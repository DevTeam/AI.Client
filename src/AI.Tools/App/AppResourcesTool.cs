namespace AI.Mcp.App;

using AI.Application.Resources;
using AI.Application.Chat;
using AI.Application.Chats;
using AI.Application.Workspace;
using AI.Application.Tools;
using AI.Contracts.Resources;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System.Text.Json;

public enum ResourceOperation { Create, Retire, CreateReview, UpdateReview, DeleteReview, DeleteHistoryCheckpoint, UndoWorkspace }

/// <summary>Manages project references; actual attachment is atomic with app_runs Submit.</summary>
[McpServerToolType]
public sealed class AppResourcesTool(IResourceService resources, IReviewService reviews,
    IHistoryCheckpointService checkpoints, IChatService chats, Func<IWorkspaceUndoGuard> guard,
    IWorkspaceUndoService undo, IAppWrites writes, IAppToolReply reply) : IAppTool
{
    public McpServerTool Create(ToolRunContext run, IAppToolReply reply) => McpServerTool.Create(ExecuteAsync,
        new McpServerToolCreateOptions
        {
            SerializerOptions = reply.Json,
            Description = "Create or retire project file and directory references; create or update mutable chat reviews. "
                          + "DeleteReview and DeleteHistoryCheckpoint require chatId and resourceId from app_read Reviews or HistoryCheckpoints. "
                          + "UndoWorkspace needs chatId and sourceMessageId of a completed turn, optionally path for a single file. "
                          + "DeleteReview also requires the preview revision to apply. Deletions and UndoWorkspace preview by default; pass dryRun false to apply. Undo requires an idle project. "
                          + "A diff review names one saved assistant change set; a message review comments on selected text. "
                          + "Create validates a path against "
                          + "the project's read grants and returns a reusable reference without reading file contents. "
                          + "Use app_read Resources to list references, and app_runs Submit to attach one to a chat turn. "
                          + "Retire needs the resource id and revision; earlier submitted turns keep their reference. "
                          + "Each mutation needs a fresh operationId, reused only to retry the same mutation."
        });

    [McpServerTool(Name = "app_resources", ReadOnly = false, Destructive = true, Idempotent = true,
        OpenWorld = false, UseStructuredContent = true, OutputSchemaType = typeof(AppWriteResult))]
    private Task<CallToolResult> ExecuteAsync(ResourceOperation operation, Guid projectId, Guid operationId,
        ChatResourceKind? kind = null, string? path = null,
        Guid? resourceId = null, long? revision = null, Guid? chatId = null,
        Guid? sourceMessageId = null, string? name = null, string[]? files = null,
        ReviewComment[]? comments = null, ChatReviewKind? reviewKind = null,
        MessageReviewComment[]? messageComments = null, bool? dryRun = null, CancellationToken cancellationToken = default)
        => writes.RunAsync(operation.ToString(), operationId, async builder =>
        {
            if (operation is ResourceOperation.DeleteReview or ResourceOperation.DeleteHistoryCheckpoint or ResourceOperation.UndoWorkspace)
            {
                var chat = chatId ?? throw new ArgumentException("'chatId' is required.");
                if (operation == ResourceOperation.UndoWorkspace)
                    return await UndoAsync(builder, projectId, chat, sourceMessageId, path, dryRun ?? true, cancellationToken);
                var id = resourceId ?? throw new ArgumentException("'resourceId' is required.");
                if (operation == ResourceOperation.DeleteHistoryCheckpoint)
                {
                    var checkpoint = (await checkpoints.ListAsync(projectId, chat, cancellationToken)).SingleOrDefault(item => item.Id == id);
                    if (checkpoint is null) return builder.Failed("History checkpoint not found.", projectId, chat);
                    if (dryRun != false)
                        return builder.Planned($"Would remove the summary of {checkpoint.CoveredMessages} messages. Messages stay in history.", projectId, chat);
                    return await checkpoints.DeleteAsync(projectId, chat, id, cancellationToken)
                        ? builder.Applied("Deleted the saved history checkpoint.", projectId, chat)
                        : builder.Failed("History checkpoint not found.", projectId, chat);
                }
                var target = await reviews.GetAsync(projectId, chat, id, cancellationToken);
                if (target is null) return builder.Failed("Review not found.", projectId, chat);
                if (dryRun != false) return builder.Planned($"Would delete review '{target.Name}'.", projectId, chat, revision: target.Revision);
                if (revision != target.Revision) return builder.Conflict(target.Revision, null, projectId, chat);
                return await reviews.DeleteAsync(projectId, chat, id, cancellationToken)
                    ? builder.Applied($"Deleted review '{target.Name}'.", projectId, chat)
                    : builder.Failed("Review not found.", projectId, chat);
            }
            if (dryRun == true) throw new ArgumentException("This operation does not support dryRun.");
            if (operation == ResourceOperation.CreateReview)
            {
                var selectedReviewKind = reviewKind ?? ChatReviewKind.Diff;
                if (selectedReviewKind == ChatReviewKind.Diff && comments is not { Length: > 0 })
                    throw new ArgumentException("A diff review needs at least one comment.");
                var review = await reviews.CreateAsync(projectId,
                    chatId ?? throw new ArgumentException("'chatId' is required."),
                    new CreateReviewRequest(sourceMessageId ?? throw new ArgumentException("'sourceMessageId' is required."),
                        name ?? throw new ArgumentException("'name' is required."), files ?? [],
                        selectedReviewKind, messageComments, comments), cancellationToken);
                return builder.Applied("Created review resource.", projectId, review.ChatId, revision: review.Revision,
                    current: JsonSerializer.SerializeToElement(review, reply.Json));
            }
            if (operation == ResourceOperation.UpdateReview)
            {
                var review = await reviews.UpdateAsync(projectId,
                    chatId ?? throw new ArgumentException("'chatId' is required."),
                    resourceId ?? throw new ArgumentException("'resourceId' is required."),
                    new UpdateReviewRequest(name ?? throw new ArgumentException("'name' is required."),
                        files ?? [], comments ?? [], revision ?? throw new ArgumentException("'revision' is required."),
                        messageComments),
                    cancellationToken);
                return review is null ? builder.Failed("Review not found.", projectId)
                    : builder.Applied("Updated review resource.", projectId, review.ChatId, revision: review.Revision,
                        current: JsonSerializer.SerializeToElement(review, reply.Json));
            }
            ResourceDefinition? result = operation switch
            {
                ResourceOperation.Create => new ResourceDefinition(await resources.CreateAsync(projectId,
                    kind ?? throw new ArgumentException("'kind' is required."),
                    path ?? throw new ArgumentException("'path' is required."), cancellationToken), 1, false),
                ResourceOperation.Retire => await resources.RetireAsync(projectId,
                    resourceId ?? throw new ArgumentException("'resourceId' is required."),
                    revision ?? throw new ArgumentException("'revision' is required."), cancellationToken),
                _ => throw new ArgumentException("Unknown resource operation.")
            };
            return result is null ? builder.Failed("Resource not found.", projectId)
                : builder.Applied(operation == ResourceOperation.Create ? "Created or reused a project reference."
                    : "Retired the project reference.", projectId, revision: result.Revision,
                    current: JsonSerializer.SerializeToElement(result, reply.Json));
        });

    private async Task<AppWriteResult> UndoAsync(AppWriteBuilder builder, Guid projectId, Guid chatId, Guid? messageId,
        string? path, bool preview, CancellationToken token)
    {
        if (messageId is null) throw new ArgumentException("'sourceMessageId' is required.");
        var message = await chats.GetReviewSourceAsync(projectId, chatId, messageId.Value, token);
        if (message?.WorkspaceChanges?.UndoId is not { } id)
            return builder.Failed("No saved file changes for this message.", projectId, chatId);
        if (!preview && await guard().IsProjectWritingAsync(projectId, token))
            return builder.Failed("Wait for active project runs before undoing files.", projectId, chatId);
        var status = preview ? await undo.StatusAsync(projectId, chatId, id, token)
            : await undo.UndoAsync(projectId, chatId, id, path, token);
        if (status is null) return builder.Failed("Undo snapshot not found.", projectId, chatId);
        if (path is not null)
        {
            var file = status.Files.FirstOrDefault(item => item.Path == path)
                ?? throw new ArgumentException("File is not in this turn's Undo snapshot.");
            status = status with { Files = [file] };
        }
        var current = JsonSerializer.SerializeToElement(status, reply.Json);
        if (preview) return builder.Planned("Checked file states for Undo.", projectId, chatId, current: current);
        if (status.Error is { } error && status.AppliedCount == 0)
            return builder.Failed(error, projectId, chatId) with { Current = current };
        return builder.Applied($"Restored {status.AppliedCount} files. {status.Error}".TrimEnd(), projectId, chatId,
            current: current) with { Error = status.Error };
    }
}

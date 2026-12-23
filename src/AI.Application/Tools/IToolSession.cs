namespace AI.Application.Tools;

using Chat;
using Contracts.Settings;
using Contracts.Tools;
using AI.Domain.Chats;
using System.Text.Json;

/// <summary>
/// A tool as the Host sees it: the function definition the provider is allowed to see, and the
/// full descriptor everything else works from. Keeping the two apart is what stops presentation
/// metadata from leaking into the model's tool list, and descriptor loss from reaching the UI.
/// </summary>
public sealed record AgentTool(
    ChatToolDefinition ModelDefinition,
    ToolDescriptor Descriptor,
    Guid ServerId,
    string OriginalName,
    string SchemaHash)
{
    // Only the App server can have calls whose timeout waits for a person rather than a tool.
    internal bool AsksTheUser => ServerId == AppMcpServer.Id && OriginalName is "ask_user" or "app_navigate" or "browser_request_control";
}

/// <summary>
/// One <c>notifications/progress</c> report from a server, as-is. A server may send none, so this
/// is an optional refinement of "still running" rather than something the UI can depend on.
/// </summary>
public sealed record ToolProgress(double Progress, double? Total, string? Message);

/// <summary>
/// What the Host is doing right now, reported as a call starts, whenever its progress changes, and
/// once more as null when it ends. Timestamping belongs to the caller, which owns the clock.
/// </summary>
public sealed record ToolActivity(
    string CallId,
    string Name,
    string Arguments,
    double? Progress = null,
    double? Total = null,
    string? Message = null);

/// <summary>A project directory grant handed to the tool server, which rejects file system paths outside of these roots.</summary>
public sealed record ToolDirectoryGrant(string Root, bool Recursive, IReadOnlyList<string> Capabilities, bool IsPrimary = false);

/// <summary>
/// Which run a tool session was opened for. A session is opened per run, so this is handed down at
/// connection time rather than asked for per call: a tool that acts on the conversation it was
/// called from should not have to be told which one that is by the model, which can be wrong about
/// it or can name somebody else's.
/// </summary>
/// <param name="Interactive">
/// Whether a person can be reached from this run. False for a run nobody is watching — a subtask
/// delegating work in the background — where anything that would stop to ask is answered "no" at
/// once instead of waiting out a timeout nobody will interrupt.
/// </param>
/// <param name="IsSubtask">
/// Whether this run was delegated by another agent. The application server uses it to reject nested
/// work immediately when every concurrency slot is held, rather than deadlocking behind its parents.
/// </param>
/// <param name="SubtaskDepth">
/// How many delegations lie between this run and the chat: 0 for the chat's own run, 1 for its
/// subtask. Compared with the configured limit before a run may delegate again.
/// </param>
public sealed record ToolRunContext(Guid ProjectId, Guid ChatId, Guid BranchId, bool Interactive,
    ChatKind Kind = default, JsonElement? KindState = null, int KindStateVersion = 1,
    bool OverlayPromptsAllowed = true, bool IsSubtask = false, int SubtaskDepth = 0,
    string? InvokedSkillId = null, IReadOnlyList<string>? SkillTargetPaths = null, string? SkillUserMessage = null,
    Skills.WorkspaceSkillPaths? ObservedSkillPaths = null, string? InvokedSkillArguments = null)
{
    public IReadOnlyList<string> WorkspaceSkillTargets() =>
        [.. SkillTargetPaths ?? [], .. ObservedSkillPaths?.Snapshot() ?? []];

    /// <summary>
    /// The paths a skill lookup answers for. A path the caller names explicitly stands in place of
    /// the ones noticed in the run: in a monorepo the subtree a skill was picked from before must
    /// not decide which of two same-named skills answers for another subtree.
    /// </summary>
    public IReadOnlyList<string> WorkspaceSkillTargets(string? targetPath) =>
        string.IsNullOrWhiteSpace(targetPath) ? WorkspaceSkillTargets() : [targetPath];

    /// <summary>
    /// No run at all: a session opened to inspect what the servers offer, never to call anything.
    /// Not interactive, because there is no conversation for an answer to return to.
    /// </summary>
    public static readonly ToolRunContext None = new(Guid.Empty, Guid.Empty, Guid.Empty, false);

    /// <summary>List host tool declarations independently of project permissions.</summary>
    public static readonly ToolRunContext Discovery = None with { IsDiscovery = true };
    public bool IsDiscovery { get; private init; }
}

/// <summary>
/// Where one call sits in the batch the model asked for, counting from one. Carried into approval
/// so a user deciding on the first of several is told there are more, rather than discovering it
/// one prompt at a time.
/// </summary>
public sealed record ToolCallPosition(int Index, int BatchSize);

/// <summary>
/// A server that was asked for but could not be started. Its tools are missing from the session;
/// the rest of the session works as usual.
/// </summary>
public sealed record ToolServerFailure(Guid ServerId, string ServerName, string Reason);

public interface IToolSession : IAsyncDisposable
{
    IReadOnlyList<AgentTool> Tools { get; }

    /// <summary>
    /// Servers left out of this session because they failed to start. One server that cannot
    /// start costs its own tools, not the whole run.
    /// </summary>
    IReadOnlyList<ToolServerFailure> Failures => [];

    string ValidateArguments(AgentTool tool, string arguments);
    Task<ToolCallResult> CallAsync(
        AgentTool tool,
        string arguments,
        IProgress<ToolProgress>? progress,
        CancellationToken cancellationToken);
}

public interface IToolSessionFactory
{
    /// <summary>
    /// Connects to the MCP servers named in <paramref name="servers"/> and presents their tools as
    /// one set. Enablement is decided by the caller from settings, because a server that is off
    /// must not be started at all — not started and then filtered out. A server that fails to
    /// start is reported in <see cref="IToolSession.Failures"/> rather than failing the call;
    /// only the caller's own cancellation ends it.
    /// </summary>
    Task<IToolSession> OpenAsync(
        IReadOnlyList<ToolDirectoryGrant> directoryGrants,
        IReadOnlySet<Guid> servers,
        ToolRunContext run,
        CancellationToken cancellationToken);
}

/// <summary>
/// One MCP server the Host knows how to reach. Directory grants are passed to every connection;
/// a server that has no use for them ignores them.
/// </summary>
public interface IMcpServerConnection
{
    Guid ServerId { get; }

    Task<IToolSession> OpenAsync(IReadOnlyList<ToolDirectoryGrant> directoryGrants, ToolRunContext run, CancellationToken cancellationToken);
}

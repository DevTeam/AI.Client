namespace AI.Mcp.App;

using AI.Application.Usage;
using AI.Contracts.Usage;
using AI.Application.Agents;
using AI.Application.Chat;
using AI.Application.Chats;
using AI.Application.Projects;
using AI.Application.Settings;
using AI.Application.Skills;
using AI.Application.Tools;
using AI.Contracts.Settings;
using AI.Contracts.Runs;
using AI.Contracts.Tools;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json;

/// <summary>
/// Runs a task in a conversation of its own and hands back only its conclusion.
/// </summary>
/// <remarks>
/// The point is the split between audiences. The subtask's whole exchange — its reasoning, every
/// tool call and every tool result — goes into <c>_meta</c>, which the contract keeps out of the
/// model-facing projection, so the user can open and read it while the caller pays context for the
/// answer alone. Delegating work this way is cheaper than reading a second chat back, which would
/// import exactly the text the delegation was meant to avoid.
///
/// Messages and results live in the parent run's registry until that run ends; no separate chat
/// is persisted. Wait and stop calls expose completed transcripts only through host metadata.
/// </remarks>
[McpServerToolType]
public sealed class AppSubtaskTool(
    Func<IAgentHarness> agent,
    IProjectService projects,
    IChatService chats,
    IGlobalSettingsRepository settings,
    IGlobalSecretStore secrets,
    IToolPresentations presentations,
    IToolResultCodec toolResultCodec,
    IAppToolReply reply,
    Func<IToolAutoApprover> autoApprover,
    ITokenUsageMeter usageMeter, IChatBranchSettingsResolver branchSettings, ISubtaskRuns runs,
    IToolCatalogRegistry? skillCalls = null) : IAppTool, IForkedSkillExecutor
{
    private const string EvidenceStart = "<subtask_evidence>";
    private const string EvidenceEnd = "</subtask_evidence>";

    private const int MaxEntryLength = 2000;

    public McpServerTool Create(ToolRunContext run, IAppToolReply reply) => new Session(this, run, reply).Create();
    private CallToolResult Failed(string error) => reply.Reply(new SubtaskSnapshot("", "", "failed", Error: error), true);

    public async Task<SkillExecutionResult> RunSkillAsync(ToolRunContext run, string skillId, string instructions,
        CancellationToken cancellationToken)
    {
        if (!SubtaskNesting.CanDelegate(run.SubtaskDepth, await settings.LoadAsync(cancellationToken)))
            return new("Failed", "Forked skill execution is unavailable at this delegation depth.");
        if (skillCalls is not null && !skillCalls.TryRecordPlaybook(run, skillId, string.Empty))
            return new("Skipped", "This forked skill already ran in this turn.");
        var candidates = await CandidatesAsync(run, null,
            runs.NextConnection(run), cancellationToken);
        var prompt = $"Execute the following skill and report the outcome.\n\n{instructions}\n\n"
            + $"User request:\n{run.SkillUserMessage}";
        var completed = await RunOneAsync(run, run.ProjectId, run.ChatId, candidates,
            skillId, prompt, _ => { }, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return new(completed.Outcome.Completed ? "Completed" : "Failed",
            completed.Outcome.Error ?? "The forked skill finished.", run.ChatId,
            Output: JsonSerializer.SerializeToElement(completed.Outcome, JsonSerializerOptions.Web));
    }

    /// <summary>
    /// Binds the tool to the run that opened the session. The tool itself is shared by every
    /// session, so the calling run cannot be held on it; the call needs it because a subtask is
    /// tracked as a child of whoever delegated it, and what identifies that parent is its branch.
    /// </summary>
    private sealed class Session(AppSubtaskTool tool, ToolRunContext run, IAppToolReply reply)
    {
        public McpServerTool Create() => McpServerTool.Create(RunAsync, new McpServerToolCreateOptions
        {
            SerializerOptions = reply.Json,
            Description = "Delegate substantial independent work to a concurrent worker. Launch early for parallel investigation, "
                + "review, research, disjoint implementation or independent verification. Returns a run-owned taskId "
                + "and queued/running status immediately. "
                + "Put essential context, absolute workspace, owned paths and restrictions in task. Continue independent work, "
                + "then collect the result with subtask_wait; do not relaunch it. The current project, chat, permissions and model "
                + "selection are supplied by the Host. A named connection overrides the marked subtask pool and inherited model. "
                + "Subtasks cannot request interactive approval. Stop of the parent run cancels its tasks."
        });

        [McpServerTool(Name = "spawn_subtask", ReadOnly = false, Destructive = false, Idempotent = false,
            OpenWorld = true, UseStructuredContent = true, OutputSchemaType = typeof(SubtaskSnapshot))]
        private Task<CallToolResult> RunAsync(
            [MinLength(1)] string task,
            [Description("Conditions the worker must verify before reporting completion.")] [MaxLength(32)] string[]? acceptanceCriteria = null,
            Guid? connectionId = null,
            [Description("Task lifetime in seconds including queue time. Defaults to one day. Use subtask_stop to cancel earlier.")]
            [Range(1, ISubtaskRuns.MaxTimeoutSeconds)] int timeoutSeconds = ISubtaskRuns.DefaultTimeoutSeconds,
            CancellationToken cancellationToken = default) =>
            tool.StartAsync(run, task, acceptanceCriteria, connectionId, timeoutSeconds, cancellationToken);
    }

    private async Task<CallToolResult> StartAsync(ToolRunContext run, string task, string[]? acceptanceCriteria,
        Guid? connectionId, int timeoutSeconds, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(task)) return Failed("Provide one nonempty task.");
        if (!SubtaskNesting.CanDelegate(run.SubtaskDepth, await settings.LoadAsync(cancellationToken)))
            return Failed("Delegation is not available from a subtask at this depth. Do the work yourself or report it as unresolved.");
        try
        {
            var candidates = await CandidatesAsync(run, connectionId,
                connectionId is null ? runs.NextConnection(run) : 0, cancellationToken);
            var prompt = Prompt(task, acceptanceCriteria);
            var snapshot = runs.Start(run, task, (activity, stopping) =>
                RunOneAsync(run, run.ProjectId, run.ChatId, candidates, task, prompt, activity, stopping), timeoutSeconds);
            return reply.Reply(snapshot, false);
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException)
        {
            return Failed(error.Message);
        }
    }

    private async Task<SubtaskCompletion> RunOneAsync(
        ToolRunContext run, Guid projectId, Guid chatId, ConnectionSettings[] candidates, string task, string prompt,
        Action<string> activity, CancellationToken cancellationToken)
    {
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        SubtaskCompletion? last = null;
        foreach (var candidate in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (runs.IsExcluded(run, candidate.Id)) continue;
            var template = new ChatCompletionRequest(candidate.BaseUrl, candidate.Model,
                await secrets.GetAsync("connection", candidate.Id, cancellationToken), string.Empty, candidate.Id, [],
                ReasoningEffort: candidate.ReasoningEffort);
            var connection = candidate.Name;
            var sink = new SubtaskSink(this, task, activity, presentations,
                (tool, arguments, ct) => autoApprover().DecideAsync(projectId, chatId, run.BranchId, tool, arguments, ct));
            activity("starting");
            // Counted in the turn that delegated the work, which the scope inherits, but apart from
            // its own answer: a fan-out is where a turn's cost usually hides.
            using var usageScope = usageMeter.Begin(new TokenUsageScope(TokenUsagePurpose.Subtask));
            try
            {
                var changes = await agent().RunAsync(new AgentRunRequest(projectId, chatId,
                        // A branch of its own keeps the subtask's workspace baseline apart from the parent's,
                        // so repeated edits here collapse against what this subtask found rather than against
                        // what the caller found. The caller is still told the total: the run is registered as
                        // its child below, and a parent's snapshot covers its children.
                        Guid.CreateVersion7(),
                        template with { Message = prompt, ContextMessages = [new ChatCompletionMessage("user", prompt)] },
                        // Nobody is behind this run, so ask_user answers itself instead of waiting for one;
                        // said once for every tool rather than per call.
                        Interactive: false,
                        ParentBranchId: run.BranchId,
                        MaxModelSteps: 40,
                        SubtaskDepth: run.SubtaskDepth + 1),
                    sink, cancellationToken);
                var rawText = sink.Answer.ToString();
                var (text, evidence) = ExtractEvidence(rawText);
                sink.Transcript.Add(new SubtaskTranscriptEntry(task, "assistant", rawText, null));
                var artifacts = changes.Files.Select(file => new SubtaskArtifact(file.Path, file.Kind.ToString(),
                    file.Additions, file.Deletions, file.PreviousPath)).ToArray();
                return new SubtaskCompletion(new SubtaskOutcome(task, text, connection, sink.Transcript.Count, sink.ToolCalls, changes.Files.Count, true, null,
                    artifacts, evidence.Checks, evidence.Unresolved, elapsed.ElapsedMilliseconds), sink.Transcript);
            }
            catch (Exception error)
            {
                // One failed subtask does not fail its siblings: the caller is told which one broke and
                // keeps whatever the others produced.
                var unavailable = !cancellationToken.IsCancellationRequested && ModelUnavailable(error);
                if (unavailable) runs.Exclude(run, candidate.Id);
                last = new SubtaskCompletion(new SubtaskOutcome(task, sink.Answer.ToString(), connection, sink.Transcript.Count, sink.ToolCalls, 0, false,
                    cancellationToken.IsCancellationRequested ? "The subtask was cancelled." : error.Message, [], [],
                    [cancellationToken.IsCancellationRequested ? "The subtask was cancelled; inspect any partial artifacts before continuing." : error.Message], elapsed.ElapsedMilliseconds), sink.Transcript);
                // Replaying a worker after a tool call could repeat a write.
                if (!unavailable || sink.ToolCalls != 0 || sink.Answer.Length != 0) break;
            }
        }
        if (last is null) throw new InvalidOperationException("No available subtask connection remains in this run.");
        return last;
    }

    private static bool ModelUnavailable(Exception error)
    {
        if (error is not HttpRequestException http) return false;
        if (http.StatusCode == System.Net.HttpStatusCode.ServiceUnavailable) return true;
        if (http.StatusCode is not (System.Net.HttpStatusCode.BadRequest or System.Net.HttpStatusCode.NotFound
            or System.Net.HttpStatusCode.Forbidden)) return false;
        var message = http.Message.ToLowerInvariant();
        return message.Contains("invalid model") || message.Contains("model_not_found")
            || message.Contains("model_unavailable") || (message.Contains("model") &&
                (message.Contains("does not exist") || message.Contains("not found")
                 || message.Contains("unavailable") || message.Contains("not available")));
    }

    /// <summary>What a subtask's turn reports, kept in memory for the outcome and its transcript.</summary>
    private sealed class SubtaskSink(AppSubtaskTool owner, string task, Action<string> reportActivity, IToolPresentations presentations,
        Func<AgentTool, string, CancellationToken, Task<ToolAutoApproval>> decide) : IAgentRunSink
    {
        // A tool message names only the call it answers, so what that call was has to be remembered
        // from the message before it — without it a result cannot be described, only dumped.
        private readonly Dictionary<string, (string Name, string Arguments)> _made = new(StringComparer.Ordinal);

        public List<SubtaskTranscriptEntry> Transcript { get; } = [];
        public System.Text.StringBuilder Answer { get; } = new();
        public int ToolCalls { get; private set; }

        public Task PersistAsync(ChatCompletionMessage message, CancellationToken cancellationToken)
        {
            if (message.ToolCalls is { Count: > 0 } calls)
            {
                ToolCalls += calls.Count;
                foreach (var call in calls) _made[call.Id] = (call.Name, call.Arguments);
                // This turn ended in tool calls, so whatever it streamed was thinking aloud on the way
                // to the answer, not the answer. Only the last turn's text is.
                Answer.Clear();
            }

            Transcript.Add(owner.Entry(task, message, _made, presentations));
            return Task.CompletedTask;
        }

        public Task TextAsync(string text, CancellationToken cancellationToken)
        {
            if (Answer.Length == 0 && text.Length > 0) reportActivity("writing");
            Answer.Append(text);
            return Task.CompletedTask;
        }

        // A subtask that reports nothing looks identical to one that has hung, so what it is doing
        // right now is forwarded to the caller's own progress channel and lands in the live row of the
        // active wait tool card.
        public Task ActivityAsync(ToolActivity? activity, CancellationToken cancellationToken)
        {
            reportActivity(activity is { } running ? ToolRef.Parse(running.Name).Name : "thinking");
            return Task.CompletedTask;
        }

        public Task TransportAsync(ChatTransportWait? wait, CancellationToken cancellationToken) => Task.CompletedTask;

        // Nobody is watching a background run, so anything that would stop to ask is refused — unless
        // the chat's own mode would have answered it without asking anyway. The subtask is told when it
        // is refused and can report what it could not do.
        public async Task<ToolApprovalAction> ApproveAsync(AgentTool tool, string arguments, long timeoutMilliseconds,
            ToolCallPosition position, CancellationToken cancellationToken) =>
            (await decide(tool, arguments, cancellationToken)).Allowed ? ToolApprovalAction.Allow : ToolApprovalAction.Deny;
    }

    private static string Prompt(string task, IReadOnlyList<string>? acceptanceCriteria)
    {
        var prompt = new System.Text.StringBuilder();
        prompt.Append(task.Trim());
        if (acceptanceCriteria is { Count: > 0 })
        {
            prompt.AppendLine().AppendLine().AppendLine("Acceptance criteria:");
            foreach (var criterion in acceptanceCriteria.Where(item => !string.IsNullOrWhiteSpace(item)))
                prompt.Append("- ").AppendLine(criterion.Trim());
        }
        prompt.AppendLine().AppendLine()
            .AppendLine("Verify your own result before finishing with as few tool calls as possible, usually one that compares the result "
                + "with its source or runs the relevant check; when cs_run is available, one script that reads both and returns only what differs "
                + "is usually that call. Fix only what failed and recheck only that; do not explore further once the "
                + "checks pass. Report only checks you actually ran; do not mark an inferred or skipped check as passed. "
                + "Write the answer and the evidence details in the language of the task above, not in English, unless the task "
                + "itself is written in another language or names the language of the report.")
            .Append("End the response with one machine-readable line in this exact form: ")
            .Append(EvidenceStart)
            .Append("{\"checks\":[{\"name\":\"check performed\",\"status\":\"Passed|Failed|NotRun\",\"details\":\"concise evidence\"}],\"unresolved\":[\"remaining issue\"]}")
            .Append(EvidenceEnd)
            .Append(". Use empty arrays when there are no checks or unresolved items.");
        return prompt.ToString();
    }

    private static (string Answer, SubtaskEvidence Evidence) ExtractEvidence(string text)
    {
        var start = text.LastIndexOf(EvidenceStart, StringComparison.Ordinal);
        if (start < 0)
            return (text, new SubtaskEvidence([], ["The subtask did not provide structured verification evidence."]));
        var jsonStart = start + EvidenceStart.Length;
        var end = text.IndexOf(EvidenceEnd, jsonStart, StringComparison.Ordinal);
        if (end < 0)
            return (text, new SubtaskEvidence([], ["The subtask returned malformed verification evidence."]));
        try
        {
            var parsed = JsonSerializer.Deserialize<ParsedSubtaskEvidence>(text[jsonStart..end], EvidenceJson);
            if (parsed is null) throw new JsonException("Empty evidence.");
            var checks = (parsed.Checks ?? []).Where(check => check is not null
                    && !string.IsNullOrWhiteSpace(check.Name)
                    && check.Status is "Passed" or "Failed" or "NotRun")
                .Select(check => check with { Name = check.Name.Trim(), Details = check.Details?.Trim() }).ToArray();
            var unresolved = (parsed.Unresolved ?? []).Where(item => !string.IsNullOrWhiteSpace(item))
                .Select(item => item.Trim()).ToArray();
            return ((text[..start] + text[(end + EvidenceEnd.Length)..]).TrimEnd(), new SubtaskEvidence(checks, unresolved));
        }
        catch (JsonException)
        {
            return (text, new SubtaskEvidence([], ["The subtask returned malformed verification evidence."]));
        }
    }

    private static readonly JsonSerializerOptions EvidenceJson = new(JsonSerializerDefaults.Web);
    private sealed record ParsedSubtaskEvidence(IReadOnlyList<SubtaskCheck>? Checks, IReadOnlyList<string>? Unresolved);
    private sealed record SubtaskEvidence(IReadOnlyList<SubtaskCheck> Checks, IReadOnlyList<string> Unresolved);

    /// <summary>
    /// Turns one message of a subtask into a line a person can read. A tool result is stored as the
    /// protocol's own JSON, and dropping that into the transcript verbatim produces escaped JSON
    /// inside escaped JSON — technically complete and practically unreadable. It is described by the
    /// same adapters that describe every other tool result instead.
    /// </summary>
    private SubtaskTranscriptEntry Entry(
        string task, ChatCompletionMessage message, Dictionary<string, (string Name, string Arguments)> made,
        IToolPresentations presentations)
    {
        if (message.ToolCallId is not { Length: > 0 } callId || !made.TryGetValue(callId, out var call))
            return new SubtaskTranscriptEntry(task, message.Role, Clamp(message.Content),
                message.ToolCalls is { Count: > 0 } named ? ToolRef.Parse(named[0].Name).Name : null);
        var described = presentations.DescribeResult(call.Name, call.Arguments,
            toolResultCodec.Read(message.Content));
        var text = described.Body is { Length: > 0 } body ? $"{described.Summary}{Environment.NewLine}{body}" : described.Summary;
        return new SubtaskTranscriptEntry(task, message.Role, Clamp(text), ToolRef.Parse(call.Name).Name);
    }

    /// <summary>
    /// Keeps one entry from swallowing the record. A single tool result can run to megabytes, and
    /// the transcript is stored in the parent's history, where that cost is paid on every read.
    /// </summary>
    private static string Clamp(string? text) =>
        text is null ? string.Empty : text.Length <= MaxEntryLength ? text : text[..MaxEntryLength] + "…";

    /// <summary>
    /// The connection the subtask speaks through: the one it was given, else one of those marked
    /// for subtasks, else the calling chat's or its project's. A named connection must be one of
    /// the user's own and switched on — the subtask chooses among what is configured, it does not
    /// describe an endpoint of its own.
    /// </summary>
    /// <param name="turn">
    /// Which unaddressed task this is. Several connections may be marked for subtasks, and the
    /// tasks that named none are dealt out over them in turn, so a fan-out is answered by several
    /// providers at once rather than queueing behind one.
    /// </param>
    private async Task<ConnectionSettings[]> CandidatesAsync(
        ToolRunContext run, Guid? requested, int turn, CancellationToken cancellationToken)
    {
        var (projectId, chatId, branchId) = (run.ProjectId, run.ChatId, run.BranchId);
        var chat = await chats.GetAsync(projectId, chatId, cancellationToken)
            ?? throw new InvalidOperationException("Chat not found.");
        var project = await projects.GetAsync(projectId, cancellationToken)
            ?? throw new InvalidOperationException("Project not found.");
        var global = await settings.LoadAsync(cancellationToken);
        // Naming a connection is exact and fails loudly. Naming none falls back to the ones marked
        // for subtasks — the whole point of that mark is that delegated work need not cost what the
        // conversation costs — and only then to whatever the conversation itself runs on.
        var marked = global.Connections.Where(item => item.ForSubtasks && item.Enabled).ToArray();
        if (requested is null && marked.Length > 0)
        {
            var available = marked.Where(item => !runs.IsExcluded(run, item.Id)).ToArray();
            if (available.Length == 0) throw new InvalidOperationException("No available subtask connection remains in this run.");
            var start = turn % available.Length;
            return [.. available[start..], .. available[..start]];
        }
        var inheritedConnectionId = branchSettings.ConnectionId(chat, branchId) ?? project.ConnectionId;
        var connection = requested is { } named
            ? global.Connections.SingleOrDefault(item => item.Id == named && item.Enabled)
              ?? throw new InvalidOperationException("No enabled connection has that id. Read the settings to see which exist.")
            : inheritedConnectionId is { } inherited
                    ? global.Connections.SingleOrDefault(item => item.Id == inherited && item.Enabled)
                      ?? throw new InvalidOperationException("The calling chat has no enabled connection.")
                    : global.Connections.SingleOrDefault(item => item.IsDefault && item.Enabled)
                      ?? throw new InvalidOperationException("The calling chat has no enabled connection.");
        if (runs.IsExcluded(run, connection.Id))
            throw new InvalidOperationException("The selected connection is unavailable for this run.");
        return [connection];
    }
}

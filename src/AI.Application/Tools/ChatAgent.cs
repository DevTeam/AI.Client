namespace AI.Application.Tools;

using Agents;
using Chat;
using Chats;
using Projects;
using Settings;
using Contracts.Chat;
using Contracts.Chats;
using Contracts.Tools;
using Contracts.Runs;
using Contracts.Settings;
using Contracts.Plans;
using Contracts.Workspace;
using Workspace;
using Instructions;
using Contracts.Instructions;
using Contracts.Skills;
using Skills;
using Usage;
using Plans;
using Contracts.Usage;
using Commands;
using System.Text;
using System.Text.Json;
using ChatKind = AI.Domain.Chats.ChatKind;

/// <remarks>
/// The tool session factory arrives as a factory rather than an instance. A session is opened per
/// run, never at construction, and the graph is circular — a tool can start a nested run, so the
/// tools depend on this agent and this agent depends on the tools. Asking for the instance here
/// closed that loop at construction time and yielded an agent holding a null factory, which failed
/// only when a run started rather than when the container was built.
/// </remarks>
public sealed class ChatAgent(IChatCompletionClient completion, Func<IToolSessionFactory> sessions,
    IProjectService projects, IGlobalSettingsRepository settings, IToolPolicyResolver policies,
    IWorkspaceChangeTracker workspace, IToolResultModelProjector modelProjector,
    IToolResultCodec toolResultCodec, IChatContextPlanner contextPlanner,
    IContextPlanDiagnostics contextDiagnostics, IChatTransportActivity transport,
    IAdaptiveContextPolicy contextPolicy, IToolCatalogRegistry toolCatalog, IToolDiscoveryGuidance toolGuidance,
    IModelContentCheckpointService checkpoints, IModelInstructionRegistry instructions,
    IModelInstructionComposer instructionComposer, IModelInstructionDiagnostics instructionDiagnostics,
    IStandingInstructions standingInstructions, IContextTokenEstimator tokenEstimator, IChatAgentInstructions agentInstructions,
    ISkillRouting skillRouting, ITokenUsageMeter usageMeter, IHistoryCheckpointService historyCheckpoints,
    IClock clock, IIdGenerator ids, Func<IChatKindPolicyRegistry> kindPolicies, IChatPlans plans,
    IConnectionContextWindowDetector contextWindows, IExecutableLocator executables,
    Func<IToolAutoApprover> autoApprover, ISubtaskRuns subtaskRuns, IToolSetMemory toolSets,
    IToolCallStandIn standIn, IParallelToolReads parallelReads, ISkillGuide? skillGuide = null) : IAgentHarness
{
    public Task<WorkspaceChangeSet> RunAsync(AgentRunRequest request, IAgentRunSink sink, CancellationToken cancellationToken) =>
        RunCoreAsync(request.ProjectId, request.ChatId, request.BranchId, request.Completion, sink.PersistAsync, sink.TextAsync,
            sink.ActivityAsync, sink.TransportAsync, sink.ApproveAsync, cancellationToken, request.Interactive,
            request.ParentBranchId, sink.DraftAsync, sink.ContextUsageAsync, sink.DraftToolCallAsync,
            request.OverlayPromptsAllowed, sink.TakeAsidesAsync, sink.StalledAsync, () => sink.JoinSignal,
            request.MaxModelSteps, request.SubtaskDepth, sink.NeedsTeamReportAsync);

    private async Task<WorkspaceChangeSet> RunCoreAsync(Guid projectId, Guid chatId, Guid branchId, ChatCompletionRequest request,
        Func<ChatCompletionMessage, CancellationToken, Task> persist,
        Func<string, CancellationToken, Task> text,
        Func<ToolActivity?, CancellationToken, Task> activity,
        Func<ChatTransportWait?, CancellationToken, Task> transportActivity,
        Func<AgentTool, string, long, ToolCallPosition, CancellationToken, Task<ToolApprovalAction>> approve,
        CancellationToken cancellationToken,
        bool interactive = true,
        Guid? parentBranchId = null,
        Func<string?, CancellationToken, Task>? draft = null,
        Func<ContextUsage, CancellationToken, Task>? contextUsage = null,
        Func<string, CancellationToken, Task>? draftToolCall = null,
        bool overlayPromptsAllowed = true,
        Func<CancellationToken, Task<IReadOnlyList<ChatCompletionMessage>>>? asides = null,
        Func<string, CancellationToken, Task>? stalledReport = null,
        Func<CancellationToken>? joinSignal = null,
        int? maxModelSteps = null,
        int subtaskDepth = 0,
        Func<CancellationToken, Task<bool>>? needsTeamReport = null)
    {
        // One key per chat, not per branch: a turn, its checkpoints and the subtasks it starts share a
        // prefix only as far as the provider's cache is routed to one place for all of them.
        request = request with { PromptCacheKey = request.PromptCacheKey ?? PromptCacheKey(chatId) };
        var estimator = tokenEstimator.ForModel(request.Model);
        using var source = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var transportScope = transport.BeginScope(transportActivity);
        var deadline = new TurnDeadline(source, MaxTurnDuration);
        var token = source.Token;
        Task Draft(string? content) => draft?.Invoke(content, token) ?? Task.CompletedTask;
        ContextPlan? lastPlan = null;
        Task Usage(ContextPlan plan, long answerTokens = 0) =>
            contextUsage?.Invoke(ToUsage(plan, answerTokens), token) ?? Task.CompletedTask;
        async Task Answer(string answer)
        {
            if (lastPlan is not null)
                await Usage(lastPlan, estimator.EstimateMessages([new ChatCompletionMessage("assistant", answer)]));
            await text(answer, token);
        }
        var global = await settings.LoadAsync(token);
        var configuredConnection = request.CredentialProfileId is { } connectionId
            ? global.Connections.SingleOrDefault(item => item.Id == connectionId)
            : global.Connections.SingleOrDefault(item => item.Model == request.Model
                && item.BaseUrl.TrimEnd('/') == request.BaseUrl.TrimEnd('/'));
        if (configuredConnection is not null)
        {
            configuredConnection = configuredConnection with { Model = request.Model };
            // Without a window set by hand, the catalog's figure for this model beats the fallback.
            configuredConnection = await contextWindows.DetectAsync(configuredConnection, token);
        }
        var project = await projects.GetAsync(projectId, token) ?? throw new InvalidOperationException("Project not found.");
        // Every server is gated the same way: enabled and not denied globally, and offered in this
        // project — not switched off here, or, for a server limited to the projects that bind it,
        // bound and switched on here. A server that fails the test is never started, so nothing it
        // could offer reaches the model or costs a process.
        bool Enabled(Guid serverId) =>
            global.McpServers.SingleOrDefault(server => server.Id == serverId) is { Enabled: true, Policy: not "Deny" } server
            && server.OfferedWith(project.McpServers.SingleOrDefault(binding => binding.Id == serverId));
        var kindPolicy = kindPolicies().Resolve(request.Kind == default ? ChatKind.Conversation : request.Kind);
        kindPolicy.ValidateState(request.KindState, request.KindStateVersion);
        var behavior = kindPolicy.Behavior;
        var servers = global.McpServers.Select(server => server.Id).Where(Enabled)
            .Where(kindPolicy.AllowsServer).ToHashSet();
        var grants = project.DirectoryGrants.Where(_ => behavior.AllowDirectoryGrants)
            .Select(grant => new ToolDirectoryGrant(grant.CanonicalRoot, grant.Recursive, grant.ToolNames,
                grant.CanonicalRoot == project.PrimaryDirectory)).ToArray();
        var subtask = parentBranchId is not null;
        var collectedSubtasks = false;
        var delegated = false;
        var run = new ToolRunContext(projectId, chatId, branchId, interactive, kindPolicy.Kind, request.KindState,
            request.KindStateVersion, overlayPromptsAllowed, subtask, subtaskDepth,
            behavior.AllowDirectoryGrants ? request.InvokedSkillId : null,
            behavior.AllowDirectoryGrants ? request.SkillTargetPaths : null, request.Message,
            behavior.AllowDirectoryGrants && !subtask ? new WorkspaceSkillPaths() : null, request.InvokedSkillArguments);
        await using var subtaskScope = subtaskRuns.Begin(run, token);
        using var catalogScope = toolCatalog.Begin(run);
        using var instructionScope = instructions.Begin(run);
        var plansAllowed = !subtask && servers.Contains(AppMcpServer.Id) && kindPolicy.AllowsTool(AppMcpServer.Id, ChatPlanResults.ToolName);
        using var planScope = plansAllowed ? await plans.BeginAsync(run, token) : null;
        // Waiting for the person stops the plan's working clock as it stops the turn's deadline.
        if (plansAllowed) deadline.PersonWait = () => plans.WaitForPerson(run);
        instructions.Upsert(run, new ModelInstruction("run.finishing", behavior.FinishingInstruction ?? FinishingInstruction,
            1_000, ModelInstructionLifetime.Run, Required: true,
            CompactContent: behavior.CompactFinishingInstruction ?? (behavior.FinishingInstruction is null ? CompactFinishingInstruction : null)));
        // Several app tools take the project and chat they act on as ids, and nothing else in the
        // context says which ones this run belongs to; a model left to guess reads lists to find them.
        if (servers.Contains(AppMcpServer.Id))
            instructions.Upsert(run, new ModelInstruction("run.context",
                $"This run: projectId {projectId}, chatId {chatId}, branchId {branchId}. The main branch id equals the chat id.",
                900, ModelInstructionLifetime.Run, Required: true));
        // A lead that has to rebuild its team's state reads every branch to do it; handed the state,
        // it reads none.
        if (request.TeamStatus is { Length: > 0 } teamStatus)
            instructions.Upsert(run, new ModelInstruction("run.team-status", teamStatus, 880,
                ModelInstructionLifetime.Run, Required: true));
        if (subtask)
            instructions.Upsert(run, new ModelInstruction("run.subtask",
                "You are a focused background worker. Execute the assigned task directly. "
                + "If a required tool is missing, use tool_search when offered and follow its invocation instructions. "
                + "Do not plan, inspect unrelated application state, or repeat successful reads and checks. "
                + (SubtaskNesting.CanDelegate(subtaskDepth, global)
                    ? "Delegate again only when the assigned work is itself independently divisible; retain each taskId, continue independent work and collect every result with subtask_wait before answering. "
                    : "Do not delegate: spawn_subtask refuses work from a subtask at this depth, so do the work yourself or report what is left as unresolved. ")
                + "For bounded reviews, aim for two to four batches of reads. Stop once you can cite evidence for the requested verdict. "
                + "A supported no-defect verdict is sufficient. Avoid speculative follow-up searches. "
                + "Keep necessary verification proportional and return a short factual result to the parent, written in the "
                + "language of the task you were given.",
                995, ModelInstructionLifetime.Run, Required: true));
        // Set while the application compacts the history itself, so its summary is accounted as a
        // compaction rather than as a checkpoint the model asked for.
        var compactingAhead = false;
        using var checkpointScope = checkpoints.Begin(run, request.Model,
            contextPolicy.ResolveCompaction(configuredConnection).HistoryKeepTokens, async (prompt, ct) =>
        {
            using var usageScope = usageMeter.Begin(new TokenUsageScope(
                compactingAhead ? TokenUsagePurpose.Compaction : TokenUsagePurpose.Checkpoint));
            return (await completion.CompleteAsync(request with
            {
                Message = prompt,
                ContextMessages = [new ChatCompletionMessage("user", prompt)],
                Tools = []
            }, ct)).Content;
        }, configuredConnection);
        var sessionFactory = servers.Count > 0 ? sessions() : null;
        var initialSession = sessionFactory is not null
            ? await sessionFactory.OpenAsync(grants, servers, run, token)
            : null;
        await using var session = initialSession is not null
            ? new RefreshableToolSession(sessionFactory!, initialSession, grants, servers, run)
            : null;
        // A server that could not start is missing from the tools without a word otherwise: the
        // model would look for its tools in vain, or quietly do the work some other way.
        void ReportUnavailableServers()
        {
            var failures = session?.Failures ?? [];
            if (failures.Count == 0)
            {
                instructions.Remove(run, "run.unavailable-servers");
                return;
            }
            instructions.Upsert(run, new ModelInstruction("run.unavailable-servers",
                "These MCP servers could not be started for this turn, so their tools are not offered: "
                + string.Join("; ", failures.Select(failure => $"{failure.ServerName} ({failure.Reason})"))
                + ". If the request needs one of them, tell the person which server failed and why.",
                960, ModelInstructionLifetime.Run, Required: true));
        }
        ReportUnavailableServers();
        if (behavior.IncludeStandingInstructions)
            await UpsertStandingAsync(run, servers.Contains(AppMcpServer.Id) && !subtask,
                await SkillsRunnableAsync(run, session?.Tools ?? [], kindPolicy, token), configuredConnection, token);
        var executionTools = session?.Tools.Where(IsExecutionTool).ToArray() ?? [];
        var approvalMode = executionTools.Length > 0
            ? await autoApprover().ModeAsync(projectId, chatId, branchId, token)
            : ToolApprovalMode.Ask;
        var installedPrograms = executionTools.Any(tool => tool.OriginalName is CommandRule.ProcessRun or CommandRule.ProcessRunSandboxed)
            ? await InstalledProgramsAsync(executables, token)
            : [];
        var runKey = new WorkspaceRunKey(projectId, chatId, branchId);
        await workspace.BeginRunAsync(runKey, grants,
            parentBranchId is { } parent ? new WorkspaceRunKey(projectId, chatId, parent) : null, token);
        async Task<WorkspaceChangeSet> FinishAsync(string answer)
        {
            var uncollected = subtaskRuns.Outstanding(run).Count;
            await subtaskRuns.StopAllAsync(run);
            if (uncollected > 0)
                answer += "\n\nSome delegated results were not collected before this run stopped. Owned subtasks have been stopped; inspect partial artifacts before continuing.";
            await Draft(null);
            await Answer(answer);
            var changes = await workspace.SnapshotAsync(runKey, token);
            if (parentBranchId is null && !changes.IsEmpty)
                changes = changes with { UndoId = await workspace.CaptureUndoAsync(runKey, changes, token) };
            await workspace.CompleteRunAsync(runKey, CancellationToken.None);
            return changes;
        }
        var context = request.ContextMessages?.ToList() ?? [new ChatCompletionMessage("user", request.Message)];
        var runStart = context.FindLastIndex(message => message.StartsTurn);
        var counts = context.Skip(Math.Max(0, runStart)).SelectMany(message => message.ToolCalls ?? [])
            .GroupBy(call => call.Name, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        var seenIds = context.SelectMany(message => message.ToolCalls ?? []).Select(call => call.Id).ToHashSet(StringComparer.Ordinal);
        // A call whose effect is not known stays refused for the rest of the run: a retried step
        // that repeats its id, or a model that replays a call from an interrupted batch, must not
        // write the same file twice. Kept by id, not by name: a write of a different file is a
        // different call. The stored history is read through the explicit marker, so it serves
        // after Stop or a restart without relying on the wording of a text.
        var effectUncertain = new HashSet<string>(StringComparer.Ordinal);
        foreach (var message in context.Where(message => message.Role == "tool" && message.ToolCallId is not null))
            if (message.EffectUnknown)
                effectUncertain.Add(message.ToolCallId!);

        // A model message carrying tool calls is only valid once every one of them has an answer.
        // When a batch is abandoned part-way — cancelled, or broken by a transport failure — the
        // call that failed and every call after it still have to be answered, or the stored history
        // becomes one the endpoint will reject and the run can never be resumed from.
        async Task AbandonAsync(IReadOnlyList<ChatToolCall> batch, int from, string reason)
        {
            for (var remaining = from; remaining < batch.Count; remaining++)
            {
                if (remaining == from) effectUncertain.Add(batch[remaining].Id);
                await persist(ToolMessage(batch[remaining].Id,
                    Error(remaining == from ? reason : "Not executed: an earlier call in the same batch did not finish."),
                    effectUnknown: remaining == from),
                    CancellationToken.None);
            }
        }

        var empty = 0;
        var compactedAfterEmpty = false;
        var interrupted = 0;
        var truncated = 0;
        var continuedAnswer = new StringBuilder();
        var stalledSteps = 0;
        var modelSteps = 0;
        int? delegationStart = null;
        var criteriaAsked = false;
        var reportAsked = false;
        var observedResults = new HashSet<(string Name, string Arguments, string Result)>();
        // The first call of each read this turn, by what it returned: a read repeated with the same
        // result is sent as a pointer to the first, not as a second copy of the same file.
        var firstReads = new Dictionary<(string Name, string Arguments, string Result), string>();
        var routed = false;
        // What the request carried in the previous step: kept, so the next request starts the same.
        var compactionMemory = new ContextCompactionMemory();
        IReadOnlyList<AgentTool>? sentTools = null;
        string? executionCapabilities = null;
        // After a failed or fruitless attempt the next waits until the request has grown again:
        // retried at every step, each would cost a summary.
        long compactAheadFrom = 0;
        // Runs mcp_app__run_skill for the routed playbook as if the model had called it: the call and its
        // result are persisted like any other, so the transcript shows the skill and a resumed run
        // sees its instructions. True when the playbook's instructions are now in the context.
        async Task<bool> LoadRoutedSkillAsync(AgentTool runSkill, SkillDefinition skill)
        {
            var call = new ChatToolCall($"route_{Guid.NewGuid():N}", runSkill.ModelDefinition.Name,
                JsonSerializer.Serialize(new { skillId = skill.Id, parameters = new { } }));
            ToolCallResult result;
            try
            {
                var arguments = session!.ValidateArguments(runSkill, call.Arguments);
                await Draft(null);
                var assistant = new ChatCompletionMessage("assistant", string.Empty, [call]);
                await persist(assistant, token);
                context.Add(assistant);
                seenIds.Add(call.Id);
                counts[call.Name] = counts.GetValueOrDefault(call.Name) + 1;
                await activity(new ToolActivity(call.Id, call.Name, arguments), token);
                try
                {
                    result = await session.CallAsync(runSkill, arguments, null, token);
                }
                catch (OperationCanceledException)
                {
                    await AbandonAsync([call], 0, "Invocation interrupted. Load the skill again if it is still needed.");
                    throw;
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    result = Error("The skill could not be loaded: " + error.Message);
                }
            }
            catch (ArgumentException)
            {
                // The schema refused the arguments before anything was persisted: leave it to the model.
                return false;
            }
            var message = ToolMessage(call.Id, result);
            await persist(message, token);
            context.Add(message);
            await activity(null, token);
            return !result.IsError;
        }

        // Told to stop calling tools, the model called one anyway. It still owes the reader an
        // account of the turn, so it is asked once more with no tools to call; the canned text is
        // only for an endpoint that cannot give even that.
        async Task<string> StalledReportAsync(IReadOnlyList<ChatCompletionMessage> messages)
        {
            await Draft(null);
            var report = new StringBuilder();
            try
            {
                await foreach (var chunk in completion.StreamAsync(request with { ContextMessages = messages, Tools = [] }, token))
                {
                    if (chunk.Content.Length == 0) continue;
                    report.Append(chunk.Content);
                    await Draft(chunk.Content);
                }
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                return StalledAnswer;
            }
            return string.IsNullOrWhiteSpace(report.ToString()) ? StalledAnswer : report.ToString();
        }

        while (true)
        {
            if (session is not null)
            {
                var latestProject = await projects.GetAsync(projectId, token)
                                    ?? throw new InvalidOperationException("Project not found.");
                var latestGrants = latestProject.DirectoryGrants.Where(_ => behavior.AllowDirectoryGrants)
                    .Select(grant => new ToolDirectoryGrant(grant.CanonicalRoot, grant.Recursive, grant.ToolNames,
                        grant.CanonicalRoot == latestProject.PrimaryDirectory)).ToArray();
                if (await session.RefreshAsync(latestGrants, token))
                {
                    await workspace.UpdateGrantsAsync(runKey, latestGrants, token);
                    instructions.Remove(run, StandingInstructions.ProjectKey);
                    if (behavior.IncludeStandingInstructions)
                        await UpsertStandingAsync(run, servers.Contains(AppMcpServer.Id) && !subtask,
                            await SkillsRunnableAsync(run, session.Tools, kindPolicy, token), configuredConnection, token);
                    ReportUnavailableServers();
                }
            }

            // A continuation after truncation is the same answer carrying on, so its draft keeps
            // growing instead of starting over.
            if (truncated == 0) await Draft(null);
            checkpoints.Update(run, context);
            var modelContext = checkpoints.Apply(run, context);
            if (maxModelSteps is { } stepLimit && modelSteps >= stepLimit)
            {
                var report = $"I stopped after the {stepLimit}-step model-step budget. Review the tool transcript for completed work; the requested task may be unfinished.";
                if (stalledReport is not null) await stalledReport(report, token);
                return await FinishAsync(report);
            }
            var permitted = new List<AgentTool>();
            if (session is not null)
            {
                var candidates = session.Tools.Where(tool => kindPolicy.AllowsTool(tool.ServerId, tool.OriginalName))
                    .Where(tool => !subtask || tool.ServerId != AppMcpServer.Id || tool.OriginalName is
                        "tool_search" or "call_tool" or "spawn_subtask" or "subtask_wait" or "subtask_stop").ToArray();
                var resolved = await policies.ResolveAsync(projectId, chatId, branchId, candidates, token);
                for (var index = 0; index < candidates.Length; index++)
                    if (resolved[index].Decision != "Deny") permitted.Add(candidates[index]);
                var capabilityText = ExecutionCapabilities(candidates, resolved, approvalMode, installedPrograms);
                if (capabilityText != executionCapabilities)
                {
                    executionCapabilities = capabilityText;
                    if (capabilityText is null) instructions.Remove(run, "run.execution-capabilities");
                    else instructions.Upsert(run, new ModelInstruction("run.execution-capabilities", capabilityText,
                        985, ModelInstructionLifetime.Run, Required: true,
                        CompactContent: ExecutionCapabilities(candidates, resolved, approvalMode, installedPrograms, compact: true),
                        AppliesToTools: ["process_run", "process_run_sandboxed", "cs_run"]));
                }
            }
            var pendingSubtasks = subtaskRuns.Outstanding(run);
            delegated |= pendingSubtasks.Count > 0;
            if (!subtask && !delegated && SubtaskNesting.CanDelegate(subtaskDepth, global)
                && permitted.Any(tool => tool.ServerId == AppMcpServer.Id && tool.OriginalName == "spawn_subtask")
                && permitted.Any(tool => tool.ServerId == AppMcpServer.Id && tool.OriginalName == "subtask_wait"))
                instructions.Upsert(run, new ModelInstruction("run.delegation",
                    "Before detailed work, identify substantial independent tasks. Prefer spawn_subtask early for separate "
                    + "review areas, competing hypotheses, research, disjoint edits or independent verification of your changes. "
                    + "For several independent, substantial review questions, launch workers before reading implementations "
                    + "unless the user or permissions preclude it. Reserve one question for yourself. Give each worker one "
                    + "question and request a concise verdict with line citations. Start your part before waiting "
                    + "and continue useful work without duplicating assignments. Handle simple or sequential work directly. "
                    + "Give workers essential context, scope, restrictions and acceptance criteria. Workers cannot request "
                    + "approval, so resolve required permissions first. Retain taskIds and evaluate results with subtask_wait.",
                    980, ModelInstructionLifetime.Run, ModelInstructionPlacement.Trailing, Required: true,
                    CompactContent: "Prefer spawn_subtask early for substantial independent reviews, investigations, disjoint edits "
                        + "or verification. Keep one part and work on it before waiting. Handle simple tasks directly. Give scope, inputs and checks. Workers cannot "
                        + "ask for approval. Continue independent work and collect taskIds with subtask_wait.",
                    AppliesToTools: ["spawn_subtask"]));
            else instructions.Remove(run, "run.delegation");
            if (maxModelSteps is { } warningLimit && modelSteps == Math.Max(1, warningLimit - 5))
                instructions.Upsert(run, new ModelInstruction("run.subtask-step-warning",
                    "Only five model steps remain. Stop exploring and complete the requested output now; verify only the essential result.",
                    995, ModelInstructionLifetime.UntilAcknowledged, Required: true));
            // A small window has no skills unless the person invoked one for this turn. Small models
            // called run_skill for skills that did not fit the task, with names of tools, and again and
            // again; each playbook then filled the window the task needed. Without the tools, the skill
            // rules and the "active skill" reminder go too.
            var withoutSkills = !contextPolicy.OffersSkills(configuredConnection) && !InvokesSkill(context);
            if (withoutSkills)
                permitted.RemoveAll(tool => tool.ServerId == AppMcpServer.Id && tool.OriginalName is "skill_search" or RunSkillTool);
            if (behavior.PinnedTools is { Count: > 0 } pinnedTools) toolCatalog.Pin(run, pinnedTools);
            // Execution and basic file tools are core in the selector, so they are offered without
            // a pin: a pin every step would narrow the rest of the selection to a handful of tools.
            toolCatalog.Update(run, permitted);
            // Once per turn, before its first step: which skill fits the new message, and which tools
            // the first steps need. The tools are pinned before the selector cuts the list.
            if (!routed)
            {
                routed = true;
                // Not in a compact window. A routed playbook is written for large models and takes much of
                // a small window; its pinned tools then crowd out the ones the request needs, and a
                // small model obeys "run this skill first" even when the route is wrong. A local model
                // given a file request was left with run_skill alone and loaded skill after skill.
                // The skills stay reachable through skill_search and run_skill.
                if (!subtask && interactive && behavior.RouteSkills && servers.Contains(AppMcpServer.Id)
                    && !contextPolicy.Resolve(configuredConnection).Compact
                    && await RouteAsync(run, context, permitted, token) is { } route)
                {
                    var runSkill = permitted.FirstOrDefault(tool =>
                        tool.ServerId == AppMcpServer.Id && tool.OriginalName == RunSkillTool);
                    var loaded = LoadsItself(route) && runSkill is not null
                                 && await LoadRoutedSkillAsync(runSkill, route.Skills[0]);
                    agentInstructions.UpsertRouteHint(run, route, loaded);
                    // The loaded playbook is now in the context, which this step was planned without.
                    if (loaded) continue;
                }
            }
            // The tools stay offered: taking them away would change the request's cached start, and
            // a call made anyway ends the run below.
            var stalled = stalledSteps >= MaxStalledSteps;
            if (stalled)
                instructions.Upsert(run, new ModelInstruction("run.stalled",
                    "Several tool calls produced no new information. Do not call another tool. Answer now: what you "
                    + "found and did, and what is missing or blocking the rest.",
                    970, ModelInstructionLifetime.Request));
            if (!subtask && behavior.UseActiveSkills && servers.Contains(AppMcpServer.Id) && !withoutSkills)
                await agentInstructions.UpsertActiveSkillAsync(run, context, token);
            else if (withoutSkills)
                agentInstructions.RemoveActiveSkill(run);
            if (pendingSubtasks.Count > 0) delegationStart ??= modelSteps;
            else delegationStart = null;
            // A focused review can drift into an audit long before the generic worker step limit.
            // Remind both sides at the point of decision, without limiting implementation work.
            if ((subtask || delegationStart.HasValue) && modelSteps - (delegationStart ?? 0) == 4)
                instructions.Upsert(run, new ModelInstruction("run.review-scope",
                    "Only for bounded reviews: conclude your assigned question now from the evidence gathered. "
                    + "A file limit is a ceiling, not a quota. Do not expand into adjacent cases. If a decisive fact is "
                    + "missing, batch only the essential lookups. State any remaining uncertainty and cite verified lines. "
                    + (pendingSubtasks.Count > 0
                        ? "Collect outstanding results with subtask_wait mode=all now if your part is supported. Do not recheck completed areas."
                        : "Return the verdict and evidence directly once supported."),
                    985, ModelInstructionLifetime.Request, Required: true));
            if (pendingSubtasks.Count > 0)
                instructions.Upsert(run, new ModelInstruction("run.subtasks",
                    "Finish only your assigned part. For a bounded review, aim for two to four batches of reads and "
                    + "stop at a supported verdict. Do not repeat worker investigations. Once only integration remains, "
                    + "call subtask_wait with mode=all and omit waitTimeoutMs. Use any if an early result unlocks work. Collect these taskIds "
                    + "before your final answer (or explicitly stop tasks you no longer need): "
                    + string.Join(", ", pendingSubtasks.Select(task => task.TaskId + " (" + task.Status + ")")),
                    990, ModelInstructionLifetime.Run, Required: true));
            else
            {
                instructions.Remove(run, "run.subtasks");
                if (collectedSubtasks)
                    instructions.Upsert(run, new ModelInstruction("run.subtask-integration",
                        "All delegated results have been collected. Integrate them now. For independent review questions, "
                        + "use supported verdicts and source citations directly. Do not repeat the workers' searches or "
                        + "reopen their files unless a specific contradiction or missing fact prevents answering. "
                        + "Report nonessential uncertainty as a limitation. If your own part is done and the requested "
                        + "evidence is present, give the combined answer now.",
                        990, ModelInstructionLifetime.UntilAcknowledged, Required: true));
                collectedSubtasks = false;
            }
            if (plansAllowed) agentInstructions.UpsertPlan(run);
            // Every step is finished and only the criteria are left: the answer this step may write
            // would be dropped at the gate below, so the check is asked for now, before it is written.
            if (plansAllowed && !criteriaAsked && plans.Current(run) is { Steps.Count: > 0 } finished
                && finished.Steps.All(step => step.IsFinished) && agentInstructions.CreateCriteriaGate(run) is { } gate)
            {
                criteriaAsked = true;
                instructions.Upsert(run, gate);
            }
            // The turn starts from the tools its branch's previous turn ended with, so its requests
            // begin as that turn's did and the provider's cached prefix still applies.
            sentTools ??= toolSets.Recall(chatId, branchId, request.Model, permitted);
            var composition = instructionComposer.Compose(run, modelContext, configuredConnection);
            var pendingTools = toolCatalog.ConsumePinned(run);
            var selection = contextPolicy.Choose(configuredConnection, request.Message, composition.Messages, permitted,
                pendingTools, sentTools, composition.Trailing is null ? 0
                    : estimator.EstimateMessages([new ChatCompletionMessage("user", composition.Trailing)]), instructions.List(run));
            var selectedTools = selection.Tools;
            var available = selectedTools.Select(item => item.ModelDefinition).ToArray();
            if (toolGuidance.ForSelection(selection) is { } discovery)
                instructions.Upsert(run, new ModelInstruction("run.tool-discovery",
                    discovery,
                    990, ModelInstructionLifetime.Request));
            else instructions.Remove(run, "run.tool-discovery");
            var calls = new List<ChatToolCall>();
            var content = new StringBuilder();
            string? finish = null;
            var chunkCount = 0;
            composition = instructionComposer.Compose(run, modelContext, configuredConnection, selectedTools);
            // Measured with the instructions and tools the request carries: they share the window.
            var stepBudget = contextPolicy.ResolveCompaction(configuredConnection, estimator.EstimateTools(available),
                composition.Trailing is null ? 0 : estimator.EstimateMessages([new ChatCompletionMessage("user", composition.Trailing)]));
            checkpoints.UpdateBudget(run, stepBudget);
            var size = estimator.EstimateMessages(composition.Messages);
            if (contextPolicy.ShouldCompactAhead(stepBudget, size, compactAheadFrom))
            {
                bool compacted;
                compactingAhead = true;
                try
                {
                    compacted = await CompactAheadAsync(run, stepBudget, token);
                }
                finally
                {
                    compactingAhead = false;
                }
                if (compacted)
                {
                    // What was read before is now a summary, so reading it again is not a repeat.
                    observedResults.Clear();
                    firstReads.Clear();
                    modelContext = checkpoints.Apply(run, context);
                    composition = instructionComposer.Compose(run, modelContext, configuredConnection, selectedTools);
                }
                // Even an accepted checkpoint waits for more input before another automatic attempt.
                compactAheadFrom = estimator.EstimateMessages(composition.Messages) + stepBudget.RetryGrowthTokens;
            }
            // The guidance and any new checkpoint are now known. Select against what will really
            // be sent, releasing definitions whose protected protocol groups were summarized away.
            selection = contextPolicy.Choose(configuredConnection, request.Message, composition.Messages, permitted,
                pendingTools, sentTools, composition.Trailing is null ? 0
                    : estimator.EstimateMessages([new ChatCompletionMessage("user", composition.Trailing)]), instructions.List(run));
            selectedTools = selection.Tools;
            sentTools = selectedTools;
            toolSets.Remember(chatId, branchId, request.Model, selectedTools);
            // With the stand-in offered, discovery hands schemas back instead of adding definitions, and
            // any permitted tool can be called: through the stand-in, or by name if the model does so.
            var deferred = selectedTools.Any(tool => tool.ModelDefinition.Name == ToolRef.CallToolName);
            toolCatalog.SetDeferred(run, deferred);
            IReadOnlyList<AgentTool> callable = deferred
                ? [.. selectedTools, .. permitted.Where(tool => !selectedTools.Any(item => item.ModelDefinition.Name == tool.ModelDefinition.Name))]
                : selectedTools;
            available = selectedTools.Select(item => item.ModelDefinition).ToArray();
            // Check discovery against the final schemas after checkpoints and guidance changed
            // the budget. Never direct the model to a control tool that was itself omitted.
            if (toolGuidance.ForSelection(selection) is { } finalDiscovery)
                instructions.Upsert(run, new ModelInstruction("run.tool-discovery", finalDiscovery,
                    990, ModelInstructionLifetime.Request));
            else instructions.Remove(run, "run.tool-discovery");
            composition = instructionComposer.Compose(run, modelContext, configuredConnection, selectedTools);
            stepBudget = contextPolicy.ResolveCompaction(configuredConnection, estimator.EstimateTools(available),
                composition.Trailing is null ? 0 : estimator.EstimateMessages([new ChatCompletionMessage("user", composition.Trailing)]));
            checkpoints.UpdateBudget(run, stepBudget);
            contextDiagnostics.RecordToolSelection(request.Model, selection);
            instructionDiagnostics.RecordInstructions(request.Model, composition.Keys, composition.EstimatedTokens);
            instructionDiagnostics.RecordInstructionSizes(request.Model, composition.Sizes ?? []);
            var plan = await contextPlanner.PlanAsync(configuredConnection, request.Model, composition.Messages, available,
                new CompletionClientSummarizer(completion, request, usageMeter), stepBudget.SummaryTargetTokens, token,
                composition.Trailing, compactionMemory);
            contextDiagnostics.Record(request.Model, plan, composition.Messages.Count, available.Length);
            lastPlan = plan;
            if (plan.HistorySummary is { } written)
            {
                // The model has just summarized the older turns to make this request fit. Kept, that
                // summary stands in for them in the rest of this run and in later turns, instead of
                // being written again for every request that would not fit without it.
                var kept = new HistoryCheckpoint(ids.Create(), written.UpToMessageId, written.Text, written.CoveredMessages,
                    written.SourceCharacters, request.Model, clock.UtcNow, HistoryCheckpointOrigin.Automatic);
                try
                {
                    await historyCheckpoints.AddAsync(projectId, chatId, kept, token);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    // Unkept, the summary still serves this run; later turns write their own.
                }
                checkpoints.PinHistory(run, kept);
                observedResults.Clear();
                firstReads.Clear();
            }
            await Usage(plan);
            if (!plan.Fits) throw new ContextWindowExceededException(plan);
            try
            {
                modelSteps++;
                await foreach (var chunk in completion.StreamAsync(
                                   request with { ContextMessages = plan.Messages, Tools = available }, token))
                {
                    chunkCount++;
                    if (chunk.ToolCalls is { } received) calls.AddRange(received);
                    if (chunk.FinishReason is { Length: > 0 } reason) finish = reason;
                    if (chunk is { ToolCallsStarted: true, ToolCallName: { Length: > 0 } starting } && draftToolCall is not null)
                        await draftToolCall(starting, token);
                    if (chunk.Content.Length == 0) continue;
                    content.Append(chunk.Content);
                    await Draft(chunk.Content);
                }
                interrupted = 0;
            }
            // A stream that broke off part-way has left nothing behind: the step is persisted only
            // once it is complete, so none of its calls ran. Asking for the step again is what the
            // person would do with Retry, and a team branch has nobody watching to press it.
            catch (Exception error) when (StreamBroke(error, token) && ++interrupted <= MaxInterruptedSteps)
            {
                await Draft(null);
                await Task.Delay(TimeSpan.FromSeconds(2 * interrupted), token);
                continue;
            }
            if (calls.Count == 0 && content.Length == 0)
            {
                // An endpoint that answers with nothing at all has not decided to stop — it has
                // failed to answer, and usually only this once. Nothing is persisted for an empty
                // turn. Keep every unacknowledged instruction: an empty provider response did not
                // act on it.
                var attempt = ++empty;
                instructionDiagnostics.RecordEmptyResponse(request.Model, attempt, finish, chunkCount, counts.Count > 0);
                instructions.Upsert(run, new ModelInstruction("response.empty",
                    "Your last response was empty. Give your answer, or call a tool if the request still needs work.",
                    980, ModelInstructionLifetime.UntilAcknowledged));
                // Long contexts are where weaker models stop answering, well inside the window they
                // declare. Before giving up, a turn with something worth summarizing is compacted once
                // and asked again; a short one has nothing to gain and fails as before.
                if (attempt > MaxEmptyTurns && !compactedAfterEmpty && await CompactAheadAsync(run, stepBudget, token))
                {
                    compactedAfterEmpty = true;
                    empty = 0;
                    observedResults.Clear();
                    firstReads.Clear();
                    modelContext = checkpoints.Apply(run, context);
                    compactAheadFrom = estimator.EstimateMessages(instructionComposer.Compose(run, modelContext, configuredConnection).Messages)
                        + stepBudget.RetryGrowthTokens;
                    continue;
                }
                if (attempt > MaxEmptyTurns)
                    throw new InvalidOperationException(
                        $"The model returned an empty response {attempt} times "
                        + $"(finish reason: {finish ?? "none"}, chunks: {chunkCount}).");
                await Task.Delay(TimeSpan.FromSeconds(empty), token);
                continue;
            }

            instructionComposer.Acknowledge(run, composition);
            empty = 0;
            if (calls.Count == 0 && Truncated(finish))
            {
                // The answer was cut at the token ceiling, not finished. Returning here would end
                // the run as a success and leave a sentence hanging, which is indistinguishable to
                // the reader from the model choosing to stop there. Instead the partial answer goes
                // back as context and the model is asked to carry on: nothing is persisted for this
                // turn, and the caller keeps appending to the same streamed message, so the
                // continuation arrives as one uninterrupted answer.
                if (++truncated > MaxTruncatedTurns)
                    throw new InvalidOperationException(
                        $"The model's answer was cut off at the token limit {MaxTruncatedTurns} times in a row.");
                context.Add(new ChatCompletionMessage("assistant", content.ToString()));
                continuedAnswer.Append(content);
                instructions.Upsert(run, new ModelInstruction("response.continue-after-truncation",
                    ContinueAfterTruncation, 900, ModelInstructionLifetime.UntilAcknowledged));
                continue;
            }

            // A parent cannot publish completion while owned work or unread results remain. Feed a
            // normal, permission-checked wait through the tool loop so its result enters history.
            if (calls.Count == 0 && !stalled && subtaskRuns.Outstanding(run) is { Count: > 0 } outstanding)
            {
                var waitTool = selectedTools.FirstOrDefault(tool => tool.ServerId == AppMcpServer.Id && tool.OriginalName == "subtask_wait");
                if (waitTool is null)
                {
                    if (!permitted.Any(tool => tool.ServerId == AppMcpServer.Id && tool.OriginalName == "subtask_wait"))
                        throw new InvalidOperationException("Cannot collect delegated work: subtask_wait is unavailable. Outstanding tasks will be stopped.");
                    toolCatalog.Pin(run, ["subtask_wait"]);
                    await Draft(null);
                    continuedAnswer.Clear();
                    continue;
                }
                calls.Add(new ChatToolCall($"collect_{Guid.CreateVersion7():N}", waitTool.ModelDefinition.Name,
                    JsonSerializer.Serialize(new { taskIds = outstanding.Select(task => task.TaskId).ToArray(), mode = "all", waitTimeoutMs = ISubtaskRuns.WaitLimitMs })));
                content.Clear();
                continuedAnswer.Clear();
            }

            truncated = 0;
            // A response without tool calls ends the turn, as the models are trained to: it is the
            // answer, published as written.
            if (calls.Count == 0)
            {
                // The plan's criteria are settled before the answer, once: an answer written over
                // criteria nobody checked reads as done when it may not be. The draft is dropped and
                // the step asked again; a second answer stands, whatever the criteria say.
                if (plansAllowed && !criteriaAsked && agentInstructions.CreateCriteriaGate(run) is { } answerGate)
                {
                    criteriaAsked = true;
                    continuedAnswer.Clear();
                    await Draft(null);
                    instructions.Upsert(run, answerGate);
                    continue;
                }
                if (!reportAsked && !stalled && needsTeamReport is not null && await needsTeamReport(token))
                {
                    reportAsked = true;
                    continuedAnswer.Clear();
                    await Draft(null);
                    instructions.Upsert(run, new ModelInstruction("team.report",
                        "Your lead has no report for this assignment. Use app_runs Submit with target Lead, mode Send, "
                        + "omitting projectId, chatId and branchId. Send Done with verified results if finished, "
                        + "or Question or Blocker if you need help. Do not claim unfinished work is done.",
                        970, ModelInstructionLifetime.Request));
                    continue;
                }
                var finalText = continuedAnswer.ToString() + content;
                continuedAnswer.Clear();
                return await FinishAsync(finalText);
            }

            // Told to stop calling tools, the model called one anyway: the loop ends here rather than
            // going round again.
            if (stalled)
            {
                var report = await StalledReportAsync(plan.Messages);
                if (stalledReport is not null) await stalledReport(report, token);
                return await FinishAsync(report);
            }

            continuedAnswer.Clear();
            var preamble = content.ToString();
            if (calls.Any(call => !seenIds.Add(call.Id)))
                throw new InvalidOperationException("Duplicate tool call IDs or excessive calls.");
            // A criterion of the plan may cite any of these as its evidence, the batch's own included.
            if (plansAllowed) foreach (var call in calls) plans.NoteCall(run, call.Id);
            var assistant = new ChatCompletionMessage("assistant", preamble, calls.ToArray());
            // Cleared first so the publication that carries the preamble also drops its draft:
            // the text changes owner without a frame showing it twice or not at all.
            await Draft(null);
            await persist(assistant, token); // Durable intent before any side effect.
            context.Add(assistant);
            checkpoints.Update(run, context);
            // The history keeps the calls as the model wrote them; what runs is the tool each one means.
            var meant = calls.Select(call => standIn.Resolve(call, permitted)).ToList();
            var toolImages = new List<string>();
            // A step is stalled only when none of its calls told the model anything new. An error
            // is information too, unless it is the same error for the same call again.
            var learned = false;
            var turnFinished = false;
            // Adjacent read-only calls that need nobody's confirmation start together, so a batch
            // takes as long as its slowest call rather than all of them in turn. Mutating, waiting
            // or approval-bound calls are barriers. Results are still recorded in the batch's order.
            using var alongside = CancellationTokenSource.CreateLinkedTokenSource(token);
            var reads = new Dictionary<int, StartedToolRead>();
            var observedSkillPath = false;
            try
            {
                for (var index = 0; index < calls.Count; index++)
                {
                    if (!reads.ContainsKey(index))
                        await parallelReads.StartAsync(meant, index, callable, session, counts, runKey, reads, alongside.Token, token);
                    var call = meant[index];
                    ToolCallResult result;
                    var effectUnknown = false;
                    try
                    {
                        token.ThrowIfCancellationRequested();
                        // The same call id after an interrupted batch could mean its effect landed;
                        // running it again would apply it twice. Say so instead.
                        if (effectUncertain.Contains(call.Id))
                            throw new ArgumentException($"Tool call '{call.Name}' has the same id as a call whose outcome is unknown; "
                                + "its effect may already have occurred. Do not repeat it with the same id; make a new call if it is still needed.");
                        if (reads.TryGetValue(index, out var read))
                        {
                            counts[call.Name] = counts.GetValueOrDefault(call.Name) + 1;
                            await activity(new ToolActivity(call.Id, call.Name, read.Arguments), token);
                            result = await read.Result;
                            await workspace.RecordEffectAsync(runKey, read.Tool.Descriptor, read.Arguments, token);
                        }
                        else
                        {
                            var tool = callable.SingleOrDefault(item => item.ModelDefinition.Name == call.Name)
                                ?? throw new ArgumentException(toolGuidance.ForUnavailableCall(call.Name, selectedTools, permitted));
                            var arguments = session!.ValidateArguments(tool, call.Arguments);
                            var policy = await PolicyAsync(projectId, chatId, branchId, tool, arguments, token);
                            // What the rules were checked against is what runs: process_run's bare program
                            // name is pinned to the file PATH found for it, and the card shows that.
                            if (policy.Command?.Subject.Arguments is { } pinned) arguments = pinned;
                            if (tool.OriginalName is CommandRule.ProcessRun or CommandRule.ProcessRunSandboxed or "cs_run" or "trigger_wait")
                            {
                                var input = System.Text.Json.Nodes.JsonNode.Parse(arguments)!;
                                var policyTimeoutMs = (int)policy.TimeoutSeconds * 1000;
                                input["timeoutMs"] = Math.Min(input["timeoutMs"]?.GetValue<int>() ?? policyTimeoutMs, policyTimeoutMs);
                                arguments = input.ToJsonString();
                            }
                            if (tool.ServerId == DefaultMcpServer.Id && tool.OriginalName is "process_run" or "process_run_sandboxed" or "process_wait")
                            {
                                var input = System.Text.Json.Nodes.JsonNode.Parse(arguments)!;
                                // Foreground patience bounds this call, not the lifetime of the managed process.
                                var wait = tool.OriginalName == "process_wait" ? 60000 : 10000;
                                input["waitTimeoutMs"] = Math.Min(input["waitTimeoutMs"]?.GetValue<int>() ?? wait, (int)policy.TimeoutSeconds * 1000);
                                arguments = input.ToJsonString();
                            }
                            if (tool.ServerId == AppMcpServer.Id && tool.OriginalName == "subtask_wait")
                            {
                                var input = System.Text.Json.Nodes.JsonNode.Parse(arguments)!;
                                input["waitTimeoutMs"] = Math.Min(input["waitTimeoutMs"]?.GetValue<int>() ?? ISubtaskRuns.WaitLimitMs,
                                    Math.Min(ISubtaskRuns.WaitLimitMs, (int)policy.TimeoutSeconds * 1000));
                                arguments = input.ToJsonString();
                            }
                            var count = counts.GetValueOrDefault(call.Name) + 1;
                            counts[call.Name] = count;
                            if (policy.Decision == "Deny") result = Error("Tool denied by current policy.");
                            else if (count > policy.MaxCalls) result = ToolCallLimitError(call.Name, count, policy);
                            // Asking to be allowed to ask is one prompt too many: the confirmation and the
                            // question put the same decision to the same person twice, and the first one
                            // tells them nothing the second does not. Deny still applies, above, so someone
                            // who does not want to be asked at all still has a way to say so.
                            else if (policy.Decision == "Ask" && !tool.AsksTheUser
                                     && await deadline.WhileWaitingForAPersonAsync(() => approve(tool, arguments, policy.TimeoutSeconds,
                                         new ToolCallPosition(index + 1, calls.Count), token)) == ToolApprovalAction.Deny)
                                // Worded for both callers: a person declining at the card, and a background run that
                                // has nobody to ask and refuses anything needing confirmation.
                                result = Error("This invocation was not approved. Do not retry it.");
                            else
                            {
                                var activeCall = new ToolActivity(call.Id, call.Name, arguments);
                                await activity(activeCall, token);
                                var current = await PolicyAsync(projectId, chatId, branchId, tool, arguments, token);
                                if (current.Decision == "Deny") result = Error("Policy changed before execution. Submit a new invocation.");
                                else
                                {
                                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                                    var callStartedMs = Environment.TickCount64;
                                    // A wait gives way to a message joining the turn: the model waits for
                                    // something to happen, and the person writing to it is that something.
                                    var joined = tool.OriginalName is "trigger_wait" or "process_wait" or "subtask_wait"
                                        ? joinSignal?.Invoke() ?? CancellationToken.None
                                        : CancellationToken.None;
                                    using var wake = joined.Register(timeout.Cancel);
                                    // A tool that is waiting on a person is not a tool that has gone quiet.
                                    // Both clocks are off while it waits: the silence timer, which would
                                    // kill the question in under a minute, and the turn's own limit, which must
                                    // not be spent on time the person took to read it.
                                    var asking = tool.AsksTheUser;
                                    // Leave a short transport margin for execution tools to report their own timeout.
                                    var patience = asking
                                        ? null
                                        : new ToolCallPatience(timeout, TimeSpan.FromSeconds(policy.TimeoutSeconds + 2));
                                    // Progress arrives on the transport's own thread while the call is in
                                    // flight, so it is forwarded fire-and-forget: a slow subscriber must
                                    // not be able to stall the tool it is reporting on.
                                    var progress = new Progress<ToolProgress>(update =>
                                    {
                                        patience?.Renew();
                                        _ = activity(
                                            activeCall with { Progress = update.Progress, Total = update.Total, Message = update.Message },
                                            CancellationToken.None);
                                    });
                                    // The baseline has to exist before the call, not after: once a write
                                    // lands there is nothing left to compare against.
                                    await workspace.RecordIntentAsync(runKey, tool.Descriptor, arguments, token);
                                    try
                                    {
                                        result = asking
                                            ? await deadline.WhileWaitingForAPersonAsync(
                                                () => session.CallAsync(tool, arguments, progress, timeout.Token))
                                            : await session.CallAsync(tool, arguments, progress, timeout.Token);
                                    }
                                    // A call that outlived its own policy timeout has failed; the turn has
                                    // not. Letting that reach the outer handler abandoned every call after
                                    // it and ended the run, so one slow server took the whole batch with
                                    // it. The run's own cancellation still does exactly that, which is the
                                    // difference this guard draws.
                                    catch (OperationCanceledException) when (!token.IsCancellationRequested && joined.IsCancellationRequested)
                                    {
                                        // The wait could not answer: cancelling the client's token ends its
                                        // own wait for the reply, so the server's structured result is thrown
                                        // away before it arrives. This turn is the one part that knows why the
                                        // call ended, so it writes the answer itself, in the result shape the
                                        // tool declares, rather than leaving the model a bare text block.
                                        result = tool.OriginalName == "trigger_wait"
                                            ? InterruptedWaitResult(arguments, Environment.TickCount64 - callStartedMs)
                                            : Text("The wait ended early because a new message joined this turn. "
                                                + "It follows these results; read it before deciding whether to wait again.");
                                    }
                                    catch (OperationCanceledException) when (!token.IsCancellationRequested)
                                    {
                                        result = Error($"The tool went silent for {policy.TimeoutSeconds} seconds. "
                                            + "Its effects may have occurred. Do not automatically repeat it.");
                                        effectUnknown = true;
                                    }

                                    await workspace.RecordEffectAsync(runKey, tool.Descriptor, arguments, token);
                                }
                            }
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        await AbandonAsync(calls, index,
                            "Invocation interrupted or timed out. Its effects may have occurred. Do not automatically repeat it.");
                        throw;
                    }
                    catch (Exception error) when (error is ArgumentException or JsonException)
                    {
                        result = Error(error.Message);
                    }
                    catch (Exception)
                    {
                        // A transport failure can happen after a side effect. Record uncertainty and stop.
                        await AbandonAsync(calls, index, "Tool transport failed; outcome unknown. Do not automatically repeat it.");
                        throw;
                    }
                    var seen = (call.Name, call.Arguments, result.ModelContent);
                    var repeated = !result.IsError
                                   && callable.FirstOrDefault(item => item.ModelDefinition.Name == call.Name) is { } used
                                   && parallelReads.CanRunAlongside(used) && !firstReads.TryAdd(seen, call.Id);
                    var message = ToolMessage(call.Id, repeated ? result with { ModelContent = RepeatedRead(firstReads[seen]) } : result, effectUnknown);
                    await persist(message, token);
                    context.Add(message);
                    var reference = ToolRef.Parse(call.Name);
                    if (!result.IsError && reference.IsBuiltIn && run.ObservedSkillPaths is { } observed)
                        observedSkillPath |= observed.Observe(reference.Name, call.Arguments);
                    if (!result.IsError
                        && callable.Any(tool => tool.ModelDefinition.Name == call.Name && tool.ServerId == AppMcpServer.Id
                            && tool.OriginalName is "subtask_wait" or "subtask_stop"))
                    {
                        subtaskRuns.Acknowledge(run, result.StructuredContent);
                        collectedSubtasks = true;
                    }
                    toolImages.AddRange(result.Content.Where(item => item.Kind == ToolContentKind.Image)
                        .Select(item => item.AssetId).OfType<string>());
                    await activity(null, token);
                    turnFinished |= !result.IsError && behavior.FinishOnSuccess is { Count: > 0 } finishingTools
                        && callable.Any(tool => tool.ServerId == AppMcpServer.Id && tool.ModelDefinition.Name == call.Name
                            && finishingTools.Contains(tool.OriginalName, StringComparer.Ordinal));
                    learned |= observedResults.Add((call.Name, call.Arguments, result.ModelContent));
                    // A bounded wait timing out is expected while work continues. Repeated snapshots
                    // and replayed terminal results still participate in the normal stall detector.
                    if (!result.IsError && callable.Any(tool => tool.ModelDefinition.Name == call.Name
                            && tool.ServerId == AppMcpServer.Id && tool.OriginalName == "subtask_wait")
                        && result.StructuredContent is { ValueKind: JsonValueKind.Object } waitResult
                        && waitResult.TryGetProperty("timedOut", out var timedOut) && timedOut.ValueKind == JsonValueKind.True)
                        learned = true;
                }
            }
            finally
            {
                // A batch left early, by an error or a stop, leaves no read running behind it.
                await alongside.CancelAsync();
                foreach (var read in reads.Values)
                    try { await read.Result; }
                    catch (Exception) { /* Its outcome went with the batch. */ }
            }
            if (turnFinished) return await FinishAsync(string.Empty);
            if (observedSkillPath && skillGuide is not null && servers.Contains(AppMcpServer.Id)
                && await SkillsRunnableAsync(run, permitted, kindPolicy, token))
                await AddWorkspaceSkillContextAsync(run, skillGuide, token);
            stalledSteps = learned ? 0 : stalledSteps + 1;
            if (toolImages.Count > 0 && configuredConnection?.ImageInput != ImageInputMode.Disabled)
                context.Add(new ChatCompletionMessage("user", "Images returned by the preceding tools:",
                    IsContextSummary: true, ImageAssetIds: toolImages));
            // Every call of the batch has its result, so a message added meanwhile can join here.
            // It is new information, so steps that found nothing new no longer count against the turn.
            if (asides is not null)
                foreach (var aside in await asides(token))
                {
                    context.Add(configuredConnection?.ImageInput == ImageInputMode.Disabled
                        ? aside with { ImageAssetIds = null }
                        : aside);
                    stalledSteps = 0;
                }
        }
    }

    private static bool IsExecutionTool(AgentTool tool) =>
        tool.OriginalName is CommandRule.ProcessRun or CommandRule.ProcessRunSandboxed or "cs_run";

    private static async Task<string[]> InstalledProgramsAsync(
        IExecutableLocator executables, CancellationToken cancellationToken)
    {
        string[] names = ["pwsh", "powershell", "python", "python3", "bash", "dotnet", "node", "git", "cmd"];
        var found = await Task.WhenAll(names.Select(async name =>
            await executables.LocateAsync(name, null, cancellationToken) is null ? null : name));
        return found.OfType<string>().ToArray();
    }

    private static string? ExecutionCapabilities(
        IReadOnlyList<AgentTool> tools,
        IReadOnlyList<EffectiveToolPolicy> policies,
        ToolApprovalMode approvalMode,
        string[] installedPrograms,
        bool compact = false)
    {
        var offered = tools.Select((tool, index) => (Tool: tool, Policy: policies[index]))
            .Where(item => IsExecutionTool(item.Tool)).ToArray();
        if (offered.Length == 0) return null;
        var text = new StringBuilder("Execution capabilities detected for this run:");
        foreach (var item in offered)
        {
            var state = item.Policy.Decision switch
            {
                "Allow" => "allowed by current policy",
                "Deny" => "denied by current policy",
                _ when approvalMode == ToolApprovalMode.FullAccess => "allowed by FullAccess mode",
                _ when approvalMode == ToolApprovalMode.Auto => "subject to automatic risk assessment",
                _ => "requires user approval unless a narrower saved rule allows the intended invocation"
            };
            text.Append("\n- ").Append(item.Tool.OriginalName).Append(": ").Append(state).Append('.');
        }
        if (compact)
            return text.Append("\nPrograms currently found on PATH: ")
                .Append(installedPrograms.Length == 0 ? "none from the standard probe list" : string.Join(", ", installedPrograms))
                .Append(". Use process_run for commands, builds, tests and installed CLI tools. It uses the host user's permissions and effective policy. cs_run remains sandboxed. ")
                .Append("For status running, prefer trigger_wait type process_completed with processSessionId set to the handle and output offsets; process_wait reads intermediate output. Do not restart or split tests. ")
                .Append("Only terminal status and exitCode establish completion. Session shutdown stops owned processes. ")
                .Append("Use process_stop only within the authorized task. Prefer cs_run for computation and bulk data processing.").ToString();
        if (offered.Any(item => item.Tool.OriginalName is CommandRule.ProcessRun or CommandRule.ProcessRunSandboxed))
        {
            text.Append("\n- Use process_run for commands, builds, tests and installed CLI tools. It runs with the host user's permissions; ")
                .Append("workingDirectory and project directory grants do not confine it. Follow the effective tool policy and saved command rules. ")
                .Append("process_run_sandboxed is for explicitly requested sandboxed execution. cs_run remains confined to session grants.");
            text.Append("\n- Both process_run variants may return status running and processId. This means the command is still running, not failed. ")
                .Append("Discover trigger_wait if needed; prefer type process_completed with processSessionId set to that handle and the returned stdoutOffset/stderrOffset for one bounded completion wait. ")
                .Append("It returns processResult with terminal status, exitCode and new output. Use process_wait for intermediate output or if trigger_wait is unavailable. ")
                .Append("Do not rerun or split a test suite because an individual wait expired. Quiet output alone does not prove a hang. ")
                .Append("Only a terminal result and exitCode establish completion; stopped and timed_out mean the check is incomplete. ")
                .Append("Full output is saved at stdoutPath/stderrPath. Use process_stop only for this session's authorized work. ")
                .Append("Session shutdown stops remaining processes, so finish waiting before reporting the verification result.");
            text.Append("\n- Programs currently found on PATH for process_run: ")
                .Append(installedPrograms.Length == 0 ? "none from the standard probe list" : string.Join(", ", installedPrograms))
                .Append(". Other programs may exist; do not assume one without checking.")
                .Append(" process_run permissions can be argument-specific, so a saved command rule may allow an intended call even when the general tool state is Ask.");
        }
        if (offered.Any(item => item.Tool.OriginalName == "cs_run" && item.Policy.Decision != "Deny"))
        {
            // One script in place of a chain of small calls is the cheapest step a run can take:
            // the model writes it once, and the calls it replaces would each cost a step and their
            // results in context.
            text.Append("\n- Prefer one cs_run script to a chain of small tool calls when the work is computation or ")
                .Append("bulk processing: counting, aggregating, parsing, comparing or transforming many files or records, ")
                .Append("exact arithmetic, or checking a hypothesis. Read inputs inside the script, pass parameters through ")
                .Append("`arguments` or `globals`, and return only the compact answer, as JSON for structured data, instead ")
                .Append("of printing raw contents. The first script of a run takes a second or two to start, later ones a few ")
                .Append("hundred milliseconds; each call is a fresh process, so keep a script self-contained. Use the code-run-csharp ")
                .Append("skill for long, risky or file-changing work.");
        }
        return text.ToString();
    }
    /// <summary>
    /// How many times a turn that produced nothing at all is asked again before the run gives up.
    /// Small on purpose: an endpoint that is genuinely answering nothing should be reported, not
    /// hammered, and the user is the one waiting through every attempt.
    /// </summary>
    private const int MaxEmptyTurns = 2;

    /// <summary>
    /// How many times in a row a step whose stream broke off is asked for again before the run
    /// fails. A provider that keeps dropping the same request is reported rather than retried forever.
    /// </summary>
    private const int MaxInterruptedSteps = 3;

    /// <summary>
    /// Whether a step failed because its stream broke off after it had started — fell silent, ended
    /// mid tool call, or lost its connection — rather than because the endpoint refused it.
    /// </summary>
    private static bool StreamBroke(Exception error, CancellationToken token) =>
        !token.IsCancellationRequested && error is ChatStreamInterruptedException or IOException
            or HttpRequestException { StatusCode: null };

    /// <summary>
    /// Summarizes what fills a context that is filling up: the earlier turns, kept as a history
    /// checkpoint, or — when they are already summarized or too small — the completed steps of a
    /// long turn in progress. False when neither was worth a summary or the model gave none.
    /// </summary>
    private async Task<bool> CompactAheadAsync(ToolRunContext run, AdaptiveCompactionBudget budget, CancellationToken token)
    {
        var minimum = budget.MinimumGainTokens;
        try
        {
            var preview = checkpoints.Preview(run, ContextCompactionScope.History);
            if (preview.CanCompact && preview.SourceTokens >= minimum
                && (await checkpoints.CompactAsync(run, budget.HistorySummaryTargetTokens, ContextCompactionScope.History, token,
                    HistoryCheckpointOrigin.Automatic, minimum)).Applied)
                return true;
            return (await checkpoints.CompactTurnAheadAsync(run, budget.HistoryKeepTokens, minimum,
                budget.SummaryTargetTokens, token)).Applied;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            // A summary that could not be written leaves the request to the deterministic compaction.
            return false;
        }
    }

    /// <summary>
    /// How many times in a row an answer may be cut off at the token ceiling and asked to continue.
    /// Each continuation is progress — a truncated turn always produced a ceiling's worth of text —
    /// so this is not a budget for patience but a stop for the pathological case: a model that has
    /// started repeating itself would otherwise be paid to do so forever, and nobody is watching,
    /// because the whole point of continuing is that it happens without anyone being told.
    /// </summary>
    private const int MaxTruncatedTurns = 5;

    /// <summary>Steps in a row in which no call told the model anything new.</summary>
    private const int MaxStalledSteps = 3;
    private const string StalledAnswer =
        "I stopped after several steps produced no new information. The request may be incomplete. "
        + "Please review the tool results and provide missing information or a different approach.";

    /// <summary>
    /// Registered as a model-only system instruction after a truncated response. It never reaches
    /// persistence or the transcript and is removed after the next provider response is accepted.
    /// </summary>
    private const string ContinueAfterTruncation =
        "Your previous message was cut off at the output token limit. Continue it from exactly where "
        + "it stopped, in the middle of the word or line if that is where the cut fell. Do not repeat "
        + "any text you have already sent, do not restate what you were doing, and do not apologise.";

    /// <summary>
    /// The base prompt, project instructions and memory index, built once per run. Their order in
    /// the preview is their order in the prompt, so the priority is taken from it. A catalog that
    /// cannot be read leaves the run without its standing layers rather than failing every chat.
    /// </summary>
    private async Task UpsertStandingAsync(ToolRunContext run, bool appToolsAvailable, bool skillsRunnable,
        ConnectionSettings? connection, CancellationToken token)
    {
        ModelContextPreview preview;
        try
        {
            preview = await standingInstructions.BuildAsync(run.ProjectId, appToolsAvailable, token, connection, skillsRunnable,
                run.SkillTargetPaths);
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
        {
            return;
        }
        for (var index = 0; index < preview.Layers.Count; index++)
        {
            if (preview.Layers[index].Content.Length == 0) continue;
            instructions.Upsert(run, new ModelInstruction(preview.Layers[index].Key, preview.Layers[index].Content,
                preview.Layers.Count - index, ModelInstructionLifetime.Run, ModelInstructionPlacement.Standing,
                UsesCapabilityInstructions: preview.Profile == "Compact" && preview.Layers[index].Key == StandingInstructions.BaseKey));
        }
    }

    private async Task AddWorkspaceSkillContextAsync(ToolRunContext run, ISkillGuide guide, CancellationToken token)
    {
        var skills = (await guide.EffectiveAsync(run.ProjectId, run.WorkspaceSkillTargets(), token))
            .Where(skill => skill.Workspace is { IsRoot: false })
            .Select(SkillCatalogEntry.Of).ToArray();
        if (skills.Length == 0) return;
        var content = "Skills available for directories used by this turn. Use the qualified ID from this list "
            + "when the task concerns its directory.\n"
            + string.Join('\n', SkillCatalogText.Lines(skills.Take(20).ToArray(), SkillCatalogForm.Brief))
            + "\nUse mcp_app__skill_search with targetPath to find further skills.";
        instructions.Upsert(run, new ModelInstruction("run.workspace-skills", content, 750, ModelInstructionLifetime.Run));
    }

    /// <summary>
    /// Whether a skill from the catalog could start in this run. A denied <c>run_skill</c> never
    /// runs, and one that asks is refused at once where nobody can answer, so a catalog offered then
    /// would only send the model to a call that fails.
    /// </summary>
    private async Task<bool> SkillsRunnableAsync(ToolRunContext run, IReadOnlyList<AgentTool> tools, IChatKindPolicy kindPolicy,
        CancellationToken token)
    {
        if (tools.FirstOrDefault(tool => tool.ServerId == AppMcpServer.Id && tool.OriginalName == RunSkillTool) is not { } tool
            || !kindPolicy.AllowsTool(tool.ServerId, tool.OriginalName)) return false;
        var policy = await policies.ResolveAsync(run.ProjectId, run.ChatId, run.BranchId, tool.ServerId, tool.OriginalName,
            tool.SchemaHash, token);
        return policy.Decision == "Allow" || policy.Decision == "Ask" && run.Interactive;
    }

    /// <summary>
    /// Asks the <c>skill-route</c> skill about the message that starts this turn, and pins the tools
    /// its first steps need. Routing that fails for any reason leaves the turn as it would have been
    /// without it.
    /// </summary>
    private async Task<SkillRoute?> RouteAsync(ToolRunContext run, IReadOnlyList<ChatCompletionMessage> context,
        IReadOnlyList<AgentTool> permitted, CancellationToken token)
    {
        SkillRoute? route;
        try
        {
            route = await skillRouting.RouteAsync(run, context, permitted, token);
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException
                                          or ArgumentException or InvalidOperationException)
        {
            return null;
        }
        if (route is not null)
            toolCatalog.Pin(run, route.Tools.Concat(route.Skills.SelectMany(skill => skill.AllowedTools ?? [])));
        return route;
    }

    /// <summary>
    /// A playbook the route names first is loaded by the application rather than suggested: told in
    /// so many words to call mcp_app__run_skill first, models still asked their own questions and did the
    /// work by hand, and the playbook's later steps — the project's first chat, opening it — never
    /// happened. Loading one only returns its instructions, so it is done without asking. A playbook
    /// with required parameters is left to the model, which has to supply them.
    /// </summary>
    private static bool LoadsItself(SkillRoute route) =>
        route is { ContinuesActive: false, Skills: [{ Kind: SkillKinds.Playbook } first, ..] }
        && !(first.ParametersSchema.ValueKind == JsonValueKind.Object
             && first.ParametersSchema.TryGetProperty("required", out var required)
             && required.ValueKind == JsonValueKind.Array && required.GetArrayLength() > 0);

    /// <summary>Whether the message that opened this turn carries a skill the person invoked.</summary>
    private static bool InvokesSkill(IReadOnlyList<ChatCompletionMessage> context) =>
        context.LastOrDefault(message => message.StartsTurn) is { } opening
        && opening.ForModel.Contains(AI.Application.Resources.ResourceModelProjection.InvokedSkillLead, StringComparison.Ordinal);

    private const string RunSkillTool = "run_skill";

    internal static string PromptCacheKey(Guid chatId) => $"chat-{chatId:N}";

    /// <summary>
    /// The run-wide rule for ending a turn. A response without tool calls is the final answer, so a
    /// model that stops to announce its next step has ended the turn there; this says not to.
    /// </summary>
    private const string FinishingInstruction =
        "Keep working with tools until the request is done. For a substantial task, you may briefly orient the user "
        + "with your first tool calls. During work, write a short user-facing note only for a meaningful finding, "
        + "a consequential decision or change of approach, a blocker, or material progress in a long run. Explain "
        + "why it matters to the user's goal. Do not narrate routine searches, edits, checks or every tool call; "
        + "do not repeat tool output. Put every sentence you write beside a tool call in assistant content, in the user's "
        + "language, alongside the next tool calls, not in reasoning or a separate reply: that text is what a progress "
        + "note is, and it is read in the conversation's language like the answer. "
        + "A reply without a tool call ends your turn and is shown to the user as your final answer, so a progress "
        + "note must not be sent as a standalone reply: include the tool calls and take the next step. Do not end by asking "
        + "permission to continue (\"Shall I…?\", \"Want me to…?\"): if the request already covers that step, do it. When a "
        + "decision is genuinely the user's, call ask_user; a question written in the reply ends your turn unanswered. "
        + "In the final answer, lead with the outcome in one or two plain sentences. Add only the few findings, "
        + "verification results and limitations needed to understand or use it; group related details and link to "
        + "sources instead of listing every step, file or command. Give a full report when the user asks for one or "
        + "the task's deliverable requires it. If blocked, state the remaining work and the specific blocker.";

    private const string CompactFinishingInstruction =
        "Complete the authorized request with tools. In assistant content alongside calls, briefly note only "
        + "meaningful findings, decisions, blockers or material progress in a long run, in the user's language; also "
        + "text beside a tool call is written in that language. "
        + "Do not narrate routine calls. "
        + "A reply without calls is final: never use it to announce another step or ask permission to continue authorized work. "
        + "Use ask_user for decisions that need the user. Lead the final answer with the outcome, then only essential "
        + "evidence and limitations; give full detail when requested or required by the deliverable.";

    /// <summary>
    /// OpenAI-compatible endpoints report the ceiling as "length"; several report the Anthropic
    /// spelling instead, and a gateway in front of either may pass through whichever it received.
    /// </summary>
    private static ContextUsage ToUsage(ContextPlan plan, long answerTokens) => new(
        plan.ContextWindowTokens,
        plan.ContextWindowSource,
        plan.InstructionTokens,
        plan.ToolDefinitionTokens,
        Math.Max(0, plan.EstimatedInputTokens - plan.InstructionTokens) + answerTokens,
        plan.ReservedOutputTokens,
        plan.OverheadTokens,
        plan.WasCompacted,
        plan.OmittedMessages);

    private static bool Truncated(string? finishReason) =>
        finishReason is "length" or "max_tokens";

    /// <summary>
    /// The longest delay a timer accepts, and therefore the longest budget a turn can be given: a
    /// deadline is there to stop a run that has gone wrong, not one the person deliberately left
    /// working, and no constant answers that for a whole day of work differently from a whole month.
    /// </summary>
    private static readonly TimeSpan MaxTurnDuration = TimeSpan.FromMilliseconds(uint.MaxValue - 1);

    /// <summary>
    /// The turn's own limit, set to <see cref="MaxTurnDuration"/>: effectively unlimited, so a turn
    /// ends by the stop button, a shutdown or an error rather than by the clock. Time spent waiting
    /// on a person does not count against it at all.
    /// </summary>
    /// <remarks>
    /// The ceiling exists to stop a run that has gone wrong, and a run stopped at a confirmation
    /// card has not gone wrong — it is doing exactly what it should. Charging the person's reading
    /// time to it meant a turn could be killed while the only thing it was waiting for was the
    /// answer sitting on screen, and the longer they thought about it the likelier that became.
    /// So the budget is given back: the ceiling measures the work, not the waiting.
    /// </remarks>
    private sealed class TurnDeadline
    {
        private readonly CancellationTokenSource _source;
        private readonly TimeSpan _budget;
        private long _expires;

        public TurnDeadline(CancellationTokenSource source, TimeSpan budget)
        {
            _source = source;
            _budget = budget;
            _expires = Environment.TickCount64 + (long)budget.TotalMilliseconds;
            Reschedule();
        }

        /// <summary>Anything else that stops while the turn waits for a person: the plan's working clock.</summary>
        public Func<IDisposable>? PersonWait { get; set; }

        public async Task<T> WhileWaitingForAPersonAsync<T>(Func<Task<T>> wait)
        {
            var started = Environment.TickCount64;
            using var paused = PersonWait?.Invoke();
            try
            {
                return await wait();
            }
            finally
            {
                _expires += Environment.TickCount64 - started;
                Reschedule();
            }
        }

        private void Reschedule()
        {
            // Handing waiting time back can push the deadline past what the runtime accepts as a
            // delay; a refused delay would end the turn with an exception instead of extending it,
            // so the extension stops at the budget itself.
            var left = TimeSpan.FromMilliseconds(Math.Clamp(_expires - Environment.TickCount64, 0, (long)_budget.TotalMilliseconds));
            try
            {
                _source.CancelAfter(left);
            }
            catch (ObjectDisposedException)
            {
                // The turn ended while the last wait was unwinding. Nothing left to extend.
            }
        }
    }

    private Task<EffectiveToolPolicy> PolicyAsync(Guid projectId, Guid chatId, Guid branchId, AgentTool tool,
        string arguments, CancellationToken token) =>
        policies.ResolveAsync(projectId, chatId, branchId, tool.ServerId, tool.OriginalName, tool.SchemaHash, arguments, token);

    // The history keeps the whole result, host metadata included; the model is sent a projection
    // without it, so a third-party server cannot smuggle anything into context through _meta.
    /// <summary>What the model is sent for a read whose result it already has from earlier in the turn.</summary>
    private static string RepeatedRead(string firstCallId) =>
        System.Text.Json.JsonSerializer.Serialize(new
        {
            unchanged = true,
            sameAs = firstCallId,
            note = "The same call returned exactly this result earlier in this turn, in call " + firstCallId
                   + "; nothing has changed since. Use that result."
        });

    private ChatCompletionMessage ToolMessage(string callId, ToolCallResult result, bool effectUnknown = false) =>
        new("tool", toolResultCodec.Write(result), ToolCallId: callId, ModelContent: result.ModelContent, EffectUnknown: effectUnknown);

    private ToolCallResult Error(string message)
    {
        var content = new[] { ToolContent.OfText(message) };
        return new ToolCallResult(content, null, null, true, modelProjector.Project(content, null, true));
    }

    private ToolCallResult Text(string message)
    {
        var content = new[] { ToolContent.OfText(message) };
        return new ToolCallResult(content, null, null, false, modelProjector.Project(content, null, false));
    }

    /// <summary>
    /// The answer for a <c>trigger_wait</c> that a new message ended. The server is willing to send
    /// this shape itself, but the client's cancellation ends its own wait for that reply, so the
    /// declared fields are written here instead: the model then reads an outcome with the wait's
    /// timing, not a sentence it has to interpret. <c>observed</c> stays out on purpose — the state of
    /// every condition lived in the cancelled call, and reporting an invented one would be worse than
    /// reporting none.
    /// </summary>
    private ToolCallResult InterruptedWaitResult(string arguments, long elapsedMs)
    {
        var input = System.Text.Json.Nodes.JsonNode.Parse(arguments);
        var conditions = (input?["conditions"] as System.Text.Json.Nodes.JsonArray)?.OfType<System.Text.Json.Nodes.JsonObject>().ToArray()
                         ?? [];
        var watched = conditions.Length == 0
            ? "the conditions"
            : $"the {conditions.Length} condition(s) it was watching";
        var structured = JsonSerializer.SerializeToElement(new
        {
            outcome = "interrupted",
            conditionIndex = (int?)null,
            type = (string?)null,
            path = (string?)null,
            processId = (int?)null,
            cpuPercent = (double?)null,
            memoryBytes = (long?)null,
            elapsedMs = Math.Max(0, elapsedMs),
            watcherOverflow = false,
            error = "A new message joined this turn. Read it before deciding whether to wait again. "
                    + $"The last state of {watched} was not read: the call ended before the server could report it.",
            timeoutMs = input?["timeoutMs"]?.GetValue<int>(),
            observed = (object?)null
        });
        var content = new[] { ToolContent.OfText(structured.GetRawText()) };
        return new ToolCallResult(content, structured, null, false, modelProjector.Project(content, structured, false));
    }

    private ToolCallResult ToolCallLimitError(string tool, int count, EffectiveToolPolicy policy)
    {
        var message = $"Tool call limit reached for '{tool}': call {count} exceeds the limit of {policy.MaxCalls} "
            + $"from the {policy.MaxCallsScope} policy. Only this tool is limited for the current run; "
            + "other available tools remain usable. Do not ask the user to continue solely because of this limit. "
            + "Continue with other tools or finish using the information already available.";
        var content = new[] { ToolContent.OfText(message) };
        var structured = JsonSerializer.SerializeToElement(new
        {
            code = "tool_call_limit_reached",
            tool,
            count,
            limit = policy.MaxCalls,
            scope = policy.MaxCallsScope,
            limitedToolOnly = true,
            otherToolsAvailable = true
        });
        return new ToolCallResult(content, structured, null, true,
            modelProjector.Project(content, structured, true));
    }

    /// <summary>
    /// Isolated, tool-free summarizer that reuses the same chat completion client as the run.
    /// The same model is asked to compress earlier turns so the planner can fall back without
    /// waiting on the model to be told to call <c>context_compact</c>; a tool list is never
    /// sent, so the summary cannot recurse into more tool calls.
    /// </summary>
    private sealed class CompletionClientSummarizer(IChatCompletionClient completion,
        ChatCompletionRequest originalRequest, ITokenUsageMeter usageMeter) : IContextSummarizer
    {
        public async Task<string> SummarizeAsync(string prompt, CancellationToken cancellationToken)
        {
            using var usageScope = usageMeter.Begin(new TokenUsageScope(TokenUsagePurpose.Compaction));
            return (await completion.CompleteAsync(originalRequest with
            {
                Message = prompt,
                ContextMessages = [new ChatCompletionMessage("user", prompt)],
                Tools = []
            }, cancellationToken)).Content;
        }
    }
}

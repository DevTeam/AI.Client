# Tool selection and adaptive context compaction

Status: implemented.

Decisions: [ADR-009](decisions/ADR-009-adaptive-context-policy.md) and
[ADR-010](decisions/ADR-010-adaptive-compaction-and-estimation.md) and
[ADR-011](decisions/ADR-011-budgeted-summary-requests.md).

## Problem

An enabled MCP catalogue can consume most of a model context window before any chat messages are
sent. In the observed case, tool definitions used 14,269 estimated tokens and left 13,123 tokens
for messages. Deterministic history compaction alone could not make the current protocol turn fit.

## Request pipeline

For every model step `ChatAgent` now:

1. applies tool permissions;
2. publishes the permitted catalogue to the run-local tool registry;
3. composes the adaptive instructions and selects tools through `IAdaptiveContextPolicy`;
4. protects tools used by the current turn and consumes pending discovery priorities;
5. plans and, when necessary, adaptively compacts the model-facing message projection;
6. calls the endpoint only when the resulting `ContextPlan` fits.

## Central adaptive policy

`AdaptiveContextPolicy` implements `IAdaptiveContextPolicy`. All
adaptive budgets, instruction admission and variants, tool ranking, tool-set replacement,
compaction thresholds, summary acceptance and estimation safety
live in this class. `StandingInstructions` reads source data, `ModelInstructionComposer` formats
selected instructions, and `ChatContextPlanner` verifies the final request using the same policy's
protocol/safety allowance.

Let `U = max(0, context window - reserved output - 256 protocol - safety)`.
Safety starts at 1,024 tokens and can increase from reported provider input counts (see below).

| Component | Budget |
|---|---|
| All instructions | `min(24,576, 60% of U)` |
| Run/step instructions, within the instruction share | `min(2,048, 10% of U)` |
| Tool definitions | `min(24,576, 20% of U)` |
| Opportunistic tool admission count | 8 below 8,192 usable tokens; 16 below 65,536; otherwise 64 |

The tool share is further reduced by the complete projected conversation, including standing
instructions, tool results and trailing guidance. It is `min(schema share, max(0, U -
max(U / 4, estimated context messages + trailing guidance)))`. At least a quarter of `U` is left
for messages even when history is short. History and tool results are projected/compacted by the existing
planner. Connection overrides, windows detected from the model catalog and the output reserve are
respected (see `20-context-management.md`); parameter count and model names do not determine the
profile. A 128K model whose catalog reports its window therefore gets the full profile instead of
the Compact one that the 32,768-token fallback forces (about 16 tools, a smaller schema share and
more frequent compaction).

The agent reselects tools after step guidance and automatic checkpoints are known, before final
planning. Definitions whose protocol groups were summarized away can then leave the request,
instead of retaining an oversized catalogue after a successful checkpoint.

Tool admission order is current-turn protocol definitions, the small control pair (`ask_user`,
`tool_search`), discovered/skill-routed tools, textual relevance, App-tool preference, smaller
schemas, and stable name. Discovered tools cannot bypass the budget. Only current-turn protocol
definitions can exceed the schema share; this does not bypass final request validation. Older
turns do not permanently pin every tool they once called.

Standing instructions use authored compact application text below 16,384 usable tokens,
or when the full source layers exceed their share. The project's own rules are retained in full; only
the text of its instruction files gives way, to their paths. Memory indexes use whole entries and
discovery pointers. The skill catalog is shown whole in the most detailed form its share allows (see
[Skills](27-skills.md#how-the-model-picks-skills)). Memory and the catalog each take their share of
what the mandatory layers leave: memory keeps at most 2,048 tokens or a quarter of the remainder,
and the catalog gets its percentage of the window up to what is still free. Neither share is
computed from what the other layer took, so a large memory index cannot shrink the catalog and a
large catalog cannot shrink memory.
Required run instructions have explicit compact variants and are retained even when the
recommendation cannot accommodate them. Optional instructions are
admitted by priority, independently of where they will be serialized.

The selected standing content is fixed for the run. A carried tool set retains its exact order
while it fits, including sets already above the current admission count. Initial opportunistic
selection uses only 80% of the schema budget; core and discovered tools can fill the whole share.
Later steps append only newly required, discovered or core capabilities, rather than admitting
tools merely because the query relevance changed. Core and discovered additions may exceed the
opportunistic count while fitting the token budget; only protocol-required definitions may exceed
that token budget. Under pressure or a necessary discovery, the set is
chosen again within the hard share and surviving tools retain their order. A stalled run keeps
its fitting tools offered and receives trailing guidance to stop calling them.

History pressure lowers the schema budget, but not below a floor: a tenth of the usable window,
or in a compact window the whole schema share (a fifth). The compact floor came from a local model
at 8,192 tokens whose history, filled by a routed playbook, left it 588 schema tokens: one tool,
`run_skill`, which it then called twelve times. History that does not fit beside the tools is
summarized or omitted by the planner instead.

A compact window does not route skills: no routing request, no automatically loaded playbook, no
pinned skill tools and no "run this skill first" guidance. Below 16,384 usable tokens
(`AdaptiveContextPolicy.OffersSkills`, the local model's 8,192-token window among them) there are
no skills at all unless the person invokes one for the turn (a skill chip in the message, whose
text then says "The user invoked the skill …"): `skill_search` and `run_skill` are not permitted,
so neither the request nor `tool_search` offers them and the `capability.skills` rule goes with
them; the standing skill catalog is empty and the "active skill" reminder is not given. The
default window of a connection whose window is unknown (32,768) keeps them. The compact base text
no longer mentions skills. Playbooks are written for large models and fill a small window, and small models
used `run_skill` for skills that did not fit the task, and even for tool names such as
`plan-update`, again and again. The application's own skills (titles, reply suggestions, tool
risk) run as separate model calls and are unaffected. A playbook is loaded once per turn for the
same arguments: the runner echoes only the parameters the playbook declares, and the comparison
treats an empty object, no arguments and the same values differently spaced as one load, so a
model that starts it over with `{}`, nothing or a made-up key gets "Skipped" instead of the
instructions again.

Protocol-required schemas come first, followed by `tool_search`, explicitly discovered schemas
and the general core set. This keeps discovery reachable in small windows without letting the
expanded core set crowd out a requested capability. If collection was omitted under schema
pressure, the parent pins `subtask_wait` for the next model step before finishing; a denied wait
is never restored through discovery.

Core tools receive priority over ordinary relevance within the remaining schema budget: `ask_user`, `tool_search`,
`call_tool` (outside compact windows), `plan_update`, `spawn_subtask`, `subtask_wait` and `subtask_stop` from the App server, `read_text_file`, `write_file`,
`edit_file`, `grep_files`, `list_directory`, `search_files`, `directory_tree`, `process_run` and
`cs_run` from the built-in server; without the navigation tools a model guessed paths and
narrowed its way through a repository with dozens of greps. Relevance is word overlap with the English tool
descriptions plus capability concepts. Words that at least a third of the descriptions share (and at least three of
them) do not count. Concepts (`IToolConcepts`) make selection independent of the request's language: keyword stems
for concepts such as File, Directory, List, Read or Delete are kept in `src/AI.Application/Search/ToolConcepts*.resx`
for English and the 16 other supported languages (ar, bn, de, es, fr, he, hi, id, it, ja, ko, pt, ru, th, vi, zh),
and `ToolConcepts` lists the concepts each built-in and App tool serves. A stem must begin a word, except in Chinese,
Japanese, Thai, Arabic and Hebrew, where it matches anywhere. Each concept the request names adds 2 to a tool's
relevance. `tool_search` answers a query in another language by its concepts and refuses only one that names no
concept, so that the model translates it. A new concept is added to every language file at once; external MCP tools
have no concepts and are matched by their descriptions only. When the request matches
some ordinary tool, ordinary tools it matches nothing of are not offered at all and stay reachable
through `tool_search`: filling the budget with them put schemas such as `app_schedule` into a bug fix
and cost every step thousands of tokens. A request that matches no description keeps the fill. Core tools also
never count as pins: a pin narrows the ordinary tools to a few beside it, which suits a skill's
first tools for one turn, not tools a run needs on every step. That narrowed limit counts ordinary
tools only (`max(8 - pins, 2)` of them): counted against the whole selection, the grown core set
alone used it up and a routed turn got no ordinary tool at all.

## Progressive tool discovery

`mcp_app__tool_search` receives a capability query and searches only tools that already passed the run's
permission policy, so a tool that asks first is found and approved when called. The query is 1–5
English words; one with letters outside the Latin script is refused with guidance to search in
English. Ranking uses the word matching skill search shares (`SearchText`): per query word, a whole
word of the tool name counts most, a word the name begins with less (`git` finds `github_issue_get`),
then the description, then parameter names and descriptions. Words are compared by their plain
forms (`files` finds `file`) and never inside another word (`read` does not find `thread`); common
words such as `the` or `tool` are ignored. A query naming a tool exactly, with or without its
server prefix, returns that tool alone, and `server` limits the search to one MCP server. It
returns bounded names and descriptions, never full schemas, best first, with `remaining` counting
further matches. The best three (`ToolCatalogRegistry.MaxPinned`) are marked `prioritized` and
pinned in the run-local registry, and their definitions become available on the next model step;
pinning every match narrowed the rest of the selection, and an exact search pins any other one.
All searches in a batch contribute to pending priorities, consumed by the next tool selection;
they do not accumulate permanent pins. A fitting carried tool set still retains the tools already offered.
Its reply explicitly says that admission depends on the schema budget. The registry is keyed by
project, chat and branch and is removed when the agent run ends. Search schemas do not contain a
changing index of omitted names; search results carry those names without changing definitions.

### Calling discovered tools through the stand-in

Outside a compact window the selection also offers the core App tool `mcp_app__call_tool`
(`ToolRef.CallToolName`), and discovery then leaves the tool list alone. Providers serialize the
tool definitions near the start of the prompt, so a pinned definition joining the list moved the
start of every later request and the provider's cache missed on the whole history: in a measured
DeepSeek run each such addition sent 140–170k tokens uncached against about 22k cached. With the
stand-in selected, the agent marks the run deferred (`IToolCatalogRegistry.SetDeferred`), and
`tool_search` pins nothing: its best three matches come back with their full description and
`inputSchema`, which stay in the history like any other result. The model calls one as
`call_tool {name, arguments}`. `IToolCallStandIn` takes the call apart before it runs: the assistant
message keeps the call as written, and the call id, policy, approval, limits and activity are those
of the named tool, resolved by exact provider-facing name or by the bare name after its server
prefix; an `arguments` string holding JSON and fields spread beside `name` are accepted. A call that
cannot be read reaches the stand-in's own server, which refuses it with guidance to search again.
In a deferred run any permitted tool can be called, through the stand-in or by its own name. The
`capability.discovery` rule and the discovery guidance describe the stand-in whenever it is
offered. A compact window does not offer it: there a schema in the history costs as much as one
in the list, and summaries drop it, so discovery pins definitions as before.

A branch's last tool list is also remembered between turns (`IToolSetMemory`, per chat, branch and
model, for an hour), so a new turn starts from the list the previous one ended with instead of
ranking afresh, and a carried list grows into the window's headroom rather than being reselected
when a required call does not fit the schema share.

### Current names and recovery after summaries

`IToolDiscoveryGuidance` formats request and error guidance in one transient service. It uses the
actual provider-facing discovery name from the selected definitions (`mcp_app__tool_search` for
App), with a `query` of a few English words, a verb and an object. It never advertises discovery when that definition is
absent, even if the tool exists in the larger permitted catalogue. The agent refreshes guidance
after final selection and any automatic checkpoint, before planning the transport request.

Current definitions are authoritative even when the entire catalogue fits. Names from previous
messages, a plan or a summary do not establish availability. Summary and merge prompts preserve
tool history as evidence rather than a current capability catalogue. An unknown call or a call to
an omitted tool receives a bounded error identifying the current recovery path; no guessed name
is translated into an executable alias. Rejected calls retain their tool-result protocol pair and
the run may continue with an offered tool under the normal permission and argument checks.

Automatic skill routing is also gated by the context planner. When its tool-free routing catalogue
cannot fit, the optional routing request is skipped and the main chat uses progressive discovery.

## Adaptive tool-result projection

`IChatContextCompactor` leaves stored `Content` and the visible transcript unchanged. Its
`IToolResultContextProjector` retains bounded process outcomes, file/application paths and ids,
errors, and diagnostic lines found in the middle of stdout/stderr or plain text. Recognized JSON
results retain those facts before spending the remaining excerpt allowance on the beginning and
end. Malformed and unknown output uses diagnostic lines and excerpts. A retained path/resource or
the original tool can retrieve the full details; the projection never includes host metadata.

If the normal 3,000 + 1,000 character allowance does not fit, compaction retries with progressively
smaller allowances down to 384 + 128. These allowances cover facts and excerpts; the marker and
labels are additional and counted by the final estimator.

Deterministic compaction first projects results, then replaces older turns with an extractive
digest, then shortens the completed head of the current turn. It works without a summarizer.
The actual current user request, system preamble, and latest protocol exchange (including parallel
calls and all their results) remain. An impossible latest exchange fails the gate instead of being
discarded. Synthetic summaries carry `IsContextSummary` in the application; they retain the user
role on the wire but do not start a new user turn or displace the real current question.

## Compaction budget and frequency

All thresholds come from `IAdaptiveContextPolicy.ResolveCompaction`. Let
`M = max(0, U - selected tool tokens - trailing guidance tokens)`, the allowance for messages,
including standing and run instructions. The reserves and tools are removed before calculating
every threshold; the agent and planner use the same basis.

| Decision | Budget |
|---|---|
| Automatic summary trigger | 70% of `M` |
| Required actual savings from an automatic checkpoint | 10% of `M`, at least one token |
| Growth before another automatic attempt | 10% of `M`, at least one token |
| Deterministic target with run-local compaction memory | 80% of `M` |
| Recent history/turn keep allowance | 20% of `M`; always retain the current turn/latest step |
| Fallback/turn summary target | `min(1,500, 10% of M)` |
| History summary target | `min(3,000, 20% of M)` |

The summary policy clamps the target to the reserved output and a quarter of usable input.
Targets below 64 tokens disable summarization. The writer measures complete source and merge
prompts with the model-bound estimator; full summary framing is measured again at acceptance.
See [request budgets and evaluation](31-context-evaluation.md) for the complete formulas.

The budget is checked before every request. Deterministic compaction runs only when the original
or carried request exceeds `M`. There is no timer or every-N-messages schedule. Its carried
projection is reused while fitting; a new cut leaves room for subsequent append-only steps.

## Prompt-cache stability

Providers cache a request by its prefix, so the request is laid out from what changes least to what
changes most:

1. standing instructions (base prompt, project instructions, memory, skill catalog);
2. run instructions that hold for the whole run (how to finish a turn, run ids);
3. the conversation, with any history checkpoint summary at its start;
4. this step's guidance — stalled run, empty response, continuation after truncation, tool
   discovery, the skill route and the active skill (`ModelInstructionPlacement.Trailing`, and any
   instruction whose lifetime is shorter than the run) — as an `<application-guidance>` block
   added to the end of the request's last message, the user's question or a tool result. Several
   chat templates reject a system message anywhere but first, and others two messages of one role
   in a row, so it is not a message of its own; only after the model's own words (an answer being
   continued) does it follow as a separate user message. Stored messages never carry it. The
   planner counts it and never compacts it.

The deterministic compaction is carried on rather than redone (`ContextCompactionMemory`): while the
next request still starts with the previous input, the previous result plus the new messages is
used as long as it fits, so its cut, trimmed tool results and digests stay put. When it has to be
redone it compacts to 80% of the limit, leaving room for the following steps.

Preserving order prevents unnecessary changes; adding a definition still changes the tools prefix.
Discovery can therefore cause an intentional cache miss. Changing transient guidance stays at the
end of the messages. The existing `PromptPrefixTracker` measures application-level prefix changes;
an unchanged prefix does not promise a cache hit at every provider.

## Compaction by the model, ahead of the limit

When messages reach 70% of `M`,
`ChatAgent` has the model summarize before anything has to be cut:

1. the earlier turns, kept as an automatic history checkpoint (below), when that frees at least a
   tenth of `M`;
2. otherwise the completed steps of the turn in progress (`CompactTurnAheadAsync`): the latest steps
   that fit the keep budget stay in full, at least the last one, and an earlier summary of the turn
   is folded into the new one. This lasts for the run.

Before applying or storing an automatic checkpoint, the policy compares the full message lists
before and after, including the summary role, prefix and retained messages. A summary that grows
the request or frees too little is rejected without replacing the existing checkpoint. Preview
eligibility uses estimated message tokens, never a character-count approximation.

A summary costs model requests and may change the cache prefix; the requests after it share a
stable, smaller prefix. Both successful and unsuccessful attempts wait for growth by another
tenth of `M` before retrying. The deterministic compaction and the planner's LLM fallback
below remain for what is left: a summary that failed, or a single step larger than the window.

## Explicit checkpoints

`app_context_compact` exposes `Preview`, `Compact` and `Reset`, each with a `scope`:

- `Turn` (default) summarizes completed work of the current turn before the compaction call. The
  checkpoint is run-local: on the next model step it replaces only the covered model-facing
  messages, keeping the current user request and the compaction tool protocol group, and it is
  discarded when the run ends.
- `History` summarizes the chat's earlier turns — all but the current one, and the one before it
  when it fits the keep budget — and keeps the summary as a history checkpoint (below), so every
  later request of the branch starts from it.

Summaries are written by `ContextSummaryWriter`: a source fitting the connection's usable token
allowance is summarized once, and a longer source is partitioned and merged within that same
allowance. Every part and merge is checked before sending. The operation has at most 64 calls and
four merge rounds. Empty parts, failures or exhausted budgets leave the original source intact.
Large tool results retain bounded diagnostics/facts and excerpts before partitioning. Summary
prompts request Goal, Constraints, Decisions, Evidence, Failures and Remaining work sections.

## History checkpoints

A history checkpoint (`HistoryCheckpoint`, stored in `{chat}.context.json` beside the chat) is a
summary that stands in for the history up to one message. When a run starts, the branch context is
built in full and the deepest checkpoint whose covered message is on the branch replaces
everything up to the first user message after it; a fork taken before that message is unaffected.
Stored messages and the visible transcript never change, and deleting the checkpoint restores the
full history for the next request.

Checkpoints are made four ways:

- the person presses Compact in the chat usage widget (`POST .../branches/{branchId}/compact`),
  which summarizes the history with the chat's connection, between turns only;
- the model calls `app_context_compact` with scope `History`;
- the agent compacts ahead of the limit (above), origin `Automatic`;
- the planner's LLM fallback: a summary it writes so that a request fits is kept and pinned for the
  rest of the run, instead of being written again for every step that would not fit without it.

The web client reads the checkpoints again as soon as a running turn reports a new summary
request, so the transcript mark appears while the turn is still going.

What stays in full is decided by size, not by count (`HistoryKeepPolicy`): recent turns are kept
from the newest back while together they fit a fifth of the connection's input window, at most
two. A chat of a few huge tool-heavy turns therefore keeps only its small last turn, or nothing
between turns — the next question then starts from the summary. The model's `History` scope always
keeps the turn in progress.

The transcript marks where the model's view begins, before the question that follows the covered
history, with the summary behind a toggle and an Undo.

## Diagnostics

Structured logs contain available and selected tool counts, available and selected schema-token
estimates, and the effective schema budget. A final context-window failure reports whether
compaction ran, how many messages were omitted and the remaining token deficit.

Context-window failures also report the total window, instruction tokens, conversation tokens and
protocol/safety allowance. When instructions and tools already exhaust the window, the error
explicitly states that history compaction cannot help. LLM fallback is skipped when the immutable
system messages and current user message cannot fit its conversation allowance.

The project settings preview shows the Compact/Full profile, window and instruction/tool shares
using existing settings rows. It uses the project/default connection and identifies that scope;
actual runs pass their chosen chat connection. Project rules exceeding the recommendation are
shown as retained, rather than silently clipped. Instruction files still have a 64 KiB read limit.

## Adaptive verification

Policy tests cover 4,096, 8,192, 16,384, 32,768, 131,072 and 250,000-token windows, growing output reserves,
instruction priorities and variants, intact project rules, current-turn protocol protection,
oversized discovered schemas, pressure eviction, and exact schema/prefix stability across steps.
Existing composition-backed chat tests run on small windows, and App-tool session tests validate
complete requests using the actual generated MCP schemas. Tests use scripted completions rather
than an external LLM.

Compared usage records carry a `PromptPrefix`: the estimated tokens shared with
the previous request of the same branch, purpose and model connection, the full estimated current
input on the same scale, and what broke the shared start — `Tools`,
`Instructions` or `History` — or nothing (`PromptPrefixTracker`, fingerprints and counts only, in memory). The
previous request's last message is allowed to be missing, since the trailing note and a continued
answer go every step. The usage widget separates actual cached input, approximate application
prefix overlap and change counts. It cannot infer provider cache expiry or total invalidation.
Older records without an overlap denominator retain usage/change counts but are excluded from
the overlap percentage. See [token usage](28-token-usage.md).

Tool selection diagnostics include `reason` (`initial`, `retained`, `expanded`, `pressure`,
`discovery`, `catalog_changed`), added/removed/changed-definition counts and an order-change flag.
They never contain prompt text, tool arguments or schema contents.

## Automatic LLM fallback

When deterministic projection and turn omission together still leave the request above the input
budget, `IChatContextPlanner.PlanAsync` falls back to a tool-free LLM summary of the older
turns. `ChatContextCompactor.CompactWithLlmAsync` reuses the same `IChatCompletionClient` as the
run, sends one user message containing the older turns and no tool list, and inserts the reply as
a `user`-role summary so untrusted history cannot be promoted to a system instruction. Token
budget for the summary comes from the policy (up to 1,500 tokens). An empty, failed or
non-improving fallback keeps the deterministic result. The final gate can fail when mandatory
input still does not fit. A persisted fallback checkpoint contains the exact summary sent,
including any final shortening, so later requests do not restore an oversized version.

## Estimation observations

`ContextTokenEstimator` counts recognized model text offline with packaged Cl100k/O200k
vocabularies; unknown models retain the conservative UTF-8 estimate. Protocol framing remains
estimated. `ContextSummaryWriter` uses the same model-bound view to budget source and merge
requests and bound multilingual results instead of multiplying tokens by two characters.
`MeteringChatCompletionClient` passes only provider-reported input usage to the adaptive policy;
estimated usage never calibrates another estimate. Reported input already includes its cached
share and is not added to cached tokens again.

The singleton `IContextEstimateSamples` holds at most 16 estimate/report pairs for each connection,
endpoint and requested model, with at most 256 keys. It stores numbers only, in memory. The policy
adds the largest positive reported-minus-estimated difference in the recent samples to the baseline
safety reserve, bounded by the window. Lower reports never reduce the baseline. Provider aliases
are attributed to the requested model; endpoint/model changes use independent observations. When
the samples expire or the application restarts the baseline applies again. This protection is
observational, not an exact tokenizer or a guarantee against every provider-specific count.

## User-visible status of automatic fallback

The fallback does not add a chat-feed notification. Diagnostics distinguish `llm_fallback` from
`input_pressure` and `reused_projection`, report saved projection tokens, and record every summary
operation's numeric outcome, transmitted tokens, call count and latency. Existing history marks
still show persisted checkpoints. Stored conversation content is unchanged.

## Making the fallback visible to the user

Three layered options, in order of effort. Each is described as a separate change so they can be
reviewed independently.

1. **Log diagnostics** (implemented). `LLM context plan` records the reason and savings;
   `LLM context summary` records the summary operation and its cost/latency inputs. No UI change.
2. **Transport-side notification.** Add a `ChatTransportWait`-style record
   `ContextCompactionNotice(int step, string kind, int omittedMessages, long estimatedTokens)`
   and report it through the existing `IChatTransportActivity.BeginScope` callback. The web
   surface already mirrors these notices in the run banner; adding one more kind is mechanical.
3. **Chat feed item.** Persist a synthetic system message in the run state, not the chat JSON,
   through `ChatRunDispatcher.ReportToolActivityAsync`. Render it as a `FeedItem` of a new
   `MessageKind.SystemNote` next to the assistant reply. Visible inline with the answer; needs
   a `MessageKind` enum entry, a `ChatFeed` renderer branch and an opt-out setting.

The order matters: option 1 lands first because it requires no UI work and gives a name to the
event that options 2 and 3 reuse. Option 3 is the only one that surfaces the event to a user
who is not looking at logs or the run banner.

## Compatibility

No chat or settings migration is required. No existing stored message is rewritten. Connections
without explicit context limits continue to use the existing defaults.

## Capability-scoped instructions in compact requests

Compact requests use a short stable core rather than the full application-tool manual. The
adaptive policy supplies one small contract for each selected application capability: discovery,
writes, security, skills, navigation, subtasks, and themes. Selection uses trusted application
server identity and tool identifiers, not user-message keywords or a separate intent classifier.
Contracts are deduplicated when several tools need the same rules. The legacy full-window guide
remains compatible; no platform-specific or model-specific prompt copies are introduced.

Schema admission reserves the corresponding contract tokens and any tool-scoped run instructions.
A schema that fits alone is insufficient if its required guidance would not fit. Instructions
needed for already-used tool calls remain mandatory; the final complete-request planner still
refuses an oversized request instead of silently removing protocol rules or user instructions.

`ModelInstruction.AppliesToTools` scopes dynamic run guidance to selected tool identifiers. The
execution-capability report, for example, is included only when a command/script tool is offered.
`UsesCapabilityInstructions` marks standing compact cores so a budget-selected compact profile
receives the same capability contracts even on a connection with a larger context window.
The initial composition has no selected capabilities; after selection the composer adds their
contracts before final planning. Existing tool retention and discovery pins continue to control
which schemas survive between steps.

Project/user instructions are never clipped by this policy. Memory and skill catalog projections
retain their existing adaptive budgets, while active skill/run controls retain their existing
lifetimes. This change does not add a summarization model, embeddings, new runtime dependencies,
or a per-phone prompt configuration. Safety and output reserves are unchanged.

Diagnostics include the size and key of every composed instruction, without its text. Individual
sizes include per-message framing and therefore need not sum to the final serialized single
system message's estimate. The request planner remains authoritative for total input cost.

`LocalAgentGreetingLiveTests` runs a Russian greeting through the production Host, dispatcher,
agent, instruction composer, budget planner, and real local model, asserting the connection uses
the package manifest's context window and the run completes. A second case grants a workspace
with two files and continues the dialogue with "какие файлы у менят есть" and "в мой директории";
it passes when the agent lists the directory and names both files. Opt in with
`AI_LOCAL_AGENT_LIVE_TEST=1` and an isolated `AI_LOCAL_MODEL_DIRECTORY`; use a different runtime
port from any active Desktop session. `AI_LOCAL_AGENT_ENGLISH_CONTROL=1` asks the same in English,
`AI_LOCAL_AGENT_TIMEOUT_SECONDS` replaces the 180-second limit, and
`AI_LOCAL_AGENT_REPORT_DIRECTORY` retains the logs and the chat transcript, also for a failed run.

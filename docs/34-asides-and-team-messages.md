# Asides and team messages

Status: `Accepted`. Scope: adding information to a branch without starting a turn, both for a person
at the composer and for a model in another branch of the same chat.

## Why

Before this change a message could only start a turn (Send), wait for one (Queue) or cut one short
(SendNow, Replace). Two things had no way through:

- **A person adding information to work in progress.** "By the way, the tests are in another
  folder" either waited behind the whole turn or interrupted it. Most of the time the model only
  needed to read it before its next step.
- **A model in one branch talking to another branch.** A team of models works in branches of one
  chat and coordinates through the main branch (see [Team work](#team-work)). Every message a
  teammate posted started a full turn of the lead and was stored as if the person had written it.

Both are the same act: *hand the branch some information; do not start a new turn for it.*

## Asides

An aside is a message submitted with `ChatSubmitMode.Aside`. What happens depends on the branch:

| Branch state | What happens |
|---|---|
| No command in flight (idle, completed, paused with only waiting messages) | The message is appended to the branch head at once, with delivery `Aside`. No model is called. |
| A command is in flight (generating, or interrupted/failed with its user message committed) | The message waits in the branch queue, marked as an aside. The running turn takes it at its next step boundary and the model reads it before its next request. It is stored with delivery `InTurn`. |
| The turn ends before another step boundary | Asides still waiting are appended right after the reply, with delivery `Aside`, before the next queued command starts. The model did not read them in that turn; they are part of the history from then on. |

### The step boundary

An aside enters a running turn only **after all results of a tool batch** and before the next model
request. Anywhere else it would split a tool call from its result, which every provider rejects. A
turn that answers without calling tools has no such boundary, so an aside sent during the final
answer becomes a plain aside after it.

Each aside joins the turn as a user message at the tool head, so the history stays a valid chain:
`assistant (tool calls) → tool results → user (aside) → assistant …`. The model sees it with a short
header saying it was added while the turn was running, so it is taken into account rather than read
as a new request that replaces the task.

### Retrying a turn

A retried turn rewinds the branch to its user message and prunes the abandoned attempt. Asides the
abandoned attempt had taken are put back into the queue, so the new attempt takes them again at its
first step boundary. Nothing the person added is lost by a retry.

### Turn boundaries

Every user message bounds a turn except an `InTurn` one, which belongs to the turn it joined: the
compact turn view keeps it among the steps, and the resume logic walks past it when looking for the
turn's user message. An `Aside` message stands between turns as an item of its own, without an
answer. Title generation counts only `Turn` messages.

The model-facing context is not regrouped: there an in-turn message is an ordinary user message
after complete tool results, which is a valid boundary for history checkpoints and compaction. It
is marked as joining the turn (`ChatCompletionMessage.JoinsTurn`), though, wherever "the current
turn" decides what the model can still do: the tools called since the turn's user message stay
protected in the tool selection, repeated calls keep counting, and the active playbook stays
active. Otherwise a lead whose charter joined its own turn lost `app_runs` under context pressure
and could not start the team it had just described.

## Composer

| Keys | Idle branch | Running branch |
|---|---|---|
| Enter | Send | **Add to the current turn** (`JoinsTurn`) |
| Ctrl+Enter | Queue, branch held | Queue after the turn |
| Ctrl+Alt+Enter | Branch | Branch |
| Esc | — | Stop |

A person's Enter during a turn is what a teammate's question is: it joins the turn in flight at its
next step, and only a turn that ends first leaves it a turn of its own — the very next one, ahead
of what was queued for later. Unlike an aside it is never left without an answer. A retry that
prunes the attempt which took it puts it back as a joining message, not as an aside. Pure asides
remain for models (`mode: Aside` in `app_runs`) and the HTTP API; the composer no longer offers
one. The queue panel shows a waiting aside with an "Aside" label: it is delivered at the next step,
not when its turn comes.

In the transcript an `InTurn` message is shown among the turn's steps with an "Added during the
turn" label, and an `Aside` message with an "Aside" label and no answer under it.

## Team messages

A message a model submits through `app_runs` carries its **sender**: the project, chat and branch of the run
that submitted it, filled in by the server from the tool run context. A model cannot set or forge it,
and the HTTP API never accepts one from a client. An optional **intent** says what the message is:

| Intent | Meaning |
|---|---|
| `question` | Needs an answer before the sender can continue |
| `answer` | Answers a question |
| `decision` | Fixes something the others must follow |
| `status` | Progress, nothing to act on |
| `blocker` | The sender is stuck and cannot continue on its own |
| `done` | The sender's part is finished; the message is its result |

`app_runs` Submit accepts `mode: Aside` and `intent`. A teammate reports `status` as an aside, which
costs the lead nothing until its next step or turn, and sends `question`, `blocker` and `done` as
ordinary messages that wake the lead. Use `target: Lead` without address IDs for either mode.
An explicit address can still point to any accessible branch, including the sender itself.
`parentMessageId` belongs to `Fork` and `Replace` only: `Send`, `Queue` and `Aside` always join the
branch head and refuse a parent message. The run dispatcher applies the same rule to submissions
from other clients, and a queued ordinary message left with an explicit parent by an older build is
released as a changed branch when that parent is no longer the branch head.

A named teammate answering its brief or a new decision, question or answer from its lead gets
one private reminder before finishing without a report. A Done, Question or Blocker sent to
the lead during that assignment counts, including a Send still queued there. An unrelated
turn does not trigger this check. If the second answer still lacks a report, the host sends
a generic blocker through the existing failure notification path. It does not forward the draft
or infer success. The roster keeps historical reports but a new assignment invalidates an older Done.

A message another branch's run sends as an ordinary message (`question`, `answer`, `blocker`,
`done`) **joins a turn in flight**: while the receiving branch has a command in flight, the turn
takes it at its next step boundary exactly like an aside, so a busy lead reads a report before its
next step instead of polling for it and then spending a whole turn on it afterwards. If that turn
ends before another boundary, the message stays queued and runs as a turn of its own, because it
needs an answer. The queue row names the sending branch and the intent. A person's messages keep
their order in the queue.

The model reads a message with a sender under a header naming the sending branch by its current
title and the intent, for example `[From branch "Backend — orders API" · question]`. The transcript
shows such a message as a card of that branch instead of a bubble of the person: the branch title,
the intent and a link that opens the branch. A message from another chat names its sender as
"Project / Chat / Branch" (the transcript reads the names from the Host, the queue row from what the
page has already loaded) and links to that branch; a sender stored before its project was recorded is
taken to be in the receiving chat's project.

## Team work

A team is rooted at a coordinating branch, normally the chat's main branch. A teammate branch can
also coordinate a subteam of its own direct children. The protocol lives in skills:

- `team-assemble` (the coordinating branch): analyses the task (goal and done, domain glossary,
  areas, phased
  plan), decomposes it into parts with owned paths and contracts (a contract one part implements and
  another tests carries its edge cases as input → output examples), and decides whether a team pays
  off — at least two parts that run at once, disjoint owned paths, contracts fixable up front, each
  part substantial. If not, it continues directly or uses `spawn_subtask` for bounded results. Otherwise it
  starts 2–4 teammates in the shared directory with inherited settings without a confirmation
  solely for the execution method. A different model or worktree setup needs an explicit choice
  unless already authorized; model recommendations use saved capability, task fit, context,
  image and price information. A subteam lead
  takes its proposal to the parent lead. It writes the "Team charter"
  into its branch as an aside and forks one "Name · Role" branch per teammate. Initial branch
  settings in a Fork are saved with the branch before its first model call. A subteam can only
  subdivide its lead's assignment and workspace mode.
- `team-coordinate` (the coordinating branch, the lead): handles team messages by intent — answers questions,
  unblocks, records decisions and sends them to the affected branches as asides, checks `done`
  against the definition of done, moves the team between phases and integrates the result.
- `team-contribute` (teammate branch): works only in the owned paths, reads its parent lead branch for
  decisions before each major step, and reports by the protocol: `status` as an aside, `question`,
  `blocker` and `done` as messages that wake the lead. It pins the file-writing tools and
  `run_skill`, starts the skills its brief names, and makes a first change in its owned paths early
  instead of reading on: a teammate that started with read-only tools once spent three hours and
  some 150 reads without writing a file. A conflict between the charter's contract, a reference
  and another teammate's work goes to the lead as a `question` at once, and the teammate carries on
  by the charter's contract until the lead decides. It may use `spawn_subtask` autonomously within
  its assigned scope, passing down contracts, owned paths, the exact workspace and Git restrictions.
  It integrates workers' results and verification evidence into one report to the lead. If its assignment warrants a subteam, it
  coordinates those children and sends one integrated result to its own lead.

Every teammate branch starts from the charter, so it inherits the whole analysis without copying it.
The charter stores conclusions rather than exploration, and each brief adds only the teammate's
goal, owned paths, contract examples, completion check and first step. Teammates make one short
execution plan, then report only new facts; questions include the concrete case, options and
recommendation, while done reports carry deliverables and verification evidence. At a phase
boundary the lead and teammate leave a compact handoff in their own branches with current results,
decisions, open questions and the next action. This preserves task-specific context when older
history is compacted without making the parent read child transcripts. The lead sends decisions
only to affected branches and shows a full team status table when it changed or the person asks.
For reads of its parent's decisions, a teammate records the last seen message id and passes it as
`afterMessageId` to `app_read` `Messages` on the next major step, so old messages are not returned
again. The id must belong to the selected branch; a branch change requires a fresh read.
The charter is written as an aside in its own step: it joins the running turn after that call's
result, which is what makes it a message the branches can start from. The forks themselves are
submitted from the coordinating branch's run, so each brief shows that branch as its sender.

`team` is a skill domain for these playbooks.

### Automatic execution choice

`chat-execution-select` is the shared policy for direct work, bounded subtasks and coordinating
teams. Working skills and team roles read its document once through `app_read` resource=Skills,
query=chat-execution-select when substantial work may have independent parts. Reading it does not
replace their active skill. Small tasks skip this lookup. No new settings or UI are involved.
Explicit user choices, existing grants, tool approvals and read-only limits remain authoritative.
Callers delegate only when briefing and integration are likely to cost less than the time saved;
they accept successful local verification with evidence and check the combined result.

Users need not ask for a team by name. `team-assemble` is reached in four ways:

- **The router.** `skill-route` puts it first for substantial independent areas needing continuing
  coordination (an API and its UI, or independent repairs across several services), or an explicit
  team request. Bounded comparisons and lookups normally stay with a working skill and subtasks.
  A broad bug can benefit too; small edits and localized bugs stay direct. A continuing task keeps
  its working skill, which reassesses execution after investigation. Team roles stay active when
  their members use subtasks. When no working skill covers substantial independent work, the router
  can select chat-execution-select itself without replacing the requested outcome.
- **Its description** names those signals, for the catalog the model reads.
- **`/team`** invokes it directly.
- **Working skills** start useful subtasks or a team after investigation, without a separate
  execution-method question. Planning skills (`code-plan`, `qa-plan`) may parallelize their own
  read-only investigation, but do not start implementation or test execution from a plan request.

`evals/AI.Routing.Evals` measures the router on messages that should and should not reach it (see
[Context request budgets and quality evaluation](31-context-evaluation.md#opt-in-model-quality-evaluation)).

The default team uses the shared directory and inherits branch settings. When requested, the team
can choose separate Git worktrees when every teammate can finish its edits from the same
committed base and the repository, clean integration checkout,
directory grants and ignored worktree paths allow them, or when the user grants a suitable
destination directory. `team-assemble` includes that choice in
the team proposal. Each teammate then edits only its assigned worktree and commits only its owned
paths on its local branch. The lead verifies and cherry-picks those commits, checks the integrated
result, and removes clean worktrees while retaining branches for recovery. `git-manage-worktree`
creates and removes the worktrees; it never pushes or deletes branches. If worktrees are not
usable, the team uses the shared directory unless that would contradict an already chosen mode.

A team role stays active while using working playbooks: teammates and coordinators read their
documents with `app_read` resource=Skills and an exact id query, then discover any missing tools.
Calling `run_skill` for a different playbook would make that helper the active task. Assembly
explicitly transitions to team-coordinate once the branches have started; role transitions and
executors still use `run_skill`; after an executor, the caller reactivates its team role and
continues the current step.

A teammate branch may launch bounded subtasks without requesting a subteam or permission solely
to delegate. Each worker stays within that teammate's assignment; the teammate remains accountable
for the result and the lead does not duplicate its workers. Subtask nesting limits govern a
subtask delegating again, not a team branch calling `spawn_subtask` for the first time.

The coordination protocol lives in the three team playbooks. Where a general skill would
conflict, the team playbook overrides it: in shared-directory mode a teammate never changes the
Git state of the shared working directory (committing is the lead's, at integration); in worktree
mode its Git changes stay on its own branch. A teammate takes questions to the lead before the
user. `code-plan` mentions `team-assemble` when its plan splits
into parallel parts on disjoint files, and the help of the send button and the branch row tells
the guide about asides and team branches.

A loaded playbook stays active only for the last few user messages (see
[Skills](27-skills.md)), and team messages are user messages. So a message that carries an intent
and comes from the same chat names the protocol in its header: "team message from the lead: keep
to the team-contribute protocol" in a teammate's branch, "team message to the lead: handle it with
the team-coordinate protocol" in the coordinating branch. A fork or a message without an intent gets no
such line.

Nobody polls. Waiting for an answer means ending the turn: the answer arrives as a message and wakes
the branch. Reading the same branch again and again brings nothing new and stops the turn as a
stall. A teammate whose turn does stop that way reports it by itself: the dispatcher sends the
model's account of the stall to its parent lead branch as a `blocker`, which wakes that lead
(see the stall rule in [Hidden model instructions](22-hidden-model-instructions-and-run-completion.md)).
A teammate's branch is recognised by its first message: a team message its parent lead sent.

### Identity

Every teammate has one identity, `Name · Role` ("Ada · Backend"), stored on its branch as
`ChatBranch.Member` and shown the same way everywhere:

- `app_runs` Fork takes `memberName` and `role` instead of `title`; the branch is named
  "Name · Role" by the server. The name is unique in the chat (case-insensitive) and is refused at
  submission, while the lead can still pick another. Names come in order from a fixed list in
  `team-assemble` (Ada, Bo, Cleo, …), so the model does not invent them.
- The chat gives each teammate a distinct accent starting with teal. Subsequent choices maximise
  the minimum distance in the OKLab a/b plane to the colours already in use. After all sixteen
  have been assigned, colours repeat in palette order. The colour is chosen where the fork is accepted
  (`ChatBranchMember.Next`) and travels with the queued command, and the domain keeps it as long as
  it is still free: every fork runs in a branch of its own, so the branches reach the chat in
  whatever order those runs commit, and a colour taken from that order would hand the same team
  different swatches from run to run. The colour is drawn as a dot in the sidebar's
  branch row and in the queue, and as the left edge and dot of the teammate's cards in the
  transcript. Only a known swatch reaches a style, as the component's `--member-color`.
- Message headers, sender cards and queue rows name a teammate by its identity, not by the branch
  title, so renaming the branch by hand changes nothing about how it is signed. In a chat with
  teammates the coordinating branch is "Lead" (the model reads "From the lead").
- The charter's teammate table starts with the identity and the branchId; the skills tell everyone
  to name each other only by identity in plans, decisions and reports.

### Guide

The application guide has a "Team work" topic (`app-guide-team`). A tour needs a team to point at,
so `app_navigate` with `target=chat.demo_team` sets up "Guide team demo" without a model
(`TeamDemoChatKindPolicy`, chat kind `team-demo`) and opens its lead's branch: the person's task,
the lead's reply, the charter as an aside, Ada · Backend and Bo · Tests with their briefs and
replies, Ada's `done` report with the lead's reply, and Bo's `question` still waiting for the lead.
Every message carries the sender, intent and identity the real protocol would, so the branch rows,
sender cards (`chat.team_message`), the Team widget and the lead's team status show what they show
in a real team. Like the plain demo chat it is removed when the tour ends unless the person writes
in it. The tour's routes: who is who (branch rows, the roster), how the team talks (team messages,
intents, Alt+Enter asides), following the team from any branch, and how to start one (/team).

### Team status for the lead

A lead that has to rebuild its team's state reads its own branch and every teammate's branch to do
it, again each turn, filling its context with transcripts it already holds. Instead, every turn of
each coordinating branch of a team starts with a model instruction `run.team-status` written by
`TeamStatusBrief`: "X of N done, K waiting for you", then one line per teammate — identity,
branchId, state (working, waiting for the person, stopped, done, idle), its latest report's intent
and first line, and a question or blocker still waiting for the lead. It is built by the same
`ChatTeamRosterCalculator` (in `AI.Contracts`) the team widget uses, so the person and the lead see
one state. `team-coordinate` tells the lead that its branch is its context, that a report is taken
as stated, that a `done` is checked against the deliverable itself, and that a teammate's branch is
read only when the result contradicts the report.

### Failures

A team runs with nobody watching each branch, so a failure must neither stop the team silently
nor wait for someone to press Retry:

- **A broken stream is retried by the agent.** When a model step's stream breaks off after it has
  started — falls silent past the idle timeout, ends in the middle of a tool call, or loses its
  connection (`ChatStreamInterruptedException`, `IOException`) — the agent asks for the step again,
  up to three times in a row, after 2, 4 and 6 seconds. Nothing of the broken step was persisted
  or executed, so this is the same as Retry. This applies to every chat, not only teams.
- **A teammate's failed turn is reported to the lead** as a `blocker` beginning with "Failed:";
  `team-coordinate` resumes that branch once with `app_runs` Resume and tells the user if it fails
  again. A turn stopped for lack of progress is reported the same way.

### Known limits

- Chat branches share the project's directory grants. In shared-directory mode they edit the same
  checkout; in worktree mode each teammate uses the absolute worktree path in the charter. The
  charter assigns owned paths to each role; nothing in code enforces that ownership or the
  per-branch worktree choice.
- The connection, approval mode and tool policies can be overridden per branch; otherwise they
  inherit from the nearest ancestor. Changing an ancestor affects descendants that still inherit.
  `app_runs` Fork accepts initial `branchSettings` so a role-specific model is in place for the
  branch's first run. The subtask connection pool does not select team branch models.
  Reasoning effort can be set on a compatible connection or overridden per branch. A team proposal
  names any role-specific effort; when unset, the provider's default remains in force. The skills
  reduce repeated explanation and messaging, but only this request parameter can ask a supporting
  provider to use less internal reasoning.
- In worktree mode a subteam starts from the clean committed HEAD of its lead's assigned worktree.
  Its lead integrates child commits into that worktree, checks the combined result, then reports
  the commits on its own branch to the parent lead. If the lead worktree is dirty or children need
  uncommitted files, the phase must be revised before starting the subteam.
- A tool with an `Ask` policy stops a teammate branch until the person answers; the sidebar marks the
  branch as needing attention.

A teammate uses the same asynchronous subtask lifecycle as the lead: each `spawn_subtask` starts
one assignment and returns a handle, while `subtask_wait` collects results after independent
work. It retains handles across wait timeouts, uses `subtask_stop` for abandoned work, and
collects every result before sending its combined report to the lead. Stop of its parent run
cancels and drains its workers; waiting alone does not stop them.


## Storage

`ChatMessage` gains two optional fields, written only when set:

- `Delivery`: `Turn` (default, omitted), `Aside` or `InTurn`.
- `Sender`: `{ ChatId, BranchId, Intent, ProjectId }`; `ProjectId` is absent from senders stored before it
  was recorded.

A queued run message gains `IsAside` and `Sender`. Documents written before this change read as
ordinary turn messages without a sender.

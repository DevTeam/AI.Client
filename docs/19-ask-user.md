# Asking the user (`ask_user`)

## Purpose

The `ask_user` tool gives the model a single way to stop and ask a human instead of guessing. It is needed where the request is genuinely ambiguous and a wrong guess costs a lot of work, or where the decision has a visible trade-off that belongs to the user: target version, refactor scope, naming, where new code goes. If the task is concrete enough to be done by stating an assumption in the answer, the model must do that instead, and this is written into the tool description.

## Mechanics

The tool lives in the in-process `App tools` server and is not different from the others by protocol: a regular schema, a regular `tools/call`. The only unusual part is that the call blocks until a person answers.

The wait is organized the same way as a tool confirmation (`PendingApproval`), because for the user it is one and the same fact — work has stopped because of them:

```
model → ask_user → IUserPromptBroker (= ChatRunDispatcher)
                      ├─ runtime.PendingPrompt + TaskCompletionSource
                      ├─ run snapshot → SSE → card in the feed
                      └─ answer ← POST /prompts/answer ← card / composer / CLI
```

`UserPrompt` is run-time state, not a storage record: a page reload preserves the question (it is in the snapshot), a host restart interrupts the turn and the question disappears with it. The answer becomes a normal tool-call result and lands in history exactly that way — a separate user message is not created.

### Run context

`IToolSessionFactory.OpenAsync` accepts `ToolRunContext(ProjectId, ChatId, BranchId, Interactive)`. The session is opened for one turn, so the tool learns its chat from the construction, not from an argument named by the model: otherwise the model could interrupt a conversation it has nothing to do with.

`IAppTool.Create(ToolRunContext)` is called for every session. `AppAskUserTool` is registered as a singleton, so the run is not held in it, but in the nested `Session` created on every `Create` call: otherwise two chats asking at the same time would answer for each other.

### Timeouts

The three limiters had to be separated explicitly:

| Limiter | What is done |
|---|---|
| `Patience` — tool silence (20–60 s from policy) | not applied to `ask_user`: a tool waiting on a human has not "gone silent" |
| `MaxCallDuration` = 24 h | not hit: the question's own timeout is 15 minutes |
| Turn deadline = effectively unlimited (`MaxTurnDuration`, about 49 days) | the time waiting for the human is returned to the budget (`TurnDeadline`), so the clock never ends a turn a person deliberately leaves working. **Fixed for confirmations too**: a turn standing on a card has not "gone wrong" |

The 15-minute expiry is not an error: `outcome: expired`, the turn continues without an answer. A person who stepped away has not refused.

### Policy

`ask_user` does not ask for confirmation: the `Ask` policy is skipped for it. The confirmation and the question itself put the same decision in front of the same person twice, and the first one conveys nothing that the second one does not. `Deny` keeps working — whoever does not want to be asked disables the tool like any other. The call limit is the shared `MaxCalls` from settings, with no special rule.

### Subtasks

In `spawn_subtask` nobody is watching the run, and it has no card of its own. The tool stays in the list but answers itself with `dismissed` and a direct message: "you are in a background subtask, there is no one to answer; do what you can, and name the unresolved choice in your final answer — the calling chat will ask it." This is the same line as confirmations, which answer `Deny` inside a subtask: the subtask is **told** "you cannot", so that it reports upward, instead of having its toolset silently reduced.

## Schema

```json
{
  "questions": [
    {
      "id": "scope",
      "label": "Scope",
      "text": "What should the refactor cover?",
      "multiSelect": false,
      "allowOther": true,
      "options": [
        { "label": "Only the changed module (Recommended)", "description": "…" },
        { "label": "All callers across the configuration" }
      ]
    }
  ]
}
```

| Constraint | Value |
|---|---|
| questions per call | 1–5, `id` is unique and non-empty |
| options per question | 0–8 (`search` 200, `rank` 20); `options` may be left out, which is zero; zero is allowed with `allowOther: true`, a path, Git or schedule picker, or a slider, scale or colour input |
| lengths | `text` ≤ 500, `label` ≤ 24, option ≤ 80, option description ≤ 160 |
| `allowOther` | defaults to `true` |

A violation is a tool error with text the model can correct itself by, not a schema rejection it can only repeat. Such a call does not reach the broker.
Every violation of the call is reported in one error, numbered when there are several, because each refusal costs the
model a whole retry: one problem at a time once turned a single faulty call into three. A message names the option by
its position and label and gives the actual length beside the limit. The schema itself demands only `id`, `text` and an
option's `label`, so a text box or a picker is asked without inventing options for it.

### Reply buttons

`answerStyle: "buttons"` (the default is `"form"`) asks a quick question as reply buttons: pressing an option is the
answer and sends it at once, with no `Answer` step. It is for one short choice — yes/no, which of two approaches — so the
call must ask exactly one question, without `multiSelect`, `pathKind` or `pickerKind`, with 2–6 options, and without
`timeoutBehavior: "submit_defaults"`; anything else is `invalid` with a message naming the rule. The result is the same as
for a form: the chosen label in `selected`, its `value` in `values`.

```json
{"answerStyle":"buttons","questions":[{"id":"apply","text":"Apply the fix to `Orders.cs`?","allowOther":false,
  "options":[{"label":"Yes, apply it (Recommended)","recommended":true},{"label":"No, only explain"}]}]}
```

The application guides (`app-guide-*`, and the "control is not in this view" menu of `app_navigate`) ask every
single-choice question this way, and built-in skills use it for their single-choice confirmations: save, apply,
stop a process, run a test. Questions that combine choices, pick paths or values, or ask several things in one call stay
forms.

The card has to tell the person that there is nothing more to press, because a card full of options usually waits for a
confirmation:

| Cue | Behavior |
|---|---|
| Shape | each option is a full-width button, not a radio row; the recommended one has an accent edge, nothing is preselected |
| Send arrow | every button ends in the composer's send arrow, which fills as a solid inverted block on hover and focus |
| No `Answer` | the action row keeps only `Decline` and `Decide yourself`; there is no submit button to look for |
| Hint | the note under the question says "Click an answer to send it right away, or press 1–N" |
| Keys | digits 1–9 send the matching option wherever the focus is, except in a text field; Up and Down walk the answers from the document, then from answer to answer, and Enter on a focused button sends it |
| Focus | a question waiting beside the chat (`overlay`) takes the focus itself, so the keyboard and a screen reader find it without a click. It is not taken from a field someone is typing in, from an open modal or from another dialog. A question in the transcript leaves the focus to the composer, and so does a timed question that sends its own recommended answers, because the focus is what pauses that countdown |
| Sending | the pressed button keeps its accent and turns its arrow into a spinner; the others fade and are disabled. An accepted answer keeps the card so until the run takes the question away, so it cannot be pressed twice; a rejected one enables it again with the error |
| Time limit | a timed overlay question shows the usual countdown line and bar, amber in the last seconds. When it runs out the outcome is `expired`: the recommended option is only marked, never sent, and the hint says that nothing is chosen. A chat question waits its 15 minutes without a countdown, like a form |
| Own answer | with `allowOther`, a single field below the buttons, "Or type your own answer and press Enter"; the composer answers too |

### Git pickers

Set `pickerKind` to `branch` or `commit`, and `repositoryPath` to an absolute directory in the
repository. `multiSelect` controls single or multiple selection for either kind. Leave `pathKind`
unset; `options: []` and `allowOther: false` are supported. Optional `revision` starts commit
history at a particular branch or revision. For example:

```json
{"questions":[{"id":"commits","label":"Commits","text":"Which commits should be applied?",
  "pickerKind":"commit","repositoryPath":"C:\\Projects\\Example","revision":"main",
  "multiSelect":true,"allowOther":false,"options":[]}]}
```

The card opens a dialog in the same style as the file/directory picker. Branches include local
and remote-tracking refs (excluding symbolic remote HEAD). Commits show short hashes, subjects,
authors and dates, with a branch selector and 100-row history pages. Filtering searches loaded
rows; loading another page keeps the selection. Up to 200 values can be selected. Multiple
selections retain click order, shown in the dialog, which matters for cherry-pick and revert.
Escape or Cancel closes the picker without changing the answer; Select applies it to the card.

Both the UI response and the tool result carry `values`: full, case-sensitive ref names such as
`refs/heads/main`, or full commit object ids, in selection order. Display labels are never used
as Git arguments. The model must still validate the selected refs/objects before mutation,
because repository state can change while a question is open. Old clients/questions remain
compatible: these fields are optional, and `selected`, `other` and `paths` keep their meanings.

### Value inputs

A question whose answer is a value rather than a choice sets `input` — one object for every kind, with `kind`
deciding which fields count. `pathKind` and `pickerKind` stay as they are; `input` cannot be combined with them.

| `kind` | Control | Fields | Answer |
|---|---|---|---|
| `number` | Slider with a box for the exact figure; options are presets with `value` `"42"` | `min`, `max` (required), `step`, `unit`, `marks` | `number`, `values: ["42"]`, `valueDescriptions: ["42 ms"]` |
| `range` | Slider with two handles and two boxes; presets `"10..20"` | as `number` | `range: {from, to}`, `values` (ordered), `valueDescriptions: ["10–20 h"]` |
| `scale` | A row of whole steps (1–5 by default), mark labels under their steps; no options | `min`, `max` (at most 10 apart), `marks` | `number`, `valueDescriptions: ["5 — Critical"]` |
| `rank` | The options in order: drag a row, its arrows, or Alt+Up / Alt+Down | — (2–20 options) | `selected` holds every option first to last, `ranked: true` |
| `search` | A filter box over up to 200 options; Up/Down/Enter in the box; chosen options of a multiple choice stay as chips | `placeholder` | as options |
| `color` | Swatches (options with `value` `#rrggbb`), the system colour picker and the hex code | — | `values: ["#3b82f6"]` |
| `text` | A text box, or several lines; with `language` it is a monospace code box; `pattern` must match the whole text and the card will not send text that does not | `multiline`, `language`, `pattern`, `placeholder`, `maxLength` (4000) | `other` |

`multiSelect` is only for `search`; `allowOther` is ignored for the slider, scale, rank and colour kinds, which are
the whole answer (so the composer does not answer them), and is always on for `text`. The Host checks every value
again with the same rules the card uses (`IUserPromptInputs`, shared by Host and Web): a number off its slider or step,
a colour that is not one, or text the pattern refuses is dropped, like a schedule value the picker could not return.

### Defaults and decisions left to the model

Every question should carry the answer the model would choose: `recommended: true` on options, or `default` for an
input, picker, path or free-text question — a number, `[from, to]`, `"#rrggbb"`, text, a date, a ref or paths. A
question answered by its options (no input other than `search`, no path or picker) takes no `default`; models write
one anyway beside `recommended: true`, so a `default` that names options by label or value (ignoring case) and agrees
with every recommendation already made becomes that recommendation. Any other `default` there makes the call `invalid`. The
card starts from it (a slider is set, a rank starts in the order offered, a picker is filled), so keeping it is an
answer like any other. A question the person leaves open — `Decide yourself`, an expired chat question, or a partial
answer — takes that default: it comes back in `answers` with `assumed: true`, the guidance names it, and the reply
bubble shows it as "Assistant chose …" under "You left it to the assistant; it went on with its defaults".

A single choice among options (no `multiSelect`, path, picker or input other than `search`) must recommend one, or
the call is `invalid` and the model is told to mark the option it would choose; a question that never expires
(`timeoutSeconds: 0`) and overlay questions are exempt. A question that still has no default — free text, a path, a
picker, several choices — keeps its place in the bubble with "No answer; the assistant's choice is in its reply" (or
"Left to the assistant; its choice is in its reply"), and the guidance tells the model to name each such choice in
its final answer, because a note written while working is folded away in the turn and the person would not see it.
Declined questions and unanswered overlay questions take no defaults. `timeoutBehavior: "submit_defaults"` accepts
any question with a recommended option or a `default`, pickers included.

### Preview

`preview` is a line under the control that follows the answer as it changes, so the consequence is read before it is
sent: `"≈ {value * 12} files"`, `"{to - from} hours a day"`, `"{count} chosen: {label}"`. Names: `value` (the first
value, else the text, else the labels), `from`, `to`, `count`, `label`, `text`; numbers, `+ - * /` and brackets;
`{expression:N}` shows N decimals. While the answer cannot be worked out the line is hidden. An unknown name or a
broken expression makes the call `invalid` with the reason.

### Remembering an answer

`rememberable: true` marks a lasting preference ("where do tests go"). The card then offers "Remember my answer"; when
it is ticked the reply carries `remember: true` and the guidance asks the model to save it with `app_memory`, following
the memory-save playbook. The application stores nothing itself: the model decides how to word and scope the memory.

### Keys

Digits 1–9 pick an option in the question that holds focus (or the first one that has options or a scale): a radio is
chosen, a checkbox toggled, a scale set. The options of that question show their digit, and the note under the card
says so. Digits typed into a text, number, search or colour box stay text. Enter answers once every question has an
answer; in a multiline box Enter is a new line and Ctrl+Enter answers.

The motion of these controls — a handle growing under the pointer, a rank row flashing where it landed, a step that
pops when chosen, the preview line appearing — is feedback on the person's own hand and is not switched off by
`prefers-reduced-motion` (Windows reports it for everyone who turns its animations off). Settings → Appearance →
Animations still turns it off.

### Option values

Any option may carry an exact `value` — a date, a version, an id — returned in `values` when the option is
chosen, next to its label in `selected`. Values of chosen options come first, in the order they were chosen,
then picked values. An option value is at most 2000 characters.

### Schedule pickers

Set `pickerKind` to `date`, `time` or `recurrence`; no `repositoryPath`. The card draws the picker inline:

| Kind | Picker | Value |
|---|---|---|
| `date` | A month calendar; several dates with `multiSelect`, numbered in the order picked | `yyyy-MM-dd` |
| `time` | Hours and minutes, typed or stepped (Arrow keys: an hour, five minutes), and common times; several with `multiSelect` and *Add time* | `HH:mm` |
| `recurrence` | The recurrence editor of the schedule widget: frequency, interval, weekdays, day of the month or counted weekday, time, start, end, with the result in words and the next three runs | recurrence JSON in the shape `app_schedule` takes |

Options are presets with a `value` in the picker's format, such as `{label:"Tomorrow", value:"2026-10-08"}`; a
preset whose value the picker could not return makes the call `invalid`. Choosing a preset fills the picker, and
adjusting the picker then is the answer, so the preset is no longer chosen. An untouched picker is no answer.
`allowOther`, `multiSelect`, partial answers and the other buttons behave as for every question. The Host checks
every value again and returns it in one spelling; a value the picker cannot return is dropped. Recurrences also
come back in `valueDescriptions` in words, to say back to the user. Schedule pickers cannot use
`timeoutBehavior='submit_defaults'`.

Read-only `/api/git/branches` and `/api/git/commits` use the host's installed Git with argument
arrays, without a shell, fetch or working-tree changes. Like filesystem browsing, they are
available only with `FileSystem:BrowseEnabled`. Git errors appear in the dialog with Retry;
branch lists are capped at 2,000 and commit pagination at an offset of 100,000.

Result:

```json
{
  "answers": [{ "id": "scope", "selected": ["Only the changed module (Recommended)"], "other": null }],
  "outcome": "answered",
  "guidance": "Proceed on the answers given. These were left to you: tests. …"
}
```

The wire carries **positions** of the options from the UI; the model receives **texts**: an answer read from history without the question in front of you should still say what was decided. An answer naming an option that does not exist is discarded rather than guessed: the two sides of the transformation are separated by the process, and a mismatch means the question was replaced.

`outcome` is `answered`, `dismissed`, `declined`, `expired`, `interrupted`, or `invalid`. For `dismissed`, `expired` and `interrupted`, `guidance` tells the model to decide on its own, name the assumption, and **not ask the same thing again**. `declined` is the opposite of `dismissed`: the person refused the question itself, so `guidance` tells the model **not** to choose, stop the work the question was about, end the turn with a short reply and wait for the next message.

## UX

The card sits at the end of the feed, where the confirmation card sits, and for the same reason: it is what the person should do next. Not a modal — the question belongs to the chat, and a neighboring chat has its own work going on.

| Decision | Behavior |
|---|---|
| Multiple questions | all at once in one card, one `Answer` button: answers are often interdependent |
| Partial answer | allowed. `Answer` is always active; questions with no selection are sent empty, and `guidance` names them one by one, so the model does not ask again |
| Delegation | `Decide yourself` button → `dismissed`: the model chooses and carries on. An empty "answer" also becomes `dismissed`: it is the same thing with a worse record |
| Refusal | `Decline` button (left edge, apart from the other two) → `declined`: the model does not choose, stops that work and waits for the person. Unlike `Stop`, the turn ends with the model's own short reply, so the chat stays coherent |
| Composer | while the question is open, sent text becomes a free answer to the first question that accepts it. Placeholder is "Answer the question above…". A queue would mean a quiet deadlock: the person writes an answer at the bottom and gets it delivered after 15 minutes |
| Keyboard | standard radio/checkbox semantics (reply buttons: see [Reply buttons](#reply-buttons)). Once every question has an answer, the card says so and Enter submits the answers and continues the chat; action buttons keep their native Enter behavior |
| Markdown | inline subset in the question text (emphasis, code, links). Options and descriptions are always plain text: they are button captions |
| "Other" | a field next to the option; typing text selects it. With zero options, the card looks like a regular input with the question as its heading |
| Attention | an "attention required" marker in the chat list, the same one a confirmation uses. No system notifications or sound |
| Reply | the answer is the person's reply, so the feed shows it as their bubble under the steps that asked it, and keeps it when the turn's steps are folded, like an aside. Each question is small and muted, its answer under it; picked paths and values are monospace; a question left open says "Left to the assistant". With nothing answered the bubble is dashed with one line instead: left to the assistant (`dismissed`), declined (danger), no answer in time (warning). `interrupted` and `invalid` questions never reached the person and have no bubble. The server reads it into `ChatMessageView.UserAnswer` (`AskUserAnswers.TryRead`), as it reads the plan, because the compact transcript and run snapshots carry neither the call's arguments nor the result's body |
| Trace | a tool-call row through `AskUserPresentationAdapter`: "Scope: Only the changed module", expands to the questions and answers without the raw arguments or the model's guidance. An answer with no selection is `Warning`: the model decided on its own (or, for `declined`, stopped), and that is worth finding later |
| Language | English, like the whole UI. The model writes the question text in the conversation's language |

`RunStateService` does not count the time spent waiting for a question as generation time, so the "model is thinking" indicator does not lie while the person is reading.

## CLI

There is no separate "non-interactive" mode of the agent: the CLI is a thin client of the same Host and the same run, so the tool is not hidden and the human answers with a command:

```
session send …                → { "status": "awaiting_answer", "prompt": { … } }
session answer --session <id> --prompt <id> --question <id> [--select 0,2] [--text <…>]
session answer --session <id> --prompt <id> --dismiss true
```

Symmetric to `awaiting_approval` / `session approve`.

## Change composition

| File | Contents |
|---|---|
| `Contracts/Runs/UserPrompt.cs` | `UserPrompt`, `UserPromptQuestion`, `UserPromptOption`, `UserPromptAnswer`, `UserPromptResponse`, `UserPromptOutcome` |
| `Contracts/Runs/UserPromptInputs.cs` | `UserPromptInput`, input kinds, `IUserPromptInputs`: validation, normalized values, words, preview |
| `Web/Components/Prompt*Field.razor` | slider, scale, rank, search and colour controls |
| `Contracts/Runs/ChatRunSnapshot.cs` | `PendingPrompt` |
| `Server/Application/Runs/IUserPromptBroker.cs` | `AskAsync`, `UserPromptRequest` |
| `Server/Application/Runs/ChatRunDispatcher.cs` | broker implementation, `AnswerPromptAsync`, releasing the question together with the turn |
| `Server/Application/Tools/IToolSession.cs` | `ToolRunContext` and its pass-through in `OpenAsync` |
| `Server/Application/Tools/ChatAgent.cs` | `TurnDeadline`, bypassing `Patience` and confirmation for `ask_user`, `interactive` |
| `Server/Infrastructure/Tools/*` | context pass-through through three factories |
| `Server/Infrastructure/Tools/App/AppAskUserTool.cs` | tool, validation, position-to-text conversion |
| `Contracts/Tools/AskUserPresentationAdapter.cs` | transcript row |
| `Contracts/Tools/AskUserAnswers.cs`, `Server/Application/Chats/ChatService.cs`, `Web/Components/AskUserAnswerCard.razor` | the person's reply in the feed |
| `Server/Hosting/Endpoints/RunEndpoints.cs` | `POST /api/projects/{p}/chats/{c}/prompts/answer?branchId=…` |
| `Web/Components/UserPromptCard.razor`, `MessageFeed.razor`, `Pages/Home.razor`, `Runs/*`, `Markdown/*`, `css` | card, composer, attention marker, inline markdown |
| `Cli/*` | `awaiting_answer`, `session answer` |

Tests: `ChatExecutionTests` — end-to-end scenario (a question stops the turn, the answer gets through, a stale answer is rejected, stop releases the question, the background run receives a denial immediately); `AppToolTests` — behavior of the tool itself (texts instead of positions, discarding a non-existent option, free text, validation, subtask).

# Chat widgets

Status: implemented.

Chat widgets are small panels about the open chat — what it holds, what it spent, what it changed
— in a column beside the conversation. This document is the reference for building one: how the
column behaves, how a widget looks, how the code is put together, and what each existing widget
decided and why.

Current widgets:

| Id | Title | Icon | Component | Shows |
| --- | --- | --- | --- | --- |
| `chat-schedule` | Schedule | `stopwatch` | `ChatScheduleWidget` | In an ordinary chat, the way to schedule it; in a scheduled chat, the countdown to the next run, its state, Run now, Pause or Resume, Edit and Remove, what the schedule does and the recent runs, each opening its branch — see [Scheduled chats](35-scheduled-chats.md) |
| `chat-plan` | Plan | `list-checks` | `ChatPlanWidget` | The plan the assistant keeps for a task of several steps on the visible branch: weighted progress, steps completed, and every step with its status, share of the work, note and time; the elapsed time and, during a run, the time left — see [Chat plans](37-chat-plans.md) |
| `chat-context` | Context | `chart-pie` | `ChatContextWidget` | How the context window of the next request is filled: the ring, its layers and what is left |
| `chat-usage` | Usage | `gauge` | `ChatUsageWidget` | Tokens, cost and where they went, with the compacting actions for a filling window |
| `chat-history` | History | `scroll` | `ChatHistoryWidget` | The summaries that stand in for earlier messages of the visible branch: who made each one, how many messages it replaced, how much shorter it is, and which turn the model's view starts from |
| `chat-instructions` | Instructions | `file-text` | `ChatInstructionsWidget` | What the next request of this project starts with — the application prompt, your rules with the `AGENTS.md` and `CLAUDE.md` files found, the memory index and the skill catalog — each with its estimated tokens against its share |
| `chat-questions` | Questions | `message-circle` | `ChatQuestionsWidget` | Every question the chat put to the person on the visible branch, with the answer that came back: answered, left open so a default stood in, dismissed, declined, expired or still waiting |
| `chat-reviews` | Reviews | `clipboard` | `ChatReviewsWidget` | The named reviews saved from this chat, with the files and comments each holds and the files nobody has commented on yet |
| `chat-files` | Files | `diff` | `ChatFilesWidget` | Files changed, lines added and removed, links to review |
| `chat-tools` | Tools | `tool` | `ChatToolsWidget` | Tool calls, outcomes and most used tools |
| `chat-skills` | Skills | `skill` | `ChatSkillsWidget` | Skills started from the slash list and run by the assistant, split by who started them, with run outcomes, skill searches; a row opens the skill's settings and locates its uses |
| `chat-memory` | Memory | `memory` | `ChatMemoryWidget` | The enabled memory the open chat works with — the person's own entries and the chat's project's — by kind and pin, with the entries the assistant saved from this chat marked; a row opens Memory settings |
| `chat-performance` | Performance | `timer` | `ChatPerformanceWidget` | Wall-clock vs active time, throughput and where request time was spent |
| `chat-subtasks` | Subtasks | `fork` | `ChatSubtasksWidget` | Delegated work the chat ran on another model: requests, tokens and share of the whole chat or the last turn |
| `chat-knowledge` | Knowledge | `book` | `ChatKnowledgeWidget` | Files and pages the assistant read on the visible branch: reads by tool, then the most read sources, each opening its preview or page and locating its reads |
| `chat-timeline` | Timeline | `history` | `ChatTimelineWidget` | A ring of where the branch's time went and one row per turn on the visible branch: when it started, how long it ran, its requests and tokens, and the tools and files it touched |
| `chat-branches` | Branches | `git-branch` | `ChatBranchesWidget` | Every stored branch of the chat: title, depth, message count, child branches and head timestamp, with a click that switches the visible branch |
| `chat-references` | References | `link` | `ChatReferencesWidget` | The files, directories, images, uploads, skills, diffs, chats and projects the messages named, added up over the whole chat or the last turn, each row opening its target and locating the messages that named it |
| `chat-models` | Models | `cpu` | `ChatModelsWidget` | Which models answered the chat and how many answer requests each served, for the whole chat or the last turn |
| `chat-team` | Team | `users` | `ChatTeamWidget` | The branches that sent team messages into the visible branch, with what each sent: messages, asides and intents, for the whole chat or the last turn, each with a click that shows its latest message |
| `chat-unfinished` | Unfinished work | `list-checks` | `ChatUnfinishedWidget` | Every run in this project that has not finished — waiting for an approval or an answer, paused, interrupted, stopped by a restart, failed with a recovery action left, still generating or with messages queued behind it — with what each waits on, a filter by reason, a click that opens its chat and branch and, where a resume is what it waits for, a button that resumes it; above them, what the latest restart stopped in any project, until it is resumed or left stopped |

## UX

### The column

- **Opening.** The `panel-right` button in the workspace header, shown only while a chat is open,
  toggles the column (`aria-pressed` reflects it). The close button in the column header does the
  same. Whether the column is open is remembered on this device.
- **Part of the layout, not a drawer.** On a wide window the column takes its own grid track
  (`--widgets-width`, 20rem) and the conversation narrows to make room. Drawers — settings,
  review, archive — open over everything, the column included. At 900px and below there is no
  room to share: the column floats over the conversation from the right edge, under the drawers,
  `min(20rem, 100vw)` wide.
- **No chat, no column.** The column is rendered only while a chat is selected; it is not an
  empty panel waiting for one.
- **Choosing widgets.** The `sliders` button in the column header opens a menu with a checkbox per
  widget, its icon, title and one-line description. Showing a widget again also unfolds it.
  Escape or a click outside closes the menu. When every widget is hidden, the column says so and
  offers "Choose widgets" instead of standing empty.
- **Folding.** The title is a button that folds the widget to its header (`aria-expanded`). A
  folded widget still states the one figure that matters in its header (`Summary`), so a column
  of folded widgets reads as a status bar. The column header has a single button — `chevrons-up`
  when at least one visible widget is open, `chevrons-down` when every visible widget is folded —
  that collapses or expands every visible widget in one click (`aria-pressed` reflects the
  current direction). Hidden widgets keep their saved folded state: the button only acts on what
  is actually on screen, so bringing a hidden widget back into the column later still shows it
  the way it was left. The button is disabled while no widget is visible.
- **Hiding.** The `x` in a widget header hides it; it comes back through the menu. Like the drag
  handle, the button appears on hover or focus, and always on touch screens.
- **Reordering.**
  - By pointer: press the handle and drag. A press that moves less than 4px is a click. The lifted
    widget follows the pointer with a shadow, a 2px accent line shows where it lands, and the list
    scrolls when the pointer nears its edges. Dropping where it already was is no move.
  - By keyboard: focus the handle and press Alt+↑ or Alt+↓. Hidden widgets are not stepped over
    one by one; the person moves among what they can see.
  - Only the handle starts a drag, so the rest of the header stays clickable and a press never
    needs a long-press to tell a drag from a scroll.
- **Deep links into widgets.** Other UI can open the column straight at a widget. The widget menu
  and the navigation targets (`widgets.<id>`) are the ways in; the composer keeps no link of its
  own, so a click near Send never moves the column.
- **Persistence.** Order, hidden and folded state are this device's preferences, kept with the
  other client settings. They survive reloads and new builds.

### Inside a widget

- **Most important first.** A widget leads with the figure people open it for — the context fill,
  the cost, the file count — and puts detail below it.
- **Scope.** Widgets whose figures can cover either the whole chat or the last turn start with the
  shared "Whole chat / Last turn" switch. Everything below it — headline, grid, breakdown, folded
  summary — follows the choice. The choice is the widget's own and starts at "Whole chat". The
  switch is hidden while the chat has nothing to count at all, so an empty widget is just its
  empty-state line.
- **The turn in progress.** A running turn counts as the last turn, and its figures grow as it
  goes. The headline says that they are not final ("so far"); the footer does not repeat it.
- **Empty states.** Every widget says what will appear and when: "Token usage appears here once
  the chat sends its first request." In the last-turn scope a widget with data elsewhere says what
  the last turn did not do: "The last turn changed no files."
- **Honesty about numbers.** Figures the endpoint did not report are marked "≈"; a cost that
  covers only some requests says "partial"; one worked out from other quotes says "estimated".
  Why is explained in a tooltip, not in another row.
- **Leave out what is empty.** A row with nothing to show is not printed as zero: no reasoning row
  without reasoning, no cache-reset row when nothing reset the cache.
- **Actions where the figures are.** A widget offers the next step where it shows the problem:
  "Compact now" beside a full context window, "Set prices" in place of an unknown cost, "Review"
  beside changed files.

### Rows

A list in a widget is a list of things — skills, tools, files, sources, references, models,
branches — and every row behaves the same, whichever widget it is in (`ChatWidgetRow`):

- **The row opens what it names, where it lives.** A skill opens in Skills settings, a tool in tool
  settings, a file in its preview or its review, a page in the browser, a chat or a branch in place.
  A row never scrolls the transcript instead: that is the second action's job.
- **Leaving or staying.** When the open leads out of the chat (settings, a preview, a review, the
  browser), an arrow (`arrow-up-right`) lights up beside the name on hover and focus. An open that
  stays in the chat — switching to a branch — has no arrow.
- **Locate.** The trailing button (`message-circle`) shows where the chat used the thing: the newest
  use first, scrolled to the centre with the arrival glint under it. Each further press goes one
  use further back, round to the newest after the oldest; Shift+press goes the other way. While it
  steps it stays lit in the accent tint and says "2/5". New uses, or another scope, start it again.
  A row whose subject is not tied to messages (a model's answers are recorded per request) has none.
- **Nothing to open.** A row with nowhere to go — an `@diff` reference — is not a button: no hover,
  no pointer, and its tile is neutral instead of accent, so whether a row opens shows at rest.
- **Details and note.** `Details` is one line of short facts joined by dots; it is cut to fit
  beside its separators, so prose never goes there. A sentence — the plan step's note — goes in
  `Note`, a line of its own under the details that wraps as it needs.
- **Keyboard.** Tab reaches the row and then its locate button; Enter opens or locates.
- **Touch.** The locate button is always shown, as the widget header's buttons are.

Where each widget stands:

| Widget | Row opens | Locate steps through |
| --- | --- | --- |
| Skills | The skill in Skills settings | Messages that used the skill |
| Tools | The tool in tool settings | Messages that called it |
| Files | The review of the newest turn that changed it | Receipts of the turns that changed it |
| Knowledge | The file or directory preview, or the page | Messages whose calls read it |
| References | The target: preview, upload, review, skill, chat, project | Messages that named it |
| Models | Model connections | — (answers are per request) |
| Team, messages into this branch | The sending branch | Messages it sent |
| Team roster, Branches, Unfinished work | The member's branch, the branch, the run's chat (already the row's action) | — |
| Timeline | The turn in the transcript: the turn is a place in the chat | — |

### Accessibility

- The column is an `aside` labelled "Chat widgets"; each widget is a `section` labelled by its
  title.
- Fold and menu buttons carry `aria-expanded`; the scope switch is a `radiogroup` of `radio`
  buttons with `aria-checked`.
- Meaning never rests on colour alone. Counts carry `+` and `−`; file kinds carry the letters
  A, M, D and R; bars are decoration (`aria-hidden`) beside numbers that say the same, or carry an
  `aria-label` of their own when they are the only statement.
- Everything that can be done by pointer can be done by keyboard, reordering included.
- Motion is short and optional. With reduced motion the column works the same, and nothing that
  explains a figure depends on an animation.

## Design

### Shell

Every widget sits in `ChatWidget`, so the column reads as one set:

```
┌──────────────────────────────────────────┐
│ ⠿ [◔] Usage           16% · $0.18  ⌄   ✕ │  header: handle, icon tile, title, folded summary, chevron, hide
├──────────────────────────────────────────┤  hairline while unfolded
│  body (.chat-widget-body)                │  .7rem .85rem .85rem padding, .78rem text
└──────────────────────────────────────────┘
```

- The card has a 1px `--color-border-subtle` border (`--color-border` on hover or focus inside),
  a radius of `.85rem × --corner-scale`, and `--color-surface` on the column's
  `--color-bg-sunken`. Widgets are .6rem apart.
- Header: 2.5rem high; the title is .8rem, weight 500. An unfolded widget separates header and
  body with a `--color-border-subtle` hairline.
- The icon sits on a 1.55rem tile, like a project's monogram in the sidebar: `--color-accent`
  on `--color-accent-bg` while the widget has something to show.
- The folded summary sits at the right edge, beside the chevron, in `--color-text-secondary`
  with tabular digits and ellipsis, so a column of folded widgets reads as a status bar: names
  down the left, figures down the right.
- The chevron points down when unfolded and right when folded.
- **A widget with nothing to show steps back.** Unfolded, that is a body holding only its
  `chat-usage-empty` line; folded, a header with no summary (every widget states one as soon as
  it has a figure). Such a widget loses its card fill and its header hairline, its icon tile
  turns neutral (`--color-fill`, `--color-text-subtle`) and its title `--color-text-muted`, so in
  a long column the widgets with figures are what the eye finds. It is matched by CSS
  (`:has()`), not flagged by the widget, so a new widget gets it by using `chat-usage-empty`.
- The column heading ("Widgets") uses the sidebar's section label: `--font-size-2xs`, weight
  600, letter-spaced capitals in `--color-text-faint`.

### Body

The body is a stack of sections (`chat-usage-section`): a 1px rule between them, .7rem padding,
.4rem gap inside. Text sizes, from largest to smallest:

| Size | Use |
| --- | --- |
| 1.35rem, 500 | One headline count (`chat-widget-count`: files, calls, reads, turns, branches, subtask requests, wall-clock) |
| .86–.9rem, 500 | Headline figures (Usage: `154k → 7k` and cost; Files: `+307 −76`; `chat-widget-secondary`: tok/s, subtask share) |
| .78rem | Body text and rows |
| .74–.76rem | Grids, list figures, the scope switch, inline links |
| .7–.72rem | Legends, column headers, footnotes, `small` qualifiers |

Figures always use tabular digits (`font-variant-numeric: tabular-nums`) and do not wrap.

### Building blocks

| Block | Classes | Looks like |
| --- | --- | --- |
| Scope switch | `chat-widget-scope` (component `ChatWidgetScopeSwitch`) | Two equal segments on `--color-fill`; the chosen one raised on `--color-surface` with a hairline ring |
| Heading row | `chat-usage-row chat-usage-heading` | Label left, figure right, baseline aligned |
| Headline | `chat-usage-row chat-usage-headline` | The scope's main figures, .9rem 500, qualifiers in `small` (Usage) |
| Count headline | `chat-widget-headline`, `chat-widget-count`, `chat-widget-headline-aside`, `chat-widget-secondary` | Every other widget: one large count and its muted unit, an optional smaller figure pushed to the right edge |
| Fact grid | `chat-usage-grid` (a `dl`) | Two label–value pairs per line: `auto 1fr auto 1fr`; labels subtle, values right-aligned; a long value takes a row of its own (`chat-usage-grid-row` + `chat-usage-grid-wide`) |
| Bar | `chat-usage-bar`, `chat-files-bar` | .35–.45rem high on `--color-fill`, segments `flex-grow` by value |
| Legend | `chat-usage-legend`, `context-swatch` | A wrapping line of swatch, label and value |
| Share bars | `chat-usage-shares` | Label, 0.3rem track, percentage |
| Widget row | `chat-widget-rows`, `chat-widget-row` (component `ChatWidgetRow`) | Tile, name with meta line, figure on the right and a 3px bar under the name; the locate button trails; see [Rows](#rows) |
| Inline link | `chat-usage-link` | Accent text, underline on hover |
| Action button | `compact-action` | The small secondary button used across the app |
| Note | `chat-usage-note`, `chat-usage-footnote`, `chat-usage-empty` | A tinted strip for warnings; subtle .72rem text for notes and empty states |

### Colour

Only theme variables, never literal colours, so every theme and both modes work:

- text: `--color-text`, `--color-text-secondary`, `--color-text-subtle`, `--color-text-faint`;
- surfaces: `--color-surface`, `--color-fill`, `--color-fill-hover`, `--color-border-subtle`;
- meaning: `--color-success` (added), `--color-danger` (removed, critical), `--color-warning`
  (filling up), `--color-accent-text` (links). Context layers use their `context-layer-*`
  colours.

Colour carries meaning only together with a sign, a letter or a word. A zero count is a muted
"—", not a coloured one.

### Alignment

A row's figure sits at the right edge with tabular digits, so counts line up down the list; a bar
that shows the same values goes on the second line of the row, under the name, instead of competing
with the numbers. The heading row above a list names the figure ("uses", "calls", "lines").

### Copy

English, sentence case, no terminal punctuation on labels. Units follow the number ("110 tok/s",
"3 files"). Plurals are spelled out ("1 turn", "4 turns"). Tooltips explain how a figure was
made; they do not repeat it. Attach explanations to values themselves, including headline counts,
grid values, list counts and legend figures. Use `title`, which the shared `tooltips.js` turns into
an `app-tooltip`; widgets do not create their own tooltip component. For abbreviated token counts,
include the unabridged count via `IUsagePresentation.FormatExact`. Explain the selected scope,
estimates and aggregation rules where they affect the meaning (for example, repeated file changes
count again in line totals, while a file path counts once). Folded summaries also expose the
widget description and full summary through a tooltip.

## Architecture

### Pieces

| Piece | File | Role |
| --- | --- | --- |
| `ChatWidgetDefinition` | `src/AI.Web/Widgets/ChatWidgets.cs` | Id, title, icon, description of a kind of widget |
| `IChatWidgetCatalog` | same | Every widget this build has, in the order a new column shows them |
| `ChatWidgetPreference` | same | One widget as the person left it: `Id`, `Hidden`, `Collapsed` |
| `IChatWidgetLayout` | same | `Arrange` saved preferences against the catalog; `Move`, `MoveBy`, `Update`; `SetCollapsed` for the column-wide toggle |
| `ChatWidgetContext` | same | What the column hands a widget: definition, preference, `ToggleCollapsed`, `Hide`, `Move` |
| `ChatWidgetScope` | same | `Chat` or `LastTurn` |
| `ChatWidgetRail` | `src/AI.Web/Components/ChatWidgetRail.razor` | The column: header, menu, list, reordering, empty state |
| `ChatWidget` | `src/AI.Web/Components/ChatWidget.razor` | The shell: handle, folding title, `Summary`, `HeaderActions`, hide |
| `ChatWidgetScopeSwitch` | `src/AI.Web/Components/ChatWidgetScopeSwitch.razor` | The shared scope switch (`Value` / `ValueChanged`) |
| `ChatWidgetRow` | `src/AI.Web/Components/ChatWidgetRow.razor` | One list row: `Tile`, `Name`, `Details`, `Note`, `Figure`, `Bar`; opens a `Resource`, an app `Link`, a web `Href` or `OnOpen`; locates `Uses` |
| `ChatWidgetActions` | `src/AI.Web/Widgets/ChatWidgets.cs` | What rows ask of the page, carried in `ChatWidgetContext.Actions`: `ShowMessage`, `OpenResource`, `Navigate` |
| `chatWidgets.js` | `src/AI.Web/wwwroot/js/chatWidgets.js` | Pointer reordering by the handle |
| Client settings | `src/AI.Web/Settings/ClientSettings.cs` | `ChatWidgetsOpen`, `ChatWidgets` |

### Data flow

```
ClientSettings ──► Home._chatWidgets ──Arrange──► ChatWidgetRail ──ChatWidgetContext──► widget
      ▲                                               │
      └──────────── SaveChatWidgetsAsync ◄── WidgetsChanged (fold, hide, move, drop)

Home (selected chat, visible branch, run snapshot, usage store) ──parameters──► widget
widget ──EventCallback──► Home (open review, compact, open connections, new chat)
```

- **`Home` owns the state.** It loads preferences at start (`WidgetLayout.Arrange(settings.ChatWidgets)`),
  passes the list to the rail, and saves what the rail reports back. The rail never writes
  settings itself; it computes the new list with `IChatWidgetLayout` and raises `WidgetsChanged`.
- **The rail owns the arrangement, the widget owns its content.** The rail renders
  `WidgetTemplate` for every shown widget with a `ChatWidgetContext`. `Home` supplies the template:
  a `switch` on `widget.Definition.Id` that renders the matching component with its data.
- **Widgets get data, not services that fetch it.** The selected chat, its visible branch, the
  run snapshot and the usage store already live in `Home` and change with the conversation.
  Passing them as parameters keeps a widget in step with what is on screen and keeps it testable.
  Usage is refreshed when the column opens and when another chat is selected
  (`RefreshChatUsageAsync`).
- **Figures come from services.** Anything worth testing — sums, grouping, ordering — lives behind
  an interface in `src/AI.Web/Widgets` or `src/AI.Web/Usage`, bound in `Composition.cs`
  (`RootBind<IX>().To<X>()`), and the component injects it. Components hold only presentation and
  the widget's own UI state, such as its scope or "show all".
- **Actions go back up.** A widget never opens drawers or calls APIs on its own; it raises an
  `EventCallback` and `Home` acts, so a review opened from a widget behaves exactly like one opened
  from the transcript.

### Saved preferences and builds

`Arrange` reconciles saved preferences with the catalog on every start: unknown ids are dropped,
duplicates collapse, widgets new to the catalog join at the end, and the person's order of the rest
is kept. Therefore:

- an id is a stable storage key — rename a widget by changing `Title`, never `Id`;
- removing a widget from the catalog is safe; its saved entry disappears on the next save;
- the catalog order only matters to people with no saved order.

### Reordering

`ChatWidgetRail` imports `chatWidgets.js` after first render and attaches it to the list with a
`DotNetObjectReference`. The script uses pointer events with pointer capture on the handle (not
HTML5 drag and drop, for touch support and a custom drop line), moves the lifted widget with a
transform, and on drop calls `OnWidgetDropped(id, beforeId)`. The rail turns that into
`Layout.Move` and raises `WidgetsChanged`; Blazor re-renders the list in the new order. The
module is disposed with the rail; `JSDisconnectedException` is ignored on teardown.

### Dependency rules

- Widget code follows the project conventions: dependencies through interfaces and Pure.DI,
  records for data, no static state.
- `AI.Web` depends only on `AI.Contracts`; a widget needing new data gets it into a contract
  first, then into `Home`.

## Adding a widget

1. **Catalog.** Add a constant and a definition to `ChatWidgetCatalog`:

   ```csharp
   public const string ChatFiles = "chat-files";

   new(ChatFiles, "Files", "diff", "Files the open chat changed, with lines added and removed")
   ```

   The icon is an `AppIcon` name; the description is the line in the show/hide menu.

2. **Service.** Put the figures behind an interface in `src/AI.Web/Widgets`, bind it in
   `src/AI.Web/Composition.cs`, and unit-test it in `tests/AI.Web.Tests/Widgets`.

3. **Component** in `src/AI.Web/Components`:

   ```razor
   @inject IMyCalculator Calculator
   <ChatWidget Widget="@Widget" Summary="@GetSummary()" Class="my-widget">
       <ChatWidgetScopeSwitch Value="_scope" ValueChanged="SetScope" />
       ...
   </ChatWidget>

   @code {
       [Parameter, EditorRequired]
       public ChatWidgetContext Widget { get; set; } = null!;

       private ChatWidgetScope _scope = ChatWidgetScope.Chat;

       protected override void OnParametersSet() => Refresh();

       private void SetScope(ChatWidgetScope scope)
       {
           _scope = scope;
           Refresh();
       }
   }
   ```

   Compute once per parameter or scope change, not in every expression that renders. Return a
   short `Summary`, or null when there is nothing to say.

4. **Template.** Add a case to the `WidgetTemplate` switch in `src/AI.Web/Pages/Home.razor`.
   `widgetChat` is the selected chat and `widgetRun` its run, if any. Use the visible branch
   (`Feed.BuildBranch(widgetChat.Messages, _branchLeafId)`), not every message of the chat, so the
   figures follow the branch being read.

5. **Styles** in `src/AI.Web/wwwroot/css/app.css`, next to the other widget rules. Reuse the
   building blocks above; add widget-specific classes with the widget's prefix (`chat-files-*`).

6. **Check it** in a running Host: folded and unfolded, both scopes, with data and empty, during a
   run, in light and dark themes, and at 900px or less. Add it to the table at the top of this
   document.

## Context widget

The context window of the next request (`ChatContextWidget`).

- **Where it came from.** The send button used to carry these figures in its tooltip, where they
  were readable only while the pointer rested on the button. The setting that switched them on and
  off is gone: the widget shows them always, and the ring around Send stays visible with them.
- **What it shows.** The same block the tooltip carried — the ring the composer draws, at 92px,
  with the used percentage and `used / capacity` in its centre, then one legend row per layer with
  its swatch and tokens, "Free" last, and the presentation's note for a window that is filling up
  or was compacted — laid out beside the ring instead of inside a tooltip.
- **Unknown layers.** Until the branch's first measured request only the draft and the reserves are
  known; the layers the Host measures read as a muted "—" rather than as an empty 0, using the same
  rule the tooltip used. Each value carries a tooltip of its own: the ring's percentage says what
  the window includes, `used / capacity` gives the unabridged counts and where the capacity comes
  from, every layer row names its tokens and why its space is held, and "Free" says what is left
  after the reserved space. An unknown layer says it is not measured yet instead of repeating "—".
- **No scope.** The window is the window as it stands, so the widget has no "Whole chat / Last
  turn" switch. Its folded summary is the percentage.
- **Empty state.** "Context figures appear here once a chat is open." The widget is rendered only
  while a chat is selected, so this is the state of a chat without a composer context rather than
  the usual one.
- Data: `ComposerContext` from `IComposerContextPresentation`, formatting and the note by the same
  presentation. The fills, the compacting actions and the provider's limits stay in the Usage
  widget. See [Token usage](28-token-usage.md).

## Usage widget

Tokens and cost (`ChatUsageWidget`).

- **Context.** One heading line — "Context · connection" on the left, `≈used / capacity  percent`
  on the right, the percentage coloured when filling up — then the layer bar, the legend with
  free space, the provider's limits when stated, and the notes and actions for a filling window
  ("Compact now", "New chat", "Compact earlier turns", "Undo" of a summary). The context section
  ignores the scope: it is always the window as it stands. The Context widget shows the same window
  as a ring; this section keeps the compacting actions that go with it.
- **Scoped figures.** Headline `input in → output out` and cost (with "partial" or "estimated", or "Set
  prices" when unknown). The flow is cumulative traffic, not a compression ratio. Then the grid:
  Turns (whole chat only), Requests, measured Cached, approximate Prefix overlap when comparable
  estimates are recorded, Reasoning, Speed, and Prefix changes on a row of its own. Overlap
  describes application stability; it does not predict cache eligibility or expiry. Legacy
  records without a denominator are excluded from overlap. Then the shares by purpose when there is more than
  one, and the "≈ estimated" footnote.
- **Last turn** is the run's live turn while it is newer than the stored one, otherwise the last
  stored turn (`GetTurn`). Requests outside any turn — naming the chat, reply suggestions — count
  in the whole chat only.
- **Folded summary:** context percentage and the scope's cost, or its token flow without prices.
- Data: `ComposerContext` from `IComposerContextPresentation`, `ChatTokenUsage` from the usage
  store, `TurnTokenUsage` from the run snapshot; formatting by `IUsagePresentation`. See
  [Token usage](28-token-usage.md).

## Files widget

Files changed by the chat (`ChatFilesWidget`, `IChatFileStatisticsCalculator`).

- **Source of truth.** Each completed run saves a receipt (`WorkspaceChanges` on its message): the
  net change of that run against content captured before it first touched each path. The widget
  adds the receipts of the visible branch.
- **Sum of edits, not net change.** A file edited in several turns appears once, with its edits
  summed: a line written in one turn and removed in the next counts on both sides. A true net
  change since the chat began would need a snapshot taken when the chat started, which does not
  exist. The total's tooltip says so.
- **Kind across turns.** Deleted if its last change deleted it; otherwise Added if its first change
  created it; otherwise Renamed if any change renamed it; otherwise Modified. A rename carries the
  file's earlier edits to its new path and keeps the original path for the tooltip.
- **Running turn.** The run snapshot's changes are added to the last turn until the receipt
  arrives; once the transcript has it (`LastTurnHasWorkspaceReceipt`) the live copy is ignored, so
  nothing is counted twice. Files changed only by the running turn cannot be reviewed yet and are
  not clickable.
- **Layout.** Scope switch; file count with "+N −M" and the added/removed bar; counts by kind
  (A new, M edited, D deleted, R renamed); "Most changed" — files by lines touched, binary files
  last, six shown with "Show N more"; then "In X of Y turns" and the review button. A row's tile
  carries the kind letter, its details the folder and an earlier name, its figure "+N −M" and its
  bar the two in their colours. The locate button steps through the receipts that changed the file.
- **Review.** A review covers one turn's receipt. A file opens the review of the newest turn that
  changed it, unfolded and scrolled to that file (`ChatFileReviewRequest`, `ReviewWorkspace.StartPath`).
  The button opens that turn's review — "Review" when the scope has one receipt, "Review latest"
  when it has several. A review of the whole chat would need a combined diff on the server.
- **Folded summary:** `files · +added −removed` for the chosen scope.

## Tools widget

Tool use on the visible branch (`ChatToolsWidget`, `IChatToolStatisticsCalculator`).

- **Scope.** Whole chat or last turn, split at user messages. Counts describe calls in this
  branch's transcript; calls inside subtasks are not included unless recorded there.
- **Source.** Assistant `ToolCalls`, paired with tool messages by `ToolCallId` within each turn.
  Repeated snapshots of the same call id count once; repeated uses with distinct ids count separately.
  Active invocations join the last turn only when the snapshot's `ActiveMessageId` is in it.
  Stored results take precedence over active invocations, avoiding double counting on completion.
- **Outcomes.** Succeeded and Errors follow `ToolResultIsError`, retained in the compact transcript
  even when the full output is omitted, or the stored result decoded through `IToolResultCodec`;
  refused calls count as errors. Active calls say Running; other calls in a live turn say
  Awaiting result. Ended calls without a result say No result. Incomplete or unrecognized legacy
  results, and omitted results without an error status, say Unknown result. Empty outcome rows are hidden.
- **Layout.** Scope switch; total calls and distinct tools; outcome grid; Most used, sorted by
  call count then name, six shown with Show more. A tool's label comes from `IToolPresentations`,
  so a dedicated adapter names it here exactly as the message feed does and an unknown tool is
  only reformatted from its call name. Each tool is a widget row: a tile by origin (`tool` built-in,
  `zap` application, `code` the built-in `cs_run`, also under the retired C# server's
  `mcp_csharp__` prefix in older history, `mcp` a server), its server and errors, the count and a relative
  bar. The row opens the tool in tool settings (`settings.tools?toolName=`), where its permission
  is set; locate steps through the messages that called it. The raw call name is in the tooltip;
  different servers remain separate. In the whole-chat scope the footer shows turns with calls.
- **Folded summary.** Call count for the selected scope, and when any call failed, the error count
  followed by their share of the calls in parentheses: `387 calls · 10 errors (3%)`. A share that
  rounds to zero percent reads `<1%`, so a single error never looks like none.
- **Live data.** The headline says so far during a running or paused turn. Draft calls with
  arguments still streaming are not counted until recorded or executing. No durations are inferred
  from message timestamps, which do not measure tool execution time.

## Knowledge widget

What the assistant read on the visible branch (`ChatKnowledgeWidget`,
`IChatKnowledgeStatisticsCalculator`).

- **Source.** The built-in read tools (`read_text_file`, `read_multiple_files`, `read_image_file`,
  `list_directory`, `directory_tree`, `search_files`, `grep_files`, `get_file_info`, `zip_list`,
  `zip_read`) and `fetch`. Write, edit, `process_run` and third-party tools never count, even when
  their results land in the model's context. A folded call keeps its `path`, `paths` and `url`
  (`ChatService.CompactArguments`), so sources are known before a turn is opened.
- **Layout.** Scope switch; reads and distinct sources; a legend of reads by tool; "Most read" —
  one widget row per path or page, most read first and then most recent, six shown with Show more.
  A row's tile says file, folder (a source only listed or searched) or page; its details name the
  folder and the tools that read it. The row opens the file or directory preview, or the page in
  the browser; locate steps through the messages whose calls read it.

## Skills widget

Skill use on the visible branch (`ChatSkillsWidget`, `IChatSkillStatisticsCalculator`).

- **Scope.** Whole chat or last turn, split where a turn starts (`ChatMessageView.StartsTurn`); the
  running turn says "so far".
- **Two sources, one count.** A user message whose `Resources` carry a `Skill` — the slash list or a
  schedule's run message — is one use "from you", once per skill per message. A `mcp_app__run_skill`
  call is one use "by the assistant", counted once by call id and paired with its result within the
  turn, like the Tools widget; active invocations join the last turn only when the snapshot's
  `ActiveMessageId` is in it. A call from another server that happens to be named `run_skill` is
  not a skill run. `mcp_app__skill_search` calls are counted apart as searches: they find skills
  and run none.
- **The skill id in a folded transcript.** The transcript the page loads leaves tool-call arguments
  out until a turn's activity is opened, so a `run_skill` call would name no skill. The Host keeps
  what names a call's subject (`ChatService.CompactArguments`): a folded `mcp_app__run_skill` call carries
  `{"skillId": …}` alone. Its parameters, which can hold whole documents for a generic skill, still
  wait for the activity. A skill the router loads before the model's first step (`route_…` call ids)
  is persisted as the same call and counts as the assistant's run.
- **Outcomes** cover only the assistant's runs; a skill from the slash list travels with the message
  and the turn that answers it is its result. Failed is a result status of `Failed` or `Cancelled`,
  or an error flag, refusals included. Skipped needs the result body (`status: Skipped`, such as a
  playbook loaded again with the same parameters); the transcript usually leaves the body out and
  keeps only `ToolResultIsError`, so a clean result without its body is Succeeded, and the tooltip
  says so. Running, Awaiting result, No result and Unknown result follow the Tools widget's rules.
- **Names, icons and kinds** come from the project's effective skills (`ISkillApi.ListAsync`, the
  list the slash command uses, loaded by `Home` with the chat's usage). A skill the list does not
  know keeps the name stored with its message, or else its id, and shows no kind.
- **Layout.** Scope switch; uses and distinct skills; a two-tone bar of uses from you (solid
  `--color-accent-strong`) and by the assistant (a 40% mix of it) with a legend that states both
  counts and the searches; the outcome grid when the assistant ran any; Most used, sorted by uses
  then name, six shown with Show more. A row is a widget row with the skill's icon on its tile,
  its name, details — kind (Playbook, Isolated, Built-in code), uses from you, by the assistant,
  failures in the danger text colour, "running" — the count, and a bar that splits the row's uses
  in the same two tones against the most used skill. A running skill rings its tile in
  `--color-generating`. The row opens the skill in Skills settings (`settings.skills?skillId=`);
  locate steps through the messages that used it. In the whole-chat scope the footer shows turns
  with skills.
- **Empty states.** "Skills appear here once you start one from the slash list or the assistant
  runs one."; in the last-turn scope with data elsewhere, "The last turn used no skills."; when the
  assistant only searched, how many times it searched and that it ran none.
- **Folded summary.** Uses, then failures when there are any, else the only skill's name or the
  number of skills.
- **What is not counted.** A playbook's steps are the assistant's ordinary tool calls and appear in
  the Tools widget; skills run inside subtasks are not in this branch's transcript.

## Memory widget

What the open chat works with from long-term memory (`ChatMemoryWidget`,
`IChatMemoryStatisticsCalculator`).

- **Scope.** No scope switch: memory is not per turn. What applies is decided before the first
  request and stays as it is until an entry, its enabled flag or the project changes.
- **What counts.** Entries the Memory settings list for the chat's project: the person's own
  (`MemoryScope.User`), which every chat of every project sees, and the project's
  (`MemoryScope.Project`, `ProjectId` equal to the chat's project). An entry of another project, and
  a disabled entry, reach no run, so neither is counted — the count is the catalog the next request
  is built from, not what is stored. A chat without a project owns no project entries, and the
  footer says so.
- **What the assistant wrote here.** `MemoryEntry.ChatId` names the chat the model wrote an entry in;
  the person's own entries have none. An entry saved from this chat carries "saved here" in the
  accent text and is counted beside the total. It is not a separate section: an entry from this
  chat applies exactly as far as its scope says.
- **Layout.** The enabled count with how many are the person's and how many the project's; a grid
  of kinds (Profile, Preference, Fact) and, when any, pins; then Entries — pinned first, then the
  ones saved here, then newest first, six shown with Show more. A row is a widget row with a pin, a
  project or a person icon on its tile, the entry's title, details — kind, scope, "pinned", "saved
  here", who wrote it last and when — and opens that entry in Memory settings
  (`aiclient://navigate/settings.memory`). Rows carry no locate button: an entry is stored, not used
  by a message, so there is no message to step to.
- **Honesty rules.** Nothing here is derived from message timestamps and nothing is estimated: every
  figure is a count of stored entries, and the tooltips say that disabled entries are left out and
  that pinned entries reach the model in full while the rest come by title until the model reads
  them. How many entries actually reached a request is not stored, so it is not shown.
- **Empty state.** "Memory appears here once you or the assistant save an entry that applies to this
  chat." — which is also the state of a Host whose memory list has not loaded.
- **Folded summary.** The enabled count, then pins when there are any, else how many entries were
  saved from this chat.
- **Data flow.** `Home` reads `IMemoryApi.ListAsync(projectId)` once per project with the chat's
  usage and again when the Memory settings drawer closes, because that drawer saves on close. The
  widget receives the list, the chat's `ProjectId` and its `Id` and recomputes only when one of them
  changes.
- **Not shown.** Memory is not per branch: the catalog is the project's, so the widget looks the
  same on every branch of a chat. A count of writes the model attempted and refused is not stored.

## Performance widget

Latency, throughput and where request time was spent (`ChatPerformanceWidget`,
`IChatPerformanceCalculator`).

- **Scope.** Whole chat or last turn, with the same switch as the other widgets. The running turn
  is treated like any last turn: its figures grow as it goes, and the widget says "so far" while
  it does. The folded summary shows the scope's throughput and wall-clock when one is known.
- **Source of truth.** Provider-reported figures come from the chat's stored usage
  (`ChatTokenUsage`) for the whole chat, and from the run snapshot's `TurnUsage` for the last
  turn — the same `ResolveTotals` rule the Usage widget uses, so the two widgets agree. Wall-clock
  and idle are worked out from message timestamps and are flagged approximate: a leading "≈" sits
  in front of them and the tooltip says so ("Whole time from the first user message to the latest,
  including pauses while you were not in the chat").
- **What it shows.**
  - **Headline — wall-clock.** "11 min ≈ wall-clock" — the time from the first user message to
    the latest. When the branch has no wall-clock span, the headline shows active time instead
    ("4 min active").
  - **Throughput.** Output tokens per second for the chosen scope, computed through
    `IUsagePresentation.OutputSpeed` so the widget honours the same "too little was measured"
    guard as Usage. The speed figure carries a plain `tok/s` label and lives on the right of the
    headline; nothing is inferred from message timestamps.
  - **Phases.** Where the active time went, as a stacked bar and a legend. Generation is the
    output tokens at the scope's output speed; Reasoning is the reasoning tokens at the same
    speed; Other is whatever is left inside the active window. The bar is hidden when there is
    only one phase (a single timed request with no reasoning and no remainder). Each segment
    has a label in the legend with its duration, so the bar never stands alone.
  - **Meta rows.** Active (the sum of request durations, when the headline shows wall-clock),
    Idle (wall-clock minus active), Requests, Output, and Reasoning when there is any. Idle keeps
    the "≈" qualifier; the others are provider figures.
  - **Footer.** "In X turns" for the chosen scope.
- **Honesty about numbers.**
  - Provider-reported figures (request duration, throughput, token counts) are quoted as they
    came in. They are the only ones the widget treats as billed.
  - Wall-clock and idle are always marked approximate: they include whatever time passed between
    two messages, which is not the model thinking.
  - No durations are inferred from message timestamps for tool execution, the same note the Tools
    widget carries. The phases bar is built from output speed and the token counts the provider
    reported, never from message spans.
- **Folded summary.** `28 tok/s · ≈ 11 min` for the chosen scope, or the throughput alone when
  wall-clock is the same as active. Null when nothing can be said.
- **Data.** `ChatTokenUsage`, `TurnTokenUsage` and the visible branch's `ChatMessageView`; shared
  formatting in `IUsagePresentation`. No new presentation service — durations are formatted inside
  the widget, and only one rule (`ms → "N s" / "N min" / "N h"`) needed to live there.
- **Architecture.** A `IChatPerformanceCalculator` in `src/AI.Web/Widgets` takes the same pair
  the Usage widget reads from Home (`ChatTokenUsage?` and `TurnTokenUsage?`) plus the visible
  branch and returns a `PerformanceStatistics` record that the widget renders. The calculator is
  bound in `Composition.cs` and tested in `tests/AI.Web.Tests/Widgets`. The widget itself is a
  `ChatWidget` like the others, with `ChatWidgetScopeSwitch`, `Summary`, and the same
  `chat-usage-*` building blocks and the shared count headline — only the phase bar uses
  widget-specific classes (`chat-performance-*`).

## Subtasks widget

Delegated work the chat ran on another model (`ChatSubtasksWidget`,
`IChatSubtaskStatisticsCalculator`).

- **Scope.** Whole chat or last turn, with the same switch as the other widgets. The running
  turn says "so far", just like Usage and Performance.
- **Source of truth.** The provider's usage ledger carries a `Subtask` slice on the chat and on
  each turn (`ChatTokenUsage.ByPurpose`, `TurnTokenUsage.ByPurpose`). That is the only honest
  source: the transcript does not record how many distinct subtasks ran, how each one finished
  or how long it took, and the widget does not invent those figures.
- **What it shows.**
  - **Headline.** Number of subtask requests in the scope, with the share of the scope's tokens
    that went to them on the right.
  - **Token breakdown.** Input, output, and reasoning (a muted row only when reasoning is
    non-zero, so an empty breakdown stays out of the way). All three come from the same
    `Subtask` slice.
  - **Footer.** "In N of M turns delegated work".
- **Honesty about numbers.**
  - Provider-reported figures (requests, input, output, reasoning) are quoted as they came in.
  - The share is `(subtask input + subtask output) / (scope input + scope output)`, not a
    fraction of requests. Null when the scope used nothing and the share would divide by zero.
  - Number of distinct subtasks, outcomes per subtask and wall-clock per subtask are not in the
    ledger and are not shown.
- **Folded summary.** `N requests · M%` when there is data; null when the scope used nothing.
- **Data.** `ChatTokenUsage`, `TurnTokenUsage` and the visible branch's `ChatMessageView`;
  formatting by `IUsagePresentation`. The widget injects the same presentation service Usage
  does, so token counts read identically across widgets.
- **Architecture.** `IChatSubtaskStatisticsCalculator` in `src/AI.Web/Widgets` takes the same
  pair the Usage and Performance widgets read from Home (`ChatTokenUsage?` and `TurnTokenUsage?`)
  plus the visible branch and the running flag, and returns a `SubtaskStatistics` record. It
  uses the same chat-vs-turn rule the Performance widget uses (`ChooseTurn`), so the three
  widgets agree on what the last turn is. Bound in `Composition.cs` and tested in
  `tests/AI.Web.Tests/Widgets`. The widget itself is a `ChatWidget` with `ChatWidgetScopeSwitch`,
  `Summary`, the same `chat-usage-*` building blocks and the shared count headline; it has no
  widget-specific classes.

## Timeline widget

One row per turn on the visible branch (`ChatTimelineWidget`,
`IChatTimelineStatisticsCalculator`).

- **Scope.** Always the whole branch — the timeline of one turn is that turn, so the shared
  "Whole chat / Last turn" switch is not shown. The empty state says so: "Turns appear here once
  the chat sends its first message."
- **Source of truth.** Two sources, aligned by position. Per-turn figures (requests, tokens)
  come from the provider usage ledger's `ChatTokenUsage.Turns` slices, matched to branch turns
  oldest first; the latest slice can be replaced by `TurnTokenUsage` when the run is on its last
  turn and the live slice starts no earlier than the stored one (the same rule Performance and
  Subtasks use, so the widgets agree). Durations and timestamps come from message
  `CreatedAt` and so are marked "≈" in markup, the same way Performance marks wall-clock.
- **What it shows.** A time ring above the list, then one row per turn, newest last. Only the newest
  eight turns are shown; older ones sit behind "Show N earlier turns" at the top of the list:
  - **Time ring.** Where the branch's wall-clock went, as a donut with a legend under it, each part
    carrying its duration and its percentage. The parts add up to the span from the first message to
    the last, split three ways: **Model requests** (provider-reported request time, clamped to the
    turn it served), **Inside turns** (the rest of each turn's span: tool execution, local work,
    pauses between requests) and **Between turns** (from a turn's last message to the next turn's
    first — the time nobody was waiting on the model). A part that is zero is not drawn, so a
    branch with no ledger has two arcs rather than a misleading third. The ring is omitted
    altogether when nothing can be measured (a single-message branch). Arcs use `pathLength`, the
    same technique as `ContextRing`, so only the dash pattern changes with the figures.
  - **Head.** Turn index (`Turn N`), local start time (`HH:mm` with full timestamp in the
    tooltip), duration when the turn has more than one message (`≈ N s` / `min` / `h`), and
    `running` while the last turn is the live one. The opening assistant turn (before the first
    user message) has no duration and its label is muted.
  - **Figures.** Requests (`N request(s)`) and input → output tokens when the provider reported
    them. Missing slices say "No usage reported" instead of a row of zeroes.
  - **Chips.** Distinct tool call names in the order they first appeared (server prefix stripped,
    same form the Tools widget uses), then the distinct files changed by the turn, taken from
    saved receipts. A file chip shows the file name; the full path is in its tooltip.
  - **Action.** A click anywhere on the row scrolls the feed to the turn's first user message via
    `OnSelectTurn`. The row's head is a button, so the keyboard reaches each turn too; the opening
    turn has no anchor, so its head is disabled and its row does not react.
- **Honesty about numbers.**
  - Provider-reported figures (requests, input, output, model time) are quoted as they came in. A
    turn with no ledger slice shows nothing rather than a placeholder, and the ring then has no
    Model requests part — the time is not guessed from timestamps.
  - Model time is clamped to the turn it served, so a request that outlasted the turn's messages
    cannot make the other parts negative; a gap that is not positive counts as zero.
  - Durations and timestamps are derived from message timestamps; they include whatever time
    passed between two messages, which is not the model thinking. The "≈" marker, the ring's
    aria-label and the tooltips say so.
  - Tool call names use the part a person recognises (after `__`), not the raw
    `mcp_server__tool` id.
- **Folded summary.** `N turn(s)` when there are any, `Turn N running` while the last one is.
- **Data.** `ChatTokenUsage`, `TurnTokenUsage`, the visible branch's `ChatMessageView`, and the
  running flag. Token formatting is shared with Usage through `IUsagePresentation`. Duration and
  time formatting live inside the widget — one rule each, both tiny.
- **Architecture.** `IChatTimelineStatisticsCalculator` in `src/AI.Web/Widgets` returns a
  `ChatTimelineStatistics` record holding one `TimelineTurn` per branch turn and a
  `TimelineTimeBreakdown` of non-zero `TimelineTimeSegment` parts for the ring. Bound in
  `Composition.cs` and tested in `tests/AI.Web.Tests/Widgets`. The widget itself is a
  `ChatWidget` with `Summary` and the same `chat-usage-*` building blocks; only the vertical
  timeline layout (rail, dot, chips) and the ring use widget-specific classes
  (`chat-timeline-*`). Clicking
  a row raises `OnSelectTurn(messageId)` and `Home.ScrollToTurnAsync` forwards it to
  `MessageFeed.ScrollToMessageAsync`, so the timeline doubles as a table of contents.
- **Ring colours.** The same roles the Performance phases use: `--color-accent-text` for measured
  model time, `--color-text-muted` for the rest of a turn, `--color-text-faint` for the gaps.
  One class per part paints both its arc (`stroke`) and its legend swatch (`background`), so the
  two cannot drift apart; no new design token was needed.

## Branches widget

The branches the chat actually has, with everything a person needs to pick one without going back
to the sidebar: title, depth, how many messages it owns, how many child branches it has, and when
its head message was recorded. The widget is also the only place that shows a branch's depth at a
glance and lets a person jump to it with one click from the column — the sidebar already lists
branches, but only here do they line up with the rest of the column's widgets and stay in scope
while the transcript is being read.

- **Scope.** Chat only, no scope switch. A single branch never has sub-branches of its own, so
  "branches of the last turn" would always be empty; "branches of the chat" is what the page
  already means by the open chat.
- **Source of truth.** Three stored values: `ChatDetails.Branches` (the list),
  `ChatMessageView.CreatedAt` (for head timestamps and message-count walks), and
  `ChatMessageView.ParentId` (to walk the message tree from each branch's root). Anything that
  cannot be inferred from those three — branch-local token accounting, tool execution time on the
  branch, TTFT — is left out and the widget does not pretend to know it. If a provider later
  reports branch-scoped usage, the calculator gains a new field; the widget's contract stays the
  same.
- **What's shown.** For every stored branch:
  - **Title** from `ChatBranchView.Title`, falling back to `Branch` when the stored title is blank
    (a cycle in the parent chain falls back too, with a finite depth).
  - **Message count** = how many messages walk from the branch's root through `ParentId`. The
    root message itself counts, and so do descendants that have not yet been given their own
    branch.
  - **Child branches** = how many other stored branches have this one as `ParentBranchId`. A
    branch with no children is not a dead end — it can still own messages that have not been
    forked yet.
  - **Head timestamp** from the head message's `CreatedAt`. The UI marks it with "≈" and the
    tooltip says so: a long idle pause before the last message counts as part of the branch's age
    rather than the user's, the same convention Timeline and Performance use.
  - **Active state**: the row whose id matches the currently visible branch gets the same accent
    bar the sidebar uses for a selected chat nav row, and `aria-current="true"` so screen readers
    announce it.
- **Honesty rules.**
  - Head timestamps come from message `CreatedAt`, not from a provider timestamp, and so are
    marked approximate. The footer states this in plain text.
  - A branch whose head message is missing is reported with zero messages and a `null` head
    timestamp — it is not silently dropped, and the row is still rendered so the user sees the
    branch exists.
  - A cycle in `ParentBranchId` is walked with a visited set so depth stays finite; the row is
    still listed, with the depth the walker reached.
- **Empty state.** "Branches appear here once a branch is created." — the chat itself is not a
  branch, and an empty `Branches` list means none have been forked yet.
- **Folded summary.** `N branches` (`N branch` when there is only one).
- **Interactivity.** Each row is a button. Clicking it raises
  `OnSelectBranch(ChatBranchSummary)` and `Home.OnWidgetBranchSelectedAsync` adapts it to a
  `BranchTreeItem` and calls the same `SelectBranchTreeItemAsync` the sidebar's branch links use,
  so the two surfaces switch branches through one code path.
- **Data.** `ChatDetails.Branches`, `ChatDetails.Messages`, and the id of the currently visible
  branch (`Home.GetSelectedBranchId()`). No scope switch, no live turn, no token ledger.
- **Architecture.** `IChatBranchesStatisticsCalculator` in `src/AI.Web/Widgets` returns a
  `ChatBranchesStatistics` record holding one `ChatBranchSummary` per stored branch. Bound in
  `Composition.cs` and tested in `tests/AI.Web.Tests/Widgets`. The widget itself is a `ChatWidget`
  with `Summary` and the shared `chat-usage-*` building blocks (`chat-usage-empty`,
  `chat-usage-section`, `chat-usage-footnote`); the row layout, depth indent, and active accent
  use widget-specific classes (`chat-branches-*`) and reuse the sidebar's `.branch-tree-line` for
  the elbow guide on child branches (depth 0 draws none), so a branch row in the widget and a
  branch row in the sidebar read as the same shape. The row is a two-column grid (icon, body); the
  guide is absolutely positioned and so takes no grid column. Meta items never wrap inside
  themselves and are separated by a CSS `·`, so a narrow panel moves whole items to the next line.

## References widget

What the chat was given and received (`ChatReferencesWidget`,
`IChatReferenceStatisticsCalculator`).

- **Scope.** Whole chat or last turn, with the same switch as the other widgets; the running turn
  says "so far". A turn starts at a person's message, the same split Performance, Files and Tools
  use, so the widgets agree on what "the last turn" is.
- **Source of truth.** `ChatMessageView.Resources` — the references the transcript stores beside
  the message that named them, on the visible branch. Nothing is parsed out of the message text:
  a path written in prose is not a reference and is not counted. The widget says so in its tooltip.
- **What counts as one reference.** Two resources are the same target when a person would call
  them so: the same path; for a file, the same line range, since a message about lines 12-40 is
  about a different part of the file than a message about the whole of it; uploaded files by their
  `AssetId`, which is what actually holds their bytes; a review by path and kind. A target named in
  three messages is one row with three mentions, not three rows — the person referred to one thing.
- **What it shows.**
  - **Headline.** Number of distinct references in the scope, and how many messages carried at
    least one. Then a legend with counts per kind — files, directories, images, diffs, skills,
    chats, projects, reviews — each with its icon, and only the kinds the scope actually has.
  - **Rows.** Most mentioned first, then by kind and path. Each row is the same label and tooltip
    the transcript draws for that reference, through `IResourcePresenter` (`Label`, `Hint`,
    `Summary`), so a reference reads identically in the widget and in the feed. A `@diff` row
    shows its captured totals (`+120 −34` or "no changes"). Six rows are shown, with "Show N more".
  - **A row** opens its target through `ChatWidgetActions.OpenResource`, the way the transcript's
    own links do: a file or directory in the preview, an upload in the asset preview, a review, a
    skill's settings, a chat, a project. An `@diff` has nowhere to open and its row is inert.
    Locate steps through the messages in scope that named the target, newest first.
  - **Footer.** "In X of Y turns references were named".
- **Honesty about numbers.**
  - Every figure is a count of stored references; none of it is inferred from timestamps, so
    nothing carries "≈".
  - Mentions beyond the first are a count of messages, not of how many times the reference was
    actually sent to a model: a message that was never answered still counts.
  - References inside subtask transcripts are not in this branch's messages and are not counted.
- **Empty state.** "Files, directories, images, uploads, skills, diffs and chats the conversation
  refers to appear here."; in the last-turn scope with data elsewhere, "The last turn named no
  references."
- **Folded summary.** `N references · M messages`; null when nothing was named.
- **Data.** The visible branch's `ChatMessageView.Resources`; labels and tooltips by
  `IResourcePresenter`. No scope switch state is stored, and no provider figure is involved.
- **Architecture.** `IChatReferenceStatisticsCalculator` in `src/AI.Web/Widgets` returns a
  `ChatReferenceStatistics` record holding one `ChatReferenceEntry` per distinct target; a pure
  function over the branch with no DI. Bound in `Composition.cs` and tested in
  `tests/AI.Web.Tests/Widgets`. The widget is a `ChatWidget` with `Summary`, the scope switch and
  the shared `chat-usage-*` building blocks (`chat-usage-section`, `chat-usage-legend`,
  `chat-usage-empty`, `chat-usage-footnote`, `chat-usage-link`) and widget rows.

## Models widget

Which models answered the chat (`ChatModelsWidget`, `IChatModelStatisticsCalculator`).

- **Scope.** Whole chat or last turn, with the same switch as the other widgets. The turn in the
  last-turn scope is chosen with the same rule Performance and Subtasks use (`ChooseTurn`), so the
  three widgets agree on which turn that is; the headline says "so far" while it runs.
- **Source of truth.** `TurnTokenUsage.AnswerModels` — one entry per answer request, as the Host
  recorded it, interrupted streams included. A model that only drafted a chat title, judged a tool
  risk, routed a skill or wrote a summary is not an answering model and does not appear. The names
  are quoted exactly as the endpoint reported them, so two spellings of one model stay two rows.
- **What it shows.**
  - **Headline.** Number of distinct answering models, and the scope's answer requests on the right.
  - **Rows.** Most requests first, then by name. Each row: the model name, its request count, its
    share of the scope's answer requests as a percentage and a bar. The tooltip names the request
    count, the share and when its first and latest request were recorded. A row opens model
    connections; it has no locate button, since an answer is recorded per request, not per message.
  - **Footer.** "In X of Y turns models answered", and a note that tokens are not recorded per
    model.
- **What is *not* implemented, and why.** The per-model **token** share does not exist client-side.
  The chat ledger groups tokens by purpose (`ChatTokenUsage.ByPurpose`), not by model. The Host's
  `TokenUsageReport.ByModel` does group usage by model, but no client endpoint serves it, so the
  widget has nothing to read. Rather than divide the scope's tokens among models by request count — which
  would be a guess dressed as a figure — the widget shows request counts and request share and says
  in the footer that tokens are not recorded per model. If a per-model usage endpoint is added to
  the Host later, the calculator gains a field and the widget a row; the contract stays the same.
  Likewise nothing is inferred from message timestamps: how long a model took to answer is not in
  these records, and the widget does not invent it.
- **Empty state.** "Models that answer the chat appear here once it sends its first request."; in
  the last-turn scope with data elsewhere, "The last turn has no recorded answer yet."
- **Folded summary.** One model: `model · N`; several: `N · top-model P%`.
- **Data.** `ChatTokenUsage` (whole chat) and `TurnTokenUsage` (the run snapshot's live turn),
  the visible branch for the turn count, and the running flag. No presentation service is injected:
  the only formatted figure is a percentage, which the widget rounds itself.
- **Architecture.** `IChatModelStatisticsCalculator` in `src/AI.Web/Widgets` returns a
  `ChatModelStatistics` record holding one `ChatModelEntry` per model; a pure function over the
  usage pair and the branch. Bound in `Composition.cs` and tested in `tests/AI.Web.Tests/Widgets`.
  The widget is a `ChatWidget` with `Summary`, `ChatWidgetScopeSwitch`, the shared count headline
  and `chat-usage-*` building blocks; the rows are widget rows.

## Plan widget

The plan of the visible branch (`ChatPlanWidget`, `IChatPlanStatisticsCalculator`); the plan itself
is described in [Chat plans](37-chat-plans.md).

- **Source of truth.** `ChatMessageView.Plan` of the newest plan result on the visible branch. The
  plan stays here after the turn that moved it, so a plan an earlier turn left unfinished can still
  be read; the chat's own card is shown only during a run and under the turn that moved the plan.
- **What it shows.**
  - **Headline.** The weighted progress as a percentage, "done" or "finished", and "N of M steps"
    on the right; the plan's title under it, then the plan's bar. The bar is one segment per step
    still in the plan, as wide as the step's share of the work and filled as far as the step has
    come, so the weights are shown once, where they add up to the whole and to the percentage.
    Skipped and failed steps have no segment: they left the measure.
  - **Rows.** One per step, in order: a status mark on the tile, the title on up to two lines, the
    status (with the reported progress of the step in progress, and "over its estimate" in the
    warning text colour when it is), and the note as a line of its own. The figure on the right is
    the step's time, as in the chat card: taken for a finished step, "4m / ~5m" for the step in
    progress during a run, "~5m" expected for a waiting step; with nothing to expect yet, a waiting
    step shows its share of the plan, muted and marked "≈". The bar under a row is the step's time
    against what it was expected to take: accent up to the expectation and the rest of it empty;
    past it the track is the time taken, the expected part neutral (`--color-fill-stronger`) and the
    rest warning after a wider gap. Neutral rather than accent, because a warm accent (amber) is too
    close to the warning colour to tell the two apart.
    Waiting and skipped steps, and steps with nothing expected, have no bar. The step in progress
    is the current row. Rows open nothing and have no locate button: a step is not a message.
  - **Why the bar is time.** Under each row it once showed the step's weight, which read as a done
    step at 15%, and then the step's own progress, which repeated its status mark and figure. Time
    against the expectation is what the row has no other way to show.
  - **Done when.** The plan's criteria of done, when it has any (see
    [Chat plans](37-chat-plans.md#criteria-of-done)), with "N of M met" counting only those that
    apply: one row each with the status mark, the criterion, its status and its evidence as the note.
    The locate button shows the tool call that showed it, when the criterion cites one.
  - **Footer.** The plan's working time and, while the branch's run works, the forecast as a range
    ("about 8-15m left", the likely finish by the clock in its tooltip), or "waiting for you" while
    the run waits for the person.
- **No scope switch.** A branch has one plan; "last turn" would only hide it.
- **Clock.** Times are on the plan's working clock (see [Chat plans](37-chat-plans.md#the-working-clock)).
  While the run works, the widget recomputes every second, so the times and the forecast move
  between plan updates; otherwise it computes once per change of the branch.
- **Empty state.** "When the assistant works through a task of several steps, its plan and progress
  appear here."
- **Folded summary.** `P% · completed/total`, and `· ✓ met/total` when the plan has criteria.
- **Architecture.** `IChatPlanStatisticsCalculator` in `src/AI.Web/Widgets` returns a
  `ChatPlanStatistics` record with one `ChatPlanStepEntry` per step, over `ChatPlanProgress` from the
  contracts. The status marks and the duration format are shared with `ChatPlanCard`.

## Team widget

Which branches are working with this one (`ChatTeamWidget`, `IChatTeamStatisticsCalculator`).

### The team as a whole

In a chat with teammates (branches with a `Member` identity, see
`docs/34-asides-and-team-messages.md`) the widget opens with the whole team, built by
`IChatTeamRosterCalculator` from every branch of the chat and the chat's run snapshots. It is the
same whichever branch is open, so a teammate's branch shows the task it is part of:

- **Task.** The person's first message on the main branch, up to three lines; a click opens the
  lead's branch at it. Under it: "X of N done", "K waiting for the lead" when teammates have an
  unanswered question or blocker, and a **Charter** link to the lead's latest "Team charter".
- **Roster.** The lead, then every teammate in the order they were started, each with its colour
  dot and "Name · Role" ("· this branch" on the visible one), its state — Working, Needs you (a
  confirmation or question waits), Stopped (failed, interrupted or paused), Done (latest report is
  `done`), Waiting — and its latest report to the lead, intent and first line. A teammate whose
  latest question or blocker came after the lead's last message into its branch shows
  "Waiting for the lead: …". A click opens that member's branch.
- **Summary.** "X/N done", with "· K waiting" when there are open items.
- **Nested teams.** A teammate can lead a team of its own (its member branches are children of its
  branch). The roster shows the team of the visible branch: the team it leads, or else the team it
  belongs to. A nested team's lead keeps its name and role with a **Lead** tag, its **Task** is the
  brief its own lead sent it, and **Task** and **Charter** open the nested lead's branch. A link
  "Part of the team led by …" above the task opens the lead of the team above. In the team above,
  a teammate that leads a team carries a count tag, and the lead's team status says "leads its own
  team of N".

The statistics below, under "Messages into this branch", are the per-branch figures described next.

- **Scope.** Whole chat or last turn, with the same switch as the other widgets. The visible branch
  is split into turns by the same rule the Models and Branches widgets use, so "the last turn" means
  the same thing in all of them; the headline says "so far" while it runs.
- **Source of truth.** `ChatMessageView.Sender` — the `{ ChatId, BranchId, Intent, ProjectId }` the Host records
  beside a message from the sending run's own context (see `docs/34-asides-and-team-messages.md`).
  A message without a sender is the person's or this branch's own and is not counted. Nothing is
  inferred from message text, from the branch list or from `Sender.ChatId`: a message naming another
  chat is still a message into this branch and is counted as one.
- **What it shows.**
  - **Headline.** Number of participating branches, and the scope's team messages on the right.
  - **Legend.** Intent totals for the scope, in the protocol's order
    (`question`, `answer`, `decision`, `blocker`, `status`, `done`), then any the protocol does not
    define, in their own spelling.
  - **Rows.** Most messages first, then by title. Each row: the branch title, its message count, how
    many of those were asides, its intent counts and the arrival time of its latest message in
    scope. The row opens the sending branch; locate steps through the messages it sent.
  - **Footer.** "In X of Y turns team messages arrived", and a note that every figure comes from the
    recorded sender and that arrival times are message timestamps.
- **Honesty rules.**
  - **Only branches that sent something appear.** The widget reports what happened, not who was
    invited: a teammate that has sent no message yet is not listed, and work a branch did without
    reporting it is invisible here.
  - **Arrival times are approximate and marked "≈".** They come from `ChatMessageView.CreatedAt`,
    which is when the Host stored the message, not when the sending branch wrote it. The tooltip
    says so, and so does the footer note.
  - **Intent words come from the sender**, quoted as the sending run named them. An intent this
    build does not know keeps its own spelling instead of being folded into a bucket, and the
    tooltip says the build has no wording of its own for it.
  - **No cost or token data.** The widget deliberately states nothing about what the team spent.
- **Empty state.** "Branches that send team messages into this one appear here."; in the last-turn
  scope with data elsewhere, "The last turn exchanged no team messages."
- **Folded summary.** `N branch/branches · M`; null when no branch took part.
- **Data.** The visible branch and the chat's stored branches, the second only to name a sending
  branch — a branch the chat no longer stores is still listed, under the `Branch` fallback the
  Branches widget uses. No presentation service is injected.
- **Architecture.** `IChatTeamStatisticsCalculator` in `src/AI.Web/Widgets` returns a
  `ChatTeamStatistics` record holding one `ChatTeamBranchSummary` per branch, each with its
  `ChatTeamIntentCount` list; a pure function over the branch. Bound in `Composition.cs` and tested
  in `tests/AI.Web.Tests/Widgets`. The widget is a `ChatWidget` with `Summary`,
  `ChatWidgetScopeSwitch`, the shared count headline and `chat-usage-*` building blocks; the rows
  use `chat-team-*`. A blocker wears the warning status token, and its word stays in the text, so
  colour never carries the meaning alone.

## Unfinished work widget

Which work in this project has not finished and still wants the person
(`ChatUnfinishedWidget`, `IChatUnfinishedStatisticsCalculator`). It is the widget to open first after
starting the application, when runs left over from the last session are waiting.

- **Scope.** The whole project, not the open chat, so it has no whole-chat/last-turn switch. The
  widget sits in whichever chat is open, but its list is the same everywhere: every run snapshot the
  client holds for the project's chats. The open chat's rows are marked instead.
- **Source of truth.** `IRunStateService.Runs` — the run snapshots the client itself keeps, loaded at
  startup and kept in step by the Host's pushes. Each one carries `Status`, `Queue`, `PendingApproval`,
  `PendingPrompt`, `Wait`, `Error` and `RecoveryActions`; the chat's own title and last-activity time
  come from the sidebar's `ChatSummary`. Nothing is inferred from token usage.
- **What the latest restart stopped.** Every run the latest start of the Host found cut short — in any
  project, not only this one — is a group of its own above everything else, until this device has
  dealt with that start (`ClientSettings.RestartSeenAt`). See [Work a restart stopped](12-ux-decisions.md#work-a-restart-stopped-2026-10-14).
  - **Heading.** `Restart · HH:mm` with the time the application was closed, or
    `Closed unexpectedly · HH:mm` (when it started again) after a crash, and the number of tasks; the tooltip has both
    full times.
  - **Note.** "What was written is kept. Nothing was run again." ("Nothing was run again." after a
    crash, which commits nothing of what was only streamed), or, when a tool call never reported
    back, that it is not run again and should be checked in its chat. While an automatic resume counts
    down: `Resuming N in S s · K waits for you` over a bar that empties with the seconds left; while
    the group resumes: `Resuming one after another`.
  - **Actions.** `Resume all` (`Resume N` when a task waits for the person, `Resume now` during the
    countdown), `Cancel` during the countdown, and `Leave stopped`, which keeps everything stopped and
    lets the rows join the list below. A task whose tool call has an unknown outcome is never part of a
    group resume; its own row still resumes it, and the model is told not to repeat the call blindly.
  - **Rows.** The same rows as below, with `stopped by restart` as the reason, the detail
    `Was running <tool>; its outcome is unknown` (in the warning colour), `Was answering: <message>` or
    `Was writing the answer` (with `; the part written is kept` after a shutdown), and `· <project>` after the title for a chat of
    another project. A row of another project opens that project and resumes there.
  - **Frame.** While the group is there the widget's border and the group take a faint warning tint.
- **What counts as unfinished.** A run is listed while it is `Generating`, `Paused`, `Interrupted` or
  `Failed` with a recovery action left, while it has a pending approval, a pending question or a
  provider wait, or while messages are still queued behind it.
- **What it shows.**
  - **Headline.** The total number of unfinished runs and how many chats they are in; each branch of a
    chat counts as its own run. On the right, how many of them need the person (in the warning colour),
    or "nothing needs you" when every run is still moving on its own.
  - **Legend and filter.** One entry per reason the project actually has, most demanding first:
    `Approval`, `Prompt`, `Wait`, `Failed`, `Restart`, `Paused`, `Interrupted`, `Running`, `Queue`. A
    run interrupted with a recorded `Interruption` counts as `Restart` (power icon); one without is a
    plain `Interrupted`. With more than
    one reason present each entry is a toggle button (`aria-pressed`) that narrows the list to that
    reason; pressing it again shows everything. A filter whose reason has gone from the project stops
    narrowing on its own.
  - **Actions.** `Resume all (N)` — `Resume shown (N)` while filtered — resumes every listed run that
    waits for a resume, one after another. While it works the button reads `Resuming i of N…` and every
    resume button is disabled. The note beside it says how many listed runs are handled in their chat.
  - **Rows.** Most demanding first, then by chat title; the first six, with `Show N more` / `Show fewer`
    beneath a longer list. Each row: the chat title; a detail line saying what the run waits on when the
    snapshot says it — `Approve <tool>` (with `i of n` for a batch), `Asks: <first question>` (with
    `+n more`), `Tries again at <time>`, the failure message, or `Next: <queued message>`, cut to one line
    of 120 characters; then the reason, `open now` or `this chat` for the open chat's runs (the row also
    gets `aria-current` and the accent background when it is the open branch), whether the run works on
    a branch, how many messages are queued, the run's own status only when it says more than the reason,
    and the chat's last-activity time. Times are compact: `HH:mm` today, `yesterday HH:mm`,
    `d MMM HH:mm` this year, the date otherwise; the tooltip has the full time. The row opens the chat —
    and its branch, when the run works on a fork. Rows waiting for a resume carry their own resume
    button, which turns into a spinner and is disabled while its request is in flight, so a second click
    cannot send it twice.
  - **Footer.** "from run snapshots" and the note that last-activity times are message timestamps.
- **Honesty rules.**
  - **Only runs the client knows about.** The list is this client's own run snapshots, not a query of
    the Host. A run the Host no longer keeps is not listed; a run the client has not yet received at
    startup appears when it arrives.
  - **Last-activity times are approximate and marked "≈".** They come from the chat's stored summary,
    which is when something was written to the chat — not when the run stopped — and they include time
    the chat sat idle. The tooltip and the footer note both say so. A retry time is the Host's own and
    carries no "≈".
  - **Resume is only offered where it is what the run waits for**: paused, interrupted, idle with
    messages queued, or failed with `Resume` among its recovery actions. An approval or a question needs
    an answer, a limit lifts on its own and a generating run is already moving — even with messages
    queued behind it — so those rows open their chat instead of showing a button that would be refused
    or do nothing. A failure without `Resume` is not offered one even when messages are queued.
  - **Empty chats and archived chats are left out**, even when a stale snapshot still names them.
- **Empty state.** "Nothing is unfinished. Runs that wait for you, were paused or interrupted, failed
  or still have messages queued appear here."
- **Folded summary.** `N stopped by the restart · M more` while the restart group is shown;
  otherwise `N need/needs you · M unfinished` while anything needs the person, or
  `M unfinished · K chat/chats`; null when nothing is unfinished.
- **Data.** The sidebar's `ChatSummary` list and `IRunStateService.Runs`, plus the open chat and branch
  from the page. No presentation service is injected; the page resumes one run per `OnResume` call and
  the widget sequences "Resume all" itself so it can show progress.
- **Architecture.** `IChatUnfinishedStatisticsCalculator` in `src/AI.Web/Widgets` returns a
  `ChatUnfinishedStatistics` record holding one `ChatUnfinishedTask` per unfinished run; a pure
  function over the chats and the run snapshots. `FindRestart` returns the `RestartRecovery` group
  from every chat the page knows; the page reads the chat lists of other projects it still lacks. Bound in `Composition.cs` and tested in
  `tests/AI.Web.Tests/Widgets`. The widget is a `ChatWidget` with `Summary`, the shared count headline
  and `chat-usage-*` building blocks; the rows use `chat-unfinished-*`. Only a reason that asks a
  person to act wears a status word colour — `--color-warning-text` for what blocks the run now and
  for what a restart stopped, `--color-danger-text` for what the person stopped — and the reason word stays in the text beside the mark, so
  colour never carries the meaning alone.

## History widget

The summaries that stand in for earlier messages of the visible branch (`ChatHistoryWidget`,
`IChatHistoryStatisticsCalculator`). It answers what the Usage widget can only hint at: which turns
the model no longer reads in full, who decided that, and what it cost.

- **Scope.** The whole chat. A summary covers history rather than a turn of its own, so a
  whole-chat/last-turn switch would describe something that does not exist.
- **Source of truth.** The `HistoryCheckpoint` records from `IChatUsageStore.CheckpointsOf`, the same
  list the Usage widget's Undo action reads, plus the visible branch for ids and turns.
- **What is shown.** A count of the summaries the branch passes through, the ratio of history
  characters to summary characters, the turn the model's view starts from and the messages that
  summary replaces, then one row per summary: who made it, its turn, how many messages it replaced,
  its compression, the model that wrote it and when. A row shows the message it covers.
- **Honesty rules.**
  - **A summary belongs to a path, not to a chat.** It covers every message up to one, so a branch
    forked before that message keeps the full history. The widget lists only the summaries whose
    covered message is on the visible branch, and says "Whole history sent" when none is.
  - **The active summary is the deepest one on the path**, the rule `GetActiveCheckpoint` uses for
    Undo, so the two cannot disagree. It wears the shared row's current state.
  - **Compression is characters, not tokens.** Both figures are stored ones; dividing them needs no
    tokenizer, and a summary of an empty document reports no ratio instead of zero.
  - **No last-turn figure is invented.** A summary made during the last turn still describes earlier
    messages, so it is not counted as last-turn history.
- **Empty state.** "Summaries of earlier turns appear here once the history is compacted, by you or
  for space."
- **Folded summary.** `N · turn T` while a summary applies; null when none does.
- **Data.** The visible branch and the stored summaries of the open chat. No request of its own.
- **Architecture.** `IChatHistoryStatisticsCalculator` in `src/AI.Web/Widgets` returns
  `ChatHistoryStatistics` with one `ChatHistoryEntry` per summary; a pure function over the branch
  and the summaries. Bound in `Composition.cs`, tested in `tests/AI.Web.Tests/Widgets`. The widget is
  a `ChatWidget` with `Summary`, the shared count headline and `chat-usage-*` building blocks; it
  adds only the tabular digits of its checkpoint row.

## Instructions widget

What the next request of a chat in this project starts with, before any conversation
(`ChatInstructionsWidget`, `IChatInstructionStatisticsCalculator`). The Context widget shows the
instructions as one number of tokens; this one opens that number.

- **Scope.** The project, not the branch: the standing prompt is built for the project's directory
  grants and settings, so every chat here starts from the same rules. The widget has no
  whole-chat/last-turn switch.
- **Source of truth.** `GET api/projects/{id}/model-context` — the Host's own `ModelContextPreview`,
  the same one the project instructions editor shows. The page reads it once per project and passes
  it in; the widget asks the Host nothing itself.
- **What is shown.** The standing token total and its share of the context window, the bar of the
  rules layer against its recommended share, one grid row per layer, then every instruction file the
  preview found: its name, its directory, whether its text is sent and its estimated tokens. A row
  opens the project's instructions.
- **Honesty rules.**
  - **Estimates, not billing.** The figures are the application's own token estimates, and the
    preview is built for the project rather than for the branch that produced the transcript.
  - **Rules are never cut for budget.** A layer over its share is marked `+` and drawn as a full bar
    in the warning colour, because the text stays in the request. A reduced layer (`Truncated`) is a
    different fact and is not counted as over budget.
  - **An instruction file is recognised by its path.** The preview names a found file by its full
    path and the sections the application writes by words, so only a `.md` name carrying a directory
    separator is listed as a file.
  - **A file found but left out is shown** as "left out", so a person who expected `AGENTS.md` to
    apply sees that it did not.
- **Empty states.** "Reading what the next request starts with…" while the preview is on its way; a
  failure is reported in the widget's words instead of stale figures from another project; and
  `No AGENTS.md or CLAUDE.md applies yet. …` when no file exists.
- **Folded summary.** `Nk · M files`; null without a preview.
- **Architecture.** `IChatInstructionStatisticsCalculator` in `src/AI.Web/Widgets` turns
  `ModelContextPreview` into `ChatInstructionStatistics` with one `ChatInstructionLayer` per layer
  and a `ChatInstructionSource` per piece; a pure function with no dependencies. Bound in
  `Composition.cs`, tested in `tests/AI.Web.Tests/Widgets`. The widget uses the shared count
  headline, bar, grid and rows; it adds `chat-instructions-*` for the rules bar only.

## Questions widget

Every question the chat put to the person on the visible branch, and what came back
(`ChatQuestionsWidget`, `IChatQuestionStatisticsCalculator`). It records the decisions the work
rested on, including the two a transcript hides: an answer nobody gave and a question nobody
settled.

- **Scope.** Whole chat or last turn, like the other message-based widgets.
- **Source of truth.** The `ask_user` calls in `ChatMessageView.ToolCalls`, with each question read
  from the call's own arguments, paired by call id with the `ChatMessageView.UserAnswer` the Host
  stored on the result. Nothing is inferred from the transcript's prose.
- **What is shown.** A count of questions, the assumed or unresolved ones beside it, a legend of
  outcomes, then one card per question. The card shows everything at once: the question, the
  answer (or the word for what happened instead), the outcome word and the link to the chat.
- **Nothing to expand.** The card does not fold and has no chevron: it exists so the question and
  the answer can be read in the column, not so they can be opened. The widget's "Show more" adds
  cards when the list is long, which is a paging of the list rather than a card open.
- **No technical detail on the card.** Who decided, when and which turn are kept out: they answered
  no question the person had, and a card that reads as a record is not what the widget is for. The
  outcome word carries the one fact that matters — whether the reply was theirs.
- **Why cards and not rows.** A compact transcript folds an `ask_user` call into its tool group, so
  a row that only scrolled to the asking message showed neither the question nor the answer. The
  question and the reply are therefore read from the data and shown in the widget itself, and the
  button is a way back to the transcript rather than the only way to see them.
- **Where the button goes.** To the stored reply when there is one — it is drawn as the person's own
  bubble and carries `id="message-<id>"`, the anchor every transcript block has for a widget row to
  scroll to — and to the asking message only when nothing was stored. The reply is also a segment
  pin *and* a step of its tool group; the scroll resolves a pin first, or it would stop at the
  group's folded tool row instead of at the reply.
- **Honesty rules.**
  - **An assumed answer is not an answer.** The run treats the assistant's default as settled, so
    the widget marks it `assumed` and keeps it out of the answered count.
  - **"Unresolved" means nothing was decided**: dismissed, declined, expired, still waiting, or a
    reply that cannot be read. Each keeps its own word in its row.
  - **A card without a result is waiting only while its turn runs.** In a finished turn the same
    shape is a run that stopped, and the row says `unreadable` rather than pretending the person is
    being asked now.
  - **Only the question tool counts.** A call to any other tool is not a question, whatever its text.
- **Empty state.** "Questions the chat puts to you appear here, with what came back."
- **Folded summary.** `N · M assumed` or `N · M unresolved`; null without questions.
- **Architecture.** `IChatQuestionStatisticsCalculator` in `src/AI.Web/Widgets` returns
  `ChatQuestionStatistics` with one `ChatQuestionEntry` per question; a pure function over the branch
  and a flag for a running turn. The entry carries the asking message id and the stored reply's id,
  and `TargetMessageId` picks between them. Bound in `Composition.cs`, tested in
  `tests/AI.Web.Tests/Widgets`. The widget adds `chat-questions-*` for the cards, the assumed
  mark and the monospace path answer; an outcome word always accompanies the colour.

## Reviews widget

The named reviews saved from this chat (`ChatReviewsWidget`, `IChatReviewStatisticsCalculator`). A
review is what the person kept to come back to: changed files with comments, or a stretch of an
answer with comments on it.

- **Scope.** Whole chat or last turn. A review is a chat resource rather than a message, so the last
  turn keeps the reviews saved from that turn's messages.
- **Source of truth.** The chat's `ChatReview` records the page already loads for the review drawer
  and the transcript, plus the visible branch for the last-turn scope.
- **What is shown.** A count of reviews and of their comments, a legend of kinds and covered files,
  then one row per review: its name, kind, files, comments, files nobody has commented on yet and
  when it last changed. A row opens the review; the locate button shows the message it was saved
  from.
- **Honesty rules.**
  - **A review records no resolved state**, so every comment is reported as open; the widget says so
    in its tooltip instead of inventing a progress figure.
  - **A review of another branch still belongs to the chat** and stays in the whole-chat list; only
    the last-turn scope narrows the list, by the message the review was saved from.
  - **Files without comments count per review**, so the same file appears once in each review that
    covers it.
- **Empty state.** "Reviews appear here once you save changed files or a part of the answer to
  comment on."
- **Folded summary.** `N reviews · M comments`; null without reviews.
- **Architecture.** `IChatReviewStatisticsCalculator` in `src/AI.Web/Widgets` returns
  `ChatReviewStatistics` with one `ChatReviewEntry` per review; a pure function over the branch and
  the stored reviews. Bound in `Composition.cs`, tested in `tests/AI.Web.Tests/Widgets`. The widget
  uses the shared count headline, legend and rows; it adds `chat-reviews-unread` for the one mark it
  needs.


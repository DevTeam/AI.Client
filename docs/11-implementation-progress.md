# Implementation progress

Status: Active

This document is the log of actually completed work. It is updated after each finished increment together with the corresponding architecture and operations documents.

## 2026-12-19 — The Notifications drawer can be emptied in one go

The drawer listed everything but could only act on a single item: one reminder at a time, one
notification at a time, and the history behind them stayed. Its footer now carries the panel's own
actions, the way every other drawer keeps its actions there.

**Dismiss all reminders** hides every background-assistant suggestion that has a reminder. It writes
one update to `ClientSettings.AssistantReminders` with `null` for each dismissed key — the value a
single `Dismiss reminder` writes — so the suggestions stay hidden after a reload, and the button is
shown only while some of them are on screen.

**Clear all** removes the corner popup and the whole history, and persists that emptiness, so the
unread dots on the chat rows and the count on the desktop badge go with it: all of them read the same
history. It asks once in place (`Clear every notification?`) because a removed history cannot be read
back, and Escape or the cancel button keeps it. `INotificationService.ClearAll` is the new member; the
desktop badge decorator forwards it, so its published count follows.

Checks: `AI.Web` builds with 0 warnings; `AI.Web.Tests` passes 845 tests, including two new
`HomeAssistantRemindersTests` and a `NotificationServiceTests` case that clears the history and reloads.


A stale `AI.Host.exe` outlived a plugin update: the ACP adapter found it through `host.json`, accepted it
because the API version matched, and the workspace kept showing the previous build's UI. The API version
cannot tell builds apart — every plugin build carries Host `1.0.0.0`, and a UI-only change alters no
assembly version at all.

`HostBuildId` (in `AI.Contracts`) now names a build by the stamps of its files: the product's own
`AI*.dll`, `appsettings*.json` and everything under `wwwroot`. `HostDescriptor.BuildId` reads it once,
`PublishedHost` carries it in `host.json`, and `/api/health` (and `/api/bridge/session`) answer it.
`HostConnector` takes its own value from the files beside the adapter and refuses a live Host whose
`BuildId` differs, with the process id and the instruction to stop it; a Host too old to answer a
`BuildId` is refused the same way. Stamps rather than content hashes: the check runs on every connect and
must not read 60 MB.

`POST /api/host/stop` (`HostLifecycleEndpoints`) is a graceful stop for a local program: runs in progress
are recorded as interrupted by a shutdown, the address file is withdrawn and the data directory is
released. A request that carries `Sec-Fetch-Site` or a foreign `Origin` is refused, so no page can stop a
Host.

The Eclipse plugin asks once per workbench run — in `IWorkbenchListener.preShutdown`, with the display
alive — whether to stop the Host of its own data directory (`HostShutdown`, `Activator`). A declined or
dismissed question leaves it running; the shared Host of the desktop app and the browser client is never
asked. `BundledHost.dataDirectory()` now names that directory once, so the offer finds the same
`host.json`.

Checks: solution builds without warnings; `HostBuildIdTests`, `HostAddressFileTests` and
`ServerStartupTests` pass (19 tests); `mvn -f ide/eclipse/pom.xml verify` builds all fourteen modules
and passes its tests (67 across the three test bundles; run with JDK 17: Tycho 4 refuses the Java 11 that
is first on `PATH`). The fast
suite has one unrelated failure,
`AdaptiveContextPolicyTests.ShouldShowTheWholeSkillCatalogInTheMostDetailedFormTheWindowAllows`, whose
expected skill-catalog text differs from the tool description the composition builds. A real workbench
run was not performed.

The plugin build found a defect of its own: `Activator.start` asked `PlatformUI.getWorkbench()`, which
throws when no workbench exists, so the bundle could not start in the headless test runtime and would
have failed the same way anywhere a UI was not up yet. The listener is now registered in a try block
that treats a missing workbench as "nothing to ask".

## 2026-11-26 — Workmate tools and the release (ADR-016, increments 6 and 7)

Increment 5 is committed as three changes (the `projectId`/`hostAddress` answer, the theme with context
commands and **Open in AI Client**, and its documentation). The two that followed finish the plan.

**Workmate tools (6).** A new optional bundle, `org.devteam.ai.workmate`, reads the Workmate plugin's
MCP server by node and key — `mcpServerEnabled` and `mcpServerPort` from its instance preferences, the
token from secure storage under `/com/e1c/edt/ai/mcp` — and turns the result into the entry
`session/new` carries: an HTTP server named `edt` at `http://127.0.0.1:<port>/mcp` with
`Authorization: Bearer <token>`, the one header the agent's client MCP support keeps. The view reaches
that bundle reflectively once it is resolved, so a workbench without 1C:EDT installs and runs the chat
with no 1C:EDT tools rather than failing to start; a server that is off or has no token adds no entry
either, and the view says why above the composer, with an action that opens Workmate's own preference
page — found through its contribution rather than by a hard-coded id, because the id belongs to another
product.

The rules about state are apart from the Eclipse stores (`WorkmateServer.Settings` and `Tokens`, two
small interfaces), so every combination is tested without a workbench: on with a token, off, absent, no
token, a blank token, a custom port, a port of 0 and one above 65535, no settings node at all, and a
store whose password was never given.

One defect was found and fixed while checking the packaged bundle rather than its tests: the bundle had
no `Bundle-Activator`, so `Activator.getDefault()` stayed null and the server would never have been read
in a real workbench. The reader no longer depends on the activator at all — `Platform.getBundle` answers
without starting anything — and the manifest declares the activator for the log.

**Release (7).** The p2 site already carries the feature, which now lists the new bundle, and `verify`
writes both the repository and a zip of it (`org.devteam.ai.site-0.1.0-SNAPSHOT.zip`, holding all three
plugins and the feature). [Public web and installers](26-public-web-and-installers.md) gains the
installation route for Eclipse and 1C:EDT: the zip through **Install New Software → Add → Archive**, the
view's id for **Show View**, the preference page for the agent command, and that the Host installer is
needed as well.

Checks: `mvn -f ide/eclipse/pom.xml verify` builds all eight modules and passes 57 tests — 46 of the
view and ACP bundles (including the 2 new ones that read `mcpServers` off the wire and pin down that a
workbench without Workmate sends an empty list) and 11 of the new `WorkmateServerTest`. The update site's
jar was opened and listed: the workmate bundle carries its classes and manifest, the feature names all
three plugins, and the zip holds them. `node --check` accepts the page's script. `AI.Acp.Tests` passes 56
tests, and its `ClientMcpServersTests` sends exactly the entry the plugin builds — `edt`, `type: http`,
`127.0.0.1:7425/mcp`, `Authorization: Bearer` — so the two sides of the protocol agree on the shape.

CI gains an `eclipse-plugin` job: one Ubuntu runner with Temurin 17 runs the same `verify` and keeps the
update-site zip as the `eclipse-update-site` artifact. It has not run yet — it will first run on the next
push, and the workflow file was only checked for parsing here, not by GitHub.

**Not verified:** no Eclipse or 1C:EDT is installed on this machine (only 1C:Enterprise itself is), so
the plugin has still never been installed into a real IDE, and the Workmate server has never been
reached over HTTP from a real session. Both remain the first thing to try by hand; every part up to the
IDE boundary is covered by tests.


## 2026-11-27 — Pinned projects, and the sidebar sections in a new order

The sidebar can pin a project to its top, the Projects list folds like Recents, and Recents now leads
the sidebar instead of following the project tree.

**Pins are the Host's, kept beside the project order.** `IProjectPinRepository` and
`JsonProjectPinRepository` keep `project-pins.json` beside `project-order.json` (a JSON array of project
ids in pin order; a missing or damaged file reads as nothing pinned), so the pins are shared by every
device and by the browser and do not touch a project's revision: pinning is not an edit of a project
and cannot conflict with one. `ProjectService.PinAsync` adds a project last among the pinned ones or
removes it, and answers false for a project that does not exist; `ProjectService.ListAsync` lists the
pinned ones first in pin order and the rest after them in the manual order, with `IsPinned` on every
`ProjectSummary`. The endpoint is `PUT /api/projects/{id}/pin` with `{ "isPinned": true|false }`
(`404` for an unknown project), reached from the client through `IProjectApi.PinAsync`.

**One row per project.** `Home.RenderProjectRow` draws a project row for both groups, and the Projects
heading lists only the projects that are not pinned (`GetUnpinnedProjects`, `GetPinnedProjects`), so no
project is drawn twice: the selectors that find a project row by its id in `js/navigationCue.js` and
`js/appGuide.js` still match exactly one. Dragging and `Alt+Up/Down` stay inside the list under the
heading; a pinned project neither moves nor serves as a drag target. The pin is offered in the project
menu (`Pin project` / `Unpin project`) and on `Alt+P` on a focused project row, and a toggled pin
re-reads the project list instead of patching it.

**Recents above Projects, Projects folding.** `Home.razor` renders the Recents section first, then the
Projects section, then Upcoming, matching Settings → Sidebar. The Projects heading is a
`.sidebar-section-toggle` like the others and keeps its `+` action beside it; its fold is remembered
with the other sidebar folds in `ai-client.sidebar-recents.v1` (`ProjectsFolded`).

Styling uses existing tokens only: `.sidebar-pinned-projects` separates the pinned group from the list
with `--color-border-subtle` and `--sidebar-row-gap`, and `.project-pin-mark` marks a pinned row in
`--color-text-faint`. The now-unused `.sidebar-section-title` rule is gone, since every section heading
is a toggle.

Checks: `dotnet build AI.slnx` is clean (no warnings, no errors); `ProjectServiceTests` gained coverage
for the pin order in `ListAsync`, for pinning last among the pinned, for unpinning while the other pins
stay, and for an unknown project (`dotnet test tests/AI.Server.Tests`).

## Open TODOs

Cross-cutting items that are not yet increments but must be picked up before they become silent behaviour gaps.

- **Surface automatic LLM context fallback in the chat feed.** Numeric log diagnostics now
  distinguish fallback, deterministic pressure and reused projections, and record summary
  operations. Optional transport/feed notices remain described in
  `21-tool-selection-and-adaptive-compaction.md`; existing history checkpoint marks remain.

## Recording rules

- Record only implemented and verified changes.
- For each increment, state the result, the affected plan stages, and the performed checks.
- Clearly separate unfinished functionality from finished.
- A significant change to an adopted decision is first formalized as a separate ADR.
- Do not consider a stage complete until its exit criteria from the implementation plan are satisfied.

## Current state of stages

| Stage | State | Done | Remaining |
|---|---|---|---|
| 0. Foundation | In progress | Solution, projects, `net10.0`, analyzers, central package management, Pure.DI, test projects | Shared clock/result contracts, CI |
| 1. Projects and storage | In progress | Project aggregate, versioned JSON project document, revision, atomic write/recovery, project and security settings CRUD | Separate documents/index, import/export and stronger recovery diagnostics |
| 2. Hosted WASM shell | In progress | Host, Web, same-origin WASM, Pure.DI composition roots, health endpoint, project and security settings UI/API | CSP, session and CSRF protection |
| 3–12 | Not started | — | Implementation per the plan |

## Increment 001 — application skeleton and project domain model

Date: 2026-08-11

State: completed

### Implemented

- Created the `AI.slnx` solution and the Domain, Contracts, Application, Infrastructure, Host, Web, History MCP, and FileSystem MCP projects.
- Configured .NET 10, nullable reference types, latest recommended analyzers, warnings as errors, and central package management.
- Connected Pure.DI and Pure.DI.MS; separate composition roots were created for Host and Web.
- Implemented the Project aggregate with ID, name, timestamps, allowed directories, and MCP server bindings.
- Implemented separate `Allow`, `Ask`, `Deny` policies for each MCP tool.
- Tool identity includes the MCP server ID and the tool name; the schema hash participates in the policy and invalidates a stale approval when the schema changes.
- Added application repository contracts and the project read scenario.
- Created a minimal Hosted Blazor WebAssembly shell and gateway health endpoint `/api/health`.
- Configured publishing and routing of static web assets for Development and Production.
- Created stubs for separate History MCP and FileSystem MCP processes. The real MCP tools have not been implemented in this increment.

### Tests

- Only fast unit tests on xUnit v3, Shouldly, and Moq are used.
- Added 6 Domain tests and 2 Application tests.
- The tests use no network, file system, processes, or external environment.

### Checks

| Check | Result |
|---|---|
| `dotnet build AI.slnx --nologo` | Success, 0 warnings, 0 errors |
| `dotnet test AI.slnx --no-build --nologo` | Success, 8 of 8 tests |
| Development: `/api/health` | HTTP 200 |
| Development: `/` and `/_framework/blazor.webassembly.js` | HTTP 200 |
| Published Production: `/api/health` | HTTP 200 |
| Published Production: `/` and `/_framework/blazor.webassembly.js` | HTTP 200 |

### Next increment

Local JSON project storage:

- versioned JSON envelope;
- repository through an interface;
- optimistic concurrency by revision;
- atomic write and recovery after an unfinished write;
- file system abstraction;
- fast unit tests without touching the real file system.

## Change log

| Date | Change |
|---|---|
| 2026-08-11 | Log created. Increment 001 and the actual state of stages 0–2 are recorded. |
| 2026-08-12 | Recorded the language rule: UI and source code comments are kept in English; existing Web shell strings were translated. |
| 2026-08-12 | Added the build application following the `dotnet-matrix/build` approach: Pure.DI composition root, interface targets, and `build`, `test`, `verify`, `publish` commands; `verify` ran successfully. |
| 2026-08-12 | Added versioned Rider configurations to run Host, verify, and publish. |
| 2026-08-12 | Test strategy extended with the `CSharpInteractive.Tests/CISettingsTests.cs` style; implemented the project JSON storage slice with in-memory unit tests, optimistic concurrency, temporary-file recovery, and Pure.DI registration in Host. |
| 2026-08-12 | Implemented project metadata CRUD: Application service, same-origin `/api/projects`, revision conflicts, Web UI for list, create, select, edit, and delete; `verify` and local API smoke checks passed. |
| 2026-08-12 | Implemented security settings CRUD: directory grants, MCP bindings, and tool policies are passed and saved as a single revisioned document; the UI supports add, remove, and edit, and Application tests verify policy-to-MCP-server consistency. |
| 2026-08-12 | Added the Live chat preview for OpenAI-compatible `chat/completions`: Host adapter, temporary unsaved API key, Web form, and unit tests for HTTP request/response mapping. A local check of an invalid request returned the expected HTTP 400. |
| 2026-08-12 | Fixed the WASM DI configuration of `HttpClient`: the base address is now taken from `NavigationManager.BaseUri`, so relative same-origin API requests work in the browser runtime. |
| 2026-08-12 | Added endpoint profiles inside the project: name, OpenAI-compatible base URL, and model are saved in the versioned project JSON. The API key is stored separately from the project document: in a local file protected by Windows DPAPI for the current user. The Web UI lets you create a profile, set or replace the key, and select the profile for live chat; the saved key is resolved only on the Host gateway and is never returned to WASM. Added unit tests of the protected credential store against an in-memory file system and a test protector. |
| 2026-08-12 | Implemented local chat history inside the project: message tree domain model, JSON documents with revision, Host/Web API, and chat create/select in the UI. After a live-chat completion a user/assistant pair is saved; the parent message defines the active context branch. Added branching unit tests and JSON round-trip tests. |
| 2026-08-12 | Added safe Markdown UI: Markdig renders the saved raw Markdown, source HTML is disabled, and the resulting HTML is sanitized by HtmlSanitizer before being emitted through `MarkupString`. Updated the plan and testing-rules documentation; the Web build succeeded with no warnings or errors. |
| 2026-08-12 | Chat branching was implemented: the UI lets any message be chosen as a branch point; the next send saves a separate child user/assistant pair and keeps the previous continuation. The OpenAI-compatible adapter receives only the selected message path and the new request; a unit test of completion context serialization was added. |
| 2026-08-12 | UI was reworked using the workspace reference: the sidebar contains projects and nested chats, the central area shows the selected branch and composer, and the right panel holds project settings and AI endpoints. Added explicit empty-project/empty-chat states, a tooltip explaining why Send is unavailable, endpoint profile cards, and a save confirmation. |
| 2026-08-12 | Fixed endpoint settings accessibility on narrow windows: next to the endpoint selector an `Add endpoint` or `Configure` button is always shown; it opens the settings panel as an overlay, automatically creates the first endpoint card, and closes the panel after saving. |
| 2026-08-12 | Fixed a transitional UI defect: the previous prototype screen remained in the DOM and became visible due to a CSS cascade (`.shell` overrode `.legacy-shell`). The legacy screen is now forcibly excluded from the layout; only the workspace UI is shown to the user. |
| 2026-08-12 | After a UX review the Codex-like desktop workspace baseline was adopted and `12-ux-decisions.md` was created. The decisions are split into the immediate workspace foundation and the deferred streaming/MCP/FileSystem stages; Codex's visual simplicity takes priority over literally reproducing redundant intermediate dialogs. |
| 2026-08-12 | The workspace foundation was started: the project inspector was split into the General/Endpoints/Security/MCP tabs, the endpoint editor was moved to master-detail, Save/Cancel were added, along with a minimal local Lucide-like SVG component for icon-only actions. The Host/Web build was run into an isolated output with no warnings/errors. |
| 2026-08-12 | The workspace foundation continued: the old prototype markup was physically removed, the project received a persisted default endpoint and a chat its own persisted `EndpointProfileId`, and a new chat inherits the project default. Resize splitters between panels were added with the layout persisted in `localStorage`, along with the composer keyboard contract (`Enter`, `Shift+Enter`, IME-safe) and clearing and restoring focus after sending. Pure.DI receives `IJSRuntime` as an external Blazor dependency; no static application services were added. |
| 2026-08-12 | Workspace slice check: Host/Web build — 0 warnings, 0 errors; Domain — 10/10, Application — 8/8, Infrastructure — 13/13. The new unit tests verify the default endpoint invariant and the JSON round trip of the selected project and chat endpoint; the tests use no network, processes or real file system. |
| 2026-08-12 | A repeat `dotnet run --project build -- verify` did not finish because of a user-started `AI.Host` (PID 53148) holding the DLL in the standard `bin`. The process was not stopped. Separate `BaseOutputPath` values were used for an independent check: the build and all 31 unit tests passed. |
| 2026-08-12 | The next Codex-like UX slice was implemented: both side panels collapse and restore, width and collapsed state are persisted in `localStorage`, and a corrupted layout value is reset safely. Shared toast feedback was added for the main project/chat/endpoint/security operations. `Test connection` was added to the endpoint master-detail: a short `chat/completions` request goes through the same Host gateway and credential store as a real chat but is not written to history. The isolated build passed with 0 warnings/errors; Domain 10/10, Application 8/8, Infrastructure 13/13. |
| 2026-08-12 | OpenAI-compatible streaming was implemented: Infrastructure sends `stream: true`, a separate SSE parser extracts `choices[0].delta.content` up to `[DONE]`, and Host proxies safe chunks into WASM. The composer shows incremental Markdown and a Stop button. The user message is saved before generation; a completed, stopped or interrupted assistant response is saved after it, and the last two are marked `Incomplete`. The JSON schema stays backward-compatible thanks to an optional field. Isolated build — 0 warnings/errors; Domain 10/10, Application 8/8, Infrastructure 16/16. |
| 2026-08-12 | The basic chat management UX was completed: New chat became an unsaved draft until the first send; revision-safe Rename/Delete API and inline delete confirmation, Copy Markdown, Edit and branch, and a sibling branch switcher were added. Choosing a sibling expands to the newest leaf. UI actions use local SVG icons and English tooltips/aria-labels. Isolated build — 0 warnings/errors; Domain 12/12, Application 10/10, Infrastructure 16/16. |
| 2026-08-12 | The chat workspace was reworked per UX feedback: duplicate collapse controls were removed, the compact sidebar keeps only Show sidebar, the endpoint selector is built into the chat header, and the draft no longer shows `New chat` or test text. The composer received a fading hint and an explicit Send button in its bottom panel. Project settings became a stable column with a pinned danger zone; Endpoints was replaced with a profile picker and a detail form. The isolated Host/Web build passed with 0 warnings/errors. |
| 2026-08-12 | Per a refined UX decision the central chat area title was removed: the chat name stays in the left navigation, and the endpoint is configured exclusively in the right inspector. The central area contains only history and composer. |
| 2026-08-12 | Per the next UX decision the right Project settings panel was completely removed from the workspace. The selected project got a `…` menu: Project settings opens a tabbed modal dialog, Delete project lives in the same menu and requires inline confirmation. The central part remains the space for history and composer. |
| 2026-08-12 | Project settings modal size was stabilized: width and height do not depend on the active tab, and on a small viewport only the inner content scrolls. |
| 2026-08-12 | The duplicate `X` button was removed from the Project settings modal: Save saves and closes, Cancel restores the saved state and closes; MCP without editing uses Close. |
| 2026-08-12 | Project settings actions were unified: a single fixed footer with `Save` and `Cancel` is used by all tabs. The endpoint-specific `Test connection` action stays next to the editable profile. |
| 2026-08-12 | Project settings was enlarged to `42rem × 52rem` with viewport clamping, so the endpoint form fits without unnecessary vertical scrolling on a standard screen. The add-endpoint button is aligned in height with the profile selector. |
| 2026-08-12 | Endpoint removal was moved next to the profile selector: a compact `−` button sits beside `+`, has a tooltip, and is disabled when no profile is selected. The bottom text remove button was removed. |
| 2026-08-12 | The decorative `AI / Foundation` block was removed from the sidebar. The sidebar hide/restore buttons got the same control row height and the same vertical position in both states. |
| 2026-08-12 | After a visual review the sidebar toggle positioning was refined: the restore button is positioned absolutely with the same top offset `0.45rem` as the hide button, and is centered inside the collapsed column. |
| 2026-08-12 | Lazy chat creation was implemented: the user can type a message right after selecting or creating a project, and the chat is created on first send and gets its title from the message text. The empty screen explains this behavior. If no endpoint is configured, sending no longer fails silently — the composer shows a specific error. |
| 2026-08-12 | The actions of the selected project were moved to compact SVG buttons: `+` creates a new chat, sliders opens the settings menu. The global text button `New chat` was removed. Send was replaced with a round light button with an up arrow. `Test connection` was shortened to `Test` while preserving the full tooltip. |
| 2026-08-12 | Context menus close on click outside the menu, when switching project or chat, and after the command runs. Chat rows got a menu with `Delete chat`, inline confirmation, and an optimistic revision check against the existing History API. |
| 2026-08-12 | Improved composer focus visibility: the textarea uses a white caret and a high-contrast text color, while the container gets a noticeable border via `focus-within`. |
| 2026-08-12 | All buttons were aligned to the shared settings-button visual system: dark neutral background, gray border, identical hover, keyboard focus, and disabled states. Icon-only, round, and text variants keep their shape; dangerous actions use a muted red semantic accent. |
| 2026-08-12 | The text `Stop` button in the composer was replaced with a round icon-only button with a square stop glyph, the tooltip `Stop generation`, and an accessibility label. |
| 2026-08-12 | After a button states audit the active Send again received a contrasting light background and a dark icon; hover lightens and slightly raises the button, active puts it back in place, disabled uses a separate dark look without a shared opacity. A single active state was added for the remaining buttons. |
| 2026-08-12 | The composer now synchronizes its text on the `input` event, not only on the `change` event standard for `InputTextArea`. Send availability is therefore recalculated while typing, without losing the textarea focus. |
| 2026-08-12 | Completing OpenAI-compatible streaming no longer depends solely on the SSE marker `[DONE]`: the parser also ends the enumeration on a non-empty standard `choices[0].finish_reason`. This removes the UI hanging in `Assistant · Generating` on endpoints that report `stop` but keep the HTTP stream open. A fast unit test was added. |
| 2026-08-12 | The role labels `Assistant` and `User` were removed from messages. The generation state was moved to a separate live status line directly above the composer and disappears once the stream completes. The continuation state text was changed to `Continuing selected chat`; a partially saved answer keeps only the `Incomplete` marker. |
| 2026-08-12 | A startup render failure after the composer live-binding change was fixed: `InputTextArea` with competing `change` and a manual `input` handler was replaced with a native `textarea` with a single `@bind:event="oninput"`. The JS keyboard attachment now receives the `ElementReference` directly. |
| 2026-08-12 | Added chat autoscroll after DOM render completes: when selecting a chat, saving a user message, and on every streaming chunk the component sets a pending scroll, and `OnAfterRenderAsync` scrolls the history container to `scrollHeight`. |
| 2026-08-12 | For an OpenAI-compatible endpoint with an improperly closed SSE a fallback idle timeout was added: if 10 seconds pass after the last event without data, the parser finishes the stream as a complete response. Standard `[DONE]` and `finish_reason` remain priority; the user-initiated Stop continues to save the partial response as `Incomplete`. |
| 2026-08-12 | Fixed the semantics of the streaming idle timeout: the deadline is now counted from the last meaningful token chunk. Empty SSE lines, comments, and keep-alive no longer reset the timer and cannot keep the UI in the `Generating...` state indefinitely. |
| 2026-08-12 | The chat context menu button was changed from the `…` glyph to the shared sliders SVG icon used for settings and contextual actions. The tooltip and accessibility label `Chat menu` were preserved. |
| 2026-08-13 | Implemented global application configuration: persistent sidebar sections `Connections`, `Security`, `MCP` open in the central area. Connections and MCP are saved in separate JSONs; secrets stay write-only on Host. Project settings was reduced to a single page with Name, Description, Connection selection, and project-only directory grants (`Read only`/`Read/write`, always recursive). The MCP UI keeps Streamable HTTP and stdio definitions without connecting or discovering tools. The current Qwen was moved by hand into the global default Connection, preserving the GUIDs of existing chats. |
| 2026-08-13 | Fixed regressions after global navigation: the composer's keyboard handler re-attaches to the new textarea DOM element when returning from a global section, so Enter again sends a message. Project settings was moved to a three-row grid layout without the removed tabs row, got a content-sized height, smaller width, and compact Description; the footer no longer stretches Save/Cancel. |
| 2026-08-13 | The composer auto-grows up to 14 rows. Before reaching the threshold the vertical scrollbar is forcibly hidden; after the threshold the height is fixed and inner scrolling is enabled. Recalculation runs on input, initial attach, focus, and programmatic text insertion. |
| 2026-08-13 | Fixed a WebAssembly crash on an empty or stale `chatComposer.js` static asset: JS enhancement is no longer a critical dependency of the first render, and import/attach errors are caught. Enter is handled directly by Blazor, while CSS `field-sizing: content` preserves the basic auto-grow without JS. |
| 2026-08-13 | For user and assistant messages the `Fork from here` action was added with a separate SVG icon. It selects the message as the leaf of a new branch, clears and focuses the composer; the next send creates a child branch without modifying the original history. |
| 2026-08-12 | Persistent structured Host logging on `Microsoft.Extensions.Logging` was added: Console and daily JSONL in `%LocalAppData%\AI\logs`, a 14-day retention, streaming event IDs `1001–1005`, with no prompt/token content or credentials. |
| 2026-08-12 | Added `AI.Cli` for headless LLM testing: separate multi-step sessions, real Host SSE route, project endpoint/protected credential, JSON stdout, `session.json`, and append-only `transcript.jsonl`. MCP/security snapshot is recorded, but `agent` honestly returns `not_supported` until the general Agent Runtime is implemented. Build automation received the `chat` command. |
| 2026-08-12 | The headless CLI was extended with a reproducible Stop check via `session send --cancel-after-ms`: the same downstream HTTP streaming request is cancelled, the result is returned as `cancelled`, and partial text is recorded only in the transcript without polluting further session context. |
| 2026-08-12 | A real smoke test revealed that the ASP.NET logging state can contain a non-serializable `RuntimeMethodInfo`. The JSONL provider was made fail-safe: property values are normalized to primitives/strings, and provider exceptions cannot return HTTP 500 to the application. |
| 2026-08-12 | A real check with Qwen3-Coder-480B confirmed end-to-end Stop: Host received 135 chunks and recorded `ChatStreamCancelled` after 2898 ms. Buffering behavior of `PostAsJsonAsync` was found in the headless CLI; streaming was switched to `SendAsync(..., ResponseHeadersRead)` so the transcript sees chunks and the partial response before cancellation. |
| 2026-08-12 | The server log of the UI hang established that Host completed 26 chunks in 850 ms as expected, so Web was getting stuck after SSE while saving history. The cleanup of `_isSending`, the cancellation source and the streaming buffer was moved into a nested `finally`; a history append/reload error no longer leaves `Generating...` and Stop, but is shown as a separate message. |
| 2026-08-12 | A repeat trace confirmed a fully successful Host + history cycle (30 chunks, POST/GET 200), but the UI did not redraw until the last JS focus interop finished. After resetting `_isSending`, `StateHasChanged` is now called immediately; focus restoration runs as a secondary step and `JSException` does not affect the completion state. |
| 2026-09-15 | A live run of "check all connections with subtasks" showed that the policy timeout measured the call duration: a fan of eight subtasks died at the 120th second along with all started work, and the slots it occupied prevented any retry. The timeout was switched to count silence — a progress notification extends patience, as does an MCP resolution — with a hard ceiling of 30 minutes per call. |
| 2026-09-15 | An empty endpoint response (no text, no calls) killed the whole run: project setup broke off in the middle and the project was left half-finished. Nothing is persisted for such a turn, so the retry sends exactly the same request and cannot duplicate any side effect — the turn retries up to two times with 1- and 2-second delays, and only then the run fails. |
| 2026-09-15 | A file system failure reached the user as "UnauthorizedAccessException: Access to the path is denied" with a stack trace but no path: .NET does not put the file name into this message, and there was no way to tell which directory was missing permissions. `PhysicalTextFileSystem` now names the path when writing, renaming and deleting, preserving the exception type — by it the dispatcher classifies the failure as `Storage`. |
| 2026-09-15 | The named path immediately showed that permissions were not the issue: the failure came on a chat file in the application's own data directory. Saving finishes by renaming the temporary file over the stored one, and Windows refuses to rename a file that someone holds open — shared read access does not help. Four parallel subtasks reading a chat their parent was writing to reproduced this reliably. The swap now goes through `File.Replace` — the platform operation meant exactly for this case — and reading opens the file with `FileShare.ReadWrite | Delete`. |
| 2026-09-15 | Live load showed that `File.Replace` shifts the failure from the writer to the readers: while the document is being swapped, it is unopenable for a fraction of a millisecond and even does not exist, so the reader gets "file in use" or a 404. The read retries up to five times with 1–4 ms delays, and only a failure that survives them all is reported; a missing file is read as missing after the same budget. Verified: 7326 parallel reads against 250 writes of a single file — zero errors. |
| 2026-09-16 | The "for subtasks" flag became multi-valued. The "only one connection" restriction was removed; untargeted tasks are distributed round-robin among marked connections, so a fan of subtasks is split between providers instead of queuing at a single one. The queue is counted only for tasks without an explicit `connectionId`. |
# 2026-08-13: branch tree and inline rename

- Accepted sidebar design variant 2: root chats with nested branch conversations.
- Added persistent custom branch titles to chat JSON while keeping the existing parent-linked message tree.
- Added branch rename and cascading delete application/API operations.
- Added selected-chat branch rendering, SVG branch icons, capped visual indentation, and inline rename for projects, chats, and branches.
- Added fast domain and serializer unit tests for branch rename, cascade deletion, and JSON restoration.
- Fixed Blazor startup after rebuilding while the browser retained an older bootstrap module: conditional requests for `/_framework/dotnet.js` could be answered by mapped static assets with `200` and an empty body. The Host now forces a complete, non-cached response for this bootstrap file.
- Replaced the plain Blazor loading placeholder with a themed application splash screen, animated indeterminate progress, accessible loading semantics, and a reduced-motion fallback.
- Disabled browser caching for the application HTML shell as well as the WebAssembly bootstrap module, so splash and startup changes appear after a normal reload rather than requiring cache cleanup.
- Aligned directory path, access mode, add, and remove controls to the same 2.7rem height in Project settings.
- Added Escape keyboard handling to close Project settings through the same cancellation flow as the Cancel button.
- Replaced text removal controls in Connections and MCP with the shared trash SVG icon and positioned the SVG add action immediately below each settings list.
- Aligned the remove action directly above the selected settings card, at the card's right edge, to make its ownership clear.
- Moved the remove action onto the selected Connections/MCP list item itself; the add action remains immediately below the list.
- Moved the Connection `Enabled` and `Default` controls into one horizontal row at the top of the editor.
- Added an explicit compact fork mode: source-message highlight, fork status above the composer, icon-only cancel, branch-specific placeholder, and a disabled fork action at the active branch leaf.
- Fixed sidebar discovery of forks created from user messages: an alternative user message can be a sibling of the original assistant response, not only another user sibling.
- Replaced ambiguous numeric message branch links with a compact SVG `N branches` picker. Its menu shows `Original response`/`Original message`, content-derived alternative names, and a check icon for the active path; Escape closes the picker.
- Added the SVG `Edit and replace branch` action for user messages, a distinct replacement composer mode, cancellation without mutation, and replacement of the selected message subtree on send.
- Reworked the replace icon as a pencil inside a circular replacement arrow and applied the same destructive color language used by delete actions to both the message action and replacement status.
- Moved the `N branches` control onto the source message where the fork actually occurs. While a fork is waiting for its first message, the source shows a compact `New branch` indicator; after send it becomes the branch picker.
- Made branch presence permanently visible below the source message as `Branch N of M`, with an SVG branch icon and a short tree connector. Copy/Fork/Edit actions remain hover-only.
- Fixed branch switching in the chat sidebar: every sibling path at a fork, including the original path, is now rendered as a selectable branch. Previously only alternatives were shown, so returning to the original path was impossible after the root restored the last selected branch.
- Changed root chat selection to always open the original path; nested branch rows continue to open their corresponding alternative paths.
- Removed the now-redundant original-path branch row from the sidebar; the root chat represents that path and nested rows represent alternatives only.
# 2026-08-13: concurrent chat runs, Host foundation

- Added the accepted concurrent-runs architecture in `docs/14-concurrent-chat-runs.md`.
- Added per-chat `ChatRunState` with queue, streaming buffer, unread/error/status state, revision, and processed operation IDs.
- Added atomic `<chatId>.run.json` persistence beside each chat document; persisted generating runs restore as interrupted with partial text retained.
- Added the singleton Host dispatcher: independent worker and cancellation source per chat, sequential queue processing, history persistence, connection credential resolution, and state publication.
- Added HTTP enqueue/stop/read commands and an SSE endpoint that sends full snapshots on connect plus subsequent snapshots.
- Added domain tests for command idempotency and restart interruption behavior.
- The WebAssembly Send/Stop pipeline is intentionally still on the previous implementation until the next stage connects queue editing, per-chat streaming, sidebar statuses, and focus/read tracking together. This avoids exposing two competing run owners in the UI.

## Increment 014 - concurrent chat runs

Date: 2026-08-13

Status: completed

- Added independent Host-owned background execution for multiple chats.
- Added persisted per-chat run state, message queues, idempotent enqueue operations, SSE snapshots, stop/pause, resume, clear, edit, remove, and reorder commands.
- A Host restart converts an active generation to `Interrupted`, preserves partial content, and leaves its queue paused until explicit resume.
- Added chat and project status indicators, unread tracking, queue controls, background completion notifications, and automatic history refresh.
- Deleting a running chat now stops its generation and clears the queue before deleting history.
- Added fast Domain unit tests for queue idempotency, recovery, editing, ordering, removal, and resume behavior.

### Follow-up fix

- Chat listing now ignores persisted `*.run.json` state documents. Previously the chat repository treated them as chat-history documents and failed with `Chat ID cannot be empty`, which the Web UI incorrectly surfaced as an endpoint failure.
- Added a fast isolated repository test using xUnit, Shouldly, and Moq.
- Streaming run snapshots and JSON persistence are throttled to a 150 ms interval instead of executing for every token. The browser bridge also coalesces pending SSE snapshots, keeping project and chat navigation responsive during generation.
- The queue, composer status, and composer now occupy explicit rows in a single-column conversation grid. Showing the queue after send no longer creates an implicit second grid column or shifts the input area horizontally.
- A message is removed from `Queued` when processing starts, rather than after its response completes. Queue items support mouse drag-and-drop ordering in addition to keyboard-accessible move up/down actions.
- Runs and queues are now scoped by `(chatId, branchId)`. Branches in the sidebar show their own generating, unread, interrupted, or failed status and can execute concurrently; chat and project rows retain aggregate priority status.
- Message submission is guarded by a single-flight flag in both Blazor and the composer JavaScript bridge. Duplicate Enter events can no longer create two chats while the first asynchronous create request is still pending.
- Opening a branch marks the actual resolved branch run as read, including pending runs anchored to a fork source. The parent chat row now shows only the original branch status instead of duplicating child-branch progress; project status remains aggregate.
- Run snapshots are applied monotonically by revision. A delayed SSE snapshot can no longer restore an unread indicator after a newer `MarkRead` response has cleared it.
- Explicit chat or branch navigation always marks the selected run as read. It no longer depends on the browser focus flag, which may still be false during the click that activates a newly loaded application tab.
- Forking closes any open message branch picker. When the background run adds the new branch to history, the UI selects the matching child of the fork source instead of selecting the last message from the entire chat.
- Run command URLs omit `branchId` for the original branch instead of sending `branchId=`. Empty nullable GUID query values caused ASP.NET binding failures and HTTP 400 responses, preventing unread status from being cleared.
- While a newly forked branch is not yet present in chat history, its pending run is treated as the selected run via the saved fork anchor. Completion now reloads history and selects the newly created child path instead of leaving the original branch visible.
- After a pending branch becomes part of history, the UI records an exact `branch root ID -> run branch ID` alias. Nested branches no longer fall back to an ancestor run when clearing unread state or resolving status.
- Active branch resolution chooses the deepest matching branch for the current leaf. Parent branches are no longer selected simultaneously with a nested branch, and `MarkRead` targets the nested run.
- Sidebar selection is exclusive: the chat row is selected only for the original branch. A parent branch leaf stops before a nested branch root, so clicking a parent branch no longer immediately resolves back into its deepest child.
- Branch status resolution no longer guesses a run from the branch root's `ParentId`. That fallback assigned one pending fork run to every sibling or descendant branch sharing the same fork point. Only direct branch IDs and exact recorded aliases may render status beside a branch.
- Selecting an option in the message branch picker follows that option's earliest child path. `Original message` no longer falls through to the newest sibling branch.
- Active generation is represented by a static green status dot, consistent with the blue unread dot and other sidebar state indicators.
- Sidebar row status and action controls use a compact right-side layout with smaller fixed icon buttons, tighter spacing, and preserved tooltips and focus targets.
- Project, chat, and branch rows share fixed right-side columns for status, add, rename, and menu controls. Unused actions leave an empty column so controls align vertically across the entire tree.
- Replaced separate sidebar status dots with a bottom-edge status line that does not consume an action column: generating uses a smoothly flowing green indeterminate animation, unread is solid blue, failed is solid red, and interrupted or paused is gray dashed. Selected-row highlighting remains independent, status details remain available through the row tooltip, and reduced-motion environments receive a static green line. Right-side project, chat, and branch actions were compacted into aligned fixed columns.
- Increased the generating-line motion contrast: a bright green highlight now travels across a darker green track using an explicitly animated background position, making progress visible instead of reading as a uniformly glowing border.
- Changed generating progress to a physically translated highlight segment over a static dark-green track. The meaningful state animation is no longer disabled by the operating system's reduced-motion preference, which had made the indicator appear static on the target workstation.
- Corrected the status geometry after visual review: state is shown only on the row's lower gray boundary. During generation, a short green highlight travels along that boundary; unread, failed, and interrupted use a blue, red, or dashed gray lower edge.
- Fixed branch switching after a background response completes. Selecting a branch now refreshes chat history and resolves its current leaf again by stable branch root ID, so the newly persisted assistant response is displayed instead of disappearing behind a stale pre-generation leaf snapshot.
- Fixed false project-level unread status caused by branch identity transition. Once a permanent run exists for a branch root, the superseded temporary fork-anchor run is excluded from project aggregation instead of remaining as an unreachable unread duplicate.
- Unified original and derived chat execution around mandatory branch identity without changing the visual tree. The original branch uses `ChatId` as `BranchId`; a derived branch preallocates its first user-message ID and uses the same value as `BranchId`. Runtime contracts, URLs, run persistence, queues, and status APIs no longer accept a null branch. Temporary fork-anchor aliases were removed, and run files now consistently use `<chatId>.<branchId>.run.json`.
- Hardened startup after the mandatory-branch change. Run persistence schema is now version 3; schema 1/2 files, missing or empty branch IDs, incomplete arrays, and malformed JSON are treated as incompatible absent runtime state instead of being published to WebAssembly and crashing project loading. Existing history and settings files are left untouched; only stale run state is ignored.
- Added run lifecycle cleanup and graph reconciliation. Project and chat deletion remove their persisted and in-memory runs. After branch deletion, message append, replacement, or worker completion, valid runs are recalculated as `ChatId` plus current alternative user-message roots; obsolete files and runtimes are cancelled and removed. This also handles a node that ceases to be a branch root when its sibling is deleted.
- Cancelling project or chat deletion now closes the entire context menu instead of returning to its initial menu state.

## 2026-09-07 — built-in MCP process_run

Implemented the stdio server of default tools, schema validation, the tool calls loop in Chat Completions, per-call confirmations, policy re-checks, and persistence of call–result pairs. The Web shows calls and results; the CLI supports a separate approval decision. The server is included in build/publish; dependencies are wired through central package management.

A real MCP call of `dotnet --info` was checked, as well as generation continuation and history recovery after restarting Host with the local test endpoint. Visual check was not performed: the browser tool blocked the local URL. See [default tools](16-default-mcp-tools.md) for boundaries and verifications.

Final check: `dotnet run --project build -- verify` — 80 tests, build without warnings or errors. `publish --output artifacts/publish-mcp-final` finished; the end-to-end scenario was repeated on the published Host and the bundled MCP server.

## 2026-09-10 — FileSystem tools and fetch in the built-in MCP

The built-in server now ships 13 tools: in addition to `process_run`, it includes `fetch` and eleven FileSystem tools (`list_allowed_directories`, `read_text_file`, `read_multiple_files`, `list_directory`, `directory_tree`, `search_files`, `get_file_info`, `write_file`, `edit_file`, `create_directory`, `move_file`). The set is selected based on the `modelcontextprotocol/servers` reference servers: `git` is not duplicated because it is already covered by `process_run`; `memory`, `sequentialthinking`, and `time` are left outside the built-in set.

The project's directory grants have gained executable meaning for the first time. `IToolSessionFactory.OpenAsync` accepts grants; `DefaultToolSessionFactory` passes them to the server via `AI_CLIENT_DIRECTORY_GRANTS`; the server-side `PathGuard` checks path absoluteness, strips `..`, resolves reparse points across the entire chain of existing components, verifies containment, and enforces the required capability. No grants mean denial, not full access. Host canonicalizes path arguments before confirmation, so user and server evaluate the same path.

Check: 93 tests in four test projects, solution compilation without warnings. A full `verify` that copies Host output files was not run — the running `AI.Host` instance was holding its own assemblies.

## 2026-09-17 — file and directory deletion in the built-in MCP

The built-in server now ships 16 tools: in addition to the previous ones, `delete_file` and `delete_directory` were added. Until now, deletion was the only capability grant with no corresponding tool: `delete` was already issued together with `Read/write`, and `move_file` already required it for its source, but there was no way to actually delete a file.

The tools are split by path kind. `delete_file` deletes only a file, `delete_directory` only a directory; each refuses paths of the other kind and names the appropriate tool instead of guessing. `delete_directory` without `recursive` removes only an empty directory; for a non-empty one it returns an error that points to the flag — a call that did not request recursion cannot remove more than the named directory. Both require the `delete` capability on the path, are declared `destructive = true` and `idempotent = false`, and return `deleted: false` with an error when the path is already gone. `delete_file` reports `bytes` — the size the file had before deletion.

The call presentation marks recursion directly in the row title ("Delete directory (recursive)"), and the result — the deleted file size. `WorkspaceChangeTracker` watches both tools: a deleted file appears in the run changes as `Deleted` with the line count taken from the content captured before the run.

Check: 395 tests in four test projects — 120 Application, 178 Infrastructure, 67 Web, 30 Domain — with no failures, solution and test projects compilation without warnings. The full `dotnet run --project build -- verify` was not run: the running `AI.Host` instance was holding the assemblies in its `bin`, so the test assemblies were run directly.

## 2026-09-23 — explicit context checkpoint in expanded turns

The chat feed now marks a successful `mcp_app__context_compact` call with a small checkpoint row after
its tool group, only while the intermediate turn is expanded. The marker uses the persisted
structured result and appears when the result arrives; pending, failed, and malformed results
do not create it. Collapsing the turn hides it, and the final assistant answer remains a separate
message. This covers the explicit tool checkpoint, not the automatic planner fallback above.

Check: Web build completed with zero warnings or errors; all 102 Web tests passed with the xUnit
v3 runner, including the pending-result and completed-turn projection cases.

Follow-up: the expanded activity API originally omitted every tool result, including the
checkpoint result needed by the row. It now includes only small results for the app's
`context_compact` tool while other tool output remains lazy. The feed recognizes the persisted
`mcp_app__context_compact` name. Checks: Server build with zero warnings, 420 Server tests passed
with one platform skip, and all 102 Web tests passed.

## 2026-10-02 — zoom controls on rendered diagrams

A rendered ```mermaid block now carries its own zoom toolbar: zoom out, the current level, zoom in
and reset. The toolbar is a sibling of the diagram inside the same block, so it scrolls with the
diagram only in the direction that matters — the block stays put while the SVG pans under it — and
it is right-aligned above the diagram rather than floating over it, so no node is ever covered.

The controls are built by `js/mermaidBlocks.js`, not by Razor: the module replaces the fence element
itself, so no component markup ever sees the block. Clicks are handled by one delegated listener on
the feed container, because Blazor re-creates the surrounding markup as the transcript diffs; a
listener per button would be lost on the next re-render. Zoom is applied as width and height in px
on the SVG, not as a `transform: scale()` — a transform leaves the layout box untouched, so an
enlarged diagram would overlap the message below it and the block would not scroll to its edges.
The percentage is a multiple of the diagram's fitted size, measured each time with mermaid's own
inline style restored first: measuring the already-zoomed box would compound the steps, and a
stored measurement would go stale when the chat column changes width. Reset writes that original
style back, so 100% reproduces exactly what mermaid drew. Steps are 25%, the range is 50–400%, and
both end buttons disable themselves at their limit instead of silently ignoring a click. The error
state deliberately gets no toolbar: it is a diagnostic to read, and the block keeps its existing
scrolling for the preserved source.

Check: `node --check` on the module passes, all `--color-*` tokens used by the new CSS resolve to
real variables in the theme blocks. The solution build was not run to a green state: it currently
fails on pre-existing errors in unrelated, uncommitted work (`AppGuide*` / `Home.Guide.cs` and a
`CA1827` in `AppAskUserTool.cs`), none of which this increment touches. Both files changed here are
static assets, so nothing in the compiled project depends on them.

## 2026-10-03 — adaptive context budgets and stable request selection

Implemented [ADR-009](decisions/ADR-009-adaptive-context-policy.md). A single transient
`AdaptiveContextPolicy`, behind `IAdaptiveContextPolicy`, owns all window-dependent budgets,
instruction variants and admission, tool ranking and carried-set replacement. The independent
selector/priority/enrichment services were removed. Standing instructions are prepared once per
run using its actual connection, and step guidance stays trailing.

Small windows receive compact application guidance and bounded memory/skill indexes. User rules
and the current request remain intact; impossible requests report the full cost breakdown and
avoid a futile LLM summary. Discovery priorities combine searches in one batch and are consumed
by the next selection. Tool schemas no longer embed a changing omitted-name catalogue. Tool sets
preserve their order while fitting, and definitions covered by an automatic checkpoint are
reselected before final planning. Optional skill routing is skipped when its catalogue cannot fit.

The project preview shows the profile, resolved window and recommended instruction/tool shares
using existing settings rows and styles. It identifies the project/default connection scope and
shows oversized user rules as retained. The context, instruction, memory and skills documents
were updated together with the new ADR.

Checks: solution build with `--no-restore -m:1 /nodeReuse:false`, zero warnings/errors; 815 Server
tests in the final serial run (814 passed, one Unix-permissions skip); all 427 Web tests passed;
`git diff --check` passed. Tests include complete requests with generated App MCP schemas across
4K–128K windows, real chat orchestration on small windows, reserve changes, priorities, checkpoint
release, discovery batches and cached-prefix stability. No external LLM is used.

Verification note: one parallel Server run failed the existing subtask transcript test because
its generated MCP schema unexpectedly required `progress`. That test passed in isolation and
the complete final serial suite passed. The intermittent parallel schema issue was not changed
by this increment.

## 2026-10-03 — measured adaptive compaction and structured result retention

Implemented [ADR-010](decisions/ADR-010-adaptive-compaction-and-estimation.md). All adaptive
compaction decisions now come from `IAdaptiveContextPolicy`: trigger, retry growth, required
actual savings, target size, recent keep allowance, summary targets and estimation safety.
Agent orchestration and final planning share the message allowance after tools, guidance and
reserves. Both successful and unsuccessful automatic attempts wait for input growth before retrying.

Automatic checkpoints compare complete projections before and after, including summary framing.
An inflated or insufficiently useful summary leaves the previous checkpoint intact. Completed
current-turn work is shortened deterministically without a summarizer, while the current question
and latest parallel call/result exchange are retained. Synthetic summaries have an explicit
application-only origin marker so their user role cannot displace the current question. Kept LLM
fallback summaries contain exactly the version sent, including any final shortening.

The transient `IToolResultContextProjector` retains bounded structured outcomes, errors, paths,
identifiers and middle-of-output diagnostics before excerpts. Unknown and malformed results use
diagnostic lines and excerpts. The shared UTF-8 estimator bounds multilingual summaries and counts
preview source tokens. A bounded singleton stores numeric provider estimate/report observations;
the policy increases the baseline safety reserve for observed underestimation, isolated by
connection, endpoint and requested model. Estimated usage never calibrates the reserve.

Checks: solution build with `--no-restore -m:1 /nodeReuse:false`, zero warnings/errors; all 92
targeted context/checkpoint/usage tests passed; the final complete serial Server run had 841 tests
(840 passed, one Unix-permissions skip); all 427 Web tests passed; `git diff --check` passed.
The added tests exercise 64-step runs across 8K–128K windows with discovery, checkpoints, a large
result and a smaller-model transition, and 80-step automatic-summary sequences. They bound
compaction/prefix-change counts and verify mandatory text, complete parallel protocols, checkpoint
rejection, multilingual sizing, calibration isolation and provider-only observations. No external
LLM is used.

## 2026-10-03 — budgeted summary requests and separate quality evaluations

Implemented [ADR-011](decisions/ADR-011-budgeted-summary-requests.md). The same adaptive policy
now budgets summary inputs, result targets, part targets and work limits. Source and merge
requests are checked in their complete rendered form before transport; fixed 40,000-character
chunks are removed. Manual history compaction, run checkpoints and planner fallback pass the
connection's actual window and output reserve. Missing parts, failed merges, exhausted budgets
and non-convergence retain the original source; cancellation propagates. Requests remain tool-free.

Recognized models use offline text tokenization with packaged Cl100k/O200k vocabularies; any other
model name is counted with the packaged o200k vocabulary, and only an empty name or an unavailable
vocabulary keeps conservative UTF-8 estimation. Model-bound estimator views also feed tool and
instruction admission, planner/compactor checks, calibration, usage and prefix measurements.
The tokenizer's shared lookup is bounded and singleton; policy and estimator services remain
transient. Protocol framing remains estimated and provider generation caps are not inferred or
sent without confirmed support. The tokenizer dependency's vulnerable transitive memory package
was upgraded explicitly to the current stable 10.0.12 version; audit warnings are not suppressed.

Summary prompts preserve structured continuation sections. Diagnostics report numeric outcomes,
calls, total transmitted prompt tokens, result tokens and elapsed time; final plans report savings
and distinguish pressure, reused projections and LLM fallback. Documentation includes the full
context diagram, formulas and limitations. Normal tests cover 2K–128K windows, complete source
coverage, Unicode, parts/merges, smaller models, failure/cancellation, work limits, known-model
counts, concurrent views and repeated continuation contracts.

Checks: solution and separate evaluation project builds passed with zero warnings/errors;
the complete final serial Server suite passed, with the Unix-permissions check skipped on Windows;
all 427 Web tests passed; `git diff --check` passed. The opt-in evaluation
project was verified to skip without its enable switch. No external model quality result is
claimed: endpoint/model configuration is required to run the shared real-model comparisons.

## 2026-10-03 — comparable prefix overlap and adaptive tool headroom

Implemented [ADR-012](decisions/ADR-012-prefix-overlap-and-tool-headroom.md). The schema ceiling
now scales to 24,576 tokens, bounded by 20% of usable input and complete projected-history
headroom. Opportunistic initial selection leaves 20% growth room. Required/discovered/core
additions retain existing order while fitting; opportunistic count limits do not force fitting
tools out. Adaptive decisions remain in `IAdaptiveContextPolicy`. Numeric diagnostics include
the transition reason and added/removed/definition-change/order-change counts.

Usage records store the same-scale estimated full input beside prefix overlap. Aggregation
excludes legacy overlap counts without denominators while preserving usage and change counts.
Comparisons are isolated by requested model, connection and endpoint as well as branch/purpose.
The existing widget separates measured cache hits, approximate overlap and prefix changes;
input/output traffic and estimated context fill are explicitly labeled. Existing styles are reused.

Checks: solution build with `--no-restore -m:1 /nodeReuse:false`, zero warnings/errors; complete
serial Server suite: 875 tests, 874 passed and one Unix-permissions skip on Windows; all 430 Web
tests passed, including rendering for new and legacy usage. Regression tests cover unknown-model
tokenization, denominator persistence/legacy exclusion, model-connection isolation, progressive
discovery at 32K/128K/250K, history pressure and permission/schema changes. No external LLM was used.

## 2026-10-03 — zip archive tools in the built-in MCP server

Added four tools to `AI.Mcp.BuiltIn` in a new `Archives` folder: `zip_list`, `zip_read`,
`zip_extract` and `zip_create`. The composition grew from 16 to 20 tools. `zip_list` reports
entries with sizes and modification times and narrows them with a glob `pattern`; `zip_read`
returns one entry as UTF-8 text and reports binary content as such; `zip_extract` unpacks into a
destination directory and plans the whole call before the first write, so a refused entry leaves
nothing behind; `zip_create` packs files and directories recursively from a temporary sibling moved
into place, so a failed call never destroys an existing archive or leaves a partial one.

Access stays fail-closed and reuses `PathGuard`: reading an archive needs the `read` capability and
writing one or extracting needs `write`, so no path outside the project's grants is ever touched.
Entry names are untrusted input: each one is re-based under the destination and checked for
containment, so a rooted name or one climbing out with `..` fails the call (Zip Slip). New shared
pieces are `ArchiveLimits` and `ArchivePaths`; `ResultBudget` and the existing reply contract are
reused, so results match their declared schema including failures.

The duplicated tool catalogues were updated in lockstep: `BuiltInToolTests` composition and a new
real-stdio scenario, `FileToolPresentationAdapter` names, call titles, safety and result summaries,
`ChatKnowledgeStatistics` read tools and labels, `WorkspaceChangeTracker.MutatingPathArguments`
(only `zip_create`, because extraction writes paths that live inside the archive and cannot be named
in the arguments), and `docs/16-default-mcp-tools.md`.

Checks: solution build with zero warnings/errors in every library and test project; the `AI.Server.Tests`
`BuiltInToolTests` class passed 19 tests, including the archive scenario covering packing, listing
with and without a glob, reading an entry and a missing one, extraction, a refused overwrite, a Zip
Slip entry, a path outside the grant and a plain file reported as not a zip. The `AI.Desktop` project
could not be relinked because a running instance held its DLLs; that step is unrelated to these
changes and every project that compiles the tools and their consumers built clean.

## 2026-10-03 — current tool names and recovery after compaction

Fixed discovery/recovery prompts that referenced the nonexistent `app_tool_search` instead of
the provider-facing `mcp_app__tool_search`. `IToolDiscoveryGuidance` is one transient Pure.DI
service for current-request and unavailable-call guidance. It references only offered control
schemas, keeps current names authoritative over historical messages/summaries, and is refreshed
after final selection/checkpoints before the planner gate. MCP metadata uses the shared discovery
name; compact guidance makes availability explicit. Summary/merge prompts preserve historical
tool names as evidence rather than a current capability catalogue. Unknown calls still receive
paired errors and are never translated into executable aliases.

Checks: solution build, zero warnings/errors; final serial Server suite: 884 tests, 883 passed
and one Unix-permissions skip; all 430 Web tests passed; `git diff --check` passed. Two
composition-backed cases build actual compacted history containing a stale `read_file` name,
reject that call without invoking the tool session, and continue through offered definitions,
with or without discovery. Unit/MCP tests cover exact names, query/limit guidance, missing
control schemas and the full-catalogue case. Tests use scripted completions, not a live Gemma run.

## 2026-10-05 — extensible file previews

The right file drawer now renders Markdown and unified diff/patch files with a Preview/Source
toggle, and browses ZIP metadata as folders with file sizes. Source links retain numbered text,
inclusive line selection and scrolling. Archive browsing includes implicit folders, limits the
listing to 1,000 entries, omits absolute/traversal names, and never extracts files. Markdown
disables raw HTML and arbitrary attributes and rejects unsafe link/image schemes, including
autolinks. Text previews retain Unicode-safe paging and the 1 MB display limit.

Server format handlers and client viewer registrations are transient Pure.DI collections.
Directory listing participates in the same format/viewer architecture. Authorization and
expiring download tickets remain in the shared service; unknown formats use the text/binary
fallback. The shared diff parser distinguishes file headers from hunk content with repeated
signs. The drawer owns only common actions and layout. Extension points and limits are described
in `24-chat-artifacts.md`.

Checks: all 463 Web tests passed; the final Markdown safety checks passed with all 19 file-preview
rendering tests. The 36 focused Server tests and three HTTP/startup tests passed, including
composition-backed format discovery, malformed archives, access revocation, ZIP limits and
unified diff numbering. The file-preview JavaScript navigation test passed. Web and Server test
projects built with zero warnings/errors. The normal solution build encountered DLL locks held
by the running Desktop app; Desktop and Host then built with zero warnings/errors into separate
verification output directories. `git diff --check` passed.

## 2026-10-07 — asides, team messages and team skills

A message can now reach a branch without starting a turn ([Asides and team messages](34-asides-and-team-messages.md)).
`ChatSubmitMode.Aside` (Alt+Enter in the composer, `mode: Aside` in `app_runs`) appends at once to
an idle branch, or waits in the queue while a command is in flight: the agent takes it after the
next tool batch's results and the model reads it with a header before its next request; whatever
arrives after the last step boundary follows the reply. A retried turn puts the asides it had
taken back into the queue. Messages carry `Delivery` (`Turn`, `Aside`, `InTurn`) and, when a model
run submitted them through `app_runs`, a server-filled `Sender` (project, chat, branch, intent); the HTTP
append endpoint drops both. Every user message except an in-turn one bounds a turn in the feed,
the turn lookups and resume. The transcript labels asides and in-turn messages, keeps an in-turn
message visible in a folded turn, and draws a message from another branch as a card with the
branch title (a link to it) and the intent. Three playbooks build team work on top of this:
`team-assemble`, `team-coordinate` and `team-contribute`, in the new `team` skill domain.

Checks: the new Server tests (aside on an idle branch, aside joining a turn after its tool
results, aside during the final answer, sender from another run, `app_runs` aside with sender,
storage round trip, queue state) and two Web feed tests pass; all 531 Web tests pass; the Server
suite passes except ten tool-approval tests in `ChatExecutionTests`, which fail identically on a
clean `be39e8c`. Host builds with no Pure.DI diagnostics. Checked in the browser against a
scripted model: an Alt+Enter aside during a turn is read by the model and stays visible in the
folded turn, idle asides appear at once, and an `app_runs` question shows its sender and intent,
in the dark blue and the light green themes.

## 2026-10-07 — scheduled chats

A conversation can become a scheduled chat (kind `scheduled`, state `ChatSchedule`) without losing its
history, and back. The Host's dispatcher (`ChatScheduler`, `ScheduledChatPass`) forks the chat from the
end of its main branch at every occurrence; the run follows `chat-schedule-run` and reports its outcome
with `app_schedule ReportRun`. Runs that wait for an approval, an answer or a resume are blocked with the
usual attention marker; failures retry by the schedule's rule; run branches are kept or deleted per
outcome after a delay, and the chat itself can be deleted on a date or after its last run. Occurrences
during a run are skipped, ones missed while the application was closed are recorded and not run.
Run branches are named by when they started and how they ended (`#12 · Tue 7 Oct 09:00 · succeeded`).
`app_schedule` reads and changes schedules; `chat-schedule-create`, `-edit`, `-delete` and `-run` ask
for every missing value through `ask_user`, which gained date, time and recurrence pickers and exact
option values. The Schedule widget converts, counts down, pauses, runs now, edits, removes and lists
runs; scheduled chats have a stopwatch icon. See [Scheduled chats](35-scheduled-chats.md).

Checks: new Server tests (calendar, dispatcher through the shipped graph, `ask_user` pickers and
`app_schedule` over MCP) and Web tests (widget states, pickers in a question card, presentation) pass;
all 592 Web tests pass; the Server suite (1013) passes except the eleven tool-approval and stale-rename
tests that fail identically on a clean `dbb731a`. Checked in the browser against a scripted model: the
three pickers answer with exact values, the widget schedules a chat, Run now starts a fork that blocks on
an approval, is shown as waiting, reports success and has its branch deleted by rule; an interrupted run
after a Host restart is shown as waiting; dark blue and light green themes.

## 2026-10-08 — a simpler composer

The composer keeps four ways of sending and the keys other agents use ([Composer rules](15-composer-rules.md)).
Enter during a generating turn joins it (`JoinsTurn`, ahead of messages queued for later, and a
`trigger_wait` in flight ends early on it); Esc stops the turn; Ctrl+Enter queues without stopping
the turn and holds an idle branch; a message sent after Stop no longer runs the stopped turn again
first. "Interrupt and send now" and the composer's aside are gone from the tooltip, the empty-chat
tips and the hints; Alt+Enter and Ctrl+Shift+Enter send as Enter does. The server keeps `SendNow`
and `Aside` for the API, `app_runs` and the queue's "send now".

Checks: new `ChatExecutionTests` (joining a turn and overtaking the queue, a message during the
final answer, Send after Stop, Queue on an idle branch, a message ending `trigger_wait`) pass; the
14 `ChatExecutionTests` that fail also fail on a clean `6d422068`. That commit's
`chat-schedule-create` description outgrew the 400-character limit, which kept the Host and every
test of the class from starting; skill descriptions may now be up to 1000 characters. Web:
595 of 597 pass; the two `SettingsControlsShouldRenderTheSameHelpTheGuideReceives` cases fail on a
missing `IPublishedDownloadLinks` registration, unrelated to the composer.

## 2026-10-08 — Scheduled in the sidebar

The left sidebar gained a **Scheduled** section: the scheduled chats
the Host will act on within the next day, across every project, the soonest first. Its rows are the
shared chat row (`RenderChatNavRow`) leading with how long is left (`now`, `~33s`, `~5m`, `~3h`,
`~2d`); opening one folds the project into the section and shows the open chat's branch tree there as
Recents does. It folds and pages like Recents, is absent while nothing is coming, and is configured
by Settings → Sidebar → Scheduled chats (`ClientSettings.SoonChatCount`, 1–10, three by default).

Scheduled chats are no longer listed by Recents: `GET /api/chats/recent` drops them next to archived
and empty chats, before its `Take`, so they cannot spend one of the few Recents places. The section
reads the Host's new `GET /api/scheduled-chats/soon` (`limit`, `horizonMinutes`), which uses the
dispatcher's own due rule (`ScheduledChats.DueAt`) — the soonest of a requested run, a retry and the
next occurrence — so the sidebar and the scheduler always agree about what comes next.

Files: `src/AI.Contracts/Schedules/ScheduledChatSummary.cs` (the shared due rule and clamps),
`src/AI.Server/Application/Schedules/ScheduledChatQuery.cs` and the route in
`ScheduleEndpoints.cs`, the registration in `src/AI.Server/Composition.cs`, `ChatEndpoints.cs`
(the Recents exclusion), `src/AI.Web/Chats/ChatScheduleApi.cs`, `src/AI.Web/Pages/Home.SoonChats.cs`,
`Home.razor` and `Home.Recents.cs` (`ChatListSurface.Soon`), `Settings/ClientSettings.cs`,
`Components/GlobalSettingsPanel.razor` and `wwwroot/css/app.css`.

Checks: `AI.Web` and `AI.Server` build with no warnings; the new Web tests
(`Widgets/ScheduledChatsTests.cs`, `HomeRecentsExclusionTests.cs`) pass, and `dotnet run --project
build -- test` reports 1331 tests, all passing on a second run (the first run failed only
`DelayedBusyIndicatorTests`, a timing test that passes on rerun); the styling was checked with the
"Show more" pager and a scheduled chat in a dark and a light theme and with a non-blue accent.

## 2026-10-08 — Notification chats setting

The sidebar's **Notifications** section pages by a setting of its own, as Recents and Scheduled
already did: Settings → Sidebar → **Notification chats** (`ClientSettings.NotifiedChatCount`, 1–10,
three by default) sets how many chats with unread notifications show before `Show more`, which opens
the rest. Before this it borrowed the Recents count, so the two sections could not be sized
separately. Its guide target is `settings.sidebar.notifications`.

Files: `src/AI.Web/Settings/ClientSettings.cs`, `src/AI.Web/Pages/Home.NotifiedChats.cs`,
`Home.razor` (the section and the panel's callback), `Components/GlobalSettingsPanel.razor`,
`src/AI.Contracts/Navigation/AppNavigationTargets.cs`, `docs/12-ux-decisions.md` and the new
`tests/AI.Web.Tests/HomeNotifiedChatsTests.cs`.

## 2026-10-08 — Sidebar chat rows stop scrolling sideways and follow Settings order

Two sidebar defects found while checking the new sections. A long chat title pushed the sidebar
wider than its column and produced a horizontal scrollbar: the row's title and its optional lead had
been wrapped in a `<span class="chat-title-line">`, and that wrapper — unlike the `.nav-item-label`
it replaced as the row's flex item — had no rules, so it never shrank. It now takes
`display: flex; flex: 1 1 auto; min-width: 0; overflow: hidden`, which makes it the shrinkable item
and restores ellipsis on the title.

The sections under the project list now read top to bottom as Settings → Sidebar does: Recents,
Notifications, Scheduled. Notifications and Scheduled had been swapped relative to the settings rows.

Files: `src/AI.Web/wwwroot/css/app.css`, `src/AI.Web/Pages/Home.razor`.

Checks: `AI.Web` builds with no warnings; `dotnet run --project build -- test` reports 1339 tests,
all passing.

## 2026-10-08 — Notifications keeps a chat after its notification is read

The sidebar's **Notifications** section dropped a chat the instant the user opened it, because the
list was built from unread notifications alone. To the user that read as the section silently losing
a chat rather than as the notification having been dealt with, so the row now stays and only leaves
once the section has forgotten it.

The candidates now come from the whole notification history instead of the unread part of it, so a
read chat keeps the row it already had. What the setting pages is unchanged: three chats at first,
`Show more` to twice that and to at least ten — `NotifiedChatsMore` mirrors `RecentChatsMore`, and a
chat is dropped only when the chats that came after it push it past that window. A read chat orders
by the last notification it had (`newest = all.Max(CreatedAt)`), so it does not move when it is read,
and the chats with something unread sort ahead of it so a read row can never push a waiting
notification below the fold. The chat opened from here is added on top of the window rather than
within it, so its row cannot vanish from under the pointer. The dot still follows the bell's rule —
not seen and not resolved — so a read row shows without one; `LoadNotifiedChatDataAsync` reads the
summaries of every retained chat (a read chat needs its title and project just as an unread one
does) and reads branches only where a dot shows.

Files: `src/AI.Web/Pages/Home.NotifiedChats.cs`, `Home.razor` (the section's comment),
`docs/12-ux-decisions.md` and `tests/AI.Web.Tests/HomeNotifiedChatsTests.cs`.

Checks: `AI.Web` builds with no warnings; `dotnet run --project build -- test` reports 1345 tests,
all passing. The new tests cover a read chat keeping its row, ordering by the newest notification
across read and unread chats, the window forgetting exactly the chats pushed past it, and the chat
open from the section being added on top of it.

## 2026-10-08 — Scheduled keeps a chat after its run has finished

The sidebar's **Scheduled** section had the same shape of problem as Notifications: it listed only
the chats whose next run fell inside the soon window, so the chat of a run that had just ended
disappeared the instant it finished — exactly when the user wants to look at what happened. A chat
whose schedule is finished now keeps a plain row, without a countdown, and is pushed down by the
newer ones until it falls past the window the section remembers.

The list therefore comes from the Host rather than from each chat's own schedule parsed in the
browser: `GET /api/scheduled-chats/soon` already walks every project's chats and reads their stored
schedules, so the finished runs are known there and survive a page reload. The shared rule in
`ScheduledChats` gained `FinishedAt`, which is the latest `FinishedAt` among the runs that are not
still `Running` — a blocked run is not finished, the dispatcher still has work for it, and `DueAt`
speaks for it instead — and `Soon` now orders what is still coming first, soonest at the top, and under
them whatever the section remembers, the run that ended last first. Two chats would otherwise slip
through: the guide's schedule demo shows five runs without ever having run one, so `FinishedAt`
returns null for a demo exactly as `DueAt` does, and a chat whose next occurrence falls beyond the
window counts as finished too — a weekly schedule must not lose its row after every run simply
because nothing comes due again today. A chat that has nothing pending and has never run is not
listed at all, so a schedule not yet started stays out.

On the Web side `ScheduledChatSummary.DueAt` became nullable and `GetSoonLead` returns null for it,
so a finished row is drawn by the same `RenderChatNavRow` as every other, only without the lead. A
chat opened from the section is added on top of the window rather than inside it, as Notifications
does, so its row cannot vanish from under the pointer.

Files: `src/AI.Contracts/Schedules/ScheduledChatSummary.cs`,
`src/AI.Server/Application/Schedules/ScheduledChatQuery.cs`, `src/AI.Web/Chats/ChatScheduleApi.cs`,
`src/AI.Web/Pages/Home.SoonChats.cs`, `Home.razor` (the section's comment), `docs/12-ux-decisions.md`
and `tests/AI.Web.Tests/Widgets/ScheduledChatsTests.cs`.

Checks: `AI.Web` builds with no warnings; `dotnet run --project build -- test` reports 1354 tests,
all passing. The new tests cover a finished run being remembered, a run still going or waiting for a
person not counting as finished, a schedule that has never run not being listed, the demo never being
remembered, a chat whose next run is further away than the window keeping its row, a chat that is
both coming due and finished being listed once as pending, the remembered chats following what is
still coming with the latest of them leading, a remembered chat never pushing a run that is about to
start out of the window, and one being forgotten once newer entries push it past it.

## 2026-10-08 — Sidebar settings fit in one row

Settings → Sidebar had three full rows that repeated the same hint. They are now one row,
**Chats per section** ("Listed before Show more"), with three labelled lists side by side: Recents,
Notifications and Scheduled. The navigation targets keep their ids and are named "Chats in
Recents", "Chats in Notifications" and "Chats in Scheduled".

Files: `src/AI.Web/Components/GlobalSettingsPanel.razor`, `src/AI.Web/wwwroot/css/app.css`
(`.section-count-options`), `src/AI.Contracts/Navigation/AppNavigationTargets.cs`,
`docs/12-ux-decisions.md`, `docs/35-scheduled-chats.md`.

Checks: `AI.Web` builds; the panel was checked in the settings drawer in the dark and light themes
with the orange accent, and changing a list still saves its count.

## 2026-10-16 — Faster turns: smaller tool inventories, patient first tokens, reads side by side

The chat "Settings tools configure" took ten minutes for 46 seconds of work. Five `app_read
McpTools` pages carried every tool's full schema, the next request grew to about 101,000 tokens, and
the endpoint did not send a first token within the fixed 90 seconds; it was asked five more times,
each time reading the whole prompt from the start. The changes below remove that and other waits
found in the agent loop.

- `app_read McpTools` returns a compact inventory by default (names, schema hashes, default
  decisions, annotations, short descriptions, parameter names); `query` returns one tool's full
  schema. The tool-configuration playbooks classify from the inventory.
- The first-token wait grows with the request (90 seconds plus one per thousand input tokens, at
  most ten minutes), the SSE parser no longer applies its own fixed 120 seconds, and a first-token
  timeout is retried once instead of five times.
- Tool policies for the offered tools are resolved from one read of the settings, the project and
  the chat per step instead of one read of each per tool.
- Reads of the built-in server and `app_read` that need no confirmation run side by side within a
  batch; results keep the batch's order.
- In "Ask for approval" mode the card is shown at once and the risk assessment joins it as advice;
  a background run refuses without an assessment.
- Skill routing runs on a connection marked for subtasks when there is one.
- `read_text_file` reads line ranges with `offset` and `limit`.
- When every plan step is finished and a criterion is unverified, the check is asked for before the
  answer instead of dropping a written answer.

Changing the descriptions and parameters of `app_read` and `read_text_file` changes their schema
hashes, so saved policies for the old hashes no longer match; both tools default to `Allow`.

Files: `src/AI.Server/Infrastructure/Tools/App/AppReadTool.cs`,
`src/AI.Server/Infrastructure/Chat/{ChatTransportPolicy,ChatCompletionSseParser,OpenAiCompatibleChatCompletionClient,RetryingChatCompletionClient}.cs`,
`src/AI.Server/Application/Chat/IChatTransportPolicy.cs`,
`src/AI.Server/Application/Tools/{ToolPolicyResolver,IToolPolicyResolver,ChatAgent}.cs`,
`src/AI.Server/Application/Runs/ChatRunDispatcher.cs`, `src/AI.Server/Application/Skills/SkillRouteSkill.cs`,
`src/AI.Mcp.BuiltIn/Files/ReadTextFileTool.cs`, the playbooks `settings-tools-configure`,
`project-tools-configure` and `project-configure`, and docs 06, 07, 16, 17, 27 and 37.

Checks: `AI.Server.Tests` 1319 tests (one Unix-only skipped), `AI.Web.Tests` 683,
`AI.Mcp.CSharp.Tests` 21 and `AI.TextCorrection.Tests` 175, all passing. New tests cover the compact
inventory's parameter names, the single first-token retry, the first-token wait growing with the
prompt, reads of one batch running at once and returning in order, a manual approval card shown
before its advice and updated with it, routing on a subtask connection, `read_text_file` ranges, and
the criteria check asked for before the answer.

## 2026-10-16 — Context window detected from the model catalog

A connection without a context-window override no longer always falls back to 32,768 tokens. The
model catalog reader takes the context length the provider reports (`loaded_context_length`,
`max_model_len`, `context_length`, `context_window`, `max_context_length`, `max_input_tokens`,
`input_token_limit`, also inside `top_provider`, `model_info`, `metadata` or `info`) into
`ResolvedModelInfo.ContextWindowTokens`. Before the first request of a turn,
`ConnectionContextWindowDetector` asks the catalog once per connection, Base URL and model (the turn
waits at most 2 seconds), stores a window found for the connection's own model as
`ConnectionSettings.DetectedContextWindow`, and keeps misses in memory for 30 minutes. The resolver
uses it as `ContextLimitSource.Detected` after an override and before the default. The 32,768-token
fallback is unchanged, so local models with short windows keep working. Saving a connection keeps
the detection while the model and Base URL stay, and a detection is not a conflicting edit. The
settings editor shows the source (`override`, `reported by the endpoint`, `default`) and applies the
window of a model picked from a loaded catalog at once.

Files: `src/AI.Contracts/Settings/{ConnectionSettings,ResolvedConnectionContextLimits,ConnectionContextLimitsResolver}.cs`,
`src/AI.Server/Infrastructure/Settings/OpenAiCompatibleConnectionModelsResolver.cs`,
`src/AI.Server/Application/Settings/{IConnectionContextWindowDetector,ConnectionContextWindowDetector,GlobalSettingsService}.cs`,
`src/AI.Server/Application/Tools/ChatAgent.cs`, `src/AI.Server/Composition.cs`,
`src/AI.Web/Components/GlobalSettingsPanel.razor`, `tests/AI.Server.Tests/TestServer.cs` (the
catalog is an edge and lists nothing in composed tests), and docs 20 and 21.

Checks: `AI.Server.Tests` 1331 tests (one Unix-only skipped) and `AI.Web.Tests` 684, all passing.
New tests cover the fields of each provider and the precedence of the loaded length, the resolver's
order and its ignoring a detection for another model, detecting once per connection and model,
storing only the connection's own model, retrying a miss, falling back when the endpoint fails,
keeping a detection on save and dropping it on a model change, and the composer treating a detected
window as real.

## 2026-10-16 — Fewer storage reads around each tool call

Every tool call in the agent loop parsed the whole chat document about five times and read it once
more for the revision check of the save, all under the chat's lock: at the call's start and end for
the run snapshot, before appending the result, inside the append and in the save. A chat holds whole
tool results, so each of those grew with every step. The tracked files of the run were read twice and
diffed again at the end of every call, and the project document was read at every step.

- `JsonChatRepository` keeps parsed chats by file stamp (length and last write time), in a cache
  bounded by document size. Reads get a clone (`ChatThread.Clone`, which shares the immutable
  messages); a save takes the revision from the cached chat while the stamp matches and keeps what
  it wrote as the cached chat. A write by anything else changes the stamp, and the file is read and
  checked again. The review-source lookups use the same cache.
- `JsonProjectRepository` keeps the last document of each project by stamp, so an unchanged project
  is not read from disk again; it is still parsed for each caller.
- `WorkspaceChangeTracker` keeps each tracked path's change while the file's stamp and baseline are
  the ones it was computed for, and decodes a file's text from the bytes it reads instead of reading
  the file again.
- The run snapshot at the start and end of a call, and the read before a tool result is appended,
  take the chat through `IChatService.GetHeaderAsync`: revision, branches, kind and settings without
  projecting every message into a view. The append itself still returns the full chat.

Files: `src/AI.Server/Domain/Chats/ChatThread.cs`,
`src/AI.Server/Application/Chats/{IChatService,ChatService}.cs`,
`src/AI.Server/Application/Runs/ChatRunDispatcher.cs`,
`src/AI.Server/Infrastructure/Storage/{JsonChatRepository,JsonProjectRepository}.cs`,
`src/AI.Server/Infrastructure/Workspace/WorkspaceChangeTracker.cs`, doc 04.

Checks: `AI.Server.Tests` 1339 tests (one Unix-only skipped), all passing. New tests: three tool
calls (four reads and a save each) read the chat file no times after the first save and write every
revision; a chat handed out changes apart from the cache, and a conflicting save leaves it intact;
another writer's save is seen and its revision checked; a clone serializes as the document read back
does; repeated project reads skip the file and see another writer; an unchanged tracked file is not
read again for the next snapshot, and a changed one is; a chat header carries the revision and
branches without messages.

## 2026-10-16 — File tools spend less of the model's context

Stored chats showed where file reads went: one `search_files` with `*` returned 68,000 characters,
most of them worktree copies under `.claude/worktrees` and the same absolute prefix repeated on each
of 1,000 entries; `grep_files` sent empty `before`/`after` lists on every match; directory entries
repeated `size: null`; CRLF files paid an escaped `\r` on every line; and a read without a range
could return 262,144 characters, which then stayed in the context for the rest of the run.

- `search_files`, `grep_files` and `directory_tree` return paths relative to `path` and skip what the
  Git repository ignores (`info/exclude` and every `.gitignore` on the way). The stored search above
  is 37% smaller from the relative paths alone, and its 1,000-entry cap is now spent on the
  project's own files.
- `grep_files` leaves out the context lists when no context was asked for.
- The model view of a structured result drops null-valued properties.
- `read_text_file` without a range returns at most 2,000 lines and 100,000 characters, ending at a
  whole line, with `totalLines` when it is cut.
- CRLF files are read with LF and `lineEndings: "CRLF"`; `write_file` restores CRLF.
- A read that returns exactly what the same call returned earlier in the turn is sent as a pointer
  to the first result.

The descriptions and result schemas of these tools changed, so their schema hashes did too; they
default to `Allow`.

Files: `src/AI.Mcp.BuiltIn/Files/{IgnoreRules,LineEndings,SearchFilesTool,GrepFilesTool,DirectoryTreeTool,ReadTextFileTool,ReadMultipleFilesTool,WriteFileTool,FileLimits,Results}.cs`,
`src/AI.Contracts/Tools/ToolResultModelProjector.cs`, `src/AI.Server/Application/Tools/ChatAgent.cs`,
docs 07 and 16.

Checks: `AI.Server.Tests` 1343 tests (one Unix-only skipped) and `AI.Web.Tests` 684, all passing. New
tests cover ignore rules (info/exclude, anchored and negated patterns, a nested `.gitignore`, the
switch that turns them off), CRLF reads and the CRLF-preserving write, a cut read with its total line
count, a repeated read sent as a pointer, and null fields left out of the model view.

## 2026-10-20 — Agent evaluation runner

`evals/AI.Agent.Evals` runs whole scenarios through a real Host and model and reports what they did
and cost. Each attempt starts its own Host on a fresh data directory and port, copies the scenario's
workspace, sends the turns through the Submit API, answers approvals and `ask_user` prompts by the
scenario's rules, and saves the chat, usage, run events and Host data. Deterministic checks (a command's
exit code, files, workspace changes, the final answer, tool-call limits) decide the verdict; `summary.md`
aggregates repeats per scenario, and `compare` sets two runs side by side. Two synthetic scenarios ship
in `evals/scenarios`: a bug fix proven by a self-checking program, and a read-only question.

The endpoint is read from `evals/connection.json`, ignored by git, with `evals/connection.example.json` as
its template.

Files: `evals/AI.Agent.Evals/*`, `evals/scenarios/*`, `evals/connection.example.json`, `.gitignore`, docs 09, 13
and README.

Checks: the runner builds without warnings; runs against a scripted OpenAI-compatible endpoint
exercised Host start-up, configuration, a tool call, repeats in parallel, the checks, both reports and
`compare`. A first run on DeepSeek-V4.1-Flash passed 4 of 4 attempts (2 per scenario).

## 2026-10-20 — Real-repository scenarios and attempt timelines

Agent scenarios can start from a commit of a real repository (exported without history) and reveal the
fix commit's tests only to the checks, as SWE-bench does. Five Pure.DI issues (#149, #150, #152, #154,
#162) ship this way, each verified to fail before and pass after its fix, with a read-only question on
the same repository, an `ask_user` scenario and a two-turn scenario in a small window. Workspaces are
git repositories; programs exiting non-zero are counted apart from failed tool calls; compactions,
`workspaceContains`, `minPrompts`/`maxPrompts` and a per-scenario `contextWindow` were added; `trace`
prints one attempt as a timeline; a turn ends only once its own run has moved, not on the previous
turn's status. The project skill `.claude/skills/agent-eval` drives the run–analyze–change–compare loop.

## 2026-10-20 — Pure.DI scenarios dropped

The Pure.DI issue and question scenarios were removed: models ran large parts of its integration
suite, so an attempt took up to 40 minutes and millions of tokens, and nearly all failed or timed out.
Real-repository scenarios now use the small Pure.DI.Solution sample (`solution-*`), which builds and
tests in seconds. Runs comparing the harness changes of this day (tool selection, refusal messages
naming the allowed roots, compaction before failing on empty responses) passed as often or more
often on DeepSeek-V4.1-Flash and Qwen3.6-35B-A3B-FP8, with 12–44% fewer input tokens on DeepSeek.

## 2026-10-22 — User scope (ADR-014, step 1)

[ADR-014](decisions/ADR-014-replaceable-boundaries-and-user-scope.md) names the boundaries that get
replaceable adapters and plans the way to several users on one Host; its first step is done. Every
stored item and every running operation now belongs to a `UserId`, with one local user while there is
no sign-in, and nothing changes for the person using the product.

- `IUserContext`/`IUserScope` over an `AsyncLocal` (`AmbientUserContext`); `Current` throws outside a
  scope. `UserScopeMiddleware` enters the request's user after the origin and bridge checks;
  `LocalUserResolver` and `LocalUserDirectory` stand for the single user.
- `IInstanceStorageLocation` (keys, logs, browser grants, lock) and `IUserStorageLocation`
  (`users/<user id>/`) replace `IProjectStorageLocation`. The usage and project caches are keyed by
  path. `scripts/move-data-to-user.cmd` and `.sh` move an existing data directory's user entries once;
  the product has no relocation logic.
- Background work enters its user explicitly through `IUserScope.Run`: run workers, lead reports, title
  and reply-draft skills, the scheduler (one pass over every user), start-up recovery and chat kinds
  (once per user), and the in-process app tool server (the user who opened the session).
- Change and navigation signals, the run registry, reply drafts and log entries are per user: another
  user's subscribers receive nothing, another user's run answers as absent.

Commits: `0eaf5909`, `0fc0c9b3`, `0badb122`, `cb47be1c`. Files: `src/AI.Server/Application/Users/*`,
`Domain/Users/UserId.cs`, `Hosting/UserScopeMiddleware.cs`, the storage locations and their consumers,
`ChatRunDispatcher`, `ChatReplySuggestions`, `ChatScheduler`, `AppToolSessionFactory`, the two signals,
the file logger, `scripts/*`, docs 02, 04, 14 and ADR-014.

Checks: `dotnet run --project build -- test-all` passes after each increment (2341 passed, 1 skipped,
before `RunOwnershipTests` was added; `AI.Server.Tests` 1410 passed with it). New tests cover the user
context and middleware, isolation of projects, settings and usage between two users, reply drafts, app
tool sessions called from another user's flow, signals, the run registry on the shipped server graph
with two users, and the user in log entries. The run-registry test was checked to fail without the
ownership filter. The relocation scripts were run on a sample data directory (first run, repeat,
conflict); they have not been run on a real installation.

## 2026-10-22 — Replaceable boundaries (ADR-014, steps 2–6)

The rest of ADR-014, each step in its own commit with its section in the ADR saying what was done and
what was left on purpose.

- **Step 2, harness.** `IAgentHarness.RunAsync(AgentRunRequest, IAgentRunSink, …)` replaces the agent's
  fifteen callbacks; optional sink members have default bodies. `ChatAgent` implements it unchanged
  inside; `ChatRunDispatcher.RunSink` and `AppSubtaskTool.SubtaskSink` are the two sinks. The model
  protocol keeps its single adapter: the request and message types are already provider-neutral, and the
  protocol switch is written with the second adapter.
- **Step 3, blob store.** `IBlobStore` with `DirectoryBlobStore` under the user's `assets/`, same layout
  as before, so no data moves; `ResourceAssetService` goes through it; `BlobStoreContractTests`. Undo
  manifests and large tool results stay where they were, for the reasons in the ADR.
- **Step 4, metadata ports.** Contract suites for the chat port (run against the JSON and the
  Host-lifetime stores) and the project port. The chat port keeps whole-chat saves, which a database can
  implement by inserting missing immutable messages. No database provider: SQLite is left for later.
- **Step 5, settings levels.** Recorded, no code: the user, project, chat and branch levels each resolve
  in one place; an instance level waits for the server profile.
- **Step 6, tool environment.** `IToolEnvironment` with `LocalToolEnvironment`; the built-in and
  user-configured stdio servers are launched only through it.

Checks: `dotnet run --project build -- test-all` passed after each step (2371 passed, 1 skipped, after
step 6). New tests: blob store contract, chat and project repository contracts, tool
environment launches. The memory file-system fake now lists files written as bytes, which the atomic
writer needs.

## 2026-10-22 — Server projects by layer (ADR-015)

`AI.Server` is split into `AI.Domain`, `AI.Application`, `AI.Infrastructure`, `AI.Tools` and `AI.Server`,
each referencing only the layers below it, so the compiler keeps the layer rule. Three crossings were
removed first: the schedule store's own file access (now `IScheduleDocumentRepository`), ASP.NET media
types in file previews (now `IMediaTypes`), and Infrastructure reading `ServerOptions`. Files moved with
`git mv`, unchanged; the built-in skills moved into `AI.Application`, which embeds them.

Commits: `b5fe8f5f`, `a81bd1c9`, `5da971a6`, `81ea6185`. Checks: `dotnet run --project build -- test-all`
after each step (2371 passed, 1 skipped); the three eval projects outside the solution build.

## 2026-11-19 — Release tags named by the version

The release now starts from a tag whose name is the version itself: `1.2.3` publishes a release and
`1.2.3-rc.1` a preview, so the `v` prefix is no longer a part of the convention. Legacy `v1.2.3` tags
keep starting the same run, and the prefix is dropped from the version the packages, the Release and
the update catalog carry. The application needed nothing: `UpdateVersion` and `PublishedUpdateFeed`
already read a tag with or without the prefix.

`.github/workflows/release.yml` gets a `prepare` job ahead of packaging. It parses the name once
(pushed tag or the manual run's input), rejects anything that is not `<major>.<minor>.<patch>` with an
optional `-<suffix>`, and refuses a pushed tag whose commit is not on `master`. Both checks fail in
seconds instead of after six platforms have packaged installers; the parsed version, tag and
prerelease flag then feed the build and the Release, instead of each job reading the tag again.

Checks: the workflow parses as YAML with the expected jobs and inputs; the `prepare` step was
extracted from the file and run against a throwaway repository with a bare origin in eight cases —
`1.2.3`, `1.2.3-rc.1`, legacy `v0.0.70-rc` and manual inputs accepted, `1.2`, `latest` and a tag on a
side branch rejected — all as expected. A real release run was not started: it publishes a GitHub
Release and needs a tag.

## 2026-11-25 — Published Host address (ADR-016, increment 1)

The server that holds a data directory now publishes where it listens. `AiClientServer` writes
`host.json` (`HostProtocol.AddressFileName`, a `PublishedHost`: address, process id, product name, API
version and version) once its port is bound, and removes it before it stops. The installed Host and the
desktop app's embedded server on `127.0.0.1:0` go through the same code, so a local program such as the
future ACP adapter finds either one. `HostAddressFile` writes atomically, turns a wildcard binding into
the loopback address, leaves a file that names another process in place, and reads a missing or broken
file as "not published". A crash leaves the file behind; readers check `/api/health` before relying on it.

Checks: `HostAddressFileTests` and `ServerStartupTests.PublishesTheBoundAddressWhileRunning` (the file
names the real port, the address answers `/api/health`, the file is gone after shutdown); the whole
`AI.Server.Tests` suite passed (1687 tests, 6 skipped). `AI.Host` and `AI.Desktop` build. Not checked by
hand in a running Desktop.

## 2026-11-25 — ACP agent, text only (ADR-016, increment 2)

`AI.Host acp` is an Agent Client Protocol agent on stdin and stdout. The new `AI.Acp` project depends
on `AI.Contracts` only: line-delimited JSON-RPC (`JsonRpcConnection`, requests handled concurrently so
`session/cancel` is not held behind `session/prompt`), the ACP v1 messages it needs, a client of the
Host API with the run events stream, and the agent (`AcpAgent`, `PromptTurn`, `TurnText`).
`initialize` connects to the Host of the data directory through `HostConnector` in `AI.Host`, which
reads `host.json` (now read by `PublishedHostFile` in `AI.Contracts`, shared with the server), checks
`/api/health`, and starts a Host when none runs: the installed one for the shared directory, one on a
system-chosen port for any other `--data-dir`. The started Host no longer inherits the starter's
standard streams (ShellExecute on Windows, closed pipes elsewhere), which kept stdout of `acp` busy with
the Host's log. `session/new` finds or creates the project whose grant is `cwd` (recursive read and
write) and a chat in it. `session/prompt` takes text and file links, streams draft text and reconciles
it with the stored answer at the end of the turn, and answers `end_turn` or `cancelled`, or the run's
error. `session/cancel` stops the run.

Checks: `AI.Acp.Tests` (22: JSON-RPC framing and errors, prompt text, turn text streaming and
reconciliation, workspace projects, and three end-to-end tests against a Host in the test process with
a scripted OpenAI-compatible model — a prompt answered in a new project, cancel, unknown session and
relative `cwd`); the end-to-end class passed five runs in a row. `AI.Server.Tests` passed (1687, 6
skipped); `AI.Host` and `AI.Desktop` build. The real executable was driven over stdio with a scratch
data directory: it started the Host, reused it on later runs (initialize in 0.2 s), and returned the
Host's "choose a connection" error as a JSON-RPC error; that run found a dispose of the event stream
while a read was pending, now fixed. Not tried in Zed or a JetBrains IDE, and not with a real model.

## 2026-11-25 — ACP agent: tool calls and approvals (ADR-016, increment 3, first part)

The ACP adapter now shows a turn's tool calls and asks the client what the run waits for.
`TurnTools` sends `tool_call` from the assistant message that requests a call (pending) or from the
run's active tools (in progress), and `tool_call_update` from the tool message that answers it
(completed or failed, with the result as the Host's own `IToolPresentations` describe it, through
`ToolCallDescriber`; a result a compact transcript left out is loaded from the message content
endpoint). The Host measures file changes per turn, so each changed file's unified diff goes to the
finished call that named the file. A pending tool approval becomes `session/request_permission`
(allow once, always allow in this chat, always allow a command pattern, deny; a cancelled request is a
deny), answered through `/tools/decision`. A single-choice `ask_user` question becomes a permission
request whose options are the answers, answered through `/prompts/answer`; other questions wait for the
AI Client window. `JsonRpcConnection` can now send requests and match their responses, and fails them
when the client goes away. A draft that briefly vanished from a snapshot no longer restarts its step,
which had sent "Hello " twice once in three runs.

Checks: `AI.Acp.Tests` 28 tests, three full runs and five runs of the end-to-end class without a
failure. New end-to-end cases have the scripted model call `write_file` in Ask mode: with the client
allowing, the file is written, the call goes from `tool_call` (kind edit) to completed and carries the
file's diff; with the client denying, the file is not written and the call fails. `AI.Host` builds (into
a scratch folder, because a running `acp` process held its output). `ask_user` over ACP is covered by
neither unit nor end-to-end tests, and nothing here was tried in a real ACP client.

## 2026-11-25 — ACP agent: the client's MCP servers (ADR-016, increment 3, second part)

The MCP servers an ACP client passes in `session/new` are now made available to the session's
project, and to it alone. The Host gained `McpServerSettings.ProjectOnly`: a server with it is offered
only where a project's security settings bind it and switch it on (`McpServerSettings.OfferedWith`,
used by `ChatAgent`'s server gate, `ToolPolicyResolver` and the Web's tool permissions drawer). The
settings panel shows the switch ("Only in projects that use it") and a "Bound projects only" mark, and
settings export and import carry it. `ClientMcpServers` in the adapter upserts each entry as such a
server under an id derived from its name and location, keeps what the person changed, saves a bearer
token as the server's credential on every session, stores a stdio environment as secrets, and binds
the project unless it has switched the server off. `initialize` now advertises HTTP MCP servers.

Checks: `AI.Acp.Tests` 35 tests, three full runs without a failure; new unit tests cover HTTP and stdio
entries, a repeated session keeping the same server and the person's choices, and refused entries
(SSE, a non-HTTP URL, no name). The end-to-end test passes the built-in server's executable as the
editor's stdio server, has the scripted model reach its tool through `tool_search` and `call_tool`,
and checks that another project's search finds nothing of it. `AI.Server.Tests` (1687, 6 skipped) and
`AI.Web.Tests` (823) pass; `AI.Host` and `AI.Desktop` build. The new settings switch reuses existing
classes and was not looked at in a browser, in any theme. Not tried in a real ACP client.

## 2026-11-25 — ACP agent: attachments (ADR-016, increment 3, third part)

A `session/prompt` now sends its resources and images as attachments instead of naming files in the
text. `PromptContentBuilder` (replacing `PromptTextBuilder`) keeps text blocks as the message text,
registers a `file:` URI that names a local file or directory in the project's resource catalog and
attaches that entry — with `Lines` from a `#L12-40` fragment, or with `IncludeContent` for a whole
file — and uploads everything else (embedded text without a local file, blobs, images) to the
project's asset store under a name with an extension. Workspace files are read by the Host when the
message is sent, so an embedded resource's text is not used and unsaved editor changes do not reach
the model. `initialize` now advertises `image` and `embeddedContext`; `audio` and non-file links are
refused.

Checks: `AI.Acp.Tests` 42 tests, three full runs without a failure. Unit tests cover text, a linked
file and directory, the three line-range spellings, uploads of an untitled buffer and an image, and the
refused blocks. An end-to-end test sends a selection of lines 2–3 of a workspace file and a PNG; the
stored user message carries the file reference with its excerpt and the uploaded image. `AI.Host`
builds. Not tried in a real ACP client.


## 2026-11-25 — ACP agent: session/load and the approval mode (ADR-016, increment 3, fourth part)

`initialize` now advertises `loadSession`. `session/load` finds the chat in the project of `cwd`,
applies the client's MCP servers, replays the transcript (`HistoryReplay`: `user_message_chunk`,
`agent_message_chunk`, and tool calls with results and diffs through `TurnTools`) and answers with the
session's modes and configuration options; an unknown chat, or one of another workspace, answers
`-32002`. `SessionOptions` shows the chat's approval mode both as ACP session modes (`ask`, `auto`,
`full-access`) and as the `mode` configuration option, which the protocol prefers; `session/set_mode`
and `session/set_config_option` change it through the Host's approval-mode endpoint, and
`session/new` answers with both.

Checks: `AI.Acp.Tests` 44 tests, two full runs without a failure. End-to-end tests read the modes and
options of a new session, change the mode through either method and find it on the chat, refuse an
unknown mode with `-32602`, and load a session in a second connection: the replay is the user message
and the answer, the loaded session takes a new prompt, and an unknown session answers `-32002`.
`AI.Host` builds. Not tried in a real ACP client.


## 2026-11-25 — ACP agent: plan and skills as commands (ADR-016, increment 3, fifth part)

The chat's plan now reaches the client: a tool result that sets the plan (`ChatMessageView.Plan`)
becomes an ACP `plan` update in a live turn and in a `session/load` replay. `SkillCommands` lists the
project's enabled skills by id and alias as `available_commands_update`, sent after the `session/new`
or `session/load` response through the new `JsonRpcReply`, whose `After` runs once the response is
written; a prompt that starts with `/command` attaches that skill as a `Skill` resource and sends the
rest as the text, and an unknown command stays text. Reasoning (`agent_thought_chunk`) is not sent:
the Host's contracts carry none.

Checks: `AI.Acp.Tests` 49 tests, two full runs without a failure. Unit tests cover the plan entries and
statuses, the command list (ids, aliases, disabled skills left out) and invoking a skill by alias; an
end-to-end test receives the commands after `session/new`, runs a bundled playbook by its command,
and finds the skill reference and the remaining text on the stored message. `AI.Host` builds. Not
tried in a real ACP client.


## 2026-11-25 — ACP agent: model and reasoning options (ADR-016, increment 3, sixth part)

`SessionOptions` now also offers the chat's connection as the `model` configuration option (`default`
plus the user's enabled connections, named by connection and described by model) and its reasoning
effort as the `reasoning` option (category `thought_level`, `default` plus the supported efforts).
`session/set_config_option` sets them through the chat's endpoint and reasoning-effort endpoints; an
unknown or disabled connection and an unsupported level answer `-32602`.

Checks: `AI.Acp.Tests` 50 tests pass. An end-to-end test reads both options of a new session, sets the
connection and `high` reasoning, finds them on the chat and in the returned options, and is refused an
unknown connection. `AI.Host` builds. Not tried in a real ACP client.


## 2026-11-25 — ACP agent: questions through form elicitation (ADR-016, increment 3 complete)

`initialize` now reads the client's capabilities, and a client that advertises
`elicitation.form` gets every `ask_user` prompt as a form elicitation (`elicitation/create`).
`UserPromptForms` turns each question into a flat property — choices as an enum, several choices as an
array, a typed alternative as `qN_other`, numbers and scales with their bounds, a range as two numbers,
colours and pickers as values, text and paths as strings — and reads an accepted form back into the
Host's answers; a declined or cancelled form dismisses the prompt. Without form elicitation the
single-choice fallback through `session/request_permission` stays. With this the agent part of the
plan (increment 3) is complete; `agent_thought_chunk` alone is not sent, for want of reasoning in the
Host's contracts.

Checks: `AI.Acp.Tests` 55 tests, two full runs without a failure. Unit tests cover the form schema for
each kind of question and reading an accepted, a declined and a cancelled form; an end-to-end test has
the scripted model find `ask_user` through `tool_search`, the client answer the form with "Blue", and
the stored answer carry it. `AI.Host` builds. Not tried in a real ACP client.


## 2026-11-26 — Eclipse plugin, theme, context and "Open in AI Client" (ADR-016, increment 5)

Increment 5 is complete in the view, and the plugin is still untried in a real Eclipse or 1C:EDT. What
this change adds:

- **The view follows the Eclipse theme.** `ChatTheme` reads the colour the view stands on and calls it
  light or dark from its luminance, so a theme the plugin never heard of is followed too; the view
  listens to `SWT.Skin` and sends the page a `theme` event only when the answer changes. The theme also
  travels in the page's address on the first load, so a dark workbench never flashes a light page.
  Opened alone in a browser, the page falls back to `prefers-color-scheme`. The same page's colours
  still come only from the token block of `chat.css`, in both themes.
- **Context commands.** `EditorContext` and `AddContextHandler` add the editor's selection, the editor's
  file and a Project Explorer selection to the next message from the editor's context menu, the menu
  bar and the Project Explorer's menu. The view shows them as chips above the composer, each removable,
  and a message may consist of a selection alone. A selection is sent as a `resource` with its text
  (the editor may hold unsaved changes); a file or a directory as a `resource_link` with a `file:` URI
  and a `#Lstart-Lend` fragment, so the agent reads the disk itself. A directory is one item, not one
  per file. `ChatContext` builds both, and a Windows path, a space, a `#`, a `?` and a Cyrillic name are
  escaped into the URI the agent will parse.
- **Open in AI Client.** `session/new` and `session/load` now answer with `projectId` and
  `hostAddress` beside the protocol's fields; an ACP client that knows nothing of them reads the same
  answer. The view composes `<host>?project=<id>&chat=<session>` and opens it in the IDE's internal
  browser, where the Web app's deep link restores that chat. The action is hidden before a session
  exists and for an agent that does not send the fields, and a chat without a project still opens.

The retry of a failed turn now carries the message's context again, because the controller keeps the
last items with the last text.

Checks: `mvn -f ide/eclipse/pom.xml verify` builds all seven modules and passes 44 tests — the 22 of
`ChatControllerTest` (context on the wire, a selection alone, an empty message refused, the open URL
with and without a project, and the old failure paths), the 10 of the new `ChatContextTest`, 5 of
`ChatThemeTest`, 7 of `UnifiedDiffTest` and the 7 of the ACP bundle. `AI.Acp.Tests` 56 tests pass,
including the new end-to-end one that reads `projectId` and `hostAddress` from a live `session/new` and
opens the chat through the API with the id it got back. A full `dotnet run --project build -- test-all`
ran 2902 tests with one failure in `TriggerWaiterTests`, a timing-sensitive idle-condition test that
passes on its own and is unrelated to this change; the two tests fixed in `ChatControllerTest` here
were the only ones this work caused.


## 2026-11-26 — Eclipse plugin skeleton (ADR-016, increment 4)

`ide/eclipse/` is a Tycho 4.0.13 build of the plugin, with Java 17 and Eclipse 2023-12 resolved from
`download.eclipse.org`:

- `bundles/org.devteam.ai.acp` — the client side of ACP v1: line-delimited JSON-RPC over the agent's
  streams (`JsonRpcConnection`), the agent process (`AcpClient.start`), permission requests
  (`AcpListener`, `PermissionOption`). It knows nothing of Eclipse.
- `bundles/org.devteam.ai.ui` — the **AI Client** view (`ChatView`, `ChatController`), the page it
  shows (`web/chat.html`, `chat.css`, `chat.js`, plain HTML, CSS and JavaScript, no build step), and
  the **AI Client** preference page that names the agent command. `WorkspaceLocation` picks the
  project of the active editor for the session's `cwd`.
- `tests/org.devteam.ai.acp.tests` — a fragment of the ACP bundle with JUnit 5 tests against
  `FakeAgent`, a scripted agent on a pair of pipes.
- `tests/org.devteam.ai.ui.tests` — a fragment of the view bundle with JUnit 5 tests of
  `ChatController` on the same kind of pipes, one test per failure path.
- `features/org.devteam.ai.feature` and `sites/org.devteam.ai.site` — the feature and the p2 update
  site, written to `sites/org.devteam.ai.site/target/repository` and zipped beside it.

Checks: `mvn -f ide/eclipse/pom.xml verify` builds all seven modules and passes the 13 tests: 5 of
the ACP client and 8 of the view's controller. The page was looked at in a browser against stubbed
`aiClient*` functions, in a light and a dark theme. The plugin was not installed into a real Eclipse
or 1C:EDT, so the view, the preference page and the agent process have not been tried inside an IDE.

Two defects the build exposed, both fixed here:

- `JsonRpcConnection.close()` deadlocked against its own reader thread. The reader holds the lock of
  the `BufferedReader` while it waits inside `read()`, so closing through that reader waited for a
  message that never came, and the first test hung the whole test runtime. The connection now closes
  the raw input stream and interrupts the reader, which releases the pending read; the futures in
  flight fail at once instead of waiting for the reader to finish.
- The test fragment imported `org.junit.jupiter.api` but not `org.junit.jupiter.api.function`, so
  `assertThrows` in two tests died with `NoClassDefFoundError: Executable`.

## 2026-11-26 — Failures in the chat view (ADR-016, increment 4)

A failure is now an event of its own rather than one more muted line in the log. `ChatController`
posts `error` with a kind (`start`, `session`, `turn`, `connection`, `cancel`), a title, the agent's
message, a hint about what to do, the technical details and whether the message can be sent again;
`chat.js` draws that as a card with the details folded away and, when it applies, **Retry**. What the
agent streamed before it failed stays above the card, and the card is dismissed by the person, so it
is never scrolled away. The kinds are decided where the cause is known: `AcpClient.start` throwing
(the command is shown), `initialize` or `session/new` failing (the connection is dropped, so a retry
starts a fresh agent), a JSON-RPC error on `session/prompt` (the agent's own message), a connection
that ends under the turn (the tail of the agent's standard error is kept for the details), and a
cancel that could not be sent.

Retry resends the message of the failed turn. The page drops the cards of that attempt and its own
bubble, and the controller posts `retry` before `user`, so the message is drawn once and not twice.
Stop pressed while the agent is still starting or the session is still opening is remembered and the
cancel goes out as soon as the session exists — before this, that press did nothing at all.

Checks: `ChatControllerTest` covers a missing executable, a refused handshake with the connection
dropped afterwards, a failed turn, an agent that hangs up after streaming text, a retry, a cancel,
and a dismissed permission; the details are checked to carry both the agent's own error and its last
standard-error lines. The page was driven in headless Chrome through the same events, 25 checks in
a light and in a dark theme: the card's parts, the retry callback, that a retried message is drawn
once, that streamed text survives the card, that markup from the agent stays text, that a reset clears
the cards and that the composer still sends afterwards.

## 2026-11-26 — Questions in the chat view (ADR-016, increment 5)

The ACP client now announces `clientCapabilities.elicitation.form` and routes `elicitation/create`
to its listener, whose default declines at once so an agent never waits for a form nobody will draw.
The Host sends `ask_user` as a flat form — one property per question, keyed by position (`q1`,
`q1_other`, `q1_from`/`q1_to`) — so `ChatController` posts the request as a `question` event under a
card of its own id, and `chat.js` builds one control per property from `requestedSchema` alone: a
select for one choice, checkboxes for several (the list sits in `items.enum` there), number boxes
with the schema's bounds, a text box, and an area for a path list. **Answer** sends `accept` with the
agent's own keys and the option labels; **Let the agent decide** sends `decline` with no content,
which the Host reads as "your choice". Empty fields are left out rather than sent as empty strings.
The card answers once and then stops taking input; a card still open when the view closes or the
connection drops is declined, so the turn does not hang on an answer that can never come. Text from
the agent is never taken as markup, the card is styled from the page's tokens only, and Enter in a
field answers a one-line question.

Checks: `AcpElicitationTest` (2) reads the announced capability out of `initialize`, drives a form
through the listener, and checks that a listener without forms declines; `ChatControllerTest` (12)
adds a question shown and answered, a dismissed question declined, an open question declined on
`dispose`, and a request that is not a form declined without a card. `mvn -f ide/eclipse/pom.xml
clean verify` builds all seven modules and passes the 23 tests. The page was driven in headless
Chrome, 34 checks in a light and in a dark theme, and the 25 checks of the failure cards still pass.
Still not tried in a real Eclipse or 1C:EDT.

## 2026-11-26 — The session's settings as selectors (ADR-016, increment 5)

The approval mode, the model and the reasoning level are now changed from the view. The Host already
answered `session/new` with `modes` and with three `configOptions` — `mode`, `model` and `reasoning` —
and the page ignored both; it now draws one selector per setting in a row above the composer and
hides the row when an agent offers none. The approval is drawn once: the agent repeats it as a
configuration option, so the mode selector wins and the duplicate is skipped. A change of the mode
goes as `session/set_mode`; every other setting goes as `session/set_config_option`, and the
automatically redrawn selectors take their values from the agent's answer rather than from what was
asked for, so a value the agent has to interpret — an effort it does not support — is shown as the
agent understood it. A refused setting is a card of its own kind (`settings`), not a silent no-op;
a setting chosen before a session exists changes nothing and does not start the agent.

Checks: `ChatControllerTest` (16) covers the mode sent as a mode, an option whose new values come
from the agent's answer, a refused setting as a card, and a setting before the session. The page was
driven in headless Chrome, 22 checks in a light and in a dark theme, and the 34 checks of the question
cards and the 25 of the failure cards still pass. Still not tried in a real Eclipse or 1C:EDT.

## 2026-11-26 — Files and changes of a tool call (ADR-016, increment 5)

A tool call said what it did, and the person then had to find the file themselves. Its file locations
are links now: clicking one opens the file in an editor with the caret on the line the agent named,
through the workspace for a file of the workspace and through the local file system for one outside it.
A path that no longer exists opens nothing — the agent has probably removed it — and a line the file
no longer has leaves the caret where the editor puts it.

The unified diff the agent sends with a change is a **Compare** link that opens the compare editor with
the file before the change on the left and after it on the right. Both sides are made of the diff's
hunks, cut out of its text by `UnifiedDiff`: an unchanged stretch between two hunks is not in the diff,
so it is not in the comparison either, and the comparison says what changed rather than showing the
whole file. Its sides are read-only, so it cannot be mistaken for the file and saved over it. A diff
the agent cut short says so in the title, and a diff with no lines in it — metadata only — opens
nothing.

Checks: `UnifiedDiffTest` (7) reads a two-hunk diff into both sides, a diff inside a message's fence, a
one-line hunk whose count is left out, a new file, a cut-short diff, a metadata-only diff and a header
with only one of its paths. `mvn -f ide/eclipse/pom.xml clean verify` builds all seven modules and
passes the 30 tests. The page was driven in headless Chrome, built from its real `chat.html`, `chat.js`
and `chat.css` with stubbed `aiClient*` functions: 17 checks pass — a call's locations draw one link
each and clicking one passes the path and the line as text, a result's diff draws a **Compare** link
that passes the path and the diff, a repeated location is not drawn twice, a call with no file keeps
its link row out of the layout, a headerless diff takes the call's own file, a malformed location draws
nothing, and a link is a button rather than an anchor the page would follow. The link colour was read
back in a light theme, a dark one and a light theme with a brown accent: it is `--accent` in all three,
and no rule outside the token block holds a colour. Still not tried in a real Eclipse or 1C:EDT: the
editor and comparison opening is the part only an IDE can show.

## 2026-11-26 — Answers as Markdown (ADR-016, increment 5)

An answer used to arrive in the view as its raw text, `**` and fence markers included. It is drawn as
Markdown now: headings, paragraphs, fenced code, ordered and unordered lists, quotes, rules and
tables, with inline code, bold, italic and links. The text of an answer is kept whole and the whole answer is drawn
after each change, because a fenced block or a list is only right once the piece it was cut in has
arrived; that drawing is coalesced on a short timer, since parsing the answer again for every piece
would cost time quadratic in its length, and the last piece is drawn at `turnEnd`. Not
`requestAnimationFrame`: it does not tick in a window that is not painted, and the tail of the answer
would wait for something else to ask for a frame.

The renderer builds DOM nodes and never markup, so an answer cannot become an element: HTML written by
a model shows as its text, and a link is a styled span whose target is its tooltip rather than an
anchor the page would follow. That is stricter than a sanitizer and needs no allowlist, because nothing
the model writes reaches the parser. A `*` counts as emphasis only when text follows it and precedes
its close, so `3 * 4` stays arithmetic; an unfinished fence is drawn as code to the end, which is what
a streamed answer looks like for a moment.

Checks: the page, its stylesheet and this script were assembled into one file and run in headless
Chrome, so the page saw the events the controller posts: an answer streamed in pieces draws headings,
the list, the fenced block, the rule and a table with its dashes' alignments, a model's
`<img onerror=…>` stays text and executes nothing, `3 * 4` is not emphasis, a second answer is drawn
mid-stream while the first stays whole, `reset` empties the feed, and the console reported no error.
The computed colours were read back in a light theme, a dark one and a light theme with a brown
accent: table heads and code take `--surface-raised`, quotes `--text-muted`, links `--accent`, and no
rule outside the token block holds a colour. `mvn -f ide/eclipse/pom.xml clean verify` builds all
seven modules; the 23 tests pass. Still not tried in a real Eclipse or 1C:EDT.

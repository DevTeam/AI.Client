# Manual browser control for user data entry: task brief

Date: 2026-12-21. Repository: `C:\Projects\DevTeam\AI.Client`.
Status: research and brief only. No application code, skills or configuration were changed
while producing this document.

This is input for another model. The user's goal: when the agent works in the built-in Host
browser and reaches a page that needs the user's own login, password or other private data,
the agent should be able to hand control to the user, let the user enter the data inside the
built-in browser, and continue afterwards. The model that takes this task chooses the design,
the scope and the steps. The sections below record what exists today and where to look, not
agreed solutions.

## 1. What the code does today

### 1.1 What the agent can already ask for

- Nine tools exist: `browser_tabs`, `browser_navigate`, `browser_inspect`, `browser_act`,
  `browser_read`, `browser_wait`, `browser_screenshot`, `browser_diagnostics`,
  `browser_viewport`. Declared in `src/AI.Contracts/Settings/AppMcpServer.cs`
  (`BrowserTools`), implemented by one abstract class in `src/AI.Tools/App/BrowserTool.cs`
  (`ExecuteAsync`, the delegate switch, and the nine sealed tool classes).
- None of them requests or refers to manual control. The only tool that could tell the user
  something without touching the browser is `ask_user`, and the project's skills forbid
  asking for secrets in chat (for example `settings-add-connections`, `mcp-import` in
  `src/AI.Application/Skills/BuiltIn/`). Whether that rule is acceptable or whether a browser
  handoff is the intended way to avoid it is for the next model/user to decide.
- `browser_act` only fills non-secret DOM fields: `ElementScripts.Act`
  (`src/AI.Browser/ElementScripts.cs`) refuses `input[type=password]` and `input[type=file]`
  when acting by element reference. Its description ends with `Never enter secrets.` The
  coordinate and keyboard path (`text` / `key` in `AI.Browser/Program.cs` `DispatchAsync`)
  does not inspect the focused element, so this is a tool-level convention rather than a
  universal engine restriction. Note this when judging what "the agent cannot enter secrets"
  really guarantees.
- An agent call that hits a paused session receives the error text `Paused for manual control.`
  (`BrowserSessions.cs`). `BrowserTool` forwards `result.Error` as the tool error; there is no
  dedicated structured "the user must act now" signal in the tool reply.
- Project skills `qa-browser-page-inspect`, `qa-browser-scenario-run`, `qa-design-review` and
  `web-google-search` (`src/AI.Application/Skills/BuiltIn/*/SKILL.md`) mention manual
  takeover only as a limitation ("after fill, text or takeover, capture may be disabled") and
  say "never enter secrets".

### 1.2 What the Host session layer already implements

`src/AI.Infrastructure/Storage/BrowserSessions.cs` is the Host-side session state machine
(`ExecuteAsync(project, chat, branch, command, bool agent, token)`). Verified facts, with
approximate line ranges:

- One worker process and one `Session` per branch directory. `Session` holds `Lease`,
  `Paused`, `NeedsInspection`, `HasInput`, `Capabilities`, `AgentSession`, activity and
  `Last` (lines around the nested `Session` class at the end of the file).
- Pause is persisted as an empty marker file `paused` inside the branch directory
  (`BranchDirectory(project, chat, branch)`, a hash under
  `<storage root>/browser/<key>/`). A new worker starts paused if the file exists
  (`session = new Session(...) { Paused = File.Exists(paused) }`).
- `take` (user side, no lease yet): sets `Last`, writes `paused`, sets `Paused = true`,
  creates `Lease = Guid.NewGuid()`, records the action, returns `new(Lease, Paused: true)`.
- `Lease` expires silently after 30 seconds without activity: `if (session.Lease != null &&
  DateTime.UtcNow - session.Last > TimeSpan.FromSeconds(30)) session.Lease = null;`
  `Last` is refreshed by non-`frame` commands and by `frame` only while a lease is held.
- `detach` (user side, lease held): clears `Lease`, leaves `Paused = true`.
- `resume` (user side): deletes `paused`, clears `Lease`, sets `Paused = false`,
  `NeedsInspection = true`, records the action. It passes through the lease check first, so
  it needs the current lease.
- `close` (user side): deletes `paused`, removes and disposes the session.
- Agent side while paused: any agent action returns `Paused for manual control.`
  (also checked before a session exists, when `paused` exists on disk). After a resume, agent
  `click`/`drag`/`fill`/`select`/`text`/`key`/`scroll` are refused with `Inspect the current
  page after manual control.` until an agent `inspect` succeeds (`NeedsInspection = false`).
- Other checks: `command.Lease != session.Lease` returns `Control changed.`; paused with no
  lease returns `Paused. Take control to continue.`; many user actions without a lease return
  `Take control first.`; `evidence` while a lease is held or after `HasInput` returns
  `Evidence is disabled during takeover and after typing. Reopen the browser to reset.`
  (`HasInput` is set by any `text` or `fill`, agent or user).
- `status` returns empty for a live session while `Lease != null` (`live.Lease != null` →
  `return new()`), otherwise `Paused`, `Capabilities`, `AgentSession`.
- `frame`, `status`, `activity`, `turnSnapshot` are the viewer read paths. While an agent
  command is in flight and no agent-command result is awaited yet, `status`/`frame` return a
  synthetic `InProgress` reply.
- `FinishTurnAsync` skips the automatic end-of-turn snapshot when `Paused`, `HasInput` or the
  worker exited.
- Journal entries (`journal.json`) record `At`, optional `Head`, `Agent` flag, `Action`,
  `Tab`, optional `TabState`, optional `Site`; no text, keystrokes or page values.
- The `AgentBrowserEndpoints` HTTP route is the only web entry to this service:
  `src/AI.Server/Hosting/Endpoints/AgentBrowserEndpoints.cs`. It allows only
  `status`, `frame`, `activity`, `turnSnapshot` for ordinary requests and answers
  `The browser is view-only.` for everything else. The only exception is environment
  `BrowserSmoke` on a loopback connection (used by `build/BrowserSmoke.ps1`).
- Registration: `src/AI.Server/Composition.cs` binds `BrowserSessions` as singleton and each
  browser tool as `IAppTool` tagged `Unique`.

### 1.3 What the Web UI does today

`src/AI.Web/Components/BrowserPanel.razor` (rendered from `src/AI.Web/Pages/Home.razor`) is
the only browser surface in the shared Web/Desktop client.

- It polls `api/browser/available`, then `status` (only accepts `{ AgentSession, Paused: false }`)
  and `frame` with `GetAsync`, which sends `BrowserCommand(action, PreviousFrame, AfterSequence)`
  and no lease. It shows the latest JPEG frame, a virtual cursor (`wwwroot/js/browserPointer.js`)
  and action text. It has no buttons for take control, resume, address, tabs, viewport or
  typing. When a frame reports `Paused`, the panel closes and drops live state.
- `.browser-stage` has `pointer-events: none` (`src/AI.Web/wwwroot/css/app.css`, around
  `.browser-stage`). Any input UI must respect `docs/33-styles-and-palette.md` and
  `AGENTS.md` (tokens only, light and dark themes, non-blue accent).
- Git history has a prior interactive prototype: `c10ca96a` ("Open the right browser drawer
  for agent sessions and show live operation history") had a drawer with take/resume,
  address bar, viewport and tab buttons, and pointer/keyboard forwarding; `f2f242a0` ("Show
  browser activity in chat and dock a read-only live view with the navigation cursor")
  replaced it with the current read-only card. `git show c10ca96a` and `git show f2f242a0`
  show the removed code and the old CSS/JS helper expectations (`browserFixture.js` position
  mapping, since removed from `wwwroot/js`).

### 1.4 What the browser worker does today

`src/AI.Browser/Program.cs` is a separate executable started by the Host with `--worker` and
talked to over stdin/stdout JSON lines (`ServeAsync`).

- It creates an Avalonia window with `NativeWebView` (WebView2 on Windows, WebKitGTK 4.1 /
  WPE WebKit 2.0 on Linux). In worker mode the window is concealed: `ShowActivated = false`,
  `Conceal(window)` sets no decorations, `Opacity = 0` and `DwmSetWindowAttribute(..., 13, 1)`
  cloak on Windows, the window is positioned at `(-30000, -30000)`, `ShowInTaskbar = false`,
  and after start `window.Hide()` (WPE is not hidden). A tab is one such window.
- `Configure` sets the isolated `UserDataFolder = <branch path>/profile`, disables DevTools
  (`e.EnableDevTools = false`), cancels new windows, and checks every navigation against
  `BrowserNetwork` (loopback SOCKS5 listener, public HTTP/HTTPS on 80/443 by public IPv4, or
  a configured local development port; Host ports blocked; URL credentials refused).
- `Protocol.Restrictions.cs` disables WebView2 settings described in its comment as web
  messages, dialogs, status, devtools, context menus, host objects, accelerators, password
  saving and autofill; denies permission prompts and cancels downloads. No OS-level
  password manager or autofill is available inside the embedded profile.
- Commands handled: `open`, `tabs`, `newTab`, `selectTab`, `closeTab`, `navigate`, `back`,
  `forward`, `stop`, `reload`, `inspect`, `read`, `frame`, `evidence`, `diagnostics`,
  `viewport`, and pointer/keyboard `click`, `scroll`, `drag`, `text`, `key` (plus DOM
  `click`/`fill`/`select` by reference in `Protocol.Elements.cs` / `ElementScripts.cs`).
- Input limits today: `text` is inserted advice `Input.insertText` on WebView2, GTK
  `InsertText`, WPE `KeyTextInput`, up to 1024 characters; `key` accepts only a fixed list
  (`Escape`, `Backspace`, `Tab`, `Enter`, `Home`, `End`, arrows, `Delete`; GTK's `GtkInput.cs`
  implements a subset and Tab only on its key path; `WpeBrowser.cs` has its own subset). No
  hover/mouse move, no modifier combinations (Ctrl/Cmd/Shift/Alt), no IME or paste command,
  no focus activation. Coordinates are normalized 0..1 against the layout viewport.
- `evidence` masks fields and embedded content with injected CSS and refuses if the mask
  cannot be verified (`CaptureEvidenceAsync`); it is disabled by the Host while a lease is
  held or after `HasInput`.
- Worker idle exit after 2 minutes without commands; session limit 4; tabs per session 4;
  all commands are serialized by one `SemaphoreSlim` gate in `BrowserSessions`.

### 1.5 Design documents and stated constraints

- `docs/decisions/ADR-017-host-managed-browser.md`: Host manages the interactive worker on
  its own machine; Desktop and Web share the AI.Web panel; exclusive control is requested
  through the Host; credentials are isolated per branch fork; no fallback engine.
- `docs/44-browser-design.md`:
  - "User journey" (line ~7): sign-in by the user, then explicit resume.
  - "Exclusive control" (lines 31-33): one lease per session with increasing generation;
    viewers read-only; pause cancels queued actions; take control revokes the agent lease;
    require explicit resume and fresh inspection; disconnected controller leaves the session
    paused; never retry an ambiguous submit; private takeover suppresses agent reads,
    recording and other viewers until resume.
  - "Permissions and privacy" (lines 93-97): always-allow policy for browsing; strip
    credentials/queries/fragments from durable records; suppress secrets in status, results,
    logs, screenshots and diagnostics; "during private entry stop capture to all but the
    controlling user, disable evidence and discard queued frames; require a fresh safe frame
    before resuming".
  - "Decision status" (lines 99-101): exclusive mouse/keyboard takeover and persistent branch
    profiles are part of the agreed first full version.
- `docs/45-browser-plan.md`: stage 4 "Agent interaction and user takeover" (line ~40) and its
  exit criterion (line ~44): an agent can complete a form, request manual sign-in and continue
  with refreshed state; sensitive content absent from all artifacts, other viewers and model
  output. End-to-end story (line ~49): take control, enter a secret, resume, attach a safe
  failure screenshot.
- `docs/43-browser-feasibility.md`: engine notes. WebView2/CDP and Linux hidden-window
  input are feasible in the tested configurations; reliability of an invisible interactive
  browser is still conditional on platform and state (visible, covered, unfocused, minimized,
  hidden). macOS is not supported.
- `docs/analysis/browser-skills-and-tools-2026-12-21.md` section 2.1 and section 4 list
  current tool limits (references one-use, snapshot masking, 4096-char read, etc.). Some of
  those limits have since changed in `49bbc402`; re-check against code before relying on them.
- `docs/06-security.md` for the project's general security rules and `docs/30-dependency-injection.md`
  for Pure.DI registration conventions. Web UI style changes must follow `docs/33-styles-and-palette.md`.

## 2. Gaps between the design and the code (facts, not solutions)

1. No trigger: the agent has no tool or structured result that asks for manual control or
   reports that it is waiting for the user.
2. No user channel: `AgentBrowserEndpoints` rejects `take`, `resume`, `detach`, `close`,
   navigation, typing and pointer commands for ordinary clients; the smoke exception is
   limited to loopback + environment `BrowserSmoke`.
3. No UI: `BrowserPanel.razor` has no control state, buttons, address bar or input forwarding;
   it discards the panel when a frame is paused and never sends a lease.
4. No trustworthy user input path: the worker is hidden and has no user-facing input command
   set (no modifiers, hover, IME/paste, focus); its window is cloaked and off-screen, so
   "typing directly into the worker window" is not something the current worker setup
   supports without change, and hidden-window input was qualified only in specific Linux and
   Windows configurations.
5. Partial private state: `Paused` + `Lease` + `HasInput` exist, but `frame` while a lease is
   held is still served by the worker, and there is no separate "private entry" state that
   hides frames from other viewers or suppresses all capture; `status` returns an empty
   result while a lease is held, so other observers cannot even see "paused for manual
   control" state.
6. No structured waiting flow: while paused the agent gets an error text; what the agent
   should do next (end its turn, wait, ask the user, stop) is not defined anywhere.
7. Lease lifetime is 30 s of inactivity; there is no heartbeat from a UI controller. A user
   who reads a login page for 30 s loses the lease; the session stays paused until the user
   takes control again. Whether that is acceptable for manual sign-in has not been decided.
8. `take` requires an existing worker session (a session is created only by `open`); there is
   no way for the user to start a session for a branch that the agent has not opened.

## 3. Places to look (map)

| Area | File | What is there |
|---|---|---|
| Contract | `src/AI.Contracts/BrowserCommand.cs` | `BrowserCommand`, `BrowserResult`, `BrowserActivity`, `BrowserCapabilities` records |
| Service boundary | `src/AI.Application/IBrowserSessions.cs` | `Available`, `SetHostPorts`, `FinishTurnAsync`, `DeleteAsync`, `ExecuteAsync(..., bool agent, ...)` |
| Session state machine | `src/AI.Infrastructure/Storage/BrowserSessions.cs` | pause/lease/`take`/`detach`/`resume`/`close`, `status`/`frame`/`activity`, worker launch, journal, `BranchDirectory`, `FinishTurnAsync`, `DeleteAsync` |
| HTTP endpoint | `src/AI.Server/Hosting/Endpoints/AgentBrowserEndpoints.cs` | allowlist and `The browser is view-only.` |
| DI and tools | `src/AI.Server/Composition.cs`, `src/AI.Tools/App/BrowserTool.cs` | nine tool bindings, tool argument mapping, JSON reply shape |
| Tool catalog/policy | `src/AI.Contracts/Settings/AppMcpServer.cs`, `src/AI.Contracts/Settings/ToolDefaultDecision.cs`, `src/AI.Contracts/Tools/AppBrowserPresentationAdapter.cs`, `src/AI.Application/Search/ToolConcepts.cs` | browser tool set, default `Allow`, labels, search concepts, legacy shared schema-hash matching |
| Worker process | `src/AI.Browser/Program.cs`, `Protocol.cs`, `Protocol.Elements.cs`, `Protocol.Restrictions.cs`, `ElementScripts.cs`, `BrowserNetwork.cs` | concealed window, navigation policy, command dispatch, DOM actions, restrictions, masking, network proxy |
| Linux input | `src/AI.Browser/GtkBrowser.cs`, `GtkInput.cs`, `WpeBrowser.cs` | engine-specific input/frame paths |
| Web UI | `src/AI.Web/Components/BrowserPanel.razor`, `BrowserPanelToggle.razor`, `Pages/Home.razor`, `wwwroot/js/browserPointer.js`, `wwwroot/css/app.css` (`.browser-*`) | observation-only panel, cursor overlay, layout |
| Smoke fixture | `build/BrowserSmoke.ps1`, `build/BrowserGtkSmoke.py` | lease/take/resume flow over HTTP in `BrowserSmoke` environment |
| Tests | `tests/AI.Server.Tests/Infrastructure/Tools/AppToolTests.cs`, `tests/AI.Web.Tests/Components/BrowserTurnCardRenderingTests.cs`, `tests/AI.Server.Tests/Infrastructure/Storage/BrowserTurnTests.cs` | nine-tool contract and privacy of control tokens, card rendering, turn snapshot storage |
| Docs | `docs/decisions/ADR-017-host-managed-browser.md`, `docs/44-browser-design.md`, `docs/45-browser-plan.md`, `docs/43-browser-feasibility.md`, `docs/27-skills.md`, `docs/33-styles-and-palette.md`, `docs/30-dependency-injection.md` | design, plan, feasibility, skill catalog, styling, DI |

Git notes: current uncommitted change is only `src/AI.Web/Pages/Home.razor` (user's work,
preserve it). Latest history around the browser: `49bbc402` (browser skills and extended
browser tools), `65de579e` (panel toggle), `f2f242a0` (read-only panel), `c10ca96a` (earlier
interactive drawer), `6512cedf` (endpoint moved to view-only), `5c550d97` (manual takeover
paused on disconnect and fresh inspection), `c0644f10` (browser enabled by default).

## 4. Decisions the implementing model or the user has to make

These are open; nothing below is recommended here.

1. **User input mechanism.** Options visible from the code: (a) forward pointer/keyboard/
   text commands from AI.Web through the Host to the hidden worker; (b) bring up the worker
   window on the Host machine's desktop for manual sign-in and hide it again; (c) both, per
   capability. Each affects Windows WebView2, Linux GTK/X11 and WPE/Wayland differently, and
   the browser may run on a Host that is remote from the Web client.
2. **Trigger and agent protocol.** Whether the agent gets a tool/action to request manual
   input, whether the user can take control unprompted, what a paused tool call should return
   and whether the turn should stop, wait or ask the user. Adding or changing a tool touches
   `AppMcpServer.BrowserTools`, default policy, schema-hash matching, presentation adapter,
   tool concepts, `docs/27-skills.md`, built-in skills that mention browser tools, and
   tests that count nine browser tools. Check whether a new schema changes saved tool
   overrides (`schemaHash` in user settings) before choosing.
3. **Who may take control.** Only the local Desktop/Host? A paired public Web client? Which
   branch/chat membership check applies, and what happens with several viewers of the same
   session (design says viewers are read-only). Look at how the current endpoint authenticates
   and scopes requests before widening its allowlist.
4. **Private-entry semantics.** Which actions count as private (typing only, a focus on a
   password field, or an explicit "private entry" mode); whether frames stop for other
   viewers and for the agent while a lease is held; how `HasInput` and evidence restrictions
   interact; whether the user's typed text can appear in any log, journal, status, tool
   result, screenshot or live frame. The design's "private takeover" paragraph is more
   demanding than the current state.
5. **Resume semantics.** Explicit resume only, or automatic after a page submits; whether
   resume is always available or requires the user to confirm; whether the fresh
   `browser_inspect` requirement stays mandatory for the agent and whether the agent's next
   action after resume is its own decision.
6. **Lease lifetime and disconnect.** Whether 30 s is kept, extended by a heartbeat, or
   changed; what happen on panel close, page reload, browser crash, Host restart and branch
   switch. The old `BrowserPanel` prototype sent `detach` on dispose; the current one has no
   lease at all.
7. **Input completeness needed for a real sign-in.** Current worker commands do not send
   mouse move/hover, modifiers, paste, IME or arbitrary special keys, and there is no address
   bar or tab control in the panel. Decide the minimum set needed for "user enters login and
   password" versus "user browses the page freely", keeping in mind the 15 s Host command
   deadline in `BrowserSessions` and the serialized command gate.
8. **Persistence and profile.** Each branch has its own persistent profile directory under
   `<storage>/browser/<hash>/profile`. A login done during manual control lives in that
   branch profile only (and is not shared with the user's own browser or sibling/child
   branches unless the fork logic copies it, which the current `ForkAsync` explicitly does
   not do for credentials). Confirm this matches the expected user experience.
9. **Scope boundary.** A minimal end-to-end path (agent asks, user types credentials, user
   resumes, agent inspects and continues) versus the full design paragraphs (virtual cursor,
   ownership transfer, private mode, other viewers, capability matrix). The implementing
   model should state what is in and out of scope and why.

## 5. Suggested verification points (for the implementer to confirm or replace)

- The user can enter a login/password into the built-in browser during an active agent turn
  and the agent can continue with fresh inspected state on both Windows WebView2 and Linux
  (GTK X11 and WPE if claimed).
- No secret appears in the model context (tool result, history), journal, logs, status text,
  evidence snapshot, live frame sent to another viewer, or `turns/` snapshot.
- While the user controls the browser, the agent's actions are refused and do not run; after
  resume, the agent must `browser_inspect` first.
- Observable state for other viewers does not leak typed content or leave them with a broken
  panel (currently `status` returns empty while a lease is held and the panel hides on
  `Paused`).
- Lease expiry, `detach`, panel close, browser worker exit and Host restart leave a
  predictable state (paused, resumable, or closed) and never replay a submitted action.
- Regression checks for the observation-only mode, existing nine tools, `BrowserSmoke.ps1`,
  the `BrowserSmoke` loopback exception, the tool policy/default behaviour, dark/light and
  non-blue-accent styling if UI changes, and existing tests listed in section 3.

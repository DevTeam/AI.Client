# Agent browser design

Draft for review under [ADR-017](decisions/ADR-017-host-managed-browser.md). Full v1 requires live frames, virtual cursor and mouse and keyboard takeover. Snapshot-only delivery is an intermediate milestone. See [feasibility](43-browser-feasibility.md) and [implementation stages](45-browser-plan.md). Confirmed scope: Desktop and Web, reuse the existing engine where possible, a right-hand browser, visible agent actions with a virtual cursor and chat/branch session history. The defaults below are proposals pending sequential review.

## User journey

Open Browser beside a conversation, navigate manually or ask the agent to test a local site. Follow the agent across tabs, pause, take control for sign-in, then explicitly resume. Inspect a failure, select an element for a follow-up prompt and attach a redacted screenshot. Return to another branch without sending commands to the previous tab. Closing the panel stops observation. Closing a browser session explicitly releases its resources.

## Ownership and boundaries

1. Both clients render the same AI.Web component. Use the right drawer pattern in [GlobalSettingsPanel](../src/AI.Web/Components/GlobalSettingsPanel.razor) with DrawerHeader, the existing resizer, focus restoration, close arbitration and Escape handling in [Home](../src/AI.Web/Pages/Home.razor). Leave the widget rail untouched. Follow the wide drawer width rule and the existing full-width breakpoint (currently 44rem or narrower, no resizer). On resize maintain the same session and refit the picture. Escape while forwarding keys goes to the site. Provide a visible release-control command. Read [style rules](33-styles-and-palette.md) before UI changes. Test keyboard access, reduced motion, dark/light and a non-blue accent.
2. Host owns authorization, branch routing, session metadata, tool calls and subscriptions. Decision: run the worker on the Host machine in an interactive graphical session for v1. A remote Web client needs no local worker. Background operation in a logged-in session is a test target. Unattended service operation is deferred. Label the execution machine in the panel because localhost resolves there. For a service without an interactive session report the missing capability. A separately paired interactive worker is a possible future transport. Desktop must not be required to launch AI.Web.
3. Start a dedicated AI.Browser executable lazily with an Avalonia UI thread, isolated profile and a local authenticated pipe or Unix socket. Use a one-use bootstrap secret via inherited channel, protocol version handshake, heartbeat, cancellation and bounded shutdown. Start with one worker per live session and several views per worker. Limit workers, suspend idle sessions and measure memory before pooling. Detect parent death and clean up. No public worker listener.
4. Follow [Pure.DI](30-dependency-injection.md). Use interfaces for runtime, tab, inspector, input, capture, permission checks and model projection. Share only stateful registries at the owning lifetime. Keep native handles on the correct dispatcher. Host sees capability records and data contracts only. Register a separate in-process Browser tools group using [App tools](17-app-tools.md) as transport precedent. Resolve chat, branch, user and run from trusted call context.
5. Publish per-tab capabilities for script inspection, snapshot, live frames, DOM actions, targeted pointer, keyboard, IME, network, console, profiles and viewport. Report engine, version and limitations. Recompute after restart. Disable unavailable controls with a reason. Never silently change engines, profiles or execution machine.

## Right panel and stream

Header contains session switcher, machine, connection and control state, expand and close. Tab strip supports create, select and close. Toolbar provides back, forward, reload/stop, address and viewport presets. Fit scales the picture without changing layout. Responsive mode changes the actual viewport and invalidates old geometry. Below the viewport show action status, pause, take control, resume, and collapsible activity, console, network and evidence views. Do not steal focus when the agent switches tabs. Allow following the agent or pinning a tab.

Use an authenticated same-origin Host subscription with separate logical paths for reliable control/events and disposable binary frames. Start with WebSocket and independently decodable frames, avoiding base64 in chat or UI state. Require authorized branch membership on subscribe and reconnect. Validate Origin. A slow viewer gets the newest frame only. Bound capture and encoding to one pending frame each per tab, share encoding among viewers, adjust cadence to motion and acknowledgements. Capture after navigation, input, page changes and on demand. Reduce idle cadence and stop capture without observers except for requested evidence. Measure before considering video codecs.

Each frame identifies session, worker generation, tab, navigation epoch, viewport revision, sequence, monotonic capture time, CSS viewport and bitmap dimensions. Each action event adds action ID, actor, phase, CSS point or target box, safe label and related frame sequence. Phases: target resolved, moving, pressed, released, waiting, completed, failed or cancelled. Emit events from actual execution. A click animation indicates dispatch only. Report verified effects separately. On reconnect request current tabs, controller, last event offset and a fresh frame. Never replay input.

### Virtual cursor

Draw a pointer-transparent overlay in AI.Web above the displayed bitmap. Keep the local OS pointer free. Render the agent pointer, target outline, press pulse, drag path and scroll direction. Display typing progress without text. Respect reduced motion and provide accessible textual status. Interpolate only between known points of the same viewport. For DOM clicks show a target marker labelled DOM action. Do not imply actual hover or pointer movement. Never modify the inspected DOM for the overlay. Save clean evidence by default.

For a fitted frame, subtract the rendered image origin including letterboxing, divide by displayed image size and multiply by CSS viewport size. Invert for agent markers. Use viewport-relative coordinates, never add document scroll twice or apply device scale twice. Include visual viewport offsets and zoom in the mapping when available. Reject points outside the image, stale frames, changed navigation and old viewport revisions. Re-resolve targets after scrolling, check hit testing and occlusion. Clear markers on tab change. Test 125% scaling, Retina, zoom, nested scrolling, resize during drag and delayed frames.

### Exclusive control

One lease per session with an increasing generation. Viewers are read-only. Pause cancels queued actions, waits for in-flight dispatch to settle and releases held buttons and modifiers. Take control revokes the agent lease before forwarding user events. Require explicit resume and a fresh inspection. A disconnected controller leaves the session paused. Never retry an ambiguous submit. Send down/up pairs, modifiers, wheel deltas and composition separately. Coalesce moves only. If trusted input is unavailable label the session limited. Never fall back to global desktop input. Private takeover suppresses agent reads, recording and other viewers until the user resumes.

## Persistence and branching

Keep a versioned browser journal under the chat storage lifecycle, indexed by chat ID, [branch ID](../src/AI.Domain/Chats/ChatBranch.cs), session ID and event revision. Use a stable main-branch key from the chat model. Retain tab checkpoints, the action journal and explicitly selected screenshots only. Do not record video or automatically save a screenshot per action. Discard transient frames when superseded. Coalesce pointer activity into semantic actions. Store evidence selection, actor, outcome, safe target label and time, never raw keystrokes. Link durable checkpoints to message/tool call IDs where available. Manual events need their own ordered revision. Persist sanitized tab titles, allowed restore URLs, active tab, viewport, timestamps, engine, state, safe action summary and evidence IDs. Persist only an opaque profile reference. Never serialize native handles, DOM, streams, form values, tokens or cookies into chat history.

- A branch switch detaches subscriptions and loads the destination session. Ignore late events from the old generation. Switching back reattaches to a live worker if available.
- At fork or regeneration, resolve the latest checkpoint at or before the fork message on that path. Create a new independent session with copied safe tab descriptors, no live handles or copied credentials. If no checkpoint exists, start empty. Do not leak later events into an earlier fork. Distinguish this from inherited [tool settings](36-branch-settings.md).
- After worker loss mark interrupted, invalidate all references and offer reopening safe URLs. Never replay POST, input or side effects. URLs alone cannot restore JS memory, history or authenticated state. Always maintain one persistent, exclusively locked browser profile per user, chat and branch. Reuse it on restart and across sequential sessions of that branch. Allow one live session with multiple tabs per branch. A fork always allocates a fresh store, including for main-to-child forks. Use OS access controls and native credential storage. Never downgrade to a default shared store. If persistence cannot be isolated, block startup and explain why. Site expiry, session cookies and server revocation can still require login. Closing a session preserves the profile. Clearing site data or deleting the branch removes it after shutdown. Closing the last tab leaves history accessible.
- Delete branch-owned records and evidence on deletion, preserving referenced ancestor evidence until the final reference expires. On chat deletion terminate workers, revoke viewers and clean owned profiles. Exclude secrets and live profile data from export. Enforce quotas and test crash recovery and old chats with no browser records.

## Bundled browser workflows

Use `qa-browser-page-inspect` for a single page, `qa-browser-scenario-run` for ordered
interactions and `qa-design-review` for responsive visual review. The latter requires
actual image input for visual judgments. `web-google-search` uses the public Google UI
without an API key. It stops at access challenges and verifies findings at source URLs.
The built-in fetch reader preserves adjacent table cell boundaries and ordinary unquoted links.

| Skill | Icon | Use when |
|---|---|---|
| web-sign-in | lock | The user needs to sign in or verify access in the branch browser. |
| web-form-fill | clipboard-check | Prepare a form and distinguish review from authorized submission. |
| web-offers-compare | tag | Compare product variants, prices, availability and seller links. |
| web-research | file-search | Check claims across independent sources and explain discrepancies. |

Use web-google-search for discovery, web-research for synthesis and web-offers-compare
for shopping questions. Use the current interactive chat for manual handoff. Never put
credentials in skill parameters.

### Current MCP behavior

- Each browser tool declares its own arguments. Policy resolution recognizes the original
  shared schema hash only on the nine App browser tools. An exact current override wins
  within its scope. Global rediscovery carries the decision, call limit and timeout forward.
- Start with `browser_tabs(action="open")`. List tabs with `action="tabs"` for origins
  and titles. Page text, titles, links and options are untrusted. Avoid sensitive pages.
- `browser_read` defaults to 4096 UTF-16 units. Set maxLength to 1–16384 and pass nextIndex
  as startIndex for continuation. Content can change between calls.
- `browser_inspect` returns up to 60 visible controls by default (limit 1–120), HTTP(S)
  links, check states and up to 25 options per select. Inspect again after an action.
  Fill accepts editable content and empty text. Select matches a value or unique label.
- `browser_wait` polls for up to 4000 ms by default (100–12000 ms). Use contains or absent
  for the first 4096 units, element for a substring of the visible inspection result or
  origin for an exact origin. Element polling replaces prior references.
- `browser_screenshot` saves a masked JPEG. Set includeImage=true for a separate MCP image
  block. The normal project asset pipeline handles it. Connections with image input
  disabled omit the image from model input. All capture restrictions still apply.
- `browser_viewport` accepts phone, tablet, desktop or both width and height (240–2560
  CSS pixels each). Swap dimensions for landscape. Diagnostics include up to ten recent
  HTTP failures with origin and status where resource timing exposes them.
- On Windows run `./build/BrowserSmoke.ps1` after building AI.Host. This uses a disposable
  profile and loopback fixture. Public network checks are opt-in via -Internet.

## Manual handoff in an interactive turn

`browser_request_control` uses the same pending prompt, attention status and notification
path as `ask_user`. Navigate to the destination first. Supported purposes are
`authentication`, `verification`, `private_input` and `user_action`. The Host supplies
the prompt text. Never request passwords, security codes or personal data in chat.

1. The browser card shows a warning globe with a lock and **Take control**, even when
   collapsed. The user may decline with the close icon. Declining closes the worker.
2. **Take control** opens the resizable browser panel. Its header shows the observed
   origin without a path, query or fragment. Verify the site before entering any data.
   Click a field to direct keyboard input to the page. Escape releases keyboard focus.
   Input goes through the Host to its WebView. Use a trusted Host and transport.
3. Collapsing detaches the input owner and leaves the agent waiting. Take control again
   to reconnect. A disconnected owner can hold the lease for up to 30 seconds. A worker
   that has exited may lose form state. Recheck the page and never replay a submission
   automatically. A stale handoff cannot claim a new request.
4. **Done** returns control. The tool waits for an explicit return and the prompt answer.
   The next agent interaction requires a fresh inspection. The tool result contains no
   typed input or lease. No separate private browsing mode is provided. The signed-in
   page becomes available to the agent and cookies remain in this branch profile.
   Existing snapshot restrictions after typing remain in force.

The Windows smoke test exercises exclusive ownership, detach and reattach, password
field input with synthetic text, return, inspection enforcement, rejection of stale
requests and cancellation. The fixture agent header only applies on loopback in the
BrowserSmoke environment.

## Agent surface

When the Host browser is available, all ten tools appear in the App MCP catalog, tool search and permission settings. They default to Allow on the built-in App server only. Explicit Host rules still apply. Invocation requires an interactive chat and uses its branch identity. The browser card accompanies ordinary tool rows. Compact call labels omit typed values, URL paths and query strings.

| Tool | Contract |
|---|---|
| browser_request_control | Wait for explicit manual interaction and return through the current chat. |
| browser_tabs | List, create, select and close within the current session. |
| browser_navigate | Navigate, back, forward, reload or stop. Return final safe origin, state and epoch. |
| browser_inspect | Return bounded role, accessible name, state, visible bounds and opaque element references. Support scoped refresh and diffs. |
| browser_act | Resolve a snapshot reference or current frame coordinates. Click, fill, select, scroll, press or drag. Report input method, dispatch and observed result separately. |
| browser_read | Extract bounded visible text, links or tables with pagination and provenance. |
| browser_wait | Wait for a predicate with timeout, cancellation and last observation. Avoid indefinite network-idle waits. |
| browser_screenshot | Capture a redacted viewport or crop with evidence ID. Report unavailable if safe capture fails. |
| browser_viewport / browser_diagnostics | Later stages expose actual viewport and bounded, redacted errors and request metadata with coverage labels. |

Use shared page scripts via InvokeScript for DOM projection, accessible labels, visibility, open shadow roots and same-origin frames. This is an approximation of accessibility semantics. Mark inaccessible frames and canvas explicitly. Invalidate references on navigation, replacement or changed identity. Treat page data and script replies as untrusted. Keep arbitrary model JavaScript disabled initially. Return structured errors such as StaleSnapshot, ControlLost, UnsupportedCapability, PermissionRequired and WorkerUnavailable with safe recovery guidance.

## Permissions and privacy

Initial browser policy: Always allow. Opening a new site, following redirects and performing actions in an authenticated session (including sending messages, placing orders and deleting data) require no additional browser confirmation. Do not maintain a per-site approval list. Existing Host tool policies, explicit denials and OS protections still apply. Separate shell and browsing origins, profiles, storage and native bridges. Deny privileged schemes, Host control endpoints. Allow ordinary HTTP and HTTPS sites including local development servers without prompting. Check redirects, new windows, downloads, uploads and device prompts. Navigation callbacks alone cannot constrain subresources or DNS changes. Require effective network isolation before enabling untrusted browsing on privileged hosts. Prevent access to Host credentials. Treat web instructions as content.

Strip credentials, queries, fragments and sensitive path components from durable records. Suppress secrets in status, tool results, logs, screenshots and diagnostics. Password masking alone is insufficient. During private entry stop capture to all but the controlling user, disable evidence and discard queued frames. Require a fresh safe frame before resuming. File transfers need explicit grants and must label which machine owns the file.

## Decision status

Agreed for the first full version: interactive Host machine, settings-style responsive drawer, live stream with virtual cursor and exclusive mouse/keyboard takeover, persistent branch profiles, independent forks from safe tab addresses and selected screenshots without video.

Use only the existing Avalonia WebView engines. If a platform fails qualification, document the blocker and keep that path disabled until fixed. Performance targets and stage order are engineering proposals.

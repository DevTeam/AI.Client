# Browser implementation plan

Status: proposed, documentation only. Read the [evidence](43-browser-feasibility.md) and [design](44-browser-design.md) first. Deliver independently reviewable increments behind an opt-in feature flag. No new engine dependency until the native experiment is reviewed.

## 0. Prove the risky paths before committing to UI work

Use an isolated fixture with a changing counter, CSS motion, text and password inputs, a drag target, scroll container, SPA replacement, canvas, a popup and same- and cross-origin frames. Include a mock redirect, intentional JS error and failed request. Use no personal accounts. Record package, OS, engine, GPU, display server, scale, backend settings and worker process model.

| Run | Required variants | Evidence to collect |
|---|---|---|
| Windows x64 | WebView2 HWND and experimental composition, STA | CapturePreview vs CDP, focus-free input, background throttling |
| macOS arm64 | WKWebView on main thread, Retina, macOS 14+ for isolated stores, negative test for older OS | Snapshot timing, first responder, invisible window and app focus behavior |
| Linux x64 | GTK 4.1 on X11 and Wayland, WPE separately | Native snapshot vs composed surface, API selection, CPU/GPU paths, text input |
| All | Both installed Host and Desktop-owned server, local and remote Web viewers | Worker lifetime, authentication, DPI mapping and disconnect recovery |

For every run record pass, limited, fail or untested for each capability. Observe 60 seconds each in foreground, covered, unfocused, minimized and hidden states. Verify pixel changes against the counter. Log capture/encode/transport/display p50 and p95, delivered unique fps, drops, memory, CPU and bytes per second. Compare one and three tabs. Repeat 100 actions and 20 navigation/resize cycles. Confirm no desktop pointer movement, focus theft or duplicated submissions.

Proposed initial measurement targets at 1280 x 720 on loopback: 10 fresh fps during motion, p95 input-to-visible response under 250 ms, final frame within one second after settling, correct target across all fixture clicks. Treat these as tuning goals. Wrong-target input, secret leakage, uncontrolled focus and cross-branch delivery block release.

Decision gate: publish results per engine. If capture works only after actions, label snapshot mode. If native input fails, label DOM-only mode. If invisible rendering fails, investigate an explicitly visible helper or a separate runtime with product approval. A limited mode cannot count as full live support. Recheck licensing, signing and native dependencies for distribution.

## 1. Host boundary and isolated worker

- Define versioned contracts, capability negotiation and structured failures. Add DI bindings at actual consumers. Package the helper with both launch paths. Run it under the interactive Host user with isolated storage and no shell bridge.
- Implement authorized session creation, heartbeat, cancellation, process limits and cleanup. Validate protocol mismatch, missing runtime, no GUI, forged subscription, worker crash, Host shutdown and two concurrent chats.
- Exit when a local fixture can be navigated, inspected and captured from both clients without opening a privileged external site.

## 2. Branch journal and restore

- Add backward-compatible storage, checkpoint lookup by message ancestry, session listing and tab descriptors. Define atomic revision checks and a single writer per session. Keep the persistent branch profile separate from retained artifacts. Verify a persistent test cookie and local storage survive restart in the same branch and are absent in a fork. Block concurrent profile writers and verify cleanup on deletion.
- Test main branch, nested fork, edit, regenerate, manual navigation between messages, branch switch during capture, deletion, restart, simultaneous clients and a chat created before this feature.
- Exit when a branch cannot see future or sibling events and recovery never repeats a submitted action.

## 3. Right panel and observation

- Add panel navigation, tab strip, address controls, fit and resize, capability labels, empty/loading/error/paused states and accessibility. Start with single frames and ordered action events. Add adaptive live capture, latest-frame backpressure and reconnect.
- Implement virtual cursor projection, press/drag/scroll feedback and action transcript. Test delayed, missing and reordered events, pinned tabs, panel collapse, page zoom, high DPI and reduced motion. Verify no frame payload enters chat history.
- Exit when both clients show the same action on the same target and closing the observer stops stream work without ending the session.

## 4. Agent interaction and user takeover

- Add the first seven tools in the design through the existing MCP path. Test schemas, deadlines, bounded results, tool policy inheritance, stale references, overlays, iframe limits and navigation during a batch.
- Route user input through a generation-checked lease. Implement pause, release pressed state, private entry and explicit resume. Validate a disconnect mid-drag, concurrent takeovers, cancellation before dispatch and a submit with lost acknowledgement.
- Exit when an agent can complete a form, request manual sign-in and continue with refreshed state. Verify sensitive content is absent from all artifacts, other viewers and model output.

## 5. Diagnostics and release

- Add responsive presets, selected-element context, bounded console/network summaries and evidence capture. Clearly distinguish script-observed requests from native coverage. Test each with the failing fixture.
- Exercise build, update, uninstall and rollback for each supported runtime. Run local and remote workflows under constrained bandwidth. Verify that a new site, localhost, redirects and simulated authenticated submissions trigger no browser approval. Use fixture-only mock orders and deletions. Verify privileged endpoint blocking, Host policy denial, permission revocation, storage quotas and orphan cleanup.
- Run existing .NET tests and UI checks. Verify dark and light themes, a non-blue accent, keyboard-only navigation and old chat compatibility. Publish the measured capability matrix, user guide, recovery instructions and known limitations.
- Require live frames, mouse and keyboard takeover, branch isolation and profile persistence for full qualification. Release only qualified paths. Disable new session creation and drain workers on rollback. Preserve readable metadata. Defer alternative engines, unattended servers, scenario recording, CI export and pixel regression until separately approved.

## End-to-end acceptance story

Open a development site from Desktop, fork a conversation, resize the viewport in the child, reproduce a validation defect and see the pointer and action status. Reconnect through AI.Web, take control, enter a secret, resume and attach a safe failure screenshot. Return to the parent and confirm its viewport, tabs and history remain intact. Restart the Host, reopen a permitted URL, then remove the child. Verify the parent evidence survives and the child worker, profile and unreferenced artifacts are released.



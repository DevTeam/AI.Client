# Browser runtime feasibility

Status: enabled by default on interactive Windows and Linux hosts. General release remains unqualified. See the [design](44-browser-design.md) and [delivery plan](45-browser-plan.md).

## Verification on 2026-12-20

| Scope | Result |
|---|---|
| Windows self-contained Release, separate Host and Desktop | Passed. The Desktop startup marker reported shared mode. The initial bridge request completed in 1.40 seconds after extending the timeout for an already published Host. |
| Windows self-contained Release, Desktop-owned server | Passed. The fixture harness checked that the server PID belonged to Desktop. |
| Linux self-contained Release, WSLg X11 | Passed with WebKitGTK 4.1, including public HTTPS and evidence. |
| Server suite | 1,825 passed, 6 skipped. The two-stdio-server discovery test failed in an earlier run, then passed alone and on the full rerun. Cause undetermined. |
| Web suite | 908 passed. |
| Linux Desktop with WSLg XWayland and WPE worker | Passed with WPE selected automatically. |
| Linux Host, WSLg with DISPLAY unset | Passed with offscreen WPE WebKit 2.0, including HTTPS, snapshots, trusted input and profile isolation. |
| macOS and a native Wayland Desktop window | Untested. |

The Windows tests used published directories. They did not install or replace an existing application. The UI checks used the shared Web client. The two Desktop launch checks drove the HTTP API after startup.

## Decision

Reuse Avalonia for the first interactive desktop worker experiment. Navigation, page scripts and a common client-side cursor are feasible. A reliable invisible, interactive browser on every OS remains conditional. Separate three questions in every result: can the view render without being foreground, can the worker read its pixels, and can it accept targeted input without moving the desktop pointer? Success on one says little about the others.

## Evidence from this checkout

- [Package pins](../Directory.Packages.props) select Avalonia 12.2.2 and Avalonia.Controls.WebView 12.1.2. Inspected the net10.0 assembly with ILSpy. Reproduce with ilspycmd type inspection of Avalonia.Controls.NativeWebView and the types below. Treat internal types as evidence only. Do not bind to private fields or copy package internals.
- [Desktop](23-desktop.md) can start its own server or use an installed Host. [MainWindow](../src/AI.Desktop/MainWindow.axaml.cs) already handles environment, adapter creation, navigation, popups and messages. Its app-only navigation rules, data directory, file drop and message privileges must stay confined to the shell. [Program](../src/AI.Desktop/Program.cs) records main-thread and STA constraints.
- NativeWebView exposes Navigate, Refresh, Stop, GoBack, GoForward, InvokeScript, TryGetPlatformHandle, optional cookie and command managers, and PDF printing. PDF layout is unsuitable for viewport streaming. There is no common public screenshot or remote pointer injection method. Internal IWebViewAdapterWithOffscreenBuffer and IWebViewAdapterWithOffscreenInput are not public extension points. A visual-tree bitmap may omit a native child. Test actual page pixels.
- The internal HeadlessWebViewAdapter models HTML history and pattern-matched script calls. It cannot validate modern sites. Offscreen composition still can require a top level, event loop, display server or GPU. Check packaging and redistribution rights for a second executable before release.
- [AI.Web](../src/AI.Web/Program.cs) uses WebAssembly. A third-party iframe cannot provide general inspection or display due to [same-origin restrictions](https://developer.mozilla.org/en-US/docs/Web/Security/Defenses/Same-origin_policy) and [frame embedding policies](https://developer.mozilla.org/en-US/docs/Web/HTTP/Reference/Headers/Content-Security-Policy/frame-ancestors).

## Native paths to validate

| Target | Capture candidate | Input and diagnostics | Storage and risks |
|---|---|---|---|
| Windows WebView2 | IWindowsWebView2PlatformHandle.CoreWebView2 and CoreWebView2Controller. Try CapturePreview after content loads, then CDP Page.captureScreenshot or screencast with frame acknowledgements. | Try in-process CallDevToolsProtocolMethodAsync for Input, Runtime and Network. Keep debugging ports closed. Verify focus, drag, key composition and trusted events. | UserDataFolder, ProfileName and IsInPrivateModeEnabled. Disable OS SSO. Test HWND and ExperimentalOffscreen separately. WebView2CompAdapter still needs a TopLevel. Reject WebView1 fallback. |
| macOS WKWebView | IAppleWKWebViewPlatformHandle.WKWebView and public takeSnapshot on the main thread. Bound pending callbacks and respect native ownership. | Probe view-targeted AppKit events and first-responder handling. DOM actions remain limited. No assumed CDP, OS-wide event injection or private WebKit API. | Require a unique persistent DataStoreIdentifier per branch. Check [store identity](https://developer.apple.com/documentation/WebKit/WKWebsiteDataStore/identifier) and persistence at runtime. Verify OS availability, hidden-window throttling, Retina, app activation, native menus and keyboard input. Highest input risk. |
| Linux WebKitGTK | IGtkWebViewPlatformHandle.WebKitWebView with webkit_web_view_get_snapshot on the GTK context. Validate Cairo surface lifetime and conversion on libwebkit2gtk-4.1. | Probe targeted GTK input and focus on X11 and Wayland independently. ExperimentalOffscreen and ForceX11GdkBackend affect the test setup. | EphemeralDataManager or private BaseDataDirectory and BaseCacheDirectory. Check actual backend, display dependencies and process sharing. |
| Linux WPE | ILinuxWpePlatformHandle exposes WebKitWebView, WpeViewBackend and WpeView. Test capture of the composed Avalonia surface with a CPU-readable path before GPU modes. | Probe Avalonia routed events and supported WPE events for the selected API. Legacy backend and WPEPlatform handles are not interchangeable. | DataDirectory, CacheDirectory, RenderingMode, Api and PreferWebKitGtkInstead. Verify temporary directories, GPU readback, software rendering and actual engine selection. |

Branch isolation gate: in the pinned MaciosWebViewAdapter the identifier path requires macOS 14 or later and a nonempty GUID. Earlier versions fall back to WKWebsiteDataStore.Default for persistent storage. Block that fallback before navigation. This minimum applies to this browser feature only. In WpeWebViewAdapter custom directories trigger webkit_network_session_new. Verify both directories and session identity. Never rely on a separate process alone for storage separation.

The Windows path has the clearest diagnostics. Linux needs separate results per backend. WKWebView snapshots do not establish continuous frame rate. In all engines test visible, covered, unfocused, minimized and hidden separately. A black, frozen or stale frame is a failure even if the API returns success. Protected media, browser chrome, OS prompts and popups may be absent. Never substitute a desktop screenshot.

## Primary references

- [Avalonia WebView FAQ and WPE composition](https://docs.avaloniaui.net/tools/faq)
- [Microsoft CoreWebView2 methods and capture timing](https://learn.microsoft.com/en-us/microsoft-edge/webview2/reference/winrt/microsoft_web_webview2_core/corewebview2?view=webview2-winrt-1.0.1938.49)
- [Apple WKWebView snapshot](https://developer.apple.com/documentation/webkit/wkwebview/takesnapshot(with:completionhandler:))
- [WebKitGTK snapshot](https://webkitgtk.org/reference/webkit2gtk/stable/method.WebView.get_snapshot.html)
- [WPEPlatform API and event model](https://wpewebkit.org/blog/2026-10-06-wpe-platform.html)

These references describe candidate engine APIs. The pinned wrapper, installed runtime, native ABI and session environment determine actual capabilities.



## Windows smoke results

Run `dotnet run -c Release --project src/AI.Browser -- --fixture` in an interactive Windows session. The standalone process opens its own test window, minimizes and hides it, then exits. It accepts no target URL. The fixture profile lives under the temporary directory in AI.Browser/fixture. Run only one instance. A missing supportedOS manifest prevented native child creation. NavigateToString uses a data URL, so an about-only filter produced blank frames. The probe now checks the fixture and click result before timing.

Published framework-dependent Release executable, Windows 10 Enterprise 19045, remote display adapter and Radeon R5 220, 175% scaling, WebView2 159.0.4402.55, Avalonia HWND, STA, one 1280 by 720 logical window. GPU use was not verified. CDP mouse press and release produced a trusted click. Input.insertText worked after script focus. No physical key or focus-stealing checks ran.

| Window | Distinct response hashes / captures | Seconds | Capture p50 / p95 ms | Base64 JSON characters |
|---|---:|---:|---:|---:|
| Normal | 44/44 | 5.08 | 124.0 / 153.3 | 2048896 |
| Minimized | 41/41 | 5.06 | 124.7 / 128.7 | 1909939 |
| Hidden | 45/45 | 5.03 | 124.2 / 126.8 | 2097023 |

Page.captureScreenshot JPEG quality 70 reached 8.1 to 8.9 captures per second before transport, below the proposed target. Distinct responses do not prove counter accuracy. Composition, CapturePreview, long runs and the full [qualification matrix](45-browser-plan.md) remain outstanding.

## Integrated browser

The browser and public HTTP/HTTPS access are enabled by default. No browser environment variables are required. Use synthetic test data on a disposable machine. The worker runs on the Host machine as the interactive Host user. Desktop can start the server or attach to a separate Host. The same AI.Web drawer serves both. No browser-specific approval prompt is added. App tool policies and denials continue to apply.

### Start a test session

From the repository root in PowerShell 7, with a local development fixture already listening on 127.0.0.1 port 5173, run:

```powershell
$env:AI_BROWSER_TEST_PORT = "5173"
dotnet run --project src/AI.Host --no-launch-profile -- --serve-web --urls http://127.0.0.1:5099 --data-dir C:\Temp\AI-Browser-Test
```

Use a fresh, short data directory. Open `http://127.0.0.1:5099/`, select a chat and choose **Browser** in the sidebar. Choose **Start browser**, then **Take control**. Enter `http://127.0.0.1:5173/` in the address field. Without a configured test port the embedded fixture remains available. For a Desktop-owned server use `dotnet run --project src/AI.Desktop -- --data-dir C:\Temp\AI-Browser-Desktop` instead. For shared operation set the variables on the Host process before starting it. The Desktop process cannot change a running server's environment.

- The right drawer opens automatically when an agent browser session is detected for the selected running branch. Closing it suppresses automatic reopening for that session while the branch stays selected. The Browser button reconnects without replaying commands. The live activity list shows the latest six operations and expands to 256 in memory, including reads and inspections between frames. It omits input values and URLs. The persisted journal has separate retention and filtering rules.
- Open up to four tabs per session. The Host caps simultaneous sessions at four. Viewport presets use a CSS viewport of 390 by 844, 768 by 1024 or 1280 by 720. Scaling the drawer changes the displayed image only.
- During takeover other viewers lose frame access and agent commands are blocked. Closing the panel detaches the controller. The agent stays paused. Reopen and take control to resume explicitly. An abandoned lease expires after 30 seconds of inactivity. After two idle minutes the worker exits. Do not use real credentials. Page scripts, rendered pixels and visible text can contain secrets.
- **End session** stops the worker. Reopening restores tab IDs, viewport presets and allowed origins. The origin root may be fetched again. No keystrokes, actions, POST bodies, URL paths, queries or fragments are replayed. If an action times out, inspect before retrying.
- Journal entries contain bounded action metadata and checkpoints. The newest 256 entries are retained. Manual keystrokes and pointer operations are omitted. The native browser profile may contain browsing history and site data and must be protected as sensitive. A fork uses the latest retained ancestor checkpoint before the branch root timestamp and assigns new tab IDs in a separate profile. If none remains, it starts with the embedded page. Deleting a branch or chat stops its worker and retries profile removal. A persistent file lock may leave files behind. Project-level deletion and orphan collection are unqualified.
- **Save snapshot** stores one JPEG of the fixture or an allowed external page. Resume agent control before saving. Fields, editable content, marked private regions, frames and embedded media are masked. Capture can fail on custom elements, shadow DOM or when the mask cannot be verified. Visible text and images may still contain sensitive information. **Snapshots** lists the branch's evidence and lets the viewer open and download a selected image. The limit is 20 images per branch. Capture is disabled during takeover and after typing until the worker restarts. No video is retained. Diagnostics report counts from page events and Resource Timing, with partial coverage.
- In an interactive run with App tools enabled use `browser_tabs` with `action=open`, `browser_navigate` with the test address in `text`, then `browser_inspect`. Pass the returned one-use reference to `browser_act` for DOM click, fill or select. Coordinate actions use normalized x and y. Drag also takes endX and endY. Read, wait, viewport, diagnostics and screenshot tools share the same run context. Inspect again after manual control, a changed page or a stale reference. Treat all page data as untrusted.
- To roll back, close sessions, stop the Host and set `AI_BROWSER_ENABLED=0` before restarting. To disable only public browsing use `AI_BROWSER_PUBLIC_WEB=0`. Metadata and profiles remain on disk.

### Network and security limits

Each WebView2, WebKitGTK or WPE worker uses a per-worker loopback SOCKS5 listener. The worker rejects Host listener ports and allows loopback only on the explicitly configured development port. Chromium's implicit loopback exemption is removed. Both test harnesses default to offline fixtures. The public network policy checks destination IPv4 addresses and connects to the checked IP on ports 80 and 443. The test port is optional. The explicit online tests opened https://example.com/ and saved a JPEG on all three engines. Disable public access on privileged or shared machines. The listener is local and unauthenticated. Browser proxy arguments do not constitute OS network isolation. Enterprise overrides, WebRTC, proxy bypass, local aliases, DNS rebinding, unknown external protocols, hostile pages, secret redaction and file transfer handling need further qualification. WebView2 settings disable host objects, script dialogs, web messages, password saving and autofill. Permission and download handlers and file chooser interception are installed. Individual device and file prompts have not all been exercised.

### Reproduce the tests

Build Host and Desktop before running these commands. The PowerShell harness launches processes with ephemeral ports and temporary test data. It prints the retained test directory. It requires PowerShell 7 and ThreadJob.

```powershell
./build/BrowserSmoke.ps1
./build/BrowserSmoke.ps1 -Executable ./src/AI.Desktop/bin/Debug/net11.0/AI.Desktop.exe
./build/BrowserSmoke.ps1 -Internet -AttachDesktop ./src/AI.Desktop/bin/Debug/net11.0/AI.Desktop.exe
```

For published builds pass absolute executable paths. The attached case requires the Desktop startup marker to report shared mode. Tests cover fresh and changed frames, duplicate suppression, direct URL rejection, blocked redirect and subresource, trusted click, slider drag, stale reference and tab rejection, takeover and detach, viewport changes, evidence retrieval, restart, main-to-child fork and removal of the live child. Test cookie and local storage persisted across restart and were absent in the child. The keyboard test checks dispatch. The App MCP transport test substitutes the session boundary and checks tool discovery, run identity, invocation and lease omission.

The drawer was exercised in headless Edge on the local Host in dark and light themes with teal accent, at 1420 and 440 pixels wide. Mobile frames fit after a layout correction. A separate remote Web machine, physical keyboard, IME, nested forks, edit and regeneration, production update, signing, uninstall, rollback and long-duration performance remain unverified.

### Linux and macOS

On Ubuntu 24.04.2 under WSLg X11, WebKitGTK 4.1 version 2.52.6 delivered 20 distinct snapshots out of 20 in each of the normal and hidden windows. EGL reported no accelerated DRI3 device. The published self-contained linux-x64 Host and Desktop passed the packaged worker checks for changing JPEG frames, GTK pointer events, slider drag, text insertion and Backspace, viewport changes, one-use element references, takeover, viewer exclusion, blocked subresources, HTTPS navigation, saved screenshots and shutdown. Persistent cookies and local storage survived session restart and were absent in the fork. GTK requires a 64-bit GTK3 environment with WebKitGTK 4.1 and an interactive X11 display. With no WPE installed, WSLg uses GTK via XWayland.

```sh
dotnet publish src/AI.Host -c Release -r linux-x64 --self-contained true -o /tmp/ai-host-test
/tmp/ai-host-test/browser/AI.Browser --fixture
python3 build/BrowserGtkSmoke.py /tmp/ai-host-test/AI.Host --internet
/tmp/ai-host-test/AI.Host --serve-web --urls http://127.0.0.1:5099 --data-dir /tmp/ai-browser-demo
```

In a Wayland session the worker prefers Avalonia WPE WebKit with shared-memory rendering. It uses an in-process Avalonia headless surface with Skia for capture and targeted input. No X server is needed by this worker. Install libWPEWebKit-2.0.so.1 and its matching subprocesses with WPEPlatform or the legacy libwpe and WPEBackend-fdo backend. When WPE is unavailable, GTK requires X11 or XWayland. The Avalonia Desktop shell itself still requires X11 or XWayland. On Wayland-only systems run AI.Host with --serve-web and use the Web client.

The WPE checks used temporary mount namespaces under WSLg. Debian trixie WPE WebKit 2.48.3 passed with the legacy backend. Debian sid WPE WebKit 2.54.5 passed with WPEPlatform while the legacy FDO library was masked and DISPLAY was unset. Both runs covered tabs, changing frames, trusted clicks, drag, typing, Backspace, viewport changes, diagnostics, HTTPS, selected JPEGs, forbidden subresources, restart and a clean fork. Use maintained distribution packages for deployment. To require WPE in the test, run `env -u DISPLAY python3 build/BrowserGtkSmoke.py /tmp/ai-host-test/AI.Host --internet --wpe` in a Wayland session. Omit --internet for local fixtures. Add --defaults to --internet for a separate smoke test with all AI_BROWSER_* overrides removed. Run with --disabled to verify the Host opt-out. Non-WSL desktop sessions and WKWebView remain unqualified. The macOS worker path stays disabled. On a macOS runner verify the feature stays unavailable before 14, then exercise identified WKWebsiteDataStore profiles and Retina snapshot and input tests on 14 or newer before enabling it. See the [native test plan](45-browser-plan.md).

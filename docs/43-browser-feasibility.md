# Browser runtime feasibility

Status: partial Windows fixture measurements for the [design](44-browser-design.md) and [delivery plan](45-browser-plan.md). See the Windows smoke results below. Recheck this inventory on package upgrades.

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

Page.captureScreenshot JPEG quality 70 reached 8.1 to 8.9 captures per second before transport, below the proposed target. Distinct responses do not prove counter accuracy. The run does not qualify any platform. Composition, CapturePreview, long runs, profile and network isolation, client delivery and the remaining plan matrix are untested. The executable rejects other platforms. For macOS and Linux use the stage 0 matrix in [the plan](45-browser-plan.md) once native adapters exist.

## Integrated Windows fixture

The Windows worker is packaged under `browser` by Host and Desktop builds. Only the embedded fixture is available. Do not enter personal or sensitive information. The standalone probe above intentionally shows a window. The integrated worker starts offscreen.

1. In PowerShell set `$env:AI_BROWSER_FIXTURE = '1'` before starting the server process. For Desktop with an installed Host, set it on the Host.
2. Run `dotnet run --project src/AI.Host --no-launch-profile -- --serve-web --urls http://127.0.0.1:5099 --data-dir C:\Temp\AI-Browser-Test` with a fresh test directory.
3. Open `http://127.0.0.1:5099/?browserFixture=1`, select a chat, choose Browser fixture and Open fixture. Take control before clicking or typing printable characters. Resume releases the lease. End session shuts down the worker. Idle workers exit after two minutes. If interrupted, reopen and inspect before repeating an action.
4. In an interactive run with App tools enabled, use the browser tools on synthetic data only. The session key comes from the run. Evidence is disabled during control and after typing. Only explicitly selected JPEGs are retained (20 per branch). The journal stores up to 256 action descriptors. The profile and journal directory uses a shortened key under the user's browser directory. Successful branch and chat deletions stop the associated workers and attempt profile cleanup. A persistent file lock can leave files behind after bounded retries.
5. To disable the experiment stop the Host, remove the environment variable and restart. Retained files remain on disk.

After a Debug Host build run `./build/BrowserSmoke.ps1` from the repository root in PowerShell 7. For a published Windows build pass `-Executable` with the absolute Host executable path. The script uses a temporary data directory, loopback and an ephemeral port. It prints the retained test directory for inspection.

Debug and published Release Host HTTP checks passed for opening, inspection, JPEG delivery, script diagnostics, selected evidence, exclusive control, trusted click, stale lease rejection, journal and close. Desktop compiled. The UI, themes, Desktop-owned runtime, remote viewers, actual model invocation and update lifecycle remain unverified. The experiment supports up to four fixture tabs, keyboard editing and navigation keys, printable input, clicks and wheel events. It lacks arbitrary URL navigation, enforced network isolation, full keyboard and drag forwarding, adaptive streaming, private sign-in and native macOS or Linux adapters. Keep general browsing disabled.

The expanded Debug and Release smoke runs covered tab creation, selection and closure, separate page state, phone (390 by 844), tablet (768 by 1024) and desktop (1280 by 720) CSS viewports, worker restart, one main-to-child fork and deletion while the child was live. A subsequent Debug run also rejected a click addressed to a previous tab. The keyboard check verifies command acceptance only.

Take control before changing tabs or resizing. Each fixture tab starts fresh after restart. IDs and viewport presets survive worker restarts. On first open a child looks for an ancestor checkpoint before the branch root timestamp within the bounded journal, assigns fresh tab IDs and creates an independent profile. Later parent changes are excluded. If no checkpoint remains, the child starts with one default tab. Nested forks, clock changes, edit and regeneration remain unqualified. No page input is replayed.

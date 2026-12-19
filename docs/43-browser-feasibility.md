# Browser runtime feasibility

Status: static assessment for the [design](44-browser-design.md) and [delivery plan](45-browser-plan.md). No live capture, native input or performance tests have run. Recheck this inventory on package upgrades.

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



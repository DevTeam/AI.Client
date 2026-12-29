namespace AI.Browser;

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform;
using Avalonia.Headless;
using Avalonia.Threading;
using System.Diagnostics;
using System.Text.Json;

internal sealed partial class Program : Application
{
    private static bool UseFixture { get; set; }
    internal static bool Wpe { get; private set; }

    [STAThread]
    public static int Main(string[] args)
    {
        var x11 = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"));
        var wayland = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));
        if (args is not ["--fixture" or "--worker"] || !Environment.UserInteractive ||
            !(OperatingSystem.IsWindows() || OperatingSystem.IsLinux() && (x11 || wayland)))
        {
            Console.Error.WriteLine("Browser requires an interactive Windows or Linux session.");
            return 2;
        }
        if (OperatingSystem.IsLinux())
        {
            Wpe = wayland && WebViewAdapterInfo.GetAdapterInfo(WebViewAdapterType.WpeWebKit).IsInstalled;
            if (!Wpe && (!x11 || !WebViewAdapterInfo.GetAdapterInfo(WebViewAdapterType.WebKitGtk).IsInstalled))
            {
                const string error = "Install WPE WebKit 2.0 with a supported backend for Wayland or WebKitGTK 4.1 for X11/XWayland.";
                Console.Error.WriteLine(error);
                if (args is ["--worker"])
                {
                    Console.ReadLine();
                    Console.ReadLine();
                    Console.WriteLine(JsonSerializer.Serialize(new AI.Contracts.BrowserResult(error)));
                }
                return 2;
            }
        }
        if (Wpe)
        {
            GtkProbe.UseWpe();
            return AppBuilder.Configure<Program>().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).UseSkia().StartWithClassicDesktopLifetime(args);
        }
        return AppBuilder.Configure<Program>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime lifetime) return;
        JsonElement restore = default;
        var portNumber = 0;
        int[] hostPorts = [];
        var publicWeb = false;
        var worker = lifetime.Args is ["--worker"];
        UseFixture = !worker;
        var profile = Path.Combine(Path.GetTempPath(), "AI.Browser", "fixture");
        if (worker)
        {
            using var hello = JsonDocument.Parse(Console.ReadLine()!);
            if (hello.RootElement.GetProperty("version").GetInt32() != 1)
                throw new InvalidDataException("Unsupported browser protocol.");
            if (hello.RootElement.TryGetProperty("restore", out var state)) restore = state.Clone();
            if (hello.RootElement.TryGetProperty("developmentPort", out var port)) portNumber = port.GetInt32();
            hostPorts = hello.RootElement.GetProperty("hostPorts").Deserialize<int[]>()!;
            publicWeb = hello.RootElement.GetProperty("publicWeb").GetBoolean();
            UseFixture = hello.RootElement.TryGetProperty("fixture", out var fixture) && fixture.ValueKind == JsonValueKind.True;
            profile = Path.Combine(hello.RootElement.GetProperty("path").GetString()!, "profile");
        }
        var view = new NativeWebView();
        var network = new BrowserNetwork(portNumber, hostPorts, publicWeb);
        lifetime.Exit += (_, _) => network.Dispose();
        var window = new Window { Width = 1280, Height = 720, ShowActivated = false, Content = view };
        if (worker)
        {
            lifetime.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Conceal(window);
            window.ShowInTaskbar = false;
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Position = new PixelPoint(-30000, -30000);
        }
        lifetime.MainWindow = window;
        Configure(view, profile, network);
        var started = false;
        view.NavigationCompleted += async (_, _) =>
        {
            if (started) return;
            started = true;
            await RunAsync();
        };

        async Task RunAsync()
        {
            try
            {
                if (worker)
                {
                    if (!Wpe) window.Hide();
                    await ServeAsync(new Tab(window, view, OperatingSystem.IsWindows() ? GetProtocol(view) : null), profile, restore, network);
                    lifetime.Shutdown();
                    return;
                }
                if (OperatingSystem.IsLinux())
                {
                    await GtkProbe.RunAsync(window, view);
                    lifetime.Shutdown();
                    return;
                }
                await ProbeAsync();
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
                lifetime.Shutdown(1);
            }
        }

        async Task ProbeAsync()
        {
            var protocol = GetProtocol(view);
            await Task.Delay(1000);
            if (await view.InvokeScript("!!document.querySelector('button')") != "true")
                throw new InvalidOperationException("Fixture did not load.");
            foreach (var type in new[] { "mousePressed", "mouseReleased" })
                await protocol.Call("Input.dispatchMouseEvent", JsonSerializer.Serialize(new { type, x = 20, y = 16, button = "left", clickCount = 1 }));
            if (await view.InvokeScript("document.querySelector('button').textContent === 'Trusted'") != "true")
                throw new InvalidOperationException("Trusted click missing.");
            await view.InvokeScript("document.querySelector('input').focus()");
            await protocol.Call("Input.insertText", """{"text":"fixture"}""");
            if (await view.InvokeScript("document.querySelector('input').value === 'fixture'") != "true")
                throw new InvalidOperationException("Text insertion failed.");
            Console.WriteLine($"Trusted click and text insertion passed. Scale={window.RenderScaling}");
            foreach (var state in new[] { "normal", "minimized", "hidden" })
            {
                if (state == "minimized") window.WindowState = WindowState.Minimized;
                if (state == "hidden") window.Hide();
                var timer = Stopwatch.StartNew();
                var frames = new HashSet<int>();
                var times = new List<double>();
                long bytes = 0;
                do
                {
                    var start = timer.Elapsed;
                    var frame = await protocol.Call("Page.captureScreenshot", """{"format":"jpeg","quality":70}""");
                    times.Add((timer.Elapsed - start).TotalMilliseconds);
                    frames.Add(frame.GetHashCode(StringComparison.Ordinal));
                    bytes += frame.Length;
                } while (timer.Elapsed.TotalSeconds < 5);
                if (frames.Count < 2) throw new InvalidOperationException($"Frozen frames in {state}.");
                times.Sort();
                Console.WriteLine($"{state} unique={frames.Count}/{times.Count} seconds={timer.Elapsed.TotalSeconds:F2} p50={times[times.Count/2]:F1} p95={times[times.Count*95/100]:F1} bytes={bytes}");
            }
            lifetime.Shutdown();
        }
        if (!worker) DispatcherTimer.RunOnce(() => lifetime.Shutdown(3), TimeSpan.FromSeconds(35));
        base.OnFrameworkInitializationCompleted();
    }

    private static void Configure(NativeWebView view, string profile, BrowserNetwork network)
    {
        if (OperatingSystem.IsLinux()) view.AdapterPreference = [Wpe ? WebViewAdapterType.WpeWebKit : WebViewAdapterType.WebKitGtk];
        view.EnvironmentRequested += (_, e) =>
        {
            if (e is LinuxWpeWebViewEnvironmentRequestedEventArgs wpe)
            {
                wpe.DataDirectory = Path.Combine(profile, "data");
                wpe.CacheDirectory = Path.Combine(profile, "cache");
                wpe.RenderingMode = WpeRenderingMode.Shm;
                return;
            }
            if (OperatingSystem.IsLinux() && e is GtkWebViewEnvironmentRequestedEventArgs gtk)
            {
                gtk.ForceX11GdkBackend = true;
                gtk.BaseDataDirectory = Path.Combine(profile, "data");
                gtk.BaseCacheDirectory = Path.Combine(profile, "cache");
                return;
            }
            if (e is not WindowsWebView2EnvironmentRequestedEventArgs settings)
                throw new PlatformNotSupportedException("WebView2 required");
            settings.UserDataFolder = profile;
            settings.AdditionalBrowserArguments = network.Arguments;
            e.EnableDevTools = false;
        };
        view.NewWindowRequested += (_, e) => e.Handled = true;
        var initial = true;
        view.NavigationStarted += (_, e) =>
        {
            e.Cancel = !(initial && e.Request?.Scheme is "data" or "about") && !network.Allows(e.Request);
            initial = false;
        };
        view.AdapterCreated += (_, _) =>
        {
            if (!UseFixture)
            {
                view.NavigateToString("<!doctype html><html><body></body></html>");
                return;
            }
            using var reader = new StreamReader(typeof(Program).Assembly.GetManifestResourceStream("AI.Browser.Fixture.html")!);
            view.NavigateToString(reader.ReadToEnd());
        };
    }

    private static Protocol GetProtocol(NativeWebView view) =>
        view.TryGetPlatformHandle() is IWindowsWebView2PlatformHandle handle && handle.CoreWebView2 != 0
            ? new Protocol(handle.CoreWebView2) : throw new PlatformNotSupportedException();

    private sealed record Tab(Window Window, NativeWebView View, Protocol? Protocol)
    {
        public bool External { get; set; }
    }

    private static async Task<AI.Contracts.BrowserResult> NavigateAsync(Tab tab, Uri? address, BrowserNetwork network, string? action = null)
    {
        var finished = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Completed(object? sender, WebViewNavigationCompletedEventArgs args) => finished.TrySetResult(args.IsSuccess);
        tab.View.NavigationCompleted += Completed;
        try
        {
            if (address != null)
            {
                tab.External = true;
                tab.View.Navigate(address);
            }
            else if (action == "reload" && tab.Protocol != null)
                await tab.Protocol.Call("Page.reload");
            else
                await tab.View.InvokeScript(action switch
                {
                    "back" => "history.back()",
                    "forward" => "history.forward()",
                    _ => "location.reload()"
                });
            if (await finished.Task.WaitAsync(TimeSpan.FromSeconds(8)) && network.Allows(tab.View.Source))
                return new(Data: tab.View.Source.GetLeftPart(UriPartial.Authority));
            return new("Navigation failed or was blocked.");
        }
        catch (TimeoutException)
        {
            return new("Navigation timed out. Inspect the current page before retrying.");
        }
        finally { tab.View.NavigationCompleted -= Completed; }
    }

    [System.Runtime.InteropServices.LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(nint window, int attribute, in int value, int size);

    private static void Conceal(Window window)
    {
        if (Wpe) return;
        window.WindowDecorations = WindowDecorations.None;
        window.Opacity = 0;
        // Cloak before the first Show. WebView2 owns a child HWND that ignores visual opacity.
        if (OperatingSystem.IsWindows() && window.TryGetPlatformHandle() is { } handle)
        {
            const int cloak = 13;
            DwmSetWindowAttribute(handle.Handle, cloak, 1, sizeof(int));
        }
    }

    private static async Task<Tab> CreateTabAsync(string profile, BrowserNetwork network)
    {
        var view = new NativeWebView();
        Configure(view, profile, network);
        var window = new Window
        {
            Width = 1280, Height = 720, ShowActivated = false, ShowInTaskbar = false,
            Position = new PixelPoint(-30000, -30000), Content = view
        };
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        view.NavigationCompleted += (_, _) => ready.TrySetResult();
        Conceal(window);
        window.Show();
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(8));
        if (!Wpe) window.Hide();
        if (OperatingSystem.IsLinux())
        {
            await GtkProbe.ConfigureAsync(GtkProbe.Handle(view), network.ProxyAddress, profile);
            return new Tab(window, view, null);
        }
        var protocol = GetProtocol(view);
        await protocol.RestrictAsync();
        return new Tab(window, view, protocol);
    }

    private static async Task ServeAsync(Tab first, string profile, JsonElement restore, BrowserNetwork network)
    {
        if (first.Protocol != null) await first.Protocol.RestrictAsync();
        else await GtkProbe.ConfigureAsync(GtkProbe.Handle(first.View), network.ProxyAddress, profile);
        var capabilities = first.Protocol == null
            ? new AI.Contracts.BrowserCapabilities(Wpe ? "WPE WebKit 2.0" : "WebKitGTK 4.1", false, network.Enabled, true, true, true, true)
            : new AI.Contracts.BrowserCapabilities("WebView2", false, network.Enabled, true, true, true, true);
        var saved = restore.ValueKind == JsonValueKind.Object;
        var ids = saved ? restore.GetProperty("Tabs").Deserialize<Guid[]>()! : [Guid.NewGuid()];
        if (ids.Length is < 1 or > 4 || ids.Distinct().Count() != ids.Length)
            throw new InvalidDataException("Invalid tab descriptors.");
        var active = ids[0];
        var tabs = new Dictionary<Guid, Tab> { [active] = first };
        foreach (var id in ids.Skip(1)) tabs.Add(id, await CreateTabAsync(profile, network));
        var sizes = new Dictionary<Guid, string>();
        if (saved)
        {
            active = restore.GetProperty("Active").GetGuid();
            if (restore.TryGetProperty("Origins", out var origins) && origins.ValueKind == JsonValueKind.Object)
            {
                foreach (var pair in origins.Deserialize<Dictionary<Guid, string>>()!)
                {
                    if (tabs.TryGetValue(pair.Key, out var target) && Uri.TryCreate(pair.Value, UriKind.Absolute, out var url)
                        && network.Allows(url) && url.GetLeftPart(UriPartial.Authority) == pair.Value)
                        await NavigateAsync(target, url, network);
                }
            }
            if (!tabs.ContainsKey(active)) throw new InvalidDataException("Invalid active tab.");
            if (restore.TryGetProperty("Viewports", out var presets) && presets.ValueKind == JsonValueKind.Object)
            {
                foreach (var pair in presets.Deserialize<Dictionary<Guid, string>>()!)
                {
                    if (!tabs.TryGetValue(pair.Key, out var target)) continue;
                    var resized = await DispatchAsync(target.View, target.Protocol, new("viewport", Text: pair.Value));
                    if (resized.Error == null) sizes.Add(pair.Key, pair.Value);
                }
            }
        }
        while (await Task.Run(Console.ReadLine).WaitAsync(TimeSpan.FromMinutes(2)) is { } line)
        {
            var command = JsonSerializer.Deserialize<AI.Contracts.BrowserCommand>(line)!;
            AI.Contracts.BrowserResult result = new();
            if (command.TargetTab is { } target && target != active)
            {
                await Console.Out.WriteLineAsync(JsonSerializer.Serialize(new AI.Contracts.BrowserResult("Stale tab. Refresh the viewport.")));
                continue;
            }
            if (command.Reference == null && command.Action is not ("frame" or "read" or "inspect" or "tabs" or "evidence"))
                tabs[active].Protocol?.Invalidate();
            switch (command.Action)
            {
                case "click" or "fill" or "select" when command.Reference != null && tabs[active].Protocol != null:
                    result = await tabs[active].Protocol!.ActAsync(command);
                    break;
                case "newTab" when tabs.Count < 4:
                    active = Guid.NewGuid();
                    tabs.Add(active, await CreateTabAsync(profile, network));
                    break;
                case "selectTab" when Guid.TryParse(command.Text, out var id) && tabs.ContainsKey(id):
                    active = id;
                    break;
                case "closeTab" when tabs.Count > 1:
                    tabs[active].Window.Close();
                    sizes.Remove(active);
                    tabs.Remove(active);
                    active = tabs.Keys.First();
                    break;
                case "frame" when !UseFixture && !tabs[active].External:
                    result = new(FrameId: "start");
                    break;
                case "evidence" when !UseFixture && !tabs[active].External:
                    result = new("Navigate to a page before capturing a snapshot.");
                    break;
                case "tabs":
                    break;
                case "navigate":
                    if (!Uri.TryCreate(command.Text, UriKind.Absolute, out var url) || !network.Allows(url))
                    {
                        result = new("The browser network policy blocked this destination.");
                        break;
                    }
                    result = await NavigateAsync(tabs[active], url, network);
                    break;
                case "stop":
                    if (tabs[active].Protocol is { } engine) await engine.Call("Page.stopLoading");
                    else await tabs[active].View.InvokeScript("window.stop()");
                    break;
                case "back" or "forward" or "reload":
                    result = await NavigateAsync(tabs[active], null, network, command.Action);
                    break;
                case "diagnostics" when tabs[active].External && tabs[active].Protocol != null:
                    result = await tabs[active].Protocol!.DiagnosticsAsync();
                    break;
                case "evidence":
                    result = await CaptureEvidenceAsync(tabs[active]);
                    break;
                default:
                    var tab = tabs[active];
                    result = await DispatchAsync(tab.View, tab.Protocol, command);
                    if (command.Action == "viewport" && result.Error == null) sizes[active] = command.Text!;
                    break;
            }
            if (command.Action == "tabs")
            {
                var titles = new Dictionary<Guid, string>();
                foreach (var (id, tab) in tabs.Where(pair => network.Allows(pair.Value.View.Source)))
                {
                    const string script = "document.title.slice(0,160)";
                    var title = tab.Protocol != null ? await tab.Protocol.EvaluatePageAsync(script)
                        : await GtkProbe.EvaluateAsync(GtkProbe.Handle(tab.View), script);
                    if (title != null && JsonSerializer.Deserialize<string>(title) is { } text) titles[id] = text;
                }
                result = result with { Titles = titles };
            }
            await Console.Out.WriteLineAsync(JsonSerializer.Serialize(result with { Tabs = [.. tabs.Keys], ActiveTab = active, Viewports = sizes,
                Capabilities = command.Action == "open" ? capabilities : null,
                Origins = tabs.Where(p => network.Allows(p.Value.View.Source))
                    .ToDictionary(p => p.Key, p => p.Value.View.Source!.GetLeftPart(UriPartial.Authority)) }));
        }
    }
    private static async Task<AI.Contracts.BrowserResult> CaptureEvidenceAsync(Tab tab)
    {
        // Preserve layout and original visibility. Refuse the frame if navigation,
        // page policy or a script prevents the mask from staying in place.
        Task<string?> EvaluateAsync(string script) => tab.Protocol != null
            ? tab.Protocol.EvaluatePageAsync(script)
            : GtkProbe.EvaluateAsync(GtkProbe.Handle(tab.View), script);
        var marker = "mask" + Guid.NewGuid().ToString("N");
        var source = tab.View.Source;
        const string fields = "input,textarea,select,[contenteditable],[data-private],[data-sensitive],iframe,frame,object,embed,canvas,video";
        var verify = $$"""
            (() => {
                const mask = document.getElementById('{{marker}}');
                if (!mask?.sheet || document.readyState !== 'complete') return false;
                for (const node of document.querySelectorAll('*')) {
                    if (node.shadowRoot || node.localName.includes('-')) return false;
                    if (node.matches('{{fields}}') && node.getClientRects().length &&
                        (getComputedStyle(node).opacity !== '0' || getComputedStyle(node).visibility !== 'hidden')) return false;
                }
                return true;
            })()
            """;
        try
        {
            await EvaluateAsync($$"""
                (() => {
                    const mask=document.createElement('style');
                    mask.id='{{marker}}';
                    mask.textContent='{{fields}} { transition:none!important; animation:none!important; visibility:hidden!important; opacity:0!important }';
                    document.documentElement.append(mask);
                })()
                """);
            await Task.Delay(250);
            if (await EvaluateAsync(verify) != "true") return new("Cannot verify snapshot redaction.");
            var frame = await DispatchAsync(tab.View, tab.Protocol, new("frame"));
            if (source != tab.View.Source || await EvaluateAsync(verify) != "true")
                return new("Page changed during capture.");
            return frame;
        }
        finally
        {
            await EvaluateAsync($"document.getElementById('{marker}')?.remove()");
        }
    }

    private static async Task<AI.Contracts.BrowserResult> DispatchAsync(NativeWebView view, Protocol? protocol,
        AI.Contracts.BrowserCommand command)
    {
        if (command.Action == "read")
        {
            var start = Math.Max(0, command.StartIndex);
            var length = Math.Clamp(command.MaxLength, 1, 16384);
            var script = $"document.body.innerText.slice({start},{(long)start + length + 1})";
            var raw = protocol != null ? await protocol.EvaluatePageAsync(script)
                : await GtkProbe.EvaluateAsync(GtkProbe.Handle(view), script);
            if (raw == null || JsonSerializer.Deserialize<string>(raw) is not { } page)
                return new("Page text unavailable.");
            return page.Length <= length ? new(Data: page) : new(Data: page[..length], NextIndex: start + length);
        }
        if (protocol == null) return await GtkBrowser.DispatchAsync(view, command);
        switch (command.Action)
        {
            case "open":
                return new(Data: "WebView2");
            case "frame":
                using (var frame = JsonDocument.Parse(await protocol.Call("Page.captureScreenshot",
                           """{"format":"jpeg","quality":70}""")))
                {
                    var data = frame.RootElement.GetProperty("data").GetString()!;
                    var digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                        System.Text.Encoding.ASCII.GetBytes(data)));
                    return new(Data: digest == command.PreviousFrame ? null : data, FrameId: digest);
                }
            case "viewport" when ElementScripts.Size(command.Text) != null:
                var (width, height) = ElementScripts.Size(command.Text)!.Value;
                await protocol.Call("Emulation.setDeviceMetricsOverride",
                    JsonSerializer.Serialize(new { width, height, deviceScaleFactor = 1, mobile = false }));
                return new(Data: await view.InvokeScript("[innerWidth,innerHeight]"));
            case "key":
                var code = command.Text switch
                {
                    "Escape" => 27, "Backspace" => 8, "Tab" => 9, "Enter" => 13, "Home" => 36, "End" => 35,
                    "ArrowLeft" => 37, "ArrowUp" => 38, "ArrowRight" => 39, "ArrowDown" => 40, "Delete" => 46,
                    _ => 0
                };
                if (code == 0) return new("Unsupported key.");
                foreach (var type in new[] { "rawKeyDown", "keyUp" })
                    await protocol.Call("Input.dispatchKeyEvent",
                        JsonSerializer.Serialize(new { type, key = command.Text, code = command.Text, windowsVirtualKeyCode = code }));
                return new();
            case "drag" when command.X is >= 0 and <= 1 && command.Y is >= 0 and <= 1 &&
                command.EndX is >= 0 and <= 1 && command.EndY is >= 0 and <= 1:
            case "click" or "scroll" when command.X is >= 0 and <= 1 && command.Y is >= 0 and <= 1:
                using (var metrics = JsonDocument.Parse(await protocol.Call("Page.getLayoutMetrics")))
                {
                    var viewport = metrics.RootElement.GetProperty("cssLayoutViewport");
                    var x = command.X * viewport.GetProperty("clientWidth").GetDouble();
                    var y = command.Y * viewport.GetProperty("clientHeight").GetDouble();
                    if (command.Action == "drag")
                    {
                        var endX = command.EndX!.Value * viewport.GetProperty("clientWidth").GetDouble();
                        var endY = command.EndY!.Value * viewport.GetProperty("clientHeight").GetDouble();
                        await protocol.Call("Input.dispatchMouseEvent", JsonSerializer.Serialize(new
                        {
                            type = "mousePressed", x, y, button = "left", buttons = 1, clickCount = 1
                        }));
                        try
                        {
                            for (var i = 1; i <= 12; i++)
                                await protocol.Call("Input.dispatchMouseEvent", JsonSerializer.Serialize(new
                                {
                                    type = "mouseMoved", x = x + (endX - x) * i / 12,
                                    y = y + (endY - y) * i / 12, button = "left", buttons = 1
                                }));
                        }
                        finally
                        {
                            await protocol.Call("Input.dispatchMouseEvent", JsonSerializer.Serialize(new
                            {
                                type = "mouseReleased", x = endX, y = endY, button = "left", buttons = 0, clickCount = 1
                            }));
                        }
                        return new(X: command.EndX.Value, Y: command.EndY.Value);
                    }
                    if (command.Action == "scroll")
                    {
                        await protocol.Call("Input.dispatchMouseEvent", JsonSerializer.Serialize(new
                        {
                            type = "mouseWheel", x, y, deltaX = 0, deltaY = command.Text == "up" ? -120 : 120
                        }));
                        return new();
                    }
                    foreach (var type in new[] { "mousePressed", "mouseReleased" })
                        await protocol.Call("Input.dispatchMouseEvent",
                            JsonSerializer.Serialize(new { type, x, y, button = "left", clickCount = 1 }));
                }
                return new();
            case "text" when command.Text is { Length: > 0 and <= 1024 }:
                await protocol.Call("Input.insertText", JsonSerializer.Serialize(new { text = command.Text }));
                return new();
            case "diagnostics":
                return new(Data: await view.InvokeScript("({coverage:'fixture script only',...window.failures})"));
            case "inspect":
                return await protocol.InspectAsync(command.Limit);
            default:
                return new("Unsupported browser command.");
        }
    }
}

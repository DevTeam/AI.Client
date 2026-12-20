namespace AI.Browser;

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform;
using Avalonia.Threading;
using System.Diagnostics;
using System.Text.Json;

internal sealed class Program : Application
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args is not ["--fixture" or "--worker"] || !OperatingSystem.IsWindows() || !Environment.UserInteractive)
        {
            Console.Error.WriteLine("Browser unavailable. Requires an interactive Windows fixture session.");
            return 2;
        }
        return AppBuilder.Configure<Program>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime lifetime) return;
        var worker = lifetime.Args is ["--worker"];
        var profile = Path.Combine(Path.GetTempPath(), "AI.Browser", "fixture");
        if (worker)
        {
            using var hello = JsonDocument.Parse(Console.ReadLine()!);
            if (hello.RootElement.GetProperty("version").GetInt32() != 1)
                throw new InvalidDataException("Unsupported browser protocol.");
            profile = Path.Combine(hello.RootElement.GetProperty("path").GetString()!, "profile");
        }
        var view = new NativeWebView();
        var window = new Window { Width = 1280, Height = 720, ShowActivated = false, Content = view };
        if (worker)
        {
            window.ShowInTaskbar = false;
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Position = new PixelPoint(-30000, -30000);
        }
        lifetime.MainWindow = window;
        view.EnvironmentRequested += (_, e) =>
        {
            if (e is not WindowsWebView2EnvironmentRequestedEventArgs settings)
                throw new PlatformNotSupportedException("WebView2 required");
            settings.UserDataFolder = profile;
            e.EnableDevTools = false;
        };
        view.NewWindowRequested += (_, e) => e.Handled = true;
        view.NavigationStarted += (_, e) => e.Cancel = e.Request?.Scheme is not ("data" or "about");
        view.AdapterCreated += (_, _) =>
        {
            using var reader = new StreamReader(typeof(Program).Assembly.GetManifestResourceStream("AI.Browser.Fixture.html")!);
            view.NavigateToString(reader.ReadToEnd());
        };
        view.NavigationCompleted += async (_, _) =>
        {
            try
            {
                if (view.TryGetPlatformHandle() is not IWindowsWebView2PlatformHandle handle || handle.CoreWebView2 == 0)
                    throw new PlatformNotSupportedException();
                var protocol = new Protocol(handle.CoreWebView2);
                await Task.Delay(1000);
                if (await view.InvokeScript("!!document.querySelector('button')") != "true")
                    throw new InvalidOperationException("Fixture did not load.");
                if (worker)
                {
                    window.Hide();
                    await ServeAsync(view, protocol);
                    lifetime.Shutdown();
                    return;
                }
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
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
                lifetime.Shutdown(1);
            }
        };
        if (!worker) DispatcherTimer.RunOnce(() => lifetime.Shutdown(3), TimeSpan.FromSeconds(35));
        base.OnFrameworkInitializationCompleted();
    }

    private static async Task ServeAsync(NativeWebView view, Protocol protocol)
    {
        while (await Task.Run(Console.ReadLine).WaitAsync(TimeSpan.FromMinutes(2)) is { } line)
        {
            var command = JsonSerializer.Deserialize<AI.Contracts.BrowserCommand>(line)!;
            var result = await DispatchAsync(view, protocol, command);
            await Console.Out.WriteLineAsync(JsonSerializer.Serialize(result));
        }
    }

    private static async Task<AI.Contracts.BrowserResult> DispatchAsync(NativeWebView view, Protocol protocol,
        AI.Contracts.BrowserCommand command)
    {
        switch (command.Action)
        {
            case "open":
                return new(Data: "WebView2 fixture v1");
            case "frame":
                using (var frame = JsonDocument.Parse(await protocol.Call("Page.captureScreenshot",
                           """{"format":"jpeg","quality":70}""")))
                    return new(Data: frame.RootElement.GetProperty("data").GetString());
            case "click" when command.X is >= 0 and <= 1 && command.Y is >= 0 and <= 1:
                using (var metrics = JsonDocument.Parse(await protocol.Call("Page.getLayoutMetrics")))
                {
                    var viewport = metrics.RootElement.GetProperty("cssLayoutViewport");
                    var x = command.X * viewport.GetProperty("clientWidth").GetDouble();
                    var y = command.Y * viewport.GetProperty("clientHeight").GetDouble();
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
            case "evidence":
                try
                {
                    var safe = await view.InvokeScript("""
                        Array.from(document.querySelectorAll('input')).every(e=>{
                            e.hidden=true;
                            return e.getClientRects().length===0
                        })
                        """);
                    if (safe != "true") return new("Unable to hide form fields.");
                    await Task.Delay(300);
                    return await DispatchAsync(view, protocol, new AI.Contracts.BrowserCommand("frame"));
                }
                finally
                {
                    await view.InvokeScript("document.querySelectorAll('input').forEach(e=>e.hidden=false)");
                }
            case "inspect":
                return new(Data: await view.InvokeScript("""
                    Array.from(document.querySelectorAll('button,input')).slice(0,50).map(e=>{
                        const r=e.getBoundingClientRect();
                        return [e.type,e.textContent,(r.x+r.width/2)/innerWidth,(r.y+r.height/2)/innerHeight]
                    })
                    """));
            case "read":
                return new(Data: await view.InvokeScript("document.body.innerText.slice(0,4096)"));
            default:
                return new("Unsupported fixture command.");
        }
    }
}

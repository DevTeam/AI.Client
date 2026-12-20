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
        if (args is not ["--fixture"] || !OperatingSystem.IsWindows() || !Environment.UserInteractive)
        {
            Console.Error.WriteLine("Browser unavailable. Requires an interactive Windows fixture session.");
            return 2;
        }
        return AppBuilder.Configure<Program>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime lifetime) return;
        var view = new NativeWebView();
        var window = new Window { Width = 1280, Height = 720, ShowActivated = false, Content = view };
        lifetime.MainWindow = window;
        view.EnvironmentRequested += (_, e) =>
        {
            if (e is not WindowsWebView2EnvironmentRequestedEventArgs settings)
                throw new PlatformNotSupportedException("WebView2 required");
            settings.UserDataFolder = Path.Combine(Path.GetTempPath(), "AI.Browser", "fixture");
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
        DispatcherTimer.RunOnce(() => lifetime.Shutdown(3), TimeSpan.FromSeconds(35));
        base.OnFrameworkInitializationCompleted();
    }
}

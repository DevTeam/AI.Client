namespace AI.Browser;

using AI.Contracts;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using SkiaSharp;
using System.Runtime.InteropServices;

internal static partial class GtkProbe
{
    private const string WpeKit = "libWPEWebKit-2.0.so.1";

    // Only one WebKit ABI may be loaded in a worker.
    public static void UseWpe()
    {
        var library = NativeLibrary.Load(WpeKit);
        NativeLibrary.SetDllImportResolver(typeof(GtkProbe).Assembly, (name, _, _) =>
            name is WebKit or "libjavascriptcoregtk-4.1.so.0" ? library : 0);
    }

    [LibraryImport(WpeKit, EntryPoint = "webkit_web_view_get_network_session")]
    private static partial nint NetworkSession(nint view);
    [LibraryImport(WpeKit, EntryPoint = "webkit_network_session_get_cookie_manager")]
    private static partial nint SessionCookies(nint session);
    [LibraryImport(WpeKit, EntryPoint = "webkit_network_session_set_proxy_settings")]
    private static partial void ApplySession(nint session, int mode, nint proxy);
}

internal static class WpeBrowser
{
    private static Window Owner(NativeWebView view) =>
        TopLevel.GetTopLevel(view) as Window ?? throw new InvalidOperationException("WPE window unavailable.");

    public static string Frame(NativeWebView view)
    {
        using var bitmap = Owner(view).CaptureRenderedFrame() ?? throw new InvalidOperationException("WPE frame unavailable.");
        using var buffer = bitmap.Lock();
        using var pixels = new SKPixmap(new SKImageInfo(buffer.Size.Width, buffer.Size.Height, SKColorType.Bgra8888,
            SKAlphaType.Premul), buffer.Address, buffer.RowBytes);
        using var data = pixels.Encode(SKEncodedImageFormat.Jpeg, 75) ?? throw new InvalidOperationException("JPEG encoding failed.");
        return Convert.ToBase64String(data.AsSpan());
    }

    public static async Task InputAsync(NativeWebView view, BrowserCommand command)
    {
        var window = Owner(view);
        var point = new Point(view.Bounds.Width * command.X, view.Bounds.Height * command.Y);
        switch (command.Action)
        {
            case "viewport":
                (window.Width, window.Height) = command.Text switch
                {
                    "phone" => (390, 844), "tablet" => (768, 1024), _ => (1280, 720)
                };
                break;
            case "scroll":
                window.MouseWheel(point, new Vector(0, command.Text == "up" ? 1 : -1));
                break;
            case "text":
                window.KeyTextInput(command.Text!);
                break;
            case "key":
                var key = command.Text switch
                {
                    "Backspace" => PhysicalKey.Backspace, "Enter" => PhysicalKey.Enter, "Tab" => PhysicalKey.Tab,
                    "ArrowLeft" => PhysicalKey.ArrowLeft, "ArrowRight" => PhysicalKey.ArrowRight,
                    "ArrowUp" => PhysicalKey.ArrowUp, "ArrowDown" => PhysicalKey.ArrowDown,
                    "Delete" => PhysicalKey.Delete, "Escape" => PhysicalKey.Escape,
                    _ => throw new ArgumentException("Unsupported key.")
                };
                window.KeyPressQwerty(key, RawInputModifiers.None);
                window.KeyReleaseQwerty(key, RawInputModifiers.None);
                break;
            default:
                window.MouseMove(point);
                window.MouseDown(point, MouseButton.Left);
                if (command.Action == "drag")
                {
                    var start = point;
                    var end = new Point(view.Bounds.Width * command.EndX!.Value, view.Bounds.Height * command.EndY!.Value);
                    for (var i = 1; i <= 12; i++)
                    {
                        point = start + (end - start) * (i / 12d);
                        window.MouseMove(point, RawInputModifiers.LeftMouseButton);
                        await Task.Delay(12);
                    }
                }
                window.MouseUp(point, MouseButton.Left);
                break;
        }
    }
}

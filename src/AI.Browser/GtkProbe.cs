namespace AI.Browser;

using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Avalonia.Controls;
using Avalonia.Platform;

internal static partial class GtkProbe
{
    private const string WebKit = "libwebkit2gtk-4.1.so.0";
    private const string Cairo = "libcairo.so.2";

    [LibraryImport("libglib-2.0.so.0", EntryPoint = "g_idle_add")]
    private static unsafe partial uint Idle(delegate* unmanaged<nint, int> callback, nint state);

    [LibraryImport(WebKit, EntryPoint = "webkit_web_view_get_snapshot")]
    private static unsafe partial void Snapshot(nint view, int region, int flags, nint cancel,
        delegate* unmanaged<nint, nint, nint, void> callback, nint state);

    [LibraryImport(WebKit, EntryPoint = "webkit_web_view_get_snapshot_finish")]
    private static partial nint Finish(nint view, nint result, nint error);

    [LibraryImport(Cairo, EntryPoint = "cairo_image_surface_get_data")]
    private static partial nint Pixels(nint surface);

    [LibraryImport(Cairo, EntryPoint = "cairo_image_surface_get_height")]
    private static partial int Height(nint surface);

    [LibraryImport(Cairo, EntryPoint = "cairo_image_surface_get_stride")]
    private static partial int Stride(nint surface);

    [LibraryImport(Cairo, EntryPoint = "cairo_surface_destroy")]
    private static partial void Destroy(nint surface);

    private sealed record Request(nint View, TaskCompletionSource<string> Completion);

    private static unsafe Task<string> ReadAsync(nint view)
    {
        var request = new Request(view, new(TaskCreationOptions.RunContinuationsAsynchronously));
        var handle = GCHandle.Alloc(request);
        if (Idle(&Start, GCHandle.ToIntPtr(handle)) == 0)
        {
            handle.Free();
            throw new InvalidOperationException("GTK dispatcher unavailable.");
        }
        return request.Completion.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [UnmanagedCallersOnly]
    private static unsafe int Start(nint state)
    {
        var request = (Request)GCHandle.FromIntPtr(state).Target!;
        try { Snapshot(request.View, 0, 0, 0, &Complete, state); }
        catch (Exception e) { request.Completion.TrySetException(e); }
        return 0;
    }

    [UnmanagedCallersOnly]
    private static unsafe void Complete(nint view, nint result, nint state)
    {
        var handle = GCHandle.FromIntPtr(state);
        var request = (Request)handle.Target!;
        nint surface = 0;
        try
        {
            surface = Finish(view, result, 0);
            if (surface == 0 || Pixels(surface) == 0) throw new InvalidOperationException("Snapshot unavailable.");
            var pixels = new ReadOnlySpan<byte>((void*)Pixels(surface), checked(Height(surface) * Stride(surface)));
            request.Completion.TrySetResult(Convert.ToHexString(SHA256.HashData(pixels)));
        }
        catch (Exception e) { request.Completion.TrySetException(e); }
        finally
        {
            if (surface != 0) Destroy(surface);
            handle.Free();
        }
    }

    public static async Task RunAsync(Window window, NativeWebView view)
    {
        if (view.TryGetPlatformHandle() is not IGtkWebViewPlatformHandle gtk || gtk.WebKitWebView == 0 ||
            !File.ReadLines("/proc/self/maps").Any(line => line.Contains("/libwebkit2gtk-4.1.so", StringComparison.Ordinal)))
            throw new PlatformNotSupportedException("WebKitGTK 4.1 required.");
        await Task.Delay(500);
        Console.WriteLine(await view.InvokeScript("document.querySelector('button').click();document.querySelector('button').textContent"));
        foreach (var state in new[] { "normal", "hidden" })
        {
            if (state == "hidden") window.Hide();
            var frames = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < 20; i++)
            {
                frames.Add(await ReadAsync(gtk.WebKitWebView));
                await Task.Delay(100);
            }
            Console.WriteLine($"WebKitGTK 4.1 {state} distinct={frames.Count}/20");
            if (frames.Count < 2) throw new InvalidOperationException("Frozen GTK snapshot.");
        }
    }
}

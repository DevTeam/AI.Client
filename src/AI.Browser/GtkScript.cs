namespace AI.Browser;

using System.Runtime.InteropServices;

internal static partial class GtkProbe
{
    private sealed record Evaluation(nint View, string Script, TaskCompletionSource<string?> Completion);

    [LibraryImport(WebKit, EntryPoint = "webkit_web_view_evaluate_javascript", StringMarshalling = StringMarshalling.Utf8)]
    private static unsafe partial void Evaluate(nint view, string script, nint length, string world, nint source,
        nint cancellable, delegate* unmanaged<nint, nint, nint, void> callback, nint data);

    [LibraryImport(WebKit, EntryPoint = "webkit_web_view_evaluate_javascript_finish")]
    private static partial nint FinishEvaluation(nint view, nint result, nint error);

    [LibraryImport("libjavascriptcoregtk-4.1.so.0", EntryPoint = "jsc_value_to_json")]
    private static partial nint ToJson(nint value, uint indent);

    [LibraryImport("libglib-2.0.so.0", EntryPoint = "g_free")]
    private static partial void FreeString(nint value);

    [LibraryImport("libgobject-2.0.so.0", EntryPoint = "g_object_unref")]
    private static partial void Release(nint value);

    [LibraryImport("libglib-2.0.so.0", EntryPoint = "g_main_context_wakeup")]
    private static partial void Wake(nint context);

    internal static unsafe Task<string?> EvaluateAsync(nint view, string script)
    {
        var request = new Evaluation(view, script, new(TaskCreationOptions.RunContinuationsAsynchronously));
        var handle = GCHandle.Alloc(request);
        if (Program.Wpe)
        {
            // Avalonia owns the WPE GLib context on the UI thread.
            delegate* unmanaged<nint, int> begin = &BeginScript;
            begin(GCHandle.ToIntPtr(handle));
            Wake(0);
        }
        else if (Idle(&BeginScript, GCHandle.ToIntPtr(handle)) == 0)
        {
            handle.Free();
            throw new InvalidOperationException("GTK context unavailable.");
        }
        return request.Completion.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [UnmanagedCallersOnly]
    private static unsafe int BeginScript(nint state)
    {
        var handle = GCHandle.FromIntPtr(state);
        var request = (Evaluation)handle.Target!;
        try { Evaluate(request.View, request.Script, -1, "AI.Browser", 0, 0, &CompleteScript, state); }
        catch (Exception error)
        {
            handle.Free();
            request.Completion.TrySetException(error);
        }
        return 0;
    }

    [UnmanagedCallersOnly]
    private static void CompleteScript(nint view, nint result, nint state)
    {
        var handle = GCHandle.FromIntPtr(state);
        var request = (Evaluation)handle.Target!;
        nint value = 0, json = 0;
        try
        {
            value = FinishEvaluation(view, result, 0);
            if (value != 0) json = ToJson(value, 0);
            request.Completion.TrySetResult(Marshal.PtrToStringUTF8(json));
        }
        catch (Exception error) { request.Completion.TrySetException(error); }
        finally
        {
            if (json != 0) FreeString(json);
            if (value != 0) Release(value);
            handle.Free();
        }
    }
}

namespace AI.Browser;

using System.Runtime.InteropServices;

internal static partial class GtkProbe
{
    [LibraryImport(WebKit, EntryPoint = "webkit_web_view_get_website_data_manager")]
    private static partial nint Manager(nint view);
    [LibraryImport(WebKit, EntryPoint = "webkit_website_data_manager_get_cookie_manager")]
    private static partial nint Cookies(nint manager);
    [LibraryImport(WebKit, EntryPoint = "webkit_cookie_manager_set_persistent_storage", StringMarshalling = StringMarshalling.Utf8)]
    private static partial void SetStorage(nint cookies, string path, int storage);
    [LibraryImport(WebKit, EntryPoint = "webkit_network_proxy_settings_new", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint Proxy(string address, nint bypass);
    [LibraryImport(WebKit, EntryPoint = "webkit_network_proxy_settings_free")]
    private static partial void FreeProxy(nint proxy);
    [LibraryImport(WebKit, EntryPoint = "webkit_website_data_manager_set_network_proxy_settings")]
    private static partial void Apply(nint manager, int mode, nint proxy);
    [LibraryImport(WebKit, EntryPoint = "webkit_web_view_get_context")]
    private static partial nint Context(nint view);
    [LibraryImport(WebKit, EntryPoint = "webkit_permission_request_deny")]
    private static partial void Deny(nint request);
    [LibraryImport(WebKit, EntryPoint = "webkit_download_cancel")]
    private static partial void CancelDownload(nint download);
    [LibraryImport(WebKit, EntryPoint = "webkit_file_chooser_request_cancel")]
    private static partial void CancelChooser(nint request);
    [LibraryImport("libgobject-2.0.so.0", EntryPoint = "g_signal_connect_data", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nuint Connect(nint instance, string signal, nint callback, nint data, nint destroy, int flags);

    [UnmanagedCallersOnly]
    private static int Permission(nint view, nint request, nint data) { Deny(request); return 1; }
    [UnmanagedCallersOnly]
    private static int Chooser(nint view, nint request, nint data) { CancelChooser(request); return 1; }
    [UnmanagedCallersOnly]
    private static void Download(nint context, nint download, nint data) => CancelDownload(download);

    [LibraryImport(WebKit, EntryPoint = "webkit_web_view_get_user_content_manager")]
    private static partial nint ContentManager(nint view);
    [LibraryImport(WebKit, EntryPoint = "webkit_user_script_new_for_world", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint Script(string source, int frames, int time, string world, nint allow, nint block);
    [LibraryImport(WebKit, EntryPoint = "webkit_user_content_manager_add_script")]
    private static partial void AddScript(nint manager, nint script);
    [LibraryImport(WebKit, EntryPoint = "webkit_user_script_unref")]
    private static partial void FreeScript(nint script);

    public static unsafe Task ConfigureAsync(nint view, string address, string profile)
    {
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handle = GCHandle.Alloc((view, address, profile, ready));
        if (Program.Wpe)
        {
            delegate* unmanaged<nint, int> configure = &Configure;
            configure(GCHandle.ToIntPtr(handle));
            Wake(0);
        }
        else if (Idle(&Configure, GCHandle.ToIntPtr(handle)) == 0)
        {
            handle.Free();
            throw new InvalidOperationException("GTK context unavailable.");
        }
        return ready.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [UnmanagedCallersOnly]
    private static unsafe int Configure(nint state)
    {
        var handle = GCHandle.FromIntPtr(state);
        var (view, address, profile, ready) = ((nint, string, string, TaskCompletionSource))handle.Target!;
        try
        {
            // Keep the named isolated script world alive between inspection and action calls.
            var script = Script(ElementScripts.Observe, 1, 0, "AI.Browser", 0, 0);
            try { AddScript(ContentManager(view), script); }
            finally { FreeScript(script); }
            var manager = Program.Wpe ? NetworkSession(view) : Manager(view);
            if (manager == 0) throw new InvalidOperationException("Missing website data manager.");
            SetStorage(Program.Wpe ? SessionCookies(manager) : Cookies(manager), Path.Combine(profile, "cookies.sqlite"), 1);
            var proxy = Proxy(address, 0);
            if (proxy == 0) throw new InvalidOperationException("Proxy initialization failed.");
            try
            {
                if (Program.Wpe) ApplySession(manager, 2, proxy);
                else Apply(manager, 2, proxy);
            }
            finally { FreeProxy(proxy); }
            if (Connect(view, "permission-request", (nint)(delegate* unmanaged<nint,nint,nint,int>)&Permission, 0, 0, 0) == 0 ||
                Connect(view, "run-file-chooser", (nint)(delegate* unmanaged<nint,nint,nint,int>)&Chooser, 0, 0, 0) == 0 ||
                Connect(Program.Wpe ? manager : Context(view), "download-started", (nint)(delegate* unmanaged<nint,nint,nint,void>)&Download, 0, 0, 0) == 0)
                throw new InvalidOperationException("GTK security hooks unavailable.");
            ready.TrySetResult();
        }
        catch (Exception error) { ready.TrySetException(error); }
        finally { handle.Free(); }
        return 0;
    }
}

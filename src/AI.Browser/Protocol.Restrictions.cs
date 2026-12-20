namespace AI.Browser;

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

// Slots from WebView2.h (1.0.4402.50). The WebView retains both handlers until it closes.
internal sealed partial class Protocol
{
    public async Task RestrictAsync()
    {
        RestrictNative();
        await Call("Page.enable");
        await Call("Page.addScriptToEvaluateOnNewDocument", System.Text.Json.JsonSerializer.Serialize(new
        {
            worldName = "AI.Browser",
            source = """
                globalThis.errorCounts={script:0,resource:0,rejection:0};
                addEventListener('error',e=>errorCounts[e.target===window?'script':'resource']++,true);
                addEventListener('unhandledrejection',()=>errorCounts.rejection++);
                """
        }));
        await Call("Page.setInterceptFileChooserDialog", """{"enabled":true,"cancel":true}""");
    }

    private unsafe void RestrictNative()
    {
        nint settings = 0;
        var getSettings = (delegate* unmanaged[Stdcall]<nint, nint*, int>)(*(void***)core)[3];
        Marshal.ThrowExceptionForHR(getSettings(core, &settings));
        try
        {
            var iid = new Guid("cb56846c-4168-4d53-b04f-03b6d6796ff2");
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(settings, in iid, out var settings4));
            try
            {
                // Web messages, dialogs, status, devtools, context menus, host objects,
                // accelerators, password saving and autofill.
                foreach (var slot in new[] { 6, 8, 10, 12, 14, 16, 24, 26, 28 })
                    Put(settings4, slot, 0);
            }
            finally { Marshal.Release(settings4); }
        }
        finally { Marshal.Release(settings); }

        Subscribe<IPermission>(core, 23, new DenyPermission());
        var version = new Guid("20d02d59-6df2-42dc-bd06-f98a694b1302");
        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(core, in version, out var fourth));
        try { Subscribe<IDownload>(fourth, 75, new CancelDownload()); }
        finally { Marshal.Release(fourth); }
    }

    private static unsafe void Put(nint target, int slot, int value) =>
        Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, int, int>)(*(void***)target)[slot])(target, value));

    private static unsafe void Subscribe<T>(nint target, int slot, T callback) where T : class
    {
        var handler = ComInterfaceMarshaller<T>.ConvertToUnmanaged(callback);
        try
        {
            long token;
            var add = (delegate* unmanaged[Stdcall]<nint, void*, long*, int>)(*(void***)target)[slot];
            Marshal.ThrowExceptionForHR(add(target, handler, &token));
        }
        finally { ComInterfaceMarshaller<T>.Free(handler); }
    }

    [GeneratedComInterface]
    [Guid("15e1c6a3-c72a-4df3-91d7-d097fbec6bfd")]
    internal partial interface IPermission
    {
        void Invoke(nint sender, nint args);
    }

    [GeneratedComClass]
    internal sealed partial class DenyPermission : IPermission
    {
        public void Invoke(nint sender, nint args) => Put(args, 7, 2);
    }

    [GeneratedComInterface]
    [Guid("efedc989-c396-41ca-83f7-07f845a55724")]
    internal partial interface IDownload
    {
        void Invoke(nint sender, nint args);
    }

    [GeneratedComClass]
    internal sealed partial class CancelDownload : IDownload
    {
        public void Invoke(nint sender, nint args)
        {
            Put(args, 5, 1);
            Put(args, 9, 1);
        }
    }
}

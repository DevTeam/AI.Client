namespace AI.Browser;

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

// ICoreWebView2::CallDevToolsProtocolMethod, WebView2.h. Only used on the UI thread.
internal sealed partial class Protocol(nint core)
{
    public unsafe Task<string> Call(string method, string parameters = "{}")
    {
        var result = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = ComInterfaceMarshaller<ICompletion>.ConvertToUnmanaged(new Completion(result));
        try
        {
            var invoke = (delegate* unmanaged[Stdcall]<nint, char*, char*, void*, int>)(*(void***)core)[36];
            fixed (char* name = method, json = parameters)
                Marshal.ThrowExceptionForHR(invoke(core, name, json, handler));
        }
        finally
        {
            ComInterfaceMarshaller<ICompletion>.Free(handler);
        }
        return result.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [GeneratedComInterface]
    [Guid("5c4889f0-5ef6-4c5a-952c-d8f1b92d0574")]
    internal partial interface ICompletion
    {
        void Invoke(int status, nint json);
    }

    [GeneratedComClass]
    internal sealed partial class Completion(TaskCompletionSource<string> result) : ICompletion
    {
        public void Invoke(int status, nint json)
        {
            if (status < 0) result.TrySetException(new InvalidOperationException($"Browser command failed {status:X8}"));
            else result.TrySetResult(Marshal.PtrToStringUni(json) ?? "{}");
        }
    }
}

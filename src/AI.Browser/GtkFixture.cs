namespace AI.Browser;

using AI.Contracts;
using Avalonia.Controls;
using System.Text.Json;

// GTK uses synthetic input without moving the desktop pointer.
internal static class GtkFixture
{
    public static async Task<BrowserResult> DispatchAsync(NativeWebView view, BrowserCommand command)
    {
        switch (command.Action)
        {
            case "open": return new(Data: "WebKitGTK 4.1 · DOM input");
            case "frame":
                var data = await GtkProbe.ReadAsync(GtkProbe.Handle(view));
                var digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                    System.Text.Encoding.ASCII.GetBytes(data)));
                return new(Data: command.PreviousFrame == digest ? null : data, FrameId: digest);
            case "read": return new(Data: await view.InvokeScript("document.body.innerText.slice(0,4096)"));
            case "inspect":
                return new(Data: await view.InvokeScript("""
                    JSON.stringify(Array.from(document.querySelectorAll('button,input,a,textarea,select,[role]')).slice(0,60).map(e=>{
                        const r=e.getBoundingClientRect();
                        return {role:e.type,name:e.textContent.slice(0,120),x:(r.x+r.width/2)/innerWidth,y:(r.y+r.height/2)/innerHeight}
                    }))
                    """));
            case "click" when command.Reference == null && command.X is >= 0 and <= 1 && command.Y is >= 0 and <= 1:
                var point = JsonSerializer.Serialize(new[] { command.X, command.Y });
                await view.InvokeScript($$"""
                    (()=>{const [x,y]={{point}}, e=document.elementFromPoint(x*innerWidth,y*innerHeight);
                    if(e){e.focus();e.click()} })()
                    """);
                return new(Data: "Synthetic DOM click dispatched.");
            case "text" when command.Text is { Length: > 0 and <= 1024 }:
                await view.InvokeScript($"document.execCommand('insertText',false,{JsonSerializer.Serialize(command.Text)})");
                return new(Data: "DOM text command dispatched.");
            case "diagnostics": return new(Data: await view.InvokeScript("JSON.stringify(window.failures)"));
            default: return new("Unavailable in WebKitGTK fixture mode.");
        }
    }
}

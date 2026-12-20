namespace AI.Browser;

using AI.Contracts;
using Avalonia.Controls;
using System.Text.Json;

// Only the embedded document is reachable on this path. Input is synthetic.
internal static class GtkFixture
{
    public static async Task<BrowserResult> DispatchAsync(NativeWebView view, BrowserCommand command)
    {
        switch (command.Action)
        {
            case "open": return new(Data: "WebKitGTK 4.1 · DOM input · embedded fixture only");
            case "frame":
                var data = await GtkProbe.ReadAsync(GtkProbe.Handle(view));
                var digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                    System.Text.Encoding.ASCII.GetBytes(data)));
                return new(Data: command.PreviousFrame == digest ? null : data, FrameId: digest);
            case "read": return new(Data: await view.InvokeScript("document.body.innerText.slice(0,4096)"));
            case "inspect":
                return new(Data: await view.InvokeScript("""
                    JSON.stringify(Array.from(document.querySelectorAll('button,input')).map(e=>{
                        const r=e.getBoundingClientRect();
                        return {role:e.type,name:e.textContent,x:(r.x+r.width/2)/innerWidth,y:(r.y+r.height/2)/innerHeight}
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

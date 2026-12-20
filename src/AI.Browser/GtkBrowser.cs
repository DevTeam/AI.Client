namespace AI.Browser;

using AI.Contracts;
using Avalonia.Controls;
using System.Text.Json;

// GTK targets the embedded widget without moving the desktop pointer.
internal static class GtkBrowser
{
    public static async Task<BrowserResult> DispatchAsync(NativeWebView view, BrowserCommand command)
    {
        switch (command.Action)
        {
            case "open": return new(Data: "WebKitGTK 4.1 · GTK pointer input");
            case "frame":
                var data = await GtkProbe.ReadAsync(GtkProbe.Handle(view));
                var digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                    System.Text.Encoding.ASCII.GetBytes(data)));
                return new(Data: command.PreviousFrame == digest ? null : data, FrameId: digest);
            case "read": return new(Data: await view.InvokeScript("document.body.innerText.slice(0,4096)"));
            case "inspect":
                return new(Data: await GtkProbe.EvaluateAsync(GtkProbe.Handle(view), ElementScripts.Inspect));
            case "click" or "fill" or "select" when command.Reference is { Length: > 0 and < 100 } && command.Text?.Length is null or <= 1024:
                var json = await GtkProbe.EvaluateAsync(GtkProbe.Handle(view), ElementScripts.Act(command));
                if (json is null or "null") return new("Stale, covered or unsupported element. Inspect again.");
                var point = JsonSerializer.Deserialize<double[]>(json)!;
                return new(Data: "DOM action dispatched.", X: point[0], Y: point[1]);
            case "click" or "scroll" or "drag" when command.Reference == null &&
                command.X is >= 0 and <= 1 && command.Y is >= 0 and <= 1 &&
                (command.Action != "drag" || command.EndX is >= 0 and <= 1 && command.EndY is >= 0 and <= 1):
                await GtkProbe.InputAsync(GtkProbe.Handle(view), command);
                return new(Data: "GTK input dispatched.", X: command.EndX ?? command.X, Y: command.EndY ?? command.Y);
            case "viewport" when command.Text is "desktop" or "tablet" or "phone":
                await GtkProbe.InputAsync(GtkProbe.Handle(view), command);
                await Task.Delay(150);
                return new(Data: await view.InvokeScript("JSON.stringify([innerWidth,innerHeight])"));
            case "reload":
                await view.InvokeScript("location.reload()");
                return new();
            case "key":
            case "text" when command.Text is { Length: > 0 and <= 1024 }:
                try { await GtkProbe.InputAsync(GtkProbe.Handle(view), command); }
                catch (ArgumentException) { return new("Unsupported key."); }
                return new(Data: "GTK keyboard command dispatched.");
            case "diagnostics": return new(Data: await GtkProbe.EvaluateAsync(GtkProbe.Handle(view), ElementScripts.Diagnostics));
            default: return new("Unsupported WebKitGTK command.");
        }
    }
}

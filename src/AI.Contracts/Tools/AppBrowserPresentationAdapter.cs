namespace AI.Contracts.Tools;

using AI.Contracts.Settings;
using System.Text.Json;

public sealed class AppBrowserPresentationAdapter : BuiltInToolPresentationAdapter
{
    protected override IReadOnlySet<string> Names => AppMcpServer.BrowserTools;
    protected override string Prefix => ToolRef.AppPrefix;

    public override ToolCallPresentation DescribeCall(ToolRef tool, JsonElement? arguments)
    {
        ArgumentNullException.ThrowIfNull(tool);
        var action = Argument(arguments, "action");
        var title = (tool.Name, action) switch
        {
            ("browser_request_control", _) => "Request browser control",
            ("browser_tabs", "tabs") => "List browser tabs",
            ("browser_tabs", "newTab") => "Open a new tab",
            ("browser_tabs", "selectTab") => "Switch tabs",
            ("browser_tabs", "closeTab") => "Close tab",
            ("browser_tabs", _) => "Open browser",
            ("browser_navigate", "back") => "Go back",
            ("browser_navigate", "forward") => "Go forward",
            ("browser_navigate", "reload") => "Reload page",
            ("browser_navigate", _) => "Visit page",
            ("browser_act", "click") => "Click on page",
            ("browser_act", "drag") => "Drag on page",
            ("browser_act", "fill") => "Fill field",
            ("browser_act", "select") => "Select option",
            ("browser_act", "text") => "Type on page",
            ("browser_act", "key") => "Press key",
            ("browser_act", "scroll") => "Scroll page",
            ("browser_inspect", _) => "Inspect page",
            ("browser_read", _) => "Read page",
            ("browser_wait", _) => "Wait for page text",
            ("browser_screenshot", _) => "Save screenshot",
            ("browser_diagnostics", _) => "Check browser diagnostics",
            ("browser_viewport", _) => "Resize browser",
            _ => "Interact with page"
        };
        var readOnly = tool.Name is "browser_read" or "browser_inspect" or "browser_wait" or "browser_diagnostics"
            || tool.Name == "browser_tabs" && action == "tabs";
        var domain = tool.Name == "browser_navigate" && action is not ("back" or "forward" or "reload")
            && Uri.TryCreate(Argument(arguments, "text"), UriKind.Absolute, out var url)
            && url.Scheme is "http" or "https" ? url.Host : null;
        return new ToolCallPresentation(title, domain, readOnly ? ToolSafety.ReadOnly : ToolSafety.Mutating);
    }

    protected override ToolResultPresentation Describe(
        ToolRef tool, JsonElement? arguments, JsonElement? structured, ToolCallResult result) =>
        new(tool.Name == "browser_screenshot" ? "Screenshot saved" : "Completed", ToolResultSeverity.Ok, [], null);
}

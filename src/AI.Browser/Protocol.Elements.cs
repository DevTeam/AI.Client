namespace AI.Browser;

using System.Text.Json;
using AI.Contracts;

internal sealed partial class Protocol
{
    private int? snapshotContext;

    public void Invalidate() => snapshotContext = null;

    private async Task<int> CreateWorldAsync()
    {
        using var tree = JsonDocument.Parse(await Call("Page.getFrameTree"));
        var frameId = tree.RootElement.GetProperty("frameTree").GetProperty("frame").GetProperty("id").GetString();
        using var world = JsonDocument.Parse(await Call("Page.createIsolatedWorld",
            JsonSerializer.Serialize(new { frameId, worldName = "AI.Browser" })));
        return world.RootElement.GetProperty("executionContextId").GetInt32();
    }

    private async Task<string?> EvaluateAsync(string expression, int contextId)
    {
        using var reply = JsonDocument.Parse(await Call("Runtime.evaluate",
            JsonSerializer.Serialize(new { expression, contextId, returnByValue = true, timeout = 1000 })));
        return reply.RootElement.TryGetProperty("result", out var result) &&
            result.TryGetProperty("value", out var value) ? value.GetRawText() : null;
    }

    public async Task<string?> EvaluatePageAsync(string script) => await EvaluateAsync(script, await CreateWorldAsync());

    public async Task<BrowserResult> DiagnosticsAsync()
    {
        var data = await EvaluateAsync("""
            (()=>{
                const entries=performance.getEntriesByType('resource').slice(-100);
                return {coverage:'DOM events and Resource Timing, last 100 resources',
                    errors:globalThis.errorCounts||null,resources:entries.length,
                    httpErrors:entries.filter(e=>e.responseStatus>=400).length};
            })()
            """, await CreateWorldAsync());
        return new(Data: data);
    }

    public async Task<BrowserResult> InspectAsync()
    {
        snapshotContext = await CreateWorldAsync();
        var data = await EvaluateAsync(ElementScripts.Inspect, snapshotContext.Value);
        return data == null ? new("Inspection failed.") : new(Data: data);
    }

    public async Task<BrowserResult> ActAsync(BrowserCommand command)
    {
        if (snapshotContext is not { } context || command.Reference is not { Length: > 0 and < 100 } ||
            command.Text?.Length > 1024) return new("Refresh the element snapshot.");
        Invalidate();
        try
        {
            var data = await EvaluateAsync(ElementScripts.Act(command), context);
            if (data == null || data == "null") return new("Stale, covered or unsupported element. Inspect again.");
            var point = JsonSerializer.Deserialize<double[]>(data)!;
            return new(Data: "DOM action dispatched. Inspect the result.", X: point[0], Y: point[1]);
        }
        catch (InvalidOperationException)
        {
            return new("Page changed. Outcome unknown. Inspect before retrying.");
        }
    }
}

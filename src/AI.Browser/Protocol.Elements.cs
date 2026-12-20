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
        var data = await EvaluateAsync("""
            (()=>{
                const nodes = globalThis.targets = new Map(), items=[];
                const prefix=crypto.getRandomValues(new Uint32Array(3)).join('-');
                for (const e of document.querySelectorAll('button,input,textarea,select,a[href],[role],[contenteditable=true]')) {
                    if (items.length===60) break;
                    const r=e.getBoundingClientRect(), x=r.x+r.width/2, y=r.y+r.height/2;
                    if (!r.width || !r.height || !e.contains(document.elementFromPoint(x,y))) continue;
                    const ref=prefix+'-'+items.length;
                    nodes.set(ref,e);
                    const role=e.getAttribute('role') || e.type || e.localName;
                    const name=e.getAttribute('aria-label') || e.labels?.[0]?.innerText ||
                        e.placeholder || (e.matches('a,button') ? e.innerText : '');
                    items.push({ref,role:role.slice(0,40),name:name.slice(0,120),disabled:!!e.disabled,
                        x:x/innerWidth,y:y/innerHeight,width:r.width,height:r.height});
                }
                return items;
            })()
            """, snapshotContext.Value);
        return data == null ? new("Inspection failed.") : new(Data: data);
    }

    public async Task<BrowserResult> ActAsync(BrowserCommand command)
    {
        if (snapshotContext is not { } context || command.Reference is not { Length: > 0 and < 100 } ||
            command.Text?.Length > 1024) return new("Refresh the element snapshot.");
        Invalidate();
        try
        {
            var data = await EvaluateAsync($$"""
                (()=>{
                    const e=globalThis.targets?.get({{JsonSerializer.Serialize(command.Reference)}});
                    if (!e?.isConnected || e.disabled || e.matches('input[type=password],input[type=file]')) return null;
                    const r=e.getBoundingClientRect(), x=r.x+r.width/2, y=r.y+r.height/2;
                    if (!e.contains(document.elementFromPoint(x,y))) return null;
                    const action={{JsonSerializer.Serialize(command.Action)}}, text={{JsonSerializer.Serialize(command.Text)}};
                    if (action==='click') e.click();
                    else if (action==='fill' && typeof text==='string' && !e.readOnly && e.matches('input,textarea')) {
                        Object.getOwnPropertyDescriptor(e instanceof HTMLInputElement ?
                            HTMLInputElement.prototype : HTMLTextAreaElement.prototype,'value').set.call(e,text);
                        e.dispatchEvent(new Event('input',{bubbles:true}));
                        e.dispatchEvent(new Event('change',{bubbles:true}));
                    } else if (action==='select' && e.matches('select') && Array.from(e.options).some(o=>o.value===text)) {
                        e.value=text;
                        e.dispatchEvent(new Event('change',{bubbles:true}));
                    } else return null;
                    return [x/innerWidth,y/innerHeight];
                })()
                """, context);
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

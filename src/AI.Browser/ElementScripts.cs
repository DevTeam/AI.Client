namespace AI.Browser;

using AI.Contracts;
using System.Text.Json;

internal static class ElementScripts
{
    internal const string Observe = """
                globalThis.errorCounts={script:0,resource:0,rejection:0};
                addEventListener('error',e=>errorCounts[e.target===window?'script':'resource']++,true);
                addEventListener('unhandledrejection',()=>errorCounts.rejection++);
                """;

    internal const string Diagnostics = """
            (()=>{
                const entries=performance.getEntriesByType('resource').slice(-100);
                return {coverage:'DOM events and Resource Timing, last 100 resources',
                    errors:globalThis.errorCounts||null,resources:entries.length,
                    failures:entries.filter(e=>e.responseStatus>=400).slice(-10)
                        .map(e=>({origin:new URL(e.name).origin,status:e.responseStatus})),
                    httpErrors:entries.filter(e=>e.responseStatus>=400).length};
            })()
            """;

    internal static string Inspect(int limit) => InspectTemplate.Replace("MAX_ITEMS",
        Math.Clamp(limit, 1, 120).ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);

    internal static (int Width, int Height)? Size(string? name) => name switch
    {
        "phone" => (390, 844),
        "tablet" => (768, 1024),
        "desktop" => (1280, 720),
        _ when name?.Split('x') is [var w, var h] && int.TryParse(w, out var width) && int.TryParse(h, out var height)
            && width is >= 240 and <= 2560 && height is >= 240 and <= 2560 => (width, height),
        _ => null
    };

    private const string InspectTemplate = """
            (()=>{
                const nodes = globalThis.targets = new Map(), items=[];
                const prefix=crypto.getRandomValues(new Uint32Array(3)).join('-');
                for (const e of document.querySelectorAll('button,input,textarea,select,a[href],[role],[contenteditable=true]')) {
                    if (items.length===MAX_ITEMS) break;
                    const r=e.getBoundingClientRect(), x=r.x+r.width/2, y=r.y+r.height/2;
                    if (!r.width || !r.height || !e.contains(document.elementFromPoint(x,y))) continue;
                    const ref=prefix+'-'+items.length;
                    nodes.set(ref,e);
                    const role=e.getAttribute('role') || e.type || e.localName;
                    const name=e.getAttribute('aria-label') || e.labels?.[0]?.innerText ||
                        e.placeholder || (e.matches('a,button') ? e.innerText : '');
                    const link=e.matches('a[href]') ? new URL(e.href,document.baseURI) : null;
                    const href=link && ['https:','http:'].includes(link.protocol) && !link.username && !link.password
                        && link.href.length<=2048 ? link.href : undefined;
                    const options=e.matches('select') ? Array.from(e.options).slice(0,25).map(o=>({
                        label:o.label.slice(0,100),value:o.value.slice(0,120),selected:o.selected,disabled:o.disabled})) : undefined;
                    items.push({ref,href,options,checked:e.matches('[type=checkbox],[type=radio]')?e.checked:undefined,role:role.slice(0,40),name:name.slice(0,120),disabled:!!e.disabled,
                        x:x/innerWidth,y:y/innerHeight,width:r.width,height:r.height});
                }
                return items;
            })()
            """;

    internal static string Act(BrowserCommand command) => $$"""
                (()=>{
                    const e=globalThis.targets?.get({{JsonSerializer.Serialize(command.Reference)}});
                    globalThis.targets?.clear();
                    if (!e?.isConnected || e.disabled || e.matches('input[type=password],input[type=file]')) return null;
                    const r=e.getBoundingClientRect(), x=r.x+r.width/2, y=r.y+r.height/2;
                    if (!e.contains(document.elementFromPoint(x,y))) return null;
                    const action={{JsonSerializer.Serialize(command.Action)}}, text={{JsonSerializer.Serialize(command.Text)}};
                    if (action==='click') e.click();
                    else if (action==='fill' && e.isContentEditable && typeof text==='string') {
                        e.textContent=text;
                        e.dispatchEvent(new Event('input',{bubbles:true}));
                    } else if (action==='fill' && typeof text==='string' && !e.readOnly && e.matches('input,textarea')) {
                        Object.getOwnPropertyDescriptor(e instanceof HTMLInputElement ?
                            HTMLInputElement.prototype : HTMLTextAreaElement.prototype,'value').set.call(e,text);
                        e.dispatchEvent(new Event('input',{bubbles:true}));
                        e.dispatchEvent(new Event('change',{bubbles:true}));
                    } else if (action==='select' && e.matches('select') ) {
                        const options=Array.from(e.options).filter(o=>!o.matches(':disabled'));
                        const matches=options.filter(o=>o.value===text);
                        const found=matches.length ? matches : options.filter(o=>o.label===text);
                        if(found.length!==1) return null;
                        e.selectedIndex=found[0].index;
                        e.dispatchEvent(new Event('input',{bubbles:true}));
                        e.dispatchEvent(new Event('change',{bubbles:true}));
                    } else return null;
                    return [x/innerWidth,y/innerHeight];
                })()
                """;
}

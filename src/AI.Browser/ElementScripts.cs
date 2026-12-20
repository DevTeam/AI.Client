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
                    httpErrors:entries.filter(e=>e.responseStatus>=400).length};
            })()
            """;

    internal const string Inspect = """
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
                """;
}

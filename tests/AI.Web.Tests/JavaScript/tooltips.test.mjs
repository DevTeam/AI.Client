import { readFileSync } from "node:fs";
import { createContext, runInContext } from "node:vm";
import { test } from "node:test";
import assert from "node:assert/strict";

const source = readFileSync(new URL("../../../src/AI.Web/wwwroot/js/tooltips.js", import.meta.url), "utf8");

// The one tooltip of the app. A title is read while the pointer already rests on the control, so
// the pause before it appears has to answer the pointer rather than be noticed as a delay; it is
// still a pause, so a pointer crossing rows does not flash a tooltip for each of them.
function fixture() {
    const listeners = new Map();
    const delays = [];
    class Element {
        constructor(title) {
            this.dataset = {};
            this.attributes = new Map([["title", title]]);
        }
        closest() { return this; }
        getAttribute(name) { return this.attributes.get(name) ?? null; }
        setAttribute(name, value) { this.attributes.set(name, value); }
        hasAttribute(name) { return this.attributes.has(name); }
        removeAttribute(name) { this.attributes.delete(name); }
        get textContent() { return ""; }
        getBoundingClientRect() { return { left: 10, right: 26, top: 10, bottom: 26 }; }
        get isConnected() { return true; }
    }
    const tooltip = {
        hidden: true, dataset: {}, style: {}, offsetWidth: 120, offsetHeight: 30,
        setAttribute() {}, replaceChildren() {}
    };
    const document = {
        body: { appendChild() {} },
        createElement: () => tooltip,
        addEventListener(type, handler) { listeners.set(type, handler); }
    };
    const context = createContext({
        Element, document, window: { addEventListener() {} },
        setTimeout: (callback, delay) => { delays.push(delay); return delays.length; },
        clearTimeout() {}
    });
    runInContext(source, context);
    return { listeners, delays, tooltip, hover: title => listeners.get("pointerover")({ target: new Element(title) }) };
}

test("the tooltip answers the pointer instead of pausing noticeably", () => {
    const f = fixture();

    f.hover("Project menu");

    assert.equal(f.delays.length, 1, "a hovered title is scheduled to appear");
    assert.ok(f.delays[0] > 0, "a delay remains, so crossing rows does not flash tooltips");
    assert.ok(f.delays[0] <= 250, `the tooltip waited ${f.delays[0]}ms, which reads as nothing happening`);
});

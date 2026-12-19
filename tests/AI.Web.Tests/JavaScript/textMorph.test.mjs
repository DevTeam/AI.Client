import { readFileSync } from "node:fs";
import { createContext, runInContext } from "node:vm";
import { test } from "node:test";
import assert from "node:assert/strict";

const source = readFileSync(new URL("../../../src/AI.Web/wwwroot/js/textMorph.js", import.meta.url), "utf8");

// Settings → Appearance → Animations is the one switch over the activity line's motion. The system's
// reduced-motion preference must not hide the decode: Windows reports it for everyone who turns off
// "Show animations in Windows", so honouring it there hid the effect from someone who wants it.
// Blazor writes the line's state into data-activity-* attributes, so a state change is one attribute
// write, reported by the observer; the script owns the text inside the line.
function fixture({ systemReducedMotion = false, animations } = {}) {
    const observers = [];
    const root = { dataset: animations === undefined ? {} : { animations: String(animations) } };
    let now = 1000;
    class Element {
        constructor(className) {
            this.className = className;
            this.dataset = {};
            this.children = [];
            this.style = {};
            this.textContent = "";
            this.isConnected = true;
            this.classList = { toggle() {} };
        }
        matches(selector) {
            return selector === ".turn-activity[data-activity-kind]" && this.className.includes("turn-activity");
        }
        querySelector(selector) {
            return this.children.find(child => child.className === selector.slice(1)) ?? null;
        }
        querySelectorAll() {
            return this.lines ?? [];
        }
        setAttribute(name, value) {
            this.attributes = { ...(this.attributes ?? {}), [name]: value };
        }
        removeAttribute(name) {
            delete this.attributes?.[name];
        }
        replaceChildren(...nodes) {
            this.children = nodes;
        }
        getBoundingClientRect() {
            return { width: 40 };
        }
    }
    const line = new Element("turn-activity");
    Object.assign(line.dataset, { activityKind: "tool", activityTitle: "Reading file", activityCount: "", activityDetail: "" });
    const title = new Element("turn-activity-title");
    line.children = [title, new Element("turn-activity-count"), new Element("turn-activity-detail")];
    const body = new Element("body");
    body.lines = [line];
    const document = {
        body,
        documentElement: root,
        createElement: () => new Element("span"),
        addEventListener() {}
    };
    const math = Object.create(Math);
    // Every unsettled letter is the first of the alphabet, so the decoding text is the same each run.
    math.random = () => 0;
    const context = createContext({
        document,
        Element,
        Math: math,
        matchMedia: () => ({ matches: systemReducedMotion, addEventListener() {} }),
        performance: { now: () => now },
        requestAnimationFrame() {},
        setInterval: () => 1,
        clearInterval() {},
        setTimeout: () => 2,
        clearTimeout() {},
        MutationObserver: class {
            constructor(callback) {
                observers.push(this);
                this.callback = callback;
            }
            observe() {}
        }
    });
    runInContext(source, context);
    // One attribute write of the line's state, as Blazor does it.
    const report = () => observers.at(-1).callback([{ type: "attributes", target: line }]);
    return {
        title,
        // The line is told a new state, and the clock runs on until the script has shown it.
        show: (state, elapsedMs = 2000) => {
            Object.assign(line.dataset, state);
            now += elapsedMs;
            report();
        }
    };
}

test("the line shows its first state at once, without decoding it", () => {
    const f = fixture();

    assert.equal(f.title.textContent, "Reading file");
});

test("the decode plays while the app's animations are on, whatever the system prefers", () => {
    const f = fixture({ systemReducedMotion: true, animations: true });

    // The hold of the first state and the pause before "Thinking…" both have to run out.
    f.show({ activityKind: "thinking", activityTitle: "Thinking…" }, 0);
    f.show({ activityKind: "thinking", activityTitle: "Thinking…" });

    const [, tail] = f.title.children;
    assert.ok(tail, "the changing text is written into a decoding tail");
    assert.equal(tail.className, "text-morph-tail");
    assert.notEqual(tail.textContent, "Thinking…", "the text decodes instead of appearing at once");
    assert.match(tail.textContent, /a{3}/, "a word not yet settled is drawn in random letters");
});

test("turning the app's animations off replaces the text at once", () => {
    const f = fixture({ animations: false });

    f.show({ activityKind: "thinking", activityTitle: "Thinking…" }, 0);
    f.show({ activityKind: "thinking", activityTitle: "Thinking…" });

    assert.equal(f.title.textContent, "Thinking…");
    assert.equal(f.title.children.length, 0, "no decoding tail is built while motion is off");
});

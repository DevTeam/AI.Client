import { createCursor, pressCursor } from "./navigationCue.js";

export function show(grip, x, y, click) {
    const card = grip?.closest(".browser-card");
    if (!card) return;
    draw(card.querySelector(".browser-pointer"), x, y, click);
    draw(card.nextElementSibling?.matches(".browser-side") && card.nextElementSibling.querySelector(".browser-pointer"), x, y, click);
}

function draw(layer, x, y, click) {
    if (!layer?.isConnected) return;
    if (x == null || y == null) {
        layer.replaceChildren();
        return;
    }
    const cursor = layer.firstElementChild ?? createCursor("browser-cursor");
    cursor.style.left = (100 * x) + "%";
    cursor.style.top = (100 * y) + "%";
    if (!cursor.isConnected) layer.append(cursor);
    if (click) pressCursor(cursor);
}

export function resizeCard(grip) {
    const card = grip?.closest(".browser-card");
    if (!card || grip.dataset.bound) return;
    grip.dataset.bound = "true";
    const key = "ai-client.browser-height.v1";
    let height = 50, drag = null;
    function apply(value, save = false) {
        height = Math.min(75, Math.max(25, Math.round(value)));
        card.style.setProperty("--browser-height", height + "dvh");
        grip.setAttribute("aria-valuenow", height);
        grip.setAttribute("aria-valuetext", height + "%");
        if (save) {
            try { localStorage.setItem(key, String(height)); } catch { }
        }
    }
    grip.setAttribute("aria-valuemin", "25");
    grip.setAttribute("aria-valuemax", "75");
    try { height = Number(localStorage.getItem(key)) || 50; } catch { }
    apply(height);
    grip.addEventListener("pointerdown", event => {
        if (event.button !== 0 || drag) return;
        grip.setPointerCapture(event.pointerId);
        drag = { id: event.pointerId, y: event.clientY, height };
    });
    grip.addEventListener("pointermove", event => {
        if (drag?.id !== event.pointerId) return;
        apply(drag.height + (drag.y - event.clientY) * 100 / window.innerHeight);
    });
    grip.addEventListener("lostpointercapture", () => {
        drag = null;
        apply(height, true);
    });
    grip.addEventListener("dblclick", () => apply(50, true));
    grip.addEventListener("keydown", event => {
        const sizes = { ArrowUp: height + 5, ArrowDown: height - 5, Home: 25, End: 75, Enter: 50 };
        if (!Object.hasOwn(sizes, event.key)) return;
        event.preventDefault();
        apply(sizes[event.key], true);
    });
}

export function resizePanel(handle) {
    const panel = handle?.closest(".browser-side");
    const shell = panel?.closest(".workspace-shell");
    if (!shell || handle.dataset.bound) return;
    handle.dataset.bound = "true";
    const key = "ai-client.browser-panel-width.v1";
    let drag = null;
    function apply(width, save = false) {
        if (width) shell.style.setProperty("--browser-preferred", width + "px");
        else shell.style.removeProperty("--browser-preferred");
        const actual = Math.round(panel.getBoundingClientRect().width);
        handle.setAttribute("aria-valuenow", Math.round(100 * actual / innerWidth));
        handle.setAttribute("aria-valuetext", actual + " pixels");
        if (save) {
            try {
                if (width) localStorage.setItem(key, String(actual));
                else localStorage.removeItem(key);
            } catch { }
        }
    }
    let saved;
    try { saved = Number(localStorage.getItem(key)); } catch { }
    apply(saved);
    handle.addEventListener("pointerdown", event => {
        if (event.button !== 0 || drag) return;
        handle.setPointerCapture(event.pointerId);
        drag = { id: event.pointerId, x: event.clientX, width: panel.getBoundingClientRect().width };
    });
    handle.addEventListener("pointermove", event => {
        if (drag?.id !== event.pointerId) return;
        apply(Math.max(1, drag.width + drag.x - event.clientX));
    });
    handle.addEventListener("lostpointercapture", () => {
        drag = null;
        apply(panel.getBoundingClientRect().width, true);
    });
    handle.addEventListener("dblclick", () => apply(null, true));
    handle.addEventListener("keydown", event => {
        if (!["ArrowLeft", "ArrowRight", "Enter"].includes(event.key)) return;
        event.preventDefault();
        apply(event.key === "Enter" ? null : panel.getBoundingClientRect().width +
            (event.key === "ArrowLeft" ? 32 : -32), true);
    });
}

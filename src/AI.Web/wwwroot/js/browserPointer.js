import { createCursor, pressCursor } from "./navigationCue.js";

export function show(layer, x, y, click) {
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

// The frontend runs in its own process on a separate origin from the API, so a relative
// URL like "api/runs/events" used to work only when both were served from the same origin.
// Now we expect an absolute base URL (e.g. `http://localhost:52173/`) and append the API path
// ourselves. Trailing slashes on the base are tolerated.
export function subscribe(baseUrl, dotNetReference) {
    const trimmed = (baseUrl || "").replace(/\/+$/, "");
    const url = trimmed + "/api/runs/events";
    const controller = new AbortController();
    // Every frame after the first is a change against the one before it, so none may be skipped.
    // Frames that arrive while the page is still applying earlier ones go over together, and the
    // page draws once for all of them: drawing each on its own kept the page busy for as long as
    // a run streamed, and typing in the composer waited behind it.
    let pending = [];
    let dispatching = false;
    let disposed = false;
    const dispatch = async () => {
        if (dispatching || disposed) return;
        dispatching = true;
        try {
            while (pending.length > 0 && !disposed) {
                const frames = pending;
                pending = [];
                await dotNetReference.invokeMethodAsync("OnRunSnapshots", frames);
            }
        } catch (error) {
            if (!disposed) console.error("Run snapshot could not be applied", error);
        } finally {
            dispatching = false;
        }
    };
    const onSnapshot = data => { pending.push(data); void dispatch(); };
    // The Host says only that something changed, never what. One pending reload is enough however
    // many signals arrive while it runs, so they collapse into a flag rather than a queue.
    let reloadPending = false;
    let reloading = false;
    const reload = async () => {
        if (reloading || disposed) return;
        reloading = true;
        try {
            while (reloadPending && !disposed) {
                reloadPending = false;
                await dotNetReference.invokeMethodAsync("OnApplicationDataChanged");
            }
        } catch (error) {
            if (!disposed) console.error("Application data could not be reloaded", error);
        } finally {
            reloading = false;
        }
    };
    const onDataChanged = () => {
        reloadPending = true;
        void reload();
    };
    // fetch can send the browser grant in a header; EventSource cannot. The same parser is used
    // for the local UI, the development server, and the published website.
    // The stream is the one request that is always open, so it also tells the page whether the
    // Host is reachable. Only changes are reported.
    let reported = null;
    let retryDelay = 2000;
    const report = status => {
        if (disposed || status === reported) return;
        reported = status;
        void dotNetReference.invokeMethodAsync("OnHostConnectionChanged", status);
    };
    const readEvents = async () => {
        while (!disposed) {
            try {
                const token = window.aiHostBridge?.token();
                const response = await fetch(url, {
                    headers: token ? { Authorization: `Bearer ${token}` } : {},
                    signal: controller.signal,
                    cache: "no-store"
                });
                if (response.status === 401) report("unauthorized");
                if (!response.ok || !response.body) throw new Error(`Events returned ${response.status}`);
                report("connected");
                retryDelay = 2000;
                const reader = response.body.getReader();
                const decoder = new TextDecoder();
                let pending = "";
                while (!disposed) {
                    const { value, done } = await reader.read();
                    if (done) break;
                    pending = (pending + decoder.decode(value, { stream: true })).replace(/\r\n/g, "\n");
                    let end;
                    while ((end = pending.indexOf("\n\n")) >= 0) {
                        const frame = pending.slice(0, end);
                        pending = pending.slice(end + 2);
                        const event = frame.split("\n").find(line => line.startsWith("event: "))?.slice(7);
                        const data = frame.split("\n").filter(line => line.startsWith("data: ")).map(line => line.slice(6)).join("\n");
                        if (event === "snapshot") onSnapshot(data);
                        else if (event === "data-changed") onDataChanged();
                        else if (event === "navigate") void dotNetReference.invokeMethodAsync("OnNavigateRequested", data)
                            .catch(error => { if (!disposed) console.error("Navigation could not be applied", error); });
                    }
                }
            } catch (error) {
                if (!disposed) {
                    if (reported === "connected" || reported === null) console.warn("Run events disconnected", error);
                    if (reported !== "unauthorized") report("offline");
                }
            }
            if (!disposed) {
                await new Promise(resolve => setTimeout(resolve, retryDelay));
                retryDelay = Math.min(retryDelay * 2, 30000);
            }
        }
    };
    void readEvents();
    return { dispose: () => { disposed = true; pending = []; reloadPending = false; controller.abort(); } };
}
export function isFocused() { return document.visibilityState === "visible" && document.hasFocus(); }

export function watchFocus(dotNetReference) {
    const handler = () => dotNetReference.invokeMethodAsync("OnApplicationFocusChanged", isFocused());
    window.addEventListener("focus", handler); window.addEventListener("blur", handler); document.addEventListener("visibilitychange", handler);
    return { dispose: () => { window.removeEventListener("focus", handler); window.removeEventListener("blur", handler); document.removeEventListener("visibilitychange", handler); } };
}

export function watchUserActivity(dotNetReference, idleSeconds) {
    const idleMs = idleSeconds * 1000;
    const heartbeatMs = 10000;
    const inputs = ["pointerdown", "keydown", "wheel", "touchstart", "input"];
    let lastActivity = performance.now();
    let lastReported = null;
    let idleTimer;
    const report = active => {
        lastReported = active;
        void dotNetReference.invokeMethodAsync("OnUserActivityChanged", active).catch(() => {});
    };
    const check = (renew = false) => {
        clearTimeout(idleTimer);
        const remaining = idleMs - (performance.now() - lastActivity);
        const active = isFocused() && remaining > 0;
        if (active !== lastReported || (active && renew)) report(active);
        if (active) idleTimer = setTimeout(check, remaining);
    };
    const onInput = event => {
        if (!event.isTrusted || !isFocused()) return;
        lastActivity = performance.now();
        check();
    };
    const onFocusChange = () => {
        if (isFocused()) lastActivity = performance.now();
        check();
    };
    for (const input of inputs) window.addEventListener(input, onInput, { capture: true, passive: true });
    window.addEventListener("focus", onFocusChange);
    window.addEventListener("blur", onFocusChange);
    document.addEventListener("visibilitychange", onFocusChange);
    const heartbeat = setInterval(() => check(true), heartbeatMs);
    check();
    return {
        dispose: () => {
            clearInterval(heartbeat);
            clearTimeout(idleTimer);
            for (const input of inputs) window.removeEventListener(input, onInput, true);
            window.removeEventListener("focus", onFocusChange);
            window.removeEventListener("blur", onFocusChange);
            document.removeEventListener("visibilitychange", onFocusChange);
            if (lastReported) report(false);
        }
    };
}

export function watchEscape(dotNetReference) {
    const locallyHandled = ".search-drawer-input, .sidebar-inline-editor, .queue-item input, .message-branch-indicator, .message-review-editor, .message-review-toggle, .message-review-comments, .review-comment-editor";
    // A settings list filter with a query spends Escape on clearing it. Blazor WebAssembly clears it
    // inside the same key event, before this document listener runs, so whether it had a query is
    // read in the capture phase, ahead of every handler.
    let clearsFilter = false;
    const capture = event => {
        clearsFilter = event.key === "Escape" && event.target instanceof HTMLInputElement
            && event.target.matches(".settings-filter-input") && event.target.value !== "";
    };
    const handler = event => {
        if (event.key !== "Escape" || event.repeat || event.defaultPrevented || clearsFilter) return;
        const target = event.target instanceof Element ? event.target : null;
        if (target?.closest(locallyHandled)) return;
        // Settings drawers save on close, and a field commits its value on change, which only
        // fires on blur: blur first so the last edit is bound before the save reads it.
        if (target?.closest(".permissions-drawer") && document.activeElement instanceof HTMLElement) document.activeElement.blur();
        void dotNetReference.invokeMethodAsync("OnEscapePressed");
    };
    window.addEventListener("keydown", capture, true);
    document.addEventListener("keydown", handler);
    return {
        dispose: () => {
            window.removeEventListener("keydown", capture, true);
            document.removeEventListener("keydown", handler);
        }
    };
}

export function showReviewSubmenu(triggerId, popupId) {
    const trigger = document.getElementById(triggerId);
    const popup = document.getElementById(popupId);
    if (!trigger || !popup) return;
    if (!popup.matches(":popover-open")) popup.showPopover();
    const anchor = trigger.getBoundingClientRect();
    const width = popup.getBoundingClientRect().width;
    const height = popup.getBoundingClientRect().height;
    const gap = 6;
    let left = anchor.right + gap;
    if (left + width + gap > window.innerWidth) left = anchor.left - width - gap;
    popup.style.left = `${Math.max(gap, Math.min(left, window.innerWidth - width - gap))}px`;
    popup.style.top = `${Math.max(gap, Math.min(anchor.top, window.innerHeight - height - gap))}px`;
    popup.querySelector("button")?.focus();
}

export function hideReviewSubmenus() {
    document.querySelectorAll(".review-submenu:popover-open").forEach(popup => popup.hidePopover());
}

/**
 * Closes a right-hand drawer or review on a press anywhere outside it without swallowing that press: the
 * backdrop no longer catches clicks, so one click both closes the drawer and opens the chat (or
 * whatever else) under the pointer. Listening in the capture phase lets the close start before
 * the target's own handler runs. The Connections/MCP buttons are left to their own handler.
 */
export function watchDrawerDismiss(dotNetReference) {
    const handler = event => {
        if (event.button !== 0) return;
        // Not one that is only sliding out (drawerTransitions.js): it is closed already.
        const drawer = document.querySelector(".permissions-drawer:not(.is-leaving), .review-workspace:not(.is-leaving)");
        const target = event.target instanceof Element ? event.target : null;
        if (!drawer || !target || target.closest(".permissions-drawer, .review-workspace, .modal-backdrop, .drawer-resizer, .sidebar-global-nav, .toast-region, .history-notifications-button")) return;
        if (drawer.matches(".browser-side") && (target.closest(".browser-card") || window.matchMedia("(min-width: 90rem)").matches)) return;
        // A small drawer docked beside the chat on a wide window (drawerLayout.js) stays while the
        // chat is used; its close button and Escape still close it.
        if (drawer.matches(".permissions-drawer:not(.is-wide)") && window.matchMedia("(min-width: 100rem)").matches) return;
        // Same reason as on Escape: commit the focused field before the settings drawer saves.
        if (document.activeElement instanceof HTMLElement && drawer.contains(document.activeElement)) document.activeElement.blur();
        void dotNetReference.invokeMethodAsync("OnDrawerDismissed");
    };
    document.addEventListener("pointerdown", handler, true);
    return { dispose: () => document.removeEventListener("pointerdown", handler, true) };
}

// The branch picker's menu sits inside the transcript's stacking context, where a full-screen
// backdrop would cover the menu too; a press anywhere outside the picker closes it instead, and
// still reaches its target.
export function watchBranchPickerDismiss(dotNetReference) {
    const handler = event => {
        if (event.button !== 0 || !document.querySelector(".branch-picker-menu")) return;
        const target = event.target instanceof Element ? event.target : null;
        // Only the button and the menu: the indicator row spans the column, and a press beside the
        // button is a press outside. A picker's own button toggles it, another's opens that one.
        if (!target || target.closest(".branch-picker-trigger, .branch-picker-menu")) return;
        void dotNetReference.invokeMethodAsync("OnBranchPickerDismissed");
    };
    document.addEventListener("pointerdown", handler, true);
    return { dispose: () => document.removeEventListener("pointerdown", handler, true) };
}

export function watchQueueDrag(dotNetReference) {
    let source = null;
    let target = null;
    const clear = () => {
        document.querySelectorAll(".queue-item.dragging, .queue-item.drop-target").forEach(item => item.classList.remove("dragging", "drop-target"));
        source = null; target = null;
    };
    const down = event => {
        const handle = event.target instanceof Element ? event.target.closest(".queue-drag-handle") : null;
        const item = handle?.closest(".queue-item[data-queue-id]");
        if (!item || event.button !== 0) return;
        event.preventDefault();
        source = item;
        target = item;
        source.classList.add("dragging");
        handle.setPointerCapture?.(event.pointerId);
    };
    const move = event => {
        if (!source) return;
        event.preventDefault();
        const item = document.elementFromPoint(event.clientX, event.clientY)?.closest(".queue-item[data-queue-id]");
        if (!item) return;
        target?.classList.remove("drop-target");
        target = item;
        if (target !== source) target.classList.add("drop-target");
    };
    const up = event => {
        if (!source) return;
        event.preventDefault();
        const sourceId = source.dataset.queueId;
        const targetId = target?.dataset.queueId;
        clear();
        if (sourceId && targetId && sourceId !== targetId) dotNetReference.invokeMethodAsync("DropQueuedMessageAsync", sourceId, targetId);
    };
    document.addEventListener("pointerdown", down); document.addEventListener("pointermove", move); document.addEventListener("pointerup", up); document.addEventListener("pointercancel", clear);
    return { dispose: () => { document.removeEventListener("pointerdown", down); document.removeEventListener("pointermove", move); document.removeEventListener("pointerup", up); document.removeEventListener("pointercancel", clear); } };
}

// Compatibility for clients that were already open while the notifications UI was removed.
// These exports intentionally do nothing and can be deleted after old tabs can no longer exist.
export async function enableNotifications() { return "denied"; }
export function notificationsEnabled() { return false; }
export function notify() {}

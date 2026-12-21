// Keep a round summary under the pointer when its in-flow details grow upward.
export function captureHeader(header) {
    return header.closest(".workspace-messages") ? header.getBoundingClientRect().top : null;
}

export function restoreHeader(header, top) {
    const scroller = header.closest(".workspace-messages");
    if (scroller) scroller.scrollTop += header.getBoundingClientRect().top - top;
}

// Resolve the intrinsic size before the summary restores its scroll position.
export async function decodeSnapshot(source) {
    const image = new Image();
    image.src = source;
    await image.decode();
}

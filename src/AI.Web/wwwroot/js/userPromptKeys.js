// A question answered by reply buttons promises "press 1–N" and a click on any answer. Its own
// @onkeydown hears a key only while the focus is inside the card, and a question that arrives beside
// the chat — an overlay, a guide step — never takes the focus from what the person was doing, so the
// digits and arrows it advertises went nowhere. This listener is the same answer the directory picker
// uses: take the keys at the document, and leave alone every key that belongs to something else.
//
// It runs in the bubble phase, so a control that handled the key first (event.defaultPrevented) keeps
// it. Cards take turns: the one attached last is the one on top, and the one below answers again once
// it is disposed.
const attached = [];

// A field the person is typing in keeps every key: a digit is text there, and an arrow walks the
// caret, the radio group or a slider.
const textEntry = element => element instanceof HTMLElement
    && (element.isContentEditable || element.matches("input, textarea, select"));

// What an arrow walks: every answer the card can be given. A reply button presses itself with Enter,
// so the arrows only have to hand the focus over.
const answerSelector = ".user-prompt-reply:not(:disabled)";

const focused = () => document.activeElement instanceof HTMLElement ? document.activeElement : null;

// Arrows belong to a list, a menu, an editor or a control that has the focus. They are the card's
// when the focus is already in it, and when nothing holds it at all — which is how a question that
// appeared beside the chat is found again without a click first.
const takesArrows = (section) => {
    const holder = focused();
    return section.contains(holder) || !holder || holder === document.body || holder === document.documentElement;
};

// A question beside the chat is the next thing to answer, and the focus is how a keyboard and a
// screen reader find it: without it the card is a panel the person is not told about. It is not
// taken from someone who is typing — a half-written message wins over a question — nor from
// another dialog, whose controls are the ones the person is on.
export function claimFocus(section) {
    if (!section || !section.isConnected) return false;
    if (document.querySelector('[aria-modal="true"], dialog[open]')) return false;
    const holder = focused();
    if (holder && holder !== document.body && holder !== document.documentElement) {
        if (textEntry(holder)) return false;
        if (holder.closest('[role="dialog"], dialog[open]')) return false;
    }
    section.focus({ preventScroll: true });
    return focused() === section;
}

export function attach(section, owner) {
    const handler = event => {
        const current = attached[attached.length - 1];
        if (!current || current.section !== section) return;
        if (!section.isConnected || event.defaultPrevented || event.isComposing || event.repeat) return;
        if (event.ctrlKey || event.altKey || event.metaKey || event.shiftKey) return;
        // Only a card that advertises the keys answers them; a form is ticked in the question that
        // holds the focus, and its digits are the card's own handler's.
        if (section.dataset.promptKeys !== "true") return;
        const target = event.target instanceof Element ? event.target : null;
        if (textEntry(target)) return;
        // Nothing behind a modal dialog is reachable by pointer, so it is not by keyboard either.
        if (document.querySelector('[aria-modal="true"], dialog[open]')) return;
        const arrows = event.key === "ArrowUp" || event.key === "ArrowDown";
        const digit = /^[1-9]$/.test(event.key);
        if (!arrows && !digit) return;
        if (!arrows && section.contains(target)) return;
        if (arrows && !takesArrows(section)) return;
        event.preventDefault();
        if (!arrows) {
            void owner.invokeMethodAsync("OnPromptShortcut", event.key).catch(() => {});
            return;
        }
        const answers = [...section.querySelectorAll(answerSelector)];
        if (answers.length === 0) return;
        const at = answers.indexOf(focused());
        const step = event.key === "ArrowDown" ? 1 : -1;
        answers[at < 0 ? (step > 0 ? 0 : answers.length - 1) : (at + step + answers.length) % answers.length].focus();
    };
    const entry = { section, owner, handler };
    attached.push(entry);
    document.addEventListener("keydown", handler);
    return {
        dispose: () => {
            document.removeEventListener("keydown", handler);
            const index = attached.indexOf(entry);
            if (index >= 0) attached.splice(index, 1);
        }
    };
}

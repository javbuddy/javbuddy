// Holds the keyboard focus in the top layer (a dialog, drawer, image viewer or player) while it's open: everything
// outside it is inert, i.e. its siblings and its ancestors' siblings up to <body>, so Tab / Shift+Tab can't move focus onto
// the page behind it (where Space or Enter would press a button such as Movie Detail's Play) and nothing there can
// be clicked. Children added next to its ancestors while it's open (the page re-rendering behind it) are made inert
// too. What app-shell.js lists (besideDialogs), such as the reconnect dialog, stays usable.
//
// Layers stack. A confirmation is often a sibling of the dialog it opens over, not a child, so only the top layer decides
// what is inert: it is worked out again each time one opens or closes.
const KEEP = `script, ${window.javbuddyKeys.besideDialogs}`;
const ROOT = '[data-modal-root]';

// Put on an opener that didn't show its focus (it was clicked) while it has the focus back: closed with Escape, the browser
// would count it as :focus-visible. CSS that reveals actions on keyboard focus leaves it out.
const QUIET = 'data-focus-returned';

// The open layers, the top one last: { root, order, opener, quiet }, where opener had the focus before the layer took it.
const layers = [];
// The opener (and quiet) a layer still on its way takes over from the one it replaces.
const inherited = new WeakMap();
let made = [];

// order: a later opened layer's is higher. The calls of two opened while this script was still loading can arrive either
// way round.
export function init(root, order) {
    if (!(root instanceof HTMLElement) || !root.isConnected) return;

    const above = layers.findIndex(other => other.order > order);
    const index = above < 0 ? layers.length : above;
    const active = document.activeElement;
    // What has the focus in a layer above this one didn't open this one.
    const outside = active instanceof HTMLElement && active !== document.body && !root.contains(active)
        && !layers.slice(index).some(other => other.root.contains(active));
    const from = outside
        ? { opener: active, quiet: !active.matches(':focus-visible') || active.hasAttribute(QUIET) }
        : inherited.get(root) ?? { opener: null, quiet: false };
    const layer = { root, order, ...from };
    layers.splice(index, 0, layer);
    makeBackgroundInert();
    if (layers.at(-1) !== layer) return;

    // Whatever on the page still has focus (e.g. the button that opened the layer) gives it up, also when nothing in the
    // layer can take it, so a key can't reach it.
    if (outside) active.blur();
    if (root.contains(document.activeElement)) return;
    root.querySelector('[autofocus]')?.focus({ preventScroll: true });
    if (!root.contains(document.activeElement)) root.focus({ preventScroll: true });
}

function close(layer) {
    const index = layers.indexOf(layer);
    layers.splice(index, 1);
    makeBackgroundInert();

    // The layer above opened from this one, whose button is gone: it goes back to where this one would have.
    const above = layers[index];
    if (above && !above.opener?.isConnected) Object.assign(above, { opener: layer.opener, quiet: layer.quiet });
    // Another layer takes this one's place, and the focus with it.
    const next = [...document.querySelectorAll(ROOT)].find(isComing);
    if (next) {
        if (layer.opener) inherited.set(next, { opener: layer.opener, quiet: layer.quiet });
        return;
    }
    // Only a lost focus is given back, not one that is somewhere else by now.
    if (document.activeElement && document.activeElement !== document.body) return;
    if (layer.opener?.isConnected) giveBack(layer);
    // The opener is gone, or can't take it (a deleted row, a button disabled since): the layer below does, so its keys work.
    if (document.activeElement === document.body) layers.at(-1)?.root.focus({ preventScroll: true });
}

function giveBack({ opener, quiet }) {
    if (quiet) opener.setAttribute(QUIET, '');
    opener.focus({ preventScroll: true });
    if (!quiet) return;
    const unmark = () => {
        // The window lost the focus, not the opener.
        if (document.activeElement === opener) return;
        opener.removeAttribute(QUIET);
        opener.removeEventListener('blur', unmark);
    };
    opener.addEventListener('blur', unmark);
    // It couldn't take the focus.
    unmark();
}

// A layer closes when its element leaves the page. .NET has no part in it: its dispose call comes before the element is
// gone, when the focus can't go back yet, and never when the circuit was lost and a resumed one has put a new page in place.
const observer = new MutationObserver((records) => {
    if (closeGone()) return;
    const top = layers.at(-1)?.root;
    for (const record of records) {
        if (!top || !record.target.contains(top)) continue;
        for (const added of record.addedNodes) {
            if (added.isConnected && !added.contains(top)) makeInert(added);
        }
    }
});

function closeGone() {
    const gone = layers.filter(layer => !layer.root.isConnected).reverse();
    gone.forEach(close);
    return gone.length > 0;
}

// An enhanced navigation that keeps the page and its open dialog (only the query changes, or Back does it) makes the header
// and sidebar match the server's markup again, which has no inert.
window.Blazor.addEventListener('enhancedload', () => {
    if (!closeGone()) makeBackgroundInert();
});

// On the page, but its own init is still to come. It mustn't go inert meanwhile: it is the next top layer.
function isComing(root) {
    return !layers.some(layer => layer.root === root);
}

function makeInert(element) {
    // Only what is made inert here is restored, so an element already inert stays that way.
    if (!(element instanceof HTMLElement) || element.inert || element.matches(KEEP)) return;
    if (element.matches(ROOT) && isComing(element) || [...element.querySelectorAll(ROOT)].some(isComing)) return;
    element.inert = true;
    made.push(element);
}

function makeBackgroundInert() {
    observer.disconnect();
    for (const element of made) element.inert = false;
    made = [];

    for (const layer of layers) {
        for (let node = layer.root; node !== document.body && node.parentElement; node = node.parentElement) {
            observer.observe(node.parentElement, { childList: true });
            if (layer !== layers.at(-1)) continue;
            for (const sibling of node.parentElement.children) {
                if (sibling !== node) makeInert(sibling);
            }
        }
    }
}

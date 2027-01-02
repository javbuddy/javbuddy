const usable = element => element.isConnected && !element.disabled;
const focusIsLost = () => !document.activeElement || document.activeElement === document.body || !usable(document.activeElement);

// See KeepFocus.razor. Returns what JsModule.BindAsync expects.
export function keepFocus(host) {
    // The page was left while this call was on its way.
    if (!host) return { unbind() { } };
    let last = null;
    let homes = [];

    const onFocusIn = e => {
        const inside = host.contains(e.target) && e.target !== host;
        last = inside ? e.target : null;
        homes = [];
        for (let home = inside ? e.target.closest('[data-focus-home]') : null; home && host.contains(home); home = home.parentElement?.closest('[data-focus-home]')) {
            homes.push(home.dataset.focusHome);
        }
    };

    // The user clicked beside it. A lost focus alone doesn't tell: moving the element takes it away too.
    const onPointerDown = e => {
        if (last && !last.contains(e.target)) last = null;
    };

    const restore = () => {
        if (!last || !focusIsLost()) return;
        // Busy: it gets the focus back once it can be used again.
        if (last.isConnected && last.disabled) return;

        let target = last.isConnected ? last : null;
        for (const key of target ? [] : homes) {
            target ??= host.querySelector(`[data-focus-home="${CSS.escape(key)}"]`);
        }
        target ??= host;
        target.focus({ preventScroll: true });
        // Only somebody using the keyboard needs to see where it went.
        if (target.matches(':focus-visible')) target.scrollIntoView({ block: 'nearest' });
    };

    const observer = new MutationObserver(restore);
    observer.observe(host, { childList: true, subtree: true, attributes: true, attributeFilter: ['disabled'] });
    document.addEventListener('focusin', onFocusIn);
    document.addEventListener('pointerdown', onPointerDown, true);
    return {
        unbind() {
            observer.disconnect();
            document.removeEventListener('focusin', onFocusIn);
            document.removeEventListener('pointerdown', onPointerDown, true);
        },
    };
}

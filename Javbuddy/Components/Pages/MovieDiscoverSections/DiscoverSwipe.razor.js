import { whileAttached } from '../../../js/attached-listener.js';
import { isShortcutBlocked } from '../../Shared/ScrubBar.razor.js';

const SLOP_PX = 6;
const FLY_MS = 220;
// A card that is still there after this wasn't moved on from: its call was lost, or it was the only one and was skipped.
const BACK_MS = 600;
const KEYS = { ArrowRight: 'Add', ArrowLeft: 'Dismiss', ArrowUp: 'Skip' };

const stillMotion = matchMedia('(prefers-reduced-motion: reduce)');

// Discover's swipe view (DiscoverSwipe.razor). The card follows the pointer here; .NET only hears what was decided.
export function bind(root, page) {
    // The page was left while this call was on its way.
    if (!root) return { unbind() { } };
    const topCard = () => root.querySelector('.deck-card.is-top');
    // How far counts as a decision: less on a narrow card.
    const threshold = card => Math.min(110, card.clientWidth * 0.3);
    let drag = null;

    const show = (card, x) => {
        card.style.transition = 'none';
        card.style.transform = x ? `translateX(${x}px) rotate(${x / 22}deg)` : '';
        const pull = Math.min(1, Math.abs(x) / threshold(card));
        root.style.setProperty('--deck-pull', pull);
        root.dataset.pull = pull < 1 ? '' : x > 0 ? 'Add' : 'Dismiss';
        root.dataset.side = x > 0 ? 'Add' : x < 0 ? 'Dismiss' : '';
    };
    const settle = () => {
        root.style.removeProperty('--deck-pull');
        delete root.dataset.pull;
        delete root.dataset.side;
    };

    // Flies a copy of the card off while the real one makes room: the next card is there as soon as the server says so.
    const flyOff = (card, move) => {
        const box = card.getBoundingClientRect();
        const from = card.style.transform;
        if (!stillMotion.matches) {
            const layer = document.createElement('div');
            layer.setAttribute('aria-hidden', 'true');
            layer.style.cssText = 'position:fixed;inset:0;overflow:hidden;pointer-events:none;z-index:1000';
            const copy = card.cloneNode(true);
            copy.classList.remove('is-top');
            copy.removeAttribute('data-deck-card');
            const stage = card.offsetParent.getBoundingClientRect();
            copy.style.cssText = `position:absolute;inset:auto;left:${stage.left}px;top:${stage.top}px;width:${card.offsetWidth}px;height:${card.offsetHeight}px;transform:${from || 'none'}`;
            layer.append(copy);
            document.body.append(layer);
            const away = innerWidth / 2 + box.width;
            const to = move === 'Skip' ? `translateY(${-box.bottom}px)` : `translateX(${move === 'Add' ? away : -away}px) rotate(${move === 'Add' ? 16 : -16}deg)`;
            const flight = copy.animate({ transform: [from || 'none', to] }, { duration: FLY_MS, easing: 'ease-in' });
            flight.onfinish = flight.oncancel = () => layer.remove();
        }
        card.style.visibility = 'hidden';
        setTimeout(() => {
            if (!card.isConnected) return;
            card.style.visibility = '';
            card.style.transform = '';
        }, BACK_MS);
        settle();
    };

    const decide = (card, move) => {
        if (card.style.visibility === 'hidden') return;
        const id = Number(card.dataset.deckCard);
        flyOff(card, move);
        page.invokeMethodAsync('HandleMove', move, id).catch(() => { });
    };

    const onDown = e => {
        const card = e.target.closest('.deck-card.is-top');
        if (!card || !e.isPrimary || e.button !== 0 || card.style.visibility === 'hidden') return;
        drag = { card, id: e.pointerId, x: e.clientX, y: e.clientY, moved: false };
    };
    const onMove = e => {
        if (!drag || e.pointerId !== drag.id) return;
        // Let go where the page didn't hear of it, such as outside the window.
        if (!(e.buttons & 1)) return release(e, true);
        const x = e.clientX - drag.x;
        if (!drag.moved) {
            if (Math.abs(x) < SLOP_PX || Math.abs(x) < Math.abs(e.clientY - drag.y)) return;
            drag.moved = true;
            try { drag.card.setPointerCapture(e.pointerId); } catch { /* not capturable */ }
        }
        show(drag.card, x);
    };
    const release = (e, cancelled) => {
        if (!drag || e.pointerId !== drag.id) return;
        const { card, x: start, moved } = drag;
        drag = null;
        if (!moved || !card.isConnected) return settle();
        const x = e.clientX - start;
        if (!cancelled && Math.abs(x) >= threshold(card)) return decide(card, x > 0 ? 'Add' : 'Dismiss');
        card.style.transition = '';
        card.style.transform = '';
        settle();
    };
    const onUp = e => release(e, false);
    const onCancel = e => release(e, true);

    // A button's own click is Blazor's; this only shows it.
    const onClick = e => {
        const move = e.target.closest('[data-deck-move]')?.dataset.deckMove;
        const card = topCard();
        if (move && card && card.style.visibility !== 'hidden') flyOff(card, move);
    };

    const onKeyDown = whileAttached(root, e => {
        if (isShortcutBlocked(e) || e.shiftKey || document.querySelector('[data-modal-root], .dropdown-backdrop')) return;
        const move = KEYS[e.key];
        const card = topCard();
        if (move && card) {
            e.preventDefault();
            // Held down, it would run through the whole deck.
            if (!e.repeat) decide(card, move);
        } else if (e.key.toLowerCase() === 'z' && !e.repeat) {
            page.invokeMethodAsync('HandleUndo').catch(() => { });
        }
    }, () => unbind());

    // Images fade in once they are there. What was already loaded isn't flagged, so it shows at once.
    const flag = node => {
        if (node.nodeType !== 1) return;
        for (const img of node.matches('img') ? [node] : node.querySelectorAll('img')) {
            if (!img.complete) img.classList.add('deck-pending');
        }
    };
    const onLoaded = e => e.target.classList?.remove('deck-pending');

    // A browser goes on loading an image that was taken off the page. With a slow site and 20 stills, those of the release
    // just left would hold up the ones of the next.
    const abandon = node => {
        if (node.nodeType !== 1 || node.isConnected) return;
        for (const img of node.matches('img') ? [node] : node.querySelectorAll('img')) {
            if (!img.complete) img.src = '';
        }
    };

    // The next release's stills, once this one's are there, and only while stills are on screen: a phone shows them in
    // its details panel, and most releases are decided without it.
    const ahead = new Map();
    const loadAhead = () => {
        const stills = root.querySelector('.deck-stills');
        const wanted = stills?.dataset.ahead?.split('\n').filter(Boolean) ?? [];
        const shown = new Set([...stills?.querySelectorAll('img') ?? []].map(img => img.getAttribute('src')));
        for (const [url, img] of ahead) {
            if (wanted.includes(url) || shown.has(url)) continue;
            // Skipped past: one still on its way would only hold up the others.
            if (!img.complete) img.src = '';
            ahead.delete(url);
        }
        if (!stills?.getClientRects().length || stills.querySelector('.deck-pending')) return;
        for (const url of wanted) {
            if (ahead.has(url)) continue;
            const img = new Image();
            img.fetchPriority = 'low';
            img.src = url;
            ahead.set(url, img);
        }
    };
    const images = new MutationObserver(records => {
        for (const record of records) {
            record.addedNodes.forEach(flag);
            record.removedNodes.forEach(abandon);
        }
        loadAhead();
    });
    flag(root);
    images.observe(root, { subtree: true, childList: true, attributes: true, attributeFilter: ['class', 'data-ahead'] });
    loadAhead();

    const listeners = [
        [root, 'pointerdown', onDown],
        // Until a drag goes sideways the pointer isn't captured, and can be let go anywhere.
        [window, 'pointermove', onMove],
        [window, 'pointerup', onUp],
        [window, 'pointercancel', onCancel],
        [root, 'click', onClick],
        [window, 'keydown', onKeyDown],
    ];
    const unbind = () => {
        for (const [target, type, handler] of listeners) target.removeEventListener(type, handler);
        for (const type of ['load', 'error']) root.removeEventListener(type, onLoaded, true);
        images.disconnect();
        for (const img of ahead.values()) if (!img.complete) img.src = '';
        ahead.clear();
    };
    // Neither bubbles.
    for (const type of ['load', 'error']) root.addEventListener(type, onLoaded, true);
    for (const [target, type, handler] of listeners) target.addEventListener(type, handler);
    return { unbind };
}

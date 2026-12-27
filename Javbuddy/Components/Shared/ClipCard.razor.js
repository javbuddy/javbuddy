import { releaseVideo } from './ScrubBar.razor.js';

// A plain left-click on a clip card opens the clip player instead of following the card's
// link to Movie Detail; ctrl/meta/shift/alt- and middle-clicks keep the browser's own behavior.
// Blazor's link interception skips a click whose default is already prevented. The host binds it to
// an element around its cards that outlives them (the Scenes wall's root, an Actor Detail clip
// section), which runs before Blazor's document listener.
export function preventPlainCardClicks(container) {
    container.addEventListener('click', e => {
        if (e.button !== 0 || e.ctrlKey || e.metaKey || e.shiftKey || e.altKey) return;
        if (e.target.closest('.scene-wall-card')) e.preventDefault();
    });
}

// A hovered card plays its hover preview, in the browser: the video goes into the card's empty
// .scene-preview-live (ScenePreviewMedia renders it with the preview's URL in data-preview-src) once the
// pointer has rested on the card for HOVER_PREVIEW_DELAY_MS, and is removed again when the pointer
// leaves. Doing it here rather than through Blazor's mouseenter/mouseleave means hovering costs no
// round trip to the server and no re-render, which added up when a scroll carried a window of cards
// under a still pointer. The delay, and restarting it while the page scrolls, keep a card that only
// passes under the pointer from starting a download. `cardSelector` names what counts as a card: the
// wall's cards by default, Movie Detail's scene cards and apex markers and the scene editor's rows for
// those hosts. Bound like preventPlainCardClicks, and the returned
// reference's unbind() unbinds it, since the window's scroll listener would otherwise outlive the host.
// The container gets data-hover-bound once it listens; data-hover-preview-delay overrides the delay
// (both are attributes Blazor never renders, so they survive its re-renders), for tests.
const HOVER_PREVIEW_DELAY_MS = 75;

export function bindHoverPreviews(container, cardSelector = '.scene-wall-card') {
    // The host left the page while this call was on its way.
    if (!container) return { unbind() { } };
    let card = null;
    let timer = 0;
    let video = null;

    const stop = () => {
        clearTimeout(timer);
        timer = 0;
        if (!video) return;
        // Hidden at once, but only released and removed once a frame without it has been painted:
        // tearing down a video that is still on screen can show its emptied surface — a blank white
        // frame over the card's still — for one frame, as the pointer moves on to the next card.
        const gone = video;
        video = null;
        gone.pause();
        gone.style.visibility = 'hidden';
        requestAnimationFrame(() => requestAnimationFrame(() => {
            releaseVideo(gone);
            gone.remove();
        }));
    };

    const play = () => {
        timer = 0;
        // Scrolling moves cards under a pointer that hasn't moved, and the browser only catches up
        // with a mouseout once it settles, so what's under the pointer now is checked.
        if (!card?.isConnected || !card.matches(':hover')) return;
        const live = card.querySelector('.scene-preview-live');
        const src = live?.dataset.previewSrc;
        if (!src) return;
        video = document.createElement('video');
        // Set as properties before the source: a muted video is the only kind Chrome autoplays.
        video.muted = true;
        video.loop = true;
        video.autoplay = true;
        video.preload = 'auto';
        video.playsInline = true;
        video.disablePictureInPicture = true;
        const poster = card.querySelector('.scene-preview-media img')?.getAttribute('src');
        if (poster) video.poster = poster;
        // Invisible until the first frame is decoded, then faded in over the still beneath it, so the
        // load (an empty or poster-only frame, a stall) is never seen.
        video.style.opacity = '0';
        video.style.transition = 'opacity 120ms ease-out';
        const shown = video;
        shown.addEventListener('playing', () => { shown.style.opacity = '1'; }, { once: true });
        video.src = src;
        live.appendChild(video);
        video.play().catch(() => { });
    };

    const schedule = () => {
        clearTimeout(timer);
        // A card marked data-hover-instant (a small, deliberate target like a timeline marker, which scrolling
        // doesn't carry under the pointer in bulk) starts at once.
        const delay = card?.hasAttribute('data-hover-instant') ? 0
            : Number(container.dataset.hoverPreviewDelay) || HOVER_PREVIEW_DELAY_MS;
        timer = setTimeout(play, delay);
    };

    const onOver = e => {
        const over = e.target.closest?.(cardSelector);
        if (over === card) return;
        stop();
        card = over && container.contains(over) ? over : null;
        if (card) schedule();
    };
    const onOut = e => {
        if (!card || card.contains(e.relatedTarget)) return;
        stop();
        card = null;
    };
    const onScroll = () => {
        if (!container.isConnected) {
            unbind();
            return;
        }
        // An instant card has no delay to restart: restarting it would rebuild its video on every scroll event.
        if (!card || card.hasAttribute('data-hover-instant')) return;
        stop();
        schedule();
    };
    // A preview generated while its card is hovered arrives without a new mouseover: Blazor adds the
    // slot (or changes its URL) under the still pointer, so the video is started from here.
    const arrivals = new MutationObserver(() => {
        if (!card || timer) return;
        const src = card.querySelector('.scene-preview-live')?.dataset.previewSrc;
        if (!src || (video?.isConnected && video.getAttribute('src') === src)) return;
        stop();
        schedule();
    });
    const unbind = () => {
        arrivals.disconnect();
        container.removeEventListener('mouseover', onOver);
        container.removeEventListener('mouseout', onOut);
        window.removeEventListener('scroll', onScroll);
        stop();
        card = null;
        delete container.dataset.hoverBound;
    };

    container.addEventListener('mouseover', onOver);
    container.addEventListener('mouseout', onOut);
    window.addEventListener('scroll', onScroll, { passive: true });
    arrivals.observe(container, { childList: true, subtree: true, attributes: true, attributeFilter: ['data-preview-src'] });
    container.dataset.hoverBound = '';
    // Blazor turns what an IJSObjectReference-returning call gets back into the reference itself.
    return { unbind };
}

// A card's tag row stays on one line: the chips that don't fit, with room left for a
// "+N" badge, are marked data-cut, and the row data-overflow, which ClipCard.razor.css hides. Hovering
// the badge marks the row data-open, revealing them, until the pointer leaves the row. Only attributes
// Blazor never renders are set, so its re-renders keep them. Bound like preventPlainCardClicks: rows the
// container gains later (Show more, the wall's virtualization) or whose tags change are measured too,
// and every row again when its card is resized.
export function measureTagOverflow(container) {
    container.addEventListener('mouseover', e => {
        e.target.closest?.('.scene-wall-tags-more')?.parentElement.setAttribute('data-open', '');
    });
    container.addEventListener('mouseout', e => {
        const row = e.target.closest?.('.scene-wall-tags[data-open]');
        if (!row || row.contains(e.relatedTarget)) return;
        row.removeAttribute('data-open');
        if (stale.delete(row)) measureTags([row.parentElement]);
    });

    const resizes = new ResizeObserver(entries => measureTags(entries.map(e => e.target)));
    const observe = root => root.querySelectorAll?.('.scene-wall-tags-slot').forEach(slot => resizes.observe(slot));
    new MutationObserver(mutations => {
        const changed = new Set();
        for (const m of mutations) {
            m.removedNodes.forEach(node => node.querySelectorAll?.('.scene-wall-tags-slot').forEach(slot => resizes.unobserve(slot)));
            m.addedNodes.forEach(observe);
            const slot = (m.target.nodeType === Node.ELEMENT_NODE ? m.target : m.target.parentElement)?.closest('.scene-wall-tags-slot');
            if (slot) changed.add(slot);
        }
        measureTags([...changed]);
    }).observe(container, { childList: true, subtree: true, characterData: true });
    observe(container);
}

// Open rows whose measuring waits for them to close.
const stale = new WeakSet();

// Measures a batch of rows in phases (every row's writes, then every row's reads) rather than row by row:
// a window shift on the Scenes wall hands over hundreds of rows at once, and interleaving a reset with a
// measurement per row forced a synchronous layout for each of them; this way the batch costs two.
function measureTags(slots) {
    const rows = [];
    for (const slot of slots) {
        if (!slot.isConnected) continue;
        const row = slot.querySelector('.scene-wall-tags');
        const badge = row?.querySelector('.scene-wall-tags-more');
        if (!badge) continue;
        // An open tray wraps its chips, so it's measured once it closes.
        if (row.hasAttribute('data-open')) {
            stale.add(row);
            continue;
        }
        rows.push({ row, badge, chips: [...row.querySelectorAll('.scene-wall-tag')] });
    }

    // Writes: back to every chip shown.
    for (const r of rows) {
        r.chips.forEach(chip => chip.removeAttribute('data-cut'));
        r.row.removeAttribute('data-overflow');
    }

    // Reads: which rows overflow.
    const overflowing = rows.filter(r => r.row.scrollWidth > r.row.clientWidth);

    // Writes: the badge, measured at its widest, so whatever count it ends up with still fits.
    for (const r of overflowing) {
        r.badge.dataset.count = `+${r.chips.length}`;
        r.row.setAttribute('data-overflow', '');
    }

    // Reads: how many chips fit before the badge.
    for (const r of overflowing) {
        const limit = r.row.getBoundingClientRect().right - r.badge.offsetWidth - parseFloat(getComputedStyle(r.row).columnGap || '0');
        let shown = 0;
        while (shown < r.chips.length && r.chips[shown].getBoundingClientRect().right <= limit) shown++;
        r.shown = shown;
    }

    // Writes: cut the rest.
    for (const r of overflowing) {
        r.chips.slice(r.shown).forEach(chip => chip.setAttribute('data-cut', ''));
        r.badge.dataset.count = `+${r.chips.length - r.shown}`;
    }
}

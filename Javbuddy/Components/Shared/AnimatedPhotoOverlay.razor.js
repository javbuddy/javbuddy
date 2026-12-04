import { releaseVideo } from './ScrubBar.razor.js';

// A hovered actor gallery tile plays its animation, in the browser: the animated image or the muted, looping
// clip goes into the tile's empty .animated-photo-live (AnimatedPhotoOverlay renders it with the original's URL
// in data-animated-src) once the pointer has rested on the tile for HOVER_DELAY_MS, and is removed again when
// the pointer leaves, so a grid of them stays still and costs nothing until one is hovered. Nothing plays while
// the user prefers reduced motion. It listens on the document, once for the whole app (ensureAnimatedHover is
// idempotent), so a host whose grid is torn down and rebuilt (a filter that empties it) has nothing to rebind.
// document.body's data-hover-preview-delay overrides the delay, and it gets data-animated-hover-bound once
// listening, for tests.
const HOVER_DELAY_MS = 75;
const TILE_SELECTOR = '.actor-photo-tile';
const reducedMotion = window.matchMedia?.('(prefers-reduced-motion: reduce)');
let bound = false;

export function ensureAnimatedHover() {
    if (bound) return;
    bound = true;
    bindAnimatedHover(document);
    document.body.dataset.animatedHoverBound = '';
}

function bindAnimatedHover(container) {
    let tile = null;
    let timer = 0;
    let media = null;

    const stop = () => {
        clearTimeout(timer);
        timer = 0;
        if (!media) return;
        // Hidden at once, removed once a frame without it is painted (see ClipCard.razor.js's bindHoverPreviews).
        const gone = media;
        media = null;
        gone.style.visibility = 'hidden';
        if (gone instanceof HTMLVideoElement) gone.pause();
        requestAnimationFrame(() => requestAnimationFrame(() => {
            if (gone instanceof HTMLVideoElement) releaseVideo(gone);
            else gone.removeAttribute('src');
            gone.remove();
        }));
    };

    const play = () => {
        timer = 0;
        if (reducedMotion?.matches) return;
        // Scrolling moves tiles under a pointer that hasn't moved, so what's under the pointer now is checked.
        if (!tile?.isConnected || !tile.matches(':hover')) return;
        const live = tile.querySelector('.animated-photo-live');
        const src = live?.dataset.animatedSrc;
        if (!src) return;

        const isVideo = live.dataset.animatedKind === 'video';
        media = document.createElement(isVideo ? 'video' : 'img');
        // Invisible until its first frame is ready, then faded in over the still beneath it.
        media.style.opacity = '0';
        media.style.transition = 'opacity 120ms ease-out';
        const shown = media;
        if (isVideo) {
            // Set as properties before the source: a muted video is the only kind Chrome autoplays.
            shown.muted = true;
            shown.loop = true;
            shown.autoplay = true;
            shown.preload = 'auto';
            shown.playsInline = true;
            shown.disablePictureInPicture = true;
            shown.addEventListener('playing', () => { shown.style.opacity = '1'; }, { once: true });
        } else {
            shown.alt = '';
            shown.decoding = 'async';
            shown.addEventListener('load', () => { shown.style.opacity = '1'; }, { once: true });
        }
        shown.src = src;
        live.appendChild(shown);
        if (isVideo) shown.play().catch(() => { });
    };

    const schedule = () => {
        clearTimeout(timer);
        timer = setTimeout(play, Number(document.body.dataset.hoverPreviewDelay) || HOVER_DELAY_MS);
    };

    const onOver = e => {
        const over = e.target.closest?.(TILE_SELECTOR);
        if (over === tile) return;
        stop();
        tile = over?.querySelector('.animated-photo-live') ? over : null;
        if (tile) schedule();
    };
    const onOut = e => {
        if (!tile || tile.contains(e.relatedTarget)) return;
        stop();
        tile = null;
    };
    const onScroll = () => {
        if (!tile) return;
        stop();
        schedule();
    };
    container.addEventListener('mouseover', onOver);
    container.addEventListener('mouseout', onOut);
    // Capture phase: the Photos page and the gallery scroll inside the window, but a scrolling ancestor would
    // carry tiles under the pointer just the same.
    window.addEventListener('scroll', onScroll, { passive: true, capture: true });
}

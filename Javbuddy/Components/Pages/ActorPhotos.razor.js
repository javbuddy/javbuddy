// Owns the browser half of the Actor Photos justified gallery: which rows are rendered, and image loading.
//
// Only the rows around the viewport are in the DOM. The server knows every row's position (JustifiedGridLayout) and
// reserves the height of the rows it leaves out, so the page is as tall as the whole collection and another window
// doesn't move what's on screen. This module measures what the server can't know (width, heading and tile height),
// and reports the viewport when it gets close to the edge of the rendered window, so a jump anywhere costs one
// round trip.
//
// Images load only within an overscan margin (~800px) of the viewport, to avoid hundreds of concurrent requests. A
// tile that leaves the margin (or the DOM) before its images finish has the unfinished requests aborted, so a fast
// scroll doesn't queue every tile it passed.

import { watchConnection } from '../../js/circuit-connection.js';

const MIN_MARGIN_PX = 800;

let observer = null;
let state = null;

export function init(container, dotNetRef) {
    dispose();
    const current = {
        container: null,
        dotNetRef,
        loadingTiles: new Set(),
        layoutObserver: null,
        windowObserver: null,
        onViewportChanged: null,
        frame: 0,
        busy: false,
        again: false,
        // Which run of sync() may still act; one the connection dropped under is left behind.
        run: 0,
        offline: false,
        // The last metrics the server answered for, and their key.
        confirmedMetrics: null,
        confirmedKey: null,
        // A report without an answer (yet): the server may or may not be using its metrics.
        unanswered: false,
        lastRequest: null,
        // The viewport's top in the timeline as of the last time the layout was the one the server knows.
        top: 0,
        // How far the user has scrolled since then.
        scrolled: 0,
        lastScrollY: window.scrollY,
        stopWatchingConnection: null,
    };
    state = current;
    current.onViewportChanged = () => {
        trackScroll(current);
        schedule(current);
    };
    window.addEventListener('scroll', current.onViewportChanged, { passive: true });
    window.addEventListener('resize', current.onViewportChanged, { passive: true });
    if ('ResizeObserver' in window) current.layoutObserver = new ResizeObserver(current.onViewportChanged);
    current.stopWatchingConnection = watchConnection(
        () => { current.offline = true; },
        () => onReconnected(current));
    // Runs right after Blazor patched in another window, before the next paint.
    current.windowObserver = new MutationObserver(() => {
        observeTiles(current);
        schedule(current);
    });

    if ('IntersectionObserver' in window) {
        const imageObserver = new IntersectionObserver((entries) => {
            for (const entry of entries) {
                if (!entry.target.isConnected) continue;
                if (entry.isIntersecting) {
                    loadImage(entry.target);
                } else {
                    cancelImage(entry.target);
                }
                if (isTileSettled(entry.target)) imageObserver.unobserve(entry.target);
            }
        }, {
            // ~800px margin loads images slightly before they scroll into the viewport
            rootMargin: `${MIN_MARGIN_PX}px 0px ${MIN_MARGIN_PX}px 0px`
        });
        observer = imageObserver;
    }

    observe(container);
}

// Called for each new list of photos: the container is another element after a filter that matched nothing.
export function observe(container) {
    if (!state) return;
    if (state.container !== container) {
        state.layoutObserver?.disconnect();
        state.windowObserver.disconnect();
        state.container = container;
        if (isUsable(container)) {
            state.layoutObserver?.observe(container);
            state.windowObserver.observe(container, {
                attributes: true,
                attributeFilter: ['class', 'data-generation', 'data-window-top', 'data-window-bottom', 'data-total-height'],
            });
        }
    }
    observeTiles(state);
    schedule(state);
}

function isUsable(container) {
    return container instanceof Element && container.isConnected;
}

function observeTiles(current) {
    observer?.disconnect();
    for (const tile of current.loadingTiles) {
        if (!tile.isConnected) cancelImage(tile);
    }
    if (!isUsable(current.container)) return;
    for (const tile of current.container.querySelectorAll('.actor-photo-tile')) {
        if (isTileSettled(tile)) continue;
        if (observer) observer.observe(tile);
        else loadImage(tile);
    }
}

// Scroll fires far faster than layout can usefully be re-read: one check per frame.
function schedule(current) {
    if (state !== current || current.frame) return;
    current.frame = requestAnimationFrame(() => {
        current.frame = 0;
        void sync(current);
    });
}

// One call to the server at a time. What changed meanwhile isn't queued but looked at again afterwards, so a
// scrollbar drag ends with the position it was let go at.
async function sync(current) {
    if (current.offline) return;
    if (current.busy) {
        current.again = true;
        return;
    }
    current.busy = true;
    const run = ++current.run;
    try {
        do {
            current.again = false;
            if (state !== current || !isUsable(current.container)) return;
            await reportLayout(current, run) || await reportViewport(current);
        } while (current.run === run && current.again);
    } catch {
        // The next scroll or resize retries.
        if (current.run === run) current.lastRequest = null;
    } finally {
        if (current.run === run) current.busy = false;
    }
}

// Gives up the call the connection may have dropped under (see circuit-connection.js), which would leave the grid
// stuck, and starts again from the current position.
function onReconnected(current) {
    current.offline = false;
    current.run++;
    current.busy = false;
    current.lastRequest = null;
    schedule(current);
}

// A page that got shorter also moves up, to its new end; that isn't the user scrolling.
function trackScroll(current) {
    const moved = window.scrollY - current.lastScrollY;
    if (moved === 0) return;
    current.lastScrollY = window.scrollY;
    const root = document.documentElement;
    if (moved < 0 && root.scrollHeight - window.innerHeight - window.scrollY < 1) return;
    current.scrolled += moved;
}

function setTop(current, top) {
    current.top = top;
    current.scrolled = 0;
    current.lastScrollY = window.scrollY;
}

function viewportTop(current) {
    return -current.container.firstElementChild.getBoundingClientRect().top;
}

async function reportLayout(current, run) {
    const section = current.container.querySelector('.actor-photos-timeline-section');
    const grid = section?.querySelector('.actor-photos-justified-grid');
    if (!grid) return false;

    const gridRect = grid.getBoundingClientRect();
    const metrics = [
        gridRect.width,
        gridRect.top - section.getBoundingClientRect().top,
        parseFloat(getComputedStyle(section).marginBottom) || 0,
        parseFloat(getComputedStyle(current.container).getPropertyValue('--tile-h')),
    ];
    // Positions are fractional, so the same heading can measure a hair differently further down the page.
    const key = metrics.map(value => value.toFixed(1)).join('|');
    if (key === current.confirmedKey && !current.unanswered) return false;

    trackScroll(current);
    const before = current.confirmedMetrics === null ? viewportTop(current) : current.top + current.scrolled;
    setTop(current, before);
    current.unanswered = true;
    const top = await current.dotNetRef.invokeMethodAsync(
        'OnLayoutMetricsChanged', ...metrics, before, window.innerHeight, current.confirmedMetrics);
    if (current.run !== run) return true;
    current.unanswered = false;
    current.confirmedMetrics = metrics;
    current.confirmedKey = key;
    current.again = true;
    if (state !== current || !isUsable(current.container)) return true;
    // Above the timeline (top <= 0) nothing it shows has moved.
    if (before > 0) {
        trackScroll(current);
        const target = top + current.scrolled;
        window.scrollBy({ top: target - viewportTop(current), behavior: 'instant' });
        setTop(current, target);
    }
    return true;
}

async function reportViewport(current) {
    const { generation, windowTop, windowBottom, totalHeight } = current.container.dataset;
    if (windowTop === undefined) return false;

    const top = viewportTop(current);
    const height = window.innerHeight;
    setTop(current, top);

    const margin = Math.max(MIN_MARGIN_PX, height * 0.75);
    const total = Number(totalHeight);
    const neededTop = Math.min(Math.max(top - margin, 0), total);
    const neededBottom = Math.min(Math.max(top + height + margin, 0), total);
    if (Number(windowTop) <= neededTop + 1 && Number(windowBottom) >= neededBottom - 1) return false;

    // A request the server can't satisfy is sent once, not forever.
    const request = `${generation}|${windowTop}|${windowBottom}|${Math.round(top)}|${height}`;
    if (request === current.lastRequest) return false;
    current.lastRequest = request;
    await current.dotNetRef.invokeMethodAsync('SetViewport', Number(generation), top, height);
    current.again = true;
    return true;
}

const tileImageSelectors = ['.actor-photo-tile-img', '.actor-photo-tile-avatar'];

function loadImage(tile) {
    for (const selector of tileImageSelectors) {
        const img = tile.querySelector(selector);
        if (!img || !img.dataset.src || img.hasAttribute('src')) continue;
        img.src = img.dataset.src;
        state?.loadingTiles.add(tile);
        if (img.complete) {
            onImageSettled(tile, img);
        } else {
            img.addEventListener('load', () => onImageSettled(tile, img), { once: true });
            img.addEventListener('error', () => onImageSettled(tile, img), { once: true });
        }
    }
}

// Removing the src attribute (rather than setting it to '') aborts the in-flight request without
// firing an error event, so the avatar's onerror handler doesn't hide it; data-src is kept so the
// tile loads again if it comes back into range.
function cancelImage(tile) {
    state?.loadingTiles.delete(tile);
    for (const selector of tileImageSelectors) {
        const img = tile.querySelector(selector);
        if (img && img.hasAttribute('src') && !img.complete) {
            img.removeAttribute('src');
        }
    }
}

function onImageSettled(tile, img) {
    // A load/error event from a request cancelImage already aborted must not count.
    if (!img.hasAttribute('src') || !img.complete) return;
    img.classList.add('loaded');
    if (!isTileSettled(tile)) return;
    state?.loadingTiles.delete(tile);
    observer?.unobserve(tile);
}

function isTileSettled(tile) {
    return tileImageSelectors.every(selector => {
        const img = tile.querySelector(selector);
        return !img || !img.dataset.src || (img.hasAttribute('src') && img.complete);
    });
}

export function dispose() {
    if (state) {
        window.removeEventListener('scroll', state.onViewportChanged);
        window.removeEventListener('resize', state.onViewportChanged);
        state.stopWatchingConnection();
        state.layoutObserver?.disconnect();
        state.windowObserver.disconnect();
        cancelAnimationFrame(state.frame);
        state = null;
    }
    observer?.disconnect();
    observer = null;
}

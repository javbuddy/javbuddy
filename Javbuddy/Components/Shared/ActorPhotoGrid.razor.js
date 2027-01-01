// Owns the browser half of ActorPhotoGrid, the justified photo grid: which rows are rendered, and image loading.
//
// Only the rows around the viewport are in the DOM. The server knows every row's position (JustifiedGridLayout) and
// reserves the height of the rows it leaves out, so the grid is as tall as the whole collection and another window
// doesn't move what's on screen. This module measures what the server can't know (width, heading and tile height),
// and reports the viewport when it gets close to the edge of the rendered window, so a jump anywhere costs one
// round trip.
//
// Images load only within an overscan margin (~800px) of the viewport, to avoid hundreds of concurrent requests. A
// tile that leaves the margin (or the DOM) before its image finishes has the unfinished request aborted, so a fast
// scroll doesn't queue every tile it passed. Native `loading="lazy"` doesn't do: when the circuit starts, it inserts the
// whole grid again in one batch, and Chromium then loads every image at once. Until this module runs, app-shell.js's
// lsPhotoGrid loads the images on screen.

import { watchConnection } from '../../js/circuit-connection.js';

const MIN_MARGIN_PX = 800;
const SAVE_INTERVAL_MS = 250;

// State is kept per grid, keyed by an id the component generates: every grid shares this module, and enhanced navigation
// can bring up the next page's grid before the previous one's dispose() runs (see VirtualizedGrid.razor.js).
const grids = new Map();

// Returns whether the grid was attached: after an enhanced navigation it may have left the page already.
export function init(id, container, dotNetRef) {
    dispose(id);
    if (!(container instanceof Element) || !container.isConnected) return false;
    const current = {
        id,
        container,
        dotNetRef,
        imageObserver: null,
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
        // Another page's URL is already in the address bar while this grid is still in the DOM.
        path: location.pathname,
        // The cookie to write for the view last seen, and the timer that does.
        view: null,
        wasWhole: false,
        viewTimer: 0,
        onPageHide: null,
    };
    grids.set(id, current);
    // The server already has a layout (ActorPhotoGridView, or a grid started again): only a difference is reported.
    const known = container.dataset.metrics?.split(':').map(Number);
    if (known) {
        current.confirmedMetrics = known;
        current.confirmedKey = metricsKey(known);
        setTop(current, viewportTop(current));
    }
    container.dataset.gridRunning = '';
    current.onPageHide = () => saveView(current);
    window.addEventListener('pagehide', current.onPageHide);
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
                    loadImage(current, entry.target);
                } else {
                    cancelImage(current, entry.target);
                }
                if (isTileSettled(entry.target)) imageObserver.unobserve(entry.target);
            }
        }, {
            // ~800px margin loads images slightly before they scroll into the viewport
            rootMargin: `${MIN_MARGIN_PX}px 0px ${MIN_MARGIN_PX}px 0px`
        });
        current.imageObserver = imageObserver;
    }

    current.layoutObserver?.observe(container);
    current.windowObserver.observe(container, {
        attributes: true,
        attributeFilter: ['class', 'data-generation', 'data-window-top', 'data-window-bottom', 'data-total-height'],
    });
    observeTiles(current);
    schedule(current);
    return true;
}

// Neither disposed nor taken out of the page.
function isLive(current) {
    return grids.get(current.id) === current && current.container.isConnected;
}

function observeTiles(current) {
    current.imageObserver?.disconnect();
    for (const tile of current.loadingTiles) {
        if (!tile.isConnected) cancelImage(current, tile);
    }
    if (!isLive(current)) return;
    for (const tile of current.container.querySelectorAll('.actor-photo-tile')) {
        if (isTileSettled(tile)) continue;
        if (current.imageObserver) current.imageObserver.observe(tile);
        else loadImage(current, tile);
    }
}

// Scroll fires far faster than layout can usefully be re-read: one check per frame.
function schedule(current) {
    if (grids.get(current.id) !== current || current.frame) return;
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
            if (!isLive(current)) return;
            rememberView(current);
            await reportLayout(current, run) || await reportViewport(current);
        } while (current.run === run && current.again);
    } catch {
        // The next scroll or resize retries.
        if (current.run === run) current.lastRequest = null;
    } finally {
        if (current.run === run) current.busy = false;
    }
}

// Keeps where the user is in the cookie the server reads on the next page load (ActorPhotoGridView.Read), at most every
// SAVE_INTERVAL_MS. A grid the user cuts to its first rows takes its own view back out of it; one that starts that way may
// only be waiting for that view.
function rememberView(current) {
    const { viewCookie, viewScope, windowTop } = current.container.dataset;
    if (!viewCookie || location.pathname !== current.path) return;
    if (current.container.classList.contains('is-limited')) {
        if (!current.wasWhole || !document.cookie.split('; ').some(c => c.startsWith(`${viewCookie}=${viewScope}:`))) return;
        current.view = `${viewCookie}=;path=/;max-age=0;samesite=lax`;
    } else {
        current.wasWhole = true;
        if (windowTop === undefined || !current.confirmedMetrics) return;
        const numbers = [...current.confirmedMetrics, viewportTop(current), window.innerHeight];
        current.view = `${viewCookie}=${viewScope}:${numbers.map(n => Number(n.toFixed(3))).join(':')};path=/;samesite=lax`;
    }
    current.viewTimer ||= setTimeout(() => saveView(current), SAVE_INTERVAL_MS);
}

function saveView(current) {
    clearTimeout(current.viewTimer);
    current.viewTimer = 0;
    if (current.view) document.cookie = current.view;
    current.view = null;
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

// Positions are fractional, so the same heading can measure a hair differently further down the page.
function metricsKey(metrics) {
    return metrics.map(value => value.toFixed(1)).join('|');
}

async function reportLayout(current, run) {
    const section = current.container.querySelector('.actor-photos-timeline-section');
    const grid = section?.querySelector('.actor-photos-justified-grid');
    if (!grid) return false;

    const gridRect = grid.getBoundingClientRect();
    const metrics = [
        gridRect.width,
        Math.max(0, gridRect.top - section.getBoundingClientRect().top),
        parseFloat(getComputedStyle(section).marginBottom) || 0,
        parseFloat(getComputedStyle(current.container).getPropertyValue('--tile-h')),
    ];
    const key = metricsKey(metrics);
    if (key === current.confirmedKey && !current.unanswered) return false;

    trackScroll(current);
    const before = current.confirmedMetrics === null ? viewportTop(current) : current.top + current.scrolled;
    setTop(current, before);
    current.unanswered = true;
    const firstReport = current.confirmedMetrics === null;
    const oldHeight = Number(current.container.dataset.totalHeight);
    const top = await current.dotNetRef.invokeMethodAsync(
        'OnLayoutMetricsChanged', ...metrics, before, window.innerHeight, current.confirmedMetrics);
    if (current.run !== run) return true;
    current.unanswered = false;
    current.confirmedMetrics = metrics;
    current.confirmedKey = key;
    current.again = true;
    if (!isLive(current)) return true;
    // Nothing on screen has moved when the viewport is above the grid (top <= 0), nor by the first layout, which breaks
    // the rows where the CSS did. Past the grid, the browser's own scroll anchoring keeps what's below it in place.
    if (firstReport || before <= 0 || before >= oldHeight) return true;
    trackScroll(current);
    const target = top + current.scrolled;
    window.scrollBy({ top: target - viewportTop(current), behavior: 'instant' });
    setTop(current, target);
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

function tileImage(tile) {
    return tile.querySelector('.actor-photo-tile-img');
}

function loadImage(current, tile) {
    const img = tileImage(tile);
    if (!img || !img.dataset.src || img.hasAttribute('src')) return;
    img.src = img.dataset.src;
    current.loadingTiles.add(tile);
    if (img.complete) {
        // Already in the browser: shown at once, without the fade-in.
        img.classList.add('instant');
        img.decoding = 'sync';
        onImageSettled(current, tile, img);
    } else {
        img.addEventListener('load', () => onImageSettled(current, tile, img), { once: true });
        img.addEventListener('error', () => onImageSettled(current, tile, img), { once: true });
    }
}

// Removing the src attribute (rather than setting it to '') aborts the in-flight request without
// firing an error event; data-src is kept so the tile loads again if it comes back into range.
function cancelImage(current, tile) {
    current.loadingTiles.delete(tile);
    const img = tileImage(tile);
    if (img && img.hasAttribute('src') && !img.complete) img.removeAttribute('src');
}

function onImageSettled(current, tile, img) {
    // A load/error event from a request cancelImage already aborted must not count.
    if (!img.hasAttribute('src') || !img.complete) return;
    img.classList.add('loaded');
    current.loadingTiles.delete(tile);
    current.imageObserver?.unobserve(tile);
}

function isTileSettled(tile) {
    const img = tileImage(tile);
    return !img || !img.dataset.src || (img.hasAttribute('src') && img.complete);
}

export function dispose(id) {
    const current = grids.get(id);
    if (!current) return;
    grids.delete(id);
    saveView(current);
    window.removeEventListener('pagehide', current.onPageHide);
    window.removeEventListener('scroll', current.onViewportChanged);
    window.removeEventListener('resize', current.onViewportChanged);
    current.stopWatchingConnection();
    current.layoutObserver?.disconnect();
    current.windowObserver.disconnect();
    current.imageObserver?.disconnect();
    cancelAnimationFrame(current.frame);
}

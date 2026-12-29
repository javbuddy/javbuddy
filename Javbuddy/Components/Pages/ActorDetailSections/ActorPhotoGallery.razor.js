// Owns viewport-proximity image loading for the actor detail page's photo gallery preview grid,
// and (once the gallery is expanded) asks Blazor for the next batch of tiles when the sentinel after
// the grid comes into view. The first visible rows load as soon as init()/observe() runs, without a scroll.
//
// Native `loading="lazy"` on these <img> tags only defers correctly on the page's initial static
// parse. Once Blazor Server's interactive circuit connects, the whole grid is re-inserted as
// fresh DOM nodes in one batch, and Chromium's lazy-loading distance heuristic fails open (loads
// everything at once) for nodes it can't yet measure at insertion time. Deferring via our own
// IntersectionObserver instead sidesteps that.

// State is kept per gallery, keyed by an id the component generates, not in one module-level slot: this
// module is shared by every gallery instance, and enhanced navigation can bring up the next page's gallery
// before the previous one's DisposeAsync runs, which would otherwise tear down the new one's observers
// (see VirtualizedGrid.razor.js).
const galleries = new Map();

export function init(id, container, ref) {
    dispose(id);
    if (!container || typeof container.querySelectorAll !== 'function') return false;

    if (!('IntersectionObserver' in window)) {
        loadAll(container);
        // Nothing can watch the sentinel, so the gallery shows a button for the next batch instead.
        return true;
    }

    const state = {
        observer: null,
        moreObserver: null,
        dotNetRef: ref ?? null,
        pending: false,
        // The grid element can be replaced (e.g. an empty selection and back), so the load-more observer
        // follows the latest one.
        container: null,
        // Which tiles the collapsed grid clips changes with its width.
        gridObserver: new ResizeObserver(() => skipClippedTiles(state)),
        grid: null,
    };

    state.observer = new IntersectionObserver((entries) => {
        for (const entry of entries) {
            if (entry.isIntersecting) {
                loadImage(entry.target);
                state.observer.unobserve(entry.target);
            }
        }
    }, {
        rootMargin: '800px 0px 800px 0px'
    });

    if (state.dotNetRef) {
        // The sentinel after the expanded grid asks Blazor for the next batch of tiles, like /actors/photos.
        state.moreObserver = new IntersectionObserver((entries) => {
            if (state.pending || !entries.some(entry => entry.isIntersecting && entry.target.isConnected)) return;
            requestMore(state);
        }, { rootMargin: '1600px 0px 1600px 0px' });
    }

    galleries.set(id, state);
    observeWithin(state, container);
    return false;
}

async function requestMore(state) {
    const current = state.moreObserver;
    const sentinel = state.container?.querySelector('.actor-photo-gallery-sentinel');
    if (!current || !sentinel) return;
    state.pending = true;
    current.disconnect();
    let failed = false;
    try {
        await state.dotNetRef.invokeMethodAsync('LoadMorePhotos', Number(sentinel.dataset.generation));
    } catch {
        // A disconnected circuit can reconnect without a render, so watch the sentinel again later:
        // right away it would only fail again on every frame while the circuit is down.
        failed = true;
    } finally {
        state.pending = false;
        const watchAgain = () => {
            if (state.moreObserver === current) observeSentinel(state);
        };
        if (failed) setTimeout(watchAgain, 2000);
        else watchAgain();
    }
}

function observeSentinel(state) {
    if (!state.moreObserver || state.pending) return;
    const sentinel = state.container?.querySelector('.actor-photo-gallery-sentinel');
    if (sentinel?.isConnected) {
        // Re-observing delivers a fresh intersection entry, so a sentinel still in range loads the next batch.
        state.moreObserver.unobserve(sentinel);
        state.moreObserver.observe(sentinel);
    }
}

// Returns whether the gallery needs the load-more button, like init (which it runs when the gallery isn't
// set up yet).
export function observe(id, container, ref) {
    const state = galleries.get(id);
    if (!state) return init(id, container, ref);
    observeWithin(state, container);
    return false;
}

function observeWithin(state, container) {
    state.container = container;
    if (!container || typeof container.querySelectorAll !== 'function') return;

    const isExpanded = container.closest('.actor-photo-gallery')?.classList.contains('actor-photo-gallery-expanded') ?? true;
    const grid = container.querySelector('.actor-photos-justified-grid') || container;
    const maxHeight = isExpanded ? Number.POSITIVE_INFINITY : (grid.offsetHeight || 1120);
    const margin = 800;
    const tiles = container.querySelectorAll('.actor-photo-tile');

    for (const tile of tiles) {
        const photoImg = tile.querySelector('.actor-photo-tile-img');
        if (!photoImg || photoImg.src) continue;

        if (tile.offsetTop < maxHeight) {
            const rect = tile.getBoundingClientRect();
            if (rect.bottom >= -margin && rect.top <= (window.innerHeight || 800) + margin) {
                loadImage(tile);
                continue;
            }
        }

        state.observer.unobserve(tile);
        state.observer.observe(tile);
    }

    if (state.grid !== grid) {
        state.gridObserver.disconnect();
        state.grid = grid;
        state.gridObserver.observe(grid);
    }
    skipClippedTiles(state);
    observeSentinel(state);
}

// The collapsed grid renders more tiles than its five rows show. Tab would otherwise go through all of them unseen,
// scrolling the clipped grid along, before it reached "Show all".
function skipClippedTiles(state) {
    const grid = state.grid;
    if (!grid?.isConnected || !grid.clientHeight) return;
    const isExpanded = grid.closest('.actor-photo-gallery')?.classList.contains('actor-photo-gallery-expanded') ?? true;
    const bottom = grid.offsetTop + grid.clientHeight;
    const tiles = [...grid.querySelectorAll('.actor-photo-tile')];
    // Measured first, then changed: alternating would lay the grid out once per tile.
    const clipped = tiles.map(tile => !isExpanded && tile.offsetTop >= bottom);
    tiles.forEach((tile, i) => {
        if (tile.inert !== clipped[i]) tile.inert = clipped[i];
    });
}

function loadImage(tile) {
    const photoImg = tile.querySelector('.actor-photo-tile-img');
    if (photoImg && photoImg.dataset.src && !photoImg.src) {
        photoImg.src = photoImg.dataset.src;
        if (photoImg.complete) {
            // Already in the browser: shown at once, without the fade-in.
            photoImg.classList.add('loaded', 'instant');
        } else {
            photoImg.addEventListener('load', () => photoImg.classList.add('loaded'), { once: true });
        }
    }
}

function loadAll(container) {
    if (!container || typeof container.querySelectorAll !== 'function') return;
    const tiles = container.querySelectorAll('.actor-photo-tile');
    for (const tile of tiles) {
        loadImage(tile);
    }
}

export function dispose(id) {
    const state = galleries.get(id);
    if (!state) return;
    galleries.delete(id);
    state.observer?.disconnect();
    state.moreObserver?.disconnect();
    state.moreObserver = null;
    state.gridObserver.disconnect();
    state.dotNetRef = null;
    state.container = null;
    state.grid = null;
}

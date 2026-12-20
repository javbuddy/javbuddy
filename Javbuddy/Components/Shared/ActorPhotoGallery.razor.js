// Owns viewport-proximity image loading for the actor detail page's photo gallery preview grid,
// and (once the gallery is expanded) asks Blazor for the next batch of tiles when the sentinel after
// the grid comes into view. The first visible rows load as soon as init()/observe() runs, without a scroll.
//
// Native `loading="lazy"` on these <img> tags only defers correctly on the page's initial static
// parse. Once Blazor Server's interactive circuit connects, the whole grid is re-inserted as
// fresh DOM nodes in one batch, and Chromium's lazy-loading distance heuristic fails open (loads
// everything at once) for nodes it can't yet measure at insertion time. Deferring via our own
// IntersectionObserver instead sidesteps that.

let observer = null;
let moreObserver = null;
let dotNetRef = null;
let pending = false;
// The grid element can be replaced (e.g. an empty selection and back), so the load-more observer follows the latest one.
let currentContainer = null;

export function init(container, ref) {
    dispose();
    dotNetRef = ref ?? null;
    if (!container || typeof container.querySelectorAll !== 'function') return false;

    if (!('IntersectionObserver' in window)) {
        loadAll(container);
        // Nothing can watch the sentinel, so the gallery shows a button for the next batch instead.
        return true;
    }

    observer = new IntersectionObserver((entries) => {
        for (const entry of entries) {
            if (entry.isIntersecting) {
                loadImage(entry.target);
                observer.unobserve(entry.target);
            }
        }
    }, {
        rootMargin: '800px 0px 800px 0px'
    });

    if (dotNetRef) {
        // The sentinel after the expanded grid asks Blazor for the next batch of tiles, like /actors/photos.
        moreObserver = new IntersectionObserver((entries) => {
            if (pending || !entries.some(entry => entry.isIntersecting && entry.target.isConnected)) return;
            requestMore(currentContainer);
        }, { rootMargin: '1600px 0px 1600px 0px' });
    }

    observe(container);
    return false;
}

async function requestMore(container) {
    const current = moreObserver;
    const sentinel = container?.querySelector('.actor-photo-gallery-sentinel');
    if (!current || !sentinel) return;
    pending = true;
    current.disconnect();
    let failed = false;
    try {
        await dotNetRef.invokeMethodAsync('LoadMorePhotos', Number(sentinel.dataset.generation));
    } catch {
        // A disconnected circuit can reconnect without a render, so watch the sentinel again later:
        // right away it would only fail again on every frame while the circuit is down.
        failed = true;
    } finally {
        pending = false;
        const watchAgain = () => {
            if (moreObserver === current) observeSentinel(currentContainer);
        };
        if (failed) setTimeout(watchAgain, 2000);
        else watchAgain();
    }
}

function observeSentinel(container) {
    if (!moreObserver || pending) return;
    const sentinel = container?.querySelector('.actor-photo-gallery-sentinel');
    if (sentinel?.isConnected) {
        // Re-observing delivers a fresh intersection entry, so a sentinel still in range loads the next batch.
        moreObserver.unobserve(sentinel);
        moreObserver.observe(sentinel);
    }
}

export function observe(container) {
    currentContainer = container;
    if (!container || typeof container.querySelectorAll !== 'function') return;
    if (!observer) {
        init(container, dotNetRef);
        return;
    }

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

        observer.unobserve(tile);
        observer.observe(tile);
    }

    observeSentinel(container);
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

export function dispose() {
    if (observer) {
        observer.disconnect();
        observer = null;
    }
    if (moreObserver) {
        moreObserver.disconnect();
        moreObserver = null;
    }
    dotNetRef = null;
    currentContainer = null;
    pending = false;
}

import { bindTouchScrub, formatTime, releaseTrickplayThumbnails, trickplayThumbnails } from '../../Shared/ScrubBar.razor.js';

// Keyed by a per-component string: the dialog's elements are gone by the time the component is disposed.
const timelines = new Map();
const EDGE_PX = 6;

// Hovering the timeline (or dragging along it on a touch screen) shows the frame, time and part at that moment. In the
// browser, as in ScrubBar: a round trip per pointer move would lag. Clicks are the segments' own, and select them.
// `trickplay` is the movie's TrickplayLayout, or null for just the time and name.
export function init(root, trickplay, durationSeconds, key) {
    dispose(key);
    const bar = root?.querySelector('.scene-removal-bar');
    const preview = root?.querySelector('.scene-removal-preview');
    const label = root?.querySelector('.scene-removal-time');
    const thumb = root?.querySelector('.scene-removal-thumb');
    if (!bar || !preview || !label || !(durationSeconds > 0)) return;

    const showThumbnail = thumb && trickplay ? trickplayThumbnails(thumb, trickplay) : null;

    const secondsAt = (clientX, rect) =>
        (rect.width > 0 ? Math.min(Math.max((clientX - rect.left) / rect.width, 0), 1) : 0) * durationSeconds;
    const onMove = (event) => {
        const rect = bar.getBoundingClientRect();
        const seconds = secondsAt(event.clientX, rect);
        // Read on each move, so a click that selects the part shows at once.
        const part = [...bar.querySelectorAll('.scene-removal-segment')].find((s) => seconds >= Number(s.dataset.start) && seconds < Number(s.dataset.end));
        showThumbnail?.(seconds);
        label.textContent = part ? `${formatTime(seconds)} · ${part.dataset.name}` : formatTime(seconds);
        preview.classList.toggle('scene-removal-preview-removed', part?.getAttribute('aria-pressed') === 'true');
        preview.classList.add('scene-removal-preview-visible');
        place(preview, rect, event.clientX);
    };
    const hide = () => preview.classList.remove('scene-removal-preview-visible');
    const preload = (event) => showThumbnail?.preload(secondsAt(event.clientX, bar.getBoundingClientRect()));

    bar.addEventListener('pointerenter', preload);
    bar.addEventListener('pointermove', onMove);
    bar.addEventListener('pointerleave', hide);
    const unbindScroll = followScroll(root, hide);
    const unbindTouchScrub = bindTouchScrub(bar, { onMove, onSeek: () => { }, onEnd: hide });

    timelines.set(key, () => {
        hide();
        bar.removeEventListener('pointerenter', preload);
        bar.removeEventListener('pointermove', onMove);
        bar.removeEventListener('pointerleave', hide);
        unbindTouchScrub();
        unbindScroll();
        if (thumb) releaseTrickplayThumbnails(thumb);
    });
}

// The Keep only menu is fixed, so that the dialog's body doesn't cut it off; this keeps it under its button when the body
// scrolls or the dialog changes size. The preview just goes: the pointer may not be over the bar any more.
function followScroll(root, hidePreview) {
    const body = root.closest('.modal-shell-body');
    if (!body) return () => { };
    const placeMenu = () => {
        const button = body.querySelector('.scene-removal-keep-menu')?.getBoundingClientRect();
        if (!button) return;
        body.style.setProperty('--scene-removal-menu-top', `${button.bottom}px`);
        body.style.setProperty('--scene-removal-menu-left', `${button.left}px`);
    };
    const onScroll = () => {
        hidePreview();
        placeMenu();
    };
    const resized = new ResizeObserver(placeMenu);
    resized.observe(body.parentElement);
    body.addEventListener('scroll', onScroll);
    window.addEventListener('resize', placeMenu);
    placeMenu();
    return () => {
        resized.disconnect();
        body.removeEventListener('scroll', onScroll);
        window.removeEventListener('resize', placeMenu);
    };
}

// Above the bar, over the dialog's header; below it where the window has no room above. Sideways it stays in the window.
function place(preview, bar, clientX) {
    const { offsetWidth: width, offsetHeight: height } = preview;
    const left = Math.max(EDGE_PX, Math.min(clientX - width / 2, document.documentElement.clientWidth - width - EDGE_PX));
    const above = bar.top - height - EDGE_PX;
    preview.style.transform = `translate(${left}px, ${above >= 0 ? above : bar.bottom + EDGE_PX}px)`;
}

export function dispose(key) {
    timelines.get(key)?.();
    timelines.delete(key);
}

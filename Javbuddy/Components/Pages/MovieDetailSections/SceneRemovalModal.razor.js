import { bindTouchScrub, formatTime, placePreview, releaseTrickplayThumbnails, trickplayThumbnails } from '../../Shared/ScrubBar.razor.js';

// Keyed by a per-component string: the dialog's elements are gone by the time the component is disposed.
const timelines = new Map();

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

    const onMove = (event) => {
        const rect = bar.getBoundingClientRect();
        const fraction = rect.width > 0 ? Math.min(Math.max((event.clientX - rect.left) / rect.width, 0), 1) : 0;
        const seconds = fraction * durationSeconds;
        // Read on each move, so a click that selects the part shows at once.
        const part = [...bar.querySelectorAll('.scene-removal-segment')].find((s) => seconds >= Number(s.dataset.start) && seconds < Number(s.dataset.end));
        showThumbnail?.(seconds);
        label.textContent = part ? `${formatTime(seconds)} · ${part.dataset.name}` : formatTime(seconds);
        preview.classList.toggle('scene-removal-preview-removed', part?.getAttribute('aria-pressed') === 'true');
        placePreview(preview, bar, event.clientX);
        preview.classList.add('scene-removal-preview-visible');
    };
    const hide = () => preview.classList.remove('scene-removal-preview-visible');
    const preload = () => showThumbnail?.preload();

    bar.addEventListener('pointerenter', preload);
    bar.addEventListener('pointermove', onMove);
    bar.addEventListener('pointerleave', hide);
    const unbindTouchScrub = bindTouchScrub(bar, { onMove, onSeek: () => { }, onEnd: hide });

    timelines.set(key, () => {
        hide();
        bar.removeEventListener('pointerenter', preload);
        bar.removeEventListener('pointermove', onMove);
        bar.removeEventListener('pointerleave', hide);
        unbindTouchScrub();
        if (thumb) releaseTrickplayThumbnails(thumb);
    });
}

export function dispose(key) {
    timelines.get(key)?.();
    timelines.delete(key);
}

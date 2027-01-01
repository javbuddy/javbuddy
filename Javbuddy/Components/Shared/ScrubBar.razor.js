// Owns the client-side behaviour of the Movie Cleanup scrub bar: hovering the timeline shows the
// trickplay thumbnail for that moment, clicking seeks the video, and the playhead follows playback.
// It runs entirely in the browser; a preview per pointer move over SignalR would lag.
//
// `config` is the serialized TrickplayLayout (camelCase): thumbnail width/height, tileWidth/tileHeight
// thumbnails per sheet, thumbnailCount, intervalMs, durationSeconds, tileUrlTemplate with an {index}
// placeholder, and startSeconds (where the first thumbnail is: a highlight's own set, else 0). A movie
// without trickplay passes just { durationSeconds } and the preview shows only the time.

import { whileAttached } from '../../js/attached-listener.js';

const PREVIEW_WIDTH_PX = 200;
const CONTROLS_STRIP_PX = 48;

// Keyed by a per-component string, not the root element: the component is disposed after its element has left
// the DOM, where Blazor can no longer resolve the ElementReference, so a lookup by root would find nothing and
// leave the Space/mute listeners on window bound to the old video, claiming Space for every later player.
const instances = new Map();

export function init(root, config, videoSelector, key) {
    dispose(key);
    if (!root || !config || !(config.durationSeconds > 0)) return;

    const track = root.querySelector('.scrub-bar-track');
    const progress = root.querySelector('.scrub-bar-progress');
    const preview = root.querySelector('.scrub-bar-preview');
    const thumb = root.querySelector('.scrub-bar-thumb');
    const label = root.querySelector('.scrub-bar-time');
    const fullscreenBtn = root.querySelector('.scrub-bar-fullscreen');
    const scrubBar = root.querySelector('.scrub-bar-track-wrap') || root;
    if (!track || !progress || !preview || !label) return;

    const showThumbnail = thumb && config.tileUrlTemplate ? trickplayThumbnails(thumb, config) : noThumbnails;

    const secondsAt = (clientX) => {
        const rect = track.getBoundingClientRect();
        const fraction = rect.width > 0 ? (clientX - rect.left) / rect.width : 0;
        return Math.min(Math.max(fraction, 0), 1) * config.durationSeconds;
    };

    // The scene under the pointer, read from SceneSegments' data-* attributes on each
    // hover so it follows scene edits without re-initialising. Ranges are [start, end).
    const sceneNameAt = (seconds) => {
        for (const segment of track.querySelectorAll('.scene-segment[data-scene-name]')) {
            const start = Number(segment.dataset.start);
            const end = Number(segment.dataset.end);
            if (seconds >= start && seconds < end) return segment.dataset.sceneName;
        }
        return null;
    };

    // A highlight span or apex marker under the pointer: hovering
    // previews, and clicking seeks to, its start rather than the pointer's position.
    const secondsFor = (event) => {
        const highlight = highlightAt(event);
        return highlight ? Number(highlight.dataset.start) : secondsAt(event.clientX);
    };

    const showPreview = (event) => {
        const highlight = highlightAt(event);
        const seconds = secondsFor(event);
        showThumbnail(seconds);
        const name = highlight ? highlight.dataset.highlightName : sceneNameAt(seconds);
        label.textContent = name ? `${formatTime(seconds)} · ${name}` : formatTime(seconds);

        placePreview(preview, track, event.clientX);
        preview.classList.add('scrub-bar-preview-visible');
    };

    const hidePreview = () => preview.classList.remove('scrub-bar-preview-visible');
    const preloadSheets = (event) => showThumbnail.preload(secondsFor(event));

    const seek = (event) => {
        const video = document.querySelector(videoSelector);
        if (!video) return;
        video.currentTime = secondsFor(event);
        if (video.paused) {
            video.play().catch(() => { });
        }
    };

    // `timeupdate` doesn't bubble, so listen in the capture phase on the document and filter to
    // our video — that also keeps working if the <video> element is replaced between cards.
    const onTimeUpdate = whileAttached(root, (event) => {
        if (!(event.target instanceof Element) || !event.target.matches(videoSelector)) return;
        const duration = event.target.duration > 0 ? event.target.duration : config.durationSeconds;
        progress.style.width = `${Math.min((event.target.currentTime / duration) * 100, 100)}%`;
    }, () => dispose(key));

    // Play/pause, the time readout and mute + volume for a player without native controls
    // (bindTransport, shared with ClipControls.razor.js). Space is claimed in the capture phase even
    // with a button focused, like Review mode's (MovieCleanup.razor.js): otherwise it pressed the
    // scene editor's last clicked button again instead of playing/pausing.
    function bindPlayerControls(bar) {
        const video = document.querySelector(videoSelector);
        if (!video) return null;
        const clock = bar.querySelector('.scrub-bar-clock');
        const transport = bindTransport({
            root: bar,
            video,
            classPrefix: 'scrub-bar',
            playBtn: bar.querySelector('.scrub-bar-play'),
            muteBtn: bar.querySelector('.scrub-bar-mute'),
            volume: bar.querySelector('.scrub-bar-volume'),
            renderEvents: ['play', 'pause', 'timeupdate', 'volumechange', 'loadedmetadata', 'durationchange', 'seeked'],
            renderExtra: () => {
                const duration = video.duration > 0 ? video.duration : config.durationSeconds;
                clock.textContent = `${formatTime(video.currentTime)} / ${formatTime(duration)}`;
            },
            claimSpaceFromButtons: true,
            dispose: () => dispose(key),
        });
        transport.render();
        return transport;
    }

    const transport = root.querySelector('.scrub-bar-play') ? bindPlayerControls(root) : null;

    scrubBar.addEventListener('pointerenter', preloadSheets);
    scrubBar.addEventListener('pointermove', showPreview);
    scrubBar.addEventListener('pointerleave', hidePreview);
    scrubBar.addEventListener('click', seek);
    // A drag only moves the playhead: unlike a tap, letting go doesn't start a paused video.
    const seekOnly = (event) => {
        const video = document.querySelector(videoSelector);
        if (video) video.currentTime = secondsAt(event.clientX);
    };
    const unbindTouchScrub = bindTouchScrub(scrubBar, { onMove: showPreview, onSeek: seekOnly, onEnd: hidePreview });
    document.addEventListener('timeupdate', onTimeUpdate, true);

    const video = document.querySelector(videoSelector);
    const container = root.closest('.cleanup-player-column, .video-player-column') || root.parentElement;
    const unbindWarm = warmOncePlaying(video, () => showThumbnail.warm(video));
    // Without native controls there's no strip at the video's bottom that a double-click must skip.
    const unbindFullscreen = bindFullscreen(root, container, video, fullscreenBtn, 'scrub-bar-is-fullscreen', transport ? 0 : CONTROLS_STRIP_PX, () => dispose(key));

    instances.set(key, () => {
        scrubBar.removeEventListener('pointerenter', preloadSheets);
        scrubBar.removeEventListener('pointermove', showPreview);
        scrubBar.removeEventListener('pointerleave', hidePreview);
        scrubBar.removeEventListener('click', seek);
        unbindTouchScrub();
        document.removeEventListener('timeupdate', onTimeUpdate, true);
        unbindFullscreen();
        unbindWarm();
        transport?.unbind();
        if (thumb) releaseTrickplayThumbnails(thumb);
    });
}

export function dispose(key) {
    const teardown = instances.get(key);
    if (teardown) {
        teardown();
        instances.delete(key);
    }
}

function noThumbnails() { }
noThumbnails.preload = () => { };
noThumbnails.warm = () => { };

// Decoded sheets kept per thumb, in bytes: enough to keep every sheet of a movie up to 4 hours
// decoded at once (15 sheets at 10 s intervals), so scrubbing never waits on one again. At 1x a
// sheet of 200 px thumbnails is ~9 MB, so they fit at full quality; at 2x the thumbnails are
// decoded smaller than the canvas's 400 px to fit (~223 px for 4 hours, ~305 px for 2 hours).
const DECODED_BUDGET_BYTES = 160 * 1024 * 1024;
const PRELOAD_CONCURRENCY = 2;
const WARM_DELAY_MS = 2000;

// Calls `warm` 2 seconds after `video` starts playing, paused since or not, so a player that is skipped straight
// away downloads no sheets and the video's own start comes first. Calls it again whenever the video has recovered
// from buffering, which warming stops for. Never when the browser is set to save data. Returns an unbind.
export function warmOncePlaying(video, warm) {
    if (!video || navigator.connection?.saveData) return () => { };
    let timer = 0;
    const arm = () => {
        // canplay also comes for a video that hasn't been started.
        if (video.paused && video.played.length === 0) return;
        clearTimeout(timer);
        timer = setTimeout(() => {
            if (video.isConnected) warm();
        }, WARM_DELAY_MS);
    };
    video.addEventListener('playing', arm);
    video.addEventListener('canplay', arm);
    // The trickplay may have loaded after the video started.
    arm();
    return () => {
        clearTimeout(timer);
        video.removeEventListener('playing', arm);
        video.removeEventListener('canplay', arm);
    };
}

const isBuffering = (video) => video.readyState < HTMLMediaElement.HAVE_FUTURE_DATA && !video.ended;

// The latest trickplayThumbnails() call for each thumb, so a sheet that finishes decoding after the
// layout was swapped (ClipControls' setTrickplay) doesn't draw the old movie's thumbnail, and the
// old call's decoded sheets are freed.
const thumbOwners = new WeakMap();

// Frees the decoded sheets of `thumb`'s latest trickplayThumbnails() call when its player goes away,
// rather than leaving up to DECODED_BUDGET_BYTES of ImageBitmaps to the GC. A sheet still decoding is
// closed when it finishes, as for a replaced call.
export function releaseTrickplayThumbnails(thumb) {
    thumbOwners.get(thumb)?.release();
    thumbOwners.delete(thumb);
}

// Sizes `thumb` for the trickplay layout in `config` and returns a function that shows the
// thumbnail for a point in the video. Also used by ClipControls.razor.js and
// MovieScenesSection.razor.js.
//
// Thumbnails are drawn on a <canvas> from sheets decoded into ImageBitmaps at the size they're shown,
// so any thumbnail of a decoded sheet is instant; until a sheet is decoded the canvas keeps the
// previous thumbnail. The sheets nearest the pointer are decoded ahead of it, one at a time, at a size
// that fits all the layout's sheets in DECODED_BUDGET_BYTES. Only a layout too long for that even at
// 1x (past ~5 hours at 10 s intervals) drops the farthest decoded sheet and decodes it again when the
// pointer returns.
//
// The returned function's `preload(atSeconds, fromSeconds, toSeconds)` shows the thumbnail at `atSeconds` and
// downloads every sheet covering the range, nearest the pointer first. Callers call it when the pointer enters.
// `warm(video, fromSeconds, toSeconds)` only downloads them, nearest the playhead first, one at a time and without
// decoding any, for a player that is open but not hovered yet. It stops while the video is buffering, until it is
// called again (see warmOncePlaying).
export function trickplayThumbnails(thumb, config) {
    thumbOwners.get(thumb)?.release();
    const owner = { release: () => { } };
    thumbOwners.set(thumb, owner);
    const isCurrent = () => thumbOwners.get(thumb) === owner;

    const thumbsPerSheet = config.tileWidth * config.tileHeight;
    const width = PREVIEW_WIDTH_PX;
    const height = Math.round(config.height * (PREVIEW_WIDTH_PX / config.width));
    thumb.style.width = `${width}px`;
    thumb.style.height = `${height}px`;

    // Kept across layouts of the same size, so the previous thumbnail stays up until the new
    // layout's sheet is decoded.
    let canvas = thumb.querySelector(':scope > canvas');
    if (!canvas) {
        canvas = document.createElement('canvas');
        canvas.style.cssText = 'display:block;width:100%;height:100%';
        thumb.append(canvas);
    }
    const dpr = Math.max(window.devicePixelRatio || 1, 1);
    const [canvasWidth, canvasHeight] = [Math.round(width * dpr), Math.round(height * dpr)];
    if (canvas.width !== canvasWidth || canvas.height !== canvasHeight) {
        canvas.width = canvasWidth;
        canvas.height = canvasHeight;
    }
    const context = canvas.getContext('2d');
    // Sheets are decoded at the canvas's resolution, never above their own, and smaller where
    // that's needed to keep all of them decoded, though not below the 1x preview's.
    const sheetCount = Math.ceil(config.thumbnailCount / thumbsPerSheet);
    const fullSheetBytes = config.tileWidth * config.width * config.tileHeight * config.height * 4;
    const fitAllScale = Math.sqrt(DECODED_BUDGET_BYTES / (sheetCount * fullSheetBytes));
    const scale = Math.min(canvasWidth / config.width, 1, Math.max(fitAllScale, width / config.width));
    const maxDecoded = scale <= fitAllScale ? sheetCount : Math.max(Math.floor(DECODED_BUDGET_BYTES / (fullSheetBytes * scale * scale)), 2);

    const startSeconds = config.startSeconds ?? 0;
    const thumbIndexAt = (seconds) => Math.min(Math.max(Math.floor(((seconds - startSeconds) * 1000) / config.intervalMs), 0), config.thumbnailCount - 1);
    const sheetUrl = (sheetIndex) => config.tileUrlTemplate.replace('{index}', sheetIndex);

    // By sheet index, once requested: { aborter, blob, bitmap, failed }.
    const sheets = new Map();
    // Null until the first hover. Until then sheets are only downloaded, since decoded ones take far more memory.
    let wanted = null;
    let range = null;
    // The sheet to work outwards from while no thumbnail is wanted yet.
    let startSheet = 0;
    // The video whose playback warming makes way for.
    let warmingFor = null;

    owner.release = () => {
        for (const sheet of sheets.values()) {
            sheet.aborter.abort();
            sheet.bitmap?.close();
        }
        sheets.clear();
    };

    const draw = (index) => {
        const sheet = sheets.get(Math.floor(index / thumbsPerSheet));
        if (!sheet?.bitmap || !isCurrent()) return;
        const withinSheet = index % thumbsPerSheet;
        const cellWidth = sheet.bitmap.width / config.tileWidth;
        const cellHeight = sheet.bitmap.height / config.tileHeight;
        context.drawImage(sheet.bitmap,
            (withinSheet % config.tileWidth) * cellWidth, Math.floor(withinSheet / config.tileWidth) * cellHeight, cellWidth, cellHeight,
            0, 0, canvasWidth, canvasHeight);
        thumb.dataset.sheet = sheetUrl(Math.floor(index / thumbsPerSheet));
    };

    // The wanted sheet first, then the preloaded range's sheets nearest to it.
    const focusSheet = () => (wanted === null ? startSheet : Math.floor(wanted / thumbsPerSheet));
    const byDistance = () => {
        const focus = focusSheet();
        const candidates = [focus];
        if (range) {
            for (let i = range[0]; i <= range[1]; i++) {
                if (i !== focus) candidates.push(i);
            }
            candidates.sort((a, b) => Math.abs(a - focus) - Math.abs(b - focus));
        }
        return candidates;
    };

    const downloading = new Set();
    const download = async (sheetIndex, priority) => {
        const sheet = { aborter: new AbortController(), blob: null, bitmap: null, failed: false };
        sheets.set(sheetIndex, sheet);
        downloading.add(sheetIndex);
        try {
            const response = await fetch(sheetUrl(sheetIndex), { priority, signal: sheet.aborter.signal });
            if (!response.ok) throw new Error(`HTTP ${response.status}`);
            sheet.blob = await response.blob();
        } catch {
            sheet.failed = true;
        }
        // Released, or cancelled for the wanted sheet.
        if (!isCurrent() || sheets.get(sheetIndex) !== sheet) return;
        downloading.delete(sheetIndex);
        downloadNext();
        pump();
    };

    // Forgets the sheet too, so it is downloaded again when its turn comes.
    const cancelDownload = (sheetIndex) => {
        sheets.get(sheetIndex).aborter.abort();
        sheets.delete(sheetIndex);
        downloading.delete(sheetIndex);
    };

    // The wanted sheet starts at once, in a slot of its own; when sheets the pointer has passed fill that too,
    // the farthest one makes way.
    const downloadNext = () => {
        const focus = focusSheet();
        if (wanted !== null && !sheets.has(focus)) {
            if (downloading.size > PRELOAD_CONCURRENCY) {
                cancelDownload([...downloading].reduce((a, b) => (Math.abs(b - focus) > Math.abs(a - focus) ? b : a)));
            }
            download(focus, 'high');
        }
        if (wanted === null && isBuffering(warmingFor)) return;
        while (range && downloading.size < (wanted === null ? 1 : PRELOAD_CONCURRENCY)) {
            const next = byDistance().find((i) => !sheets.has(i));
            if (next === undefined) return;
            download(next, 'low');
        }
    };

    const decode = async (sheetIndex) => {
        const sheet = sheets.get(sheetIndex);
        try {
            const full = await createImageBitmap(sheet.blob);
            const bitmap = scale < 1
                ? await createImageBitmap(full, { resizeWidth: Math.round(full.width * scale), resizeHeight: Math.round(full.height * scale), resizeQuality: 'medium' })
                : full;
            if (bitmap !== full) full.close();
            if (!isCurrent() || sheets.get(sheetIndex) !== sheet) {
                bitmap.close();
                return;
            }
            sheet.bitmap = bitmap;
            if (wanted !== null && Math.floor(wanted / thumbsPerSheet) === sheetIndex) draw(wanted);
        } catch {
            sheet.failed = true;
        }
    };

    const nextToDecode = () => {
        const focus = focusSheet();
        const candidates = byDistance();
        const pending = candidates.find((i) => sheets.get(i)?.blob && !sheets.get(i).bitmap && !sheets.get(i).failed);
        if (pending === undefined) return null;

        const decoded = [...sheets.entries()].filter(([, sheet]) => sheet.bitmap);
        if (decoded.length < maxDecoded) return pending;
        const [farthest, farthestSheet] = decoded.reduce((a, b) => (Math.abs(b[0] - focus) > Math.abs(a[0] - focus) ? b : a));
        if (Math.abs(farthest - focus) <= Math.abs(pending - focus)) return null;
        farthestSheet.bitmap.close();
        farthestSheet.bitmap = null;
        return pending;
    };

    // One decode at a time, so at most one full-size sheet is in memory besides the kept ones.
    let decoding = false;
    const pump = async () => {
        if (decoding || wanted === null) return;
        decoding = true;
        try {
            let next;
            while (isCurrent() && (next = nextToDecode()) !== null) await decode(next);
        } finally {
            decoding = false;
        }
    };

    const show = (seconds) => {
        wanted = thumbIndexAt(seconds);
        draw(wanted);
        downloadNext();
        pump();
    };

    const setRange = (fromSeconds, toSeconds) => {
        range = [Math.floor(thumbIndexAt(fromSeconds) / thumbsPerSheet), Math.min(Math.floor(thumbIndexAt(toSeconds) / thumbsPerSheet), sheetCount - 1)];
    };

    show.preload = (atSeconds, fromSeconds = startSeconds, toSeconds = startSeconds + config.durationSeconds) => {
        // Each hover tries the sheets that failed once more.
        for (const [index, sheet] of sheets) {
            if (sheet.failed) sheets.delete(index);
        }
        setRange(fromSeconds, toSeconds);
        show(atSeconds);
    };

    show.warm = (video, fromSeconds = startSeconds, toSeconds = startSeconds + config.durationSeconds) => {
        // A hover that began before these thumbnails were there came without a preload, so the range is still to be set.
        if (!isCurrent() || (wanted !== null && range)) return;
        warmingFor = video;
        startSheet = Math.floor(thumbIndexAt(video.currentTime) / thumbsPerSheet);
        setRange(fromSeconds, toSeconds);
        downloadNext();
    };

    return show;
}

// The highlight or apex on a seek track under the pointer. pointerenter's target is the track itself, whatever is
// under the pointer.
export function highlightAt(event) {
    const target = event.type === 'pointerenter' ? document.elementFromPoint(event.clientX, event.clientY) : event.target;
    return target instanceof Element ? target.closest('.highlight-segment[data-start], .apex-marker[data-start]') : null;
}

// Centers the hover preview on the pointer, kept inside the track.
export function placePreview(preview, track, clientX) {
    const rect = track.getBoundingClientRect();
    const half = PREVIEW_WIDTH_PX / 2;
    const x = Math.min(Math.max(clientX - rect.left, half), Math.max(rect.width - half, half));
    preview.style.left = `${x}px`;
}

const RESUME_FULLSCREEN_MS = 3000;
let resumeFullscreenUntil = 0;
// The class of the fullscreen column that went away, so only the same kind of column (Review's
// replacement) resumes it, not some other player opened soon after.
let resumeFullscreenClass = null;

const isEditableElement = (element) => element instanceof Element
    && (element.closest('input, textarea, select') !== null || element.isContentEditable);

// Stops a <video> and aborts its stream: emptying the element (dropping src and calling load()) is the
// spec'd way to release a media resource. Taking a <video> out of the page only pauses it; it keeps its
// HTTP request open, and its buffered media, until it is garbage-collected.
export function releaseVideo(video) {
    video.pause();
    video.removeAttribute('src');
    video.load();
}

// True when a bare-letter shortcut (like F for fullscreen) must be left alone: a modifier is held
// (Ctrl/Cmd+F is the browser's Find), another handler already claimed the key, a field has focus,
// or a dialog is open over the player.
export function isShortcutBlocked(event) {
    return event.defaultPrevented || event.ctrlKey || event.metaKey || event.altKey
        || isEditableElement(event.target) || isEditableElement(document.activeElement)
        || document.querySelector('.image-lightbox-backdrop, .modal-shell-backdrop') !== null;
}

// Touch scrubbing for a seek track (ScrubBar's and ClipControls'): a finger dragged along it previews
// (onMove, the hover preview) and calls onSeek where it's let go (a player jumps there without starting
// playback; only a tap plays), once, rather than on every move, which
// would restart the video's range request each time. The pointer is captured, so the drag keeps going off
// the track. A tap that doesn't move is left to the track's click, so a highlight still snaps to its
// start. A mouse is left alone: it previews on hover and seeks on click already. Returns an unbind.
const DRAG_SLOP_PX = 6;
export function bindTouchScrub(track, { onMove, onSeek, onEnd }) {
    let drag = null;
    let swallowClick = false;
    const onDown = (event) => {
        if (event.pointerType === 'mouse' || !event.isPrimary) return;
        drag = { id: event.pointerId, x: event.clientX, moved: false };
        swallowClick = false;
        try { track.setPointerCapture(event.pointerId); } catch { /* not capturable */ }
    };
    const onPointerMove = (event) => {
        if (!drag || event.pointerId !== drag.id) return;
        if (Math.abs(event.clientX - drag.x) > DRAG_SLOP_PX) drag.moved = true;
        if (drag.moved) onMove(event);
    };
    const finish = (event, seek) => {
        if (!drag || event.pointerId !== drag.id) return;
        const moved = drag.moved;
        drag = null;
        if (moved && seek) {
            swallowClick = true;
            onSeek(event);
        }
        if (moved) onEnd();
    };
    const onUp = (event) => finish(event, true);
    const onCancel = (event) => finish(event, false);
    const onClick = (event) => {
        if (!swallowClick) return;
        swallowClick = false;
        event.stopImmediatePropagation();
    };
    const listeners = [
        ['pointerdown', onDown],
        ['pointermove', onPointerMove],
        ['pointerup', onUp],
        ['pointercancel', onCancel],
    ];
    for (const [type, handler] of listeners) track.addEventListener(type, handler);
    // Captured, so it runs before the track's own click (seek) and can stop it after a drag.
    track.addEventListener('click', onClick, true);
    return () => {
        for (const [type, handler] of listeners) track.removeEventListener(type, handler);
        track.removeEventListener('click', onClick, true);
    };
}

// Transport shared by the movie player's ScrubBar and the clip player's ClipControls: click on the
// video and the play button play/pause, the mute button and volume slider drive the video, Space
// plays/pauses, and a mouse press on a button keeps focus where it was so Space keeps playing/pausing
// instead of pressing that button again. Everything the two players show differs (time readout, clip
// range, progress), so that part is theirs: `renderExtra` runs inside `render`.
//
// `options`: { root, video, classPrefix, playBtn, muteBtn, volume, renderEvents, renderExtra,
// claimSpaceFromButtons, extraKeys, dispose }.
//  - root gets `${classPrefix}-playing` / `${classPrefix}-muted`, which the host's CSS uses to swap icons.
//  - renderEvents: the video events that re-render. A host with its own handler for an event (the clip
//    player's play and timeupdate) leaves it out and calls the returned `render` from there.
//  - claimSpaceFromButtons: Space is handled in the capture phase and also while a button has focus
//    (ScrubBar); otherwise in the bubble phase, and a focused button keeps its own Space (ClipControls).
//  - extraKeys: more bare-letter shortcuts under the same guard, { n: handler } (lower case).
//  - dispose: the host's own dispose, called when `root` is found to have left the page without it.
// Returns { render, unbind }; unbind removes every listener it added.
export function bindTransport({ root, video, classPrefix, playBtn, muteBtn, volume, renderEvents, renderExtra, claimSpaceFromButtons = false, extraKeys = {}, dispose }) {
    const render = () => {
        renderExtra?.();
        root.classList.toggle(`${classPrefix}-playing`, !video.paused);
        root.classList.toggle(`${classPrefix}-muted`, video.muted || video.volume === 0);
        volume.value = video.muted ? 0 : video.volume;
    };
    const togglePlay = () => {
        if (video.paused) {
            video.play().catch(() => { });
        } else {
            video.pause();
        }
    };
    const onMute = () => {
        video.muted = !video.muted;
        if (!video.muted && video.volume === 0) video.volume = 1;
    };
    const onVolume = () => {
        video.volume = Number(volume.value);
        video.muted = video.volume === 0;
    };
    const isButton = (element) => element instanceof Element && element.closest('button') !== null;

    const keys = { ' ': togglePlay, ...extraKeys };
    const onKeyDown = whileAttached(root, (event) => {
        const action = keys[event.key.length === 1 ? event.key.toLowerCase() : event.key];
        if (!action || isShortcutBlocked(event)) return;
        if (!claimSpaceFromButtons && (isButton(event.target) || isButton(document.activeElement))) return;
        event.preventDefault();
        action();
    }, dispose);
    // A mouse click leaves focus where it was, so Space keeps playing/pausing instead of pressing the
    // last clicked button again (e.g. flipping Loop). Keyboard focus still reaches the buttons.
    const keepFocus = (event) => {
        if (isButton(event.target)) event.preventDefault();
    };

    const keyCapture = claimSpaceFromButtons;
    const listeners = [
        [video, 'click', togglePlay],
        ...renderEvents.map(type => [video, type, render]),
        [playBtn, 'click', togglePlay],
        [muteBtn, 'click', onMute],
        [volume, 'input', onVolume],
        [root, 'mousedown', keepFocus],
        [window, 'keydown', onKeyDown, keyCapture],
    ];
    for (const [target, type, handler, capture] of listeners) target.addEventListener(type, handler, capture);
    return {
        render,
        unbind: () => {
            for (const [target, type, handler, capture] of listeners) target.removeEventListener(type, handler, capture);
        },
    };
}

// Fullscreen for a player column: the button, the `f` key, double-clicking the video (above its
// bottom `controlsStripPx`, where native controls sit) and the video's own fullscreen request all
// toggle `container`, so the controls under the video stay visible. `root` gets `fullscreenClass`
// while it's fullscreen. Focus moves into `container` for that time, and leaving it hands focus back
// to whatever had it — the player's Esc-to-close handler (VideoPlayerShell.razor.js) listens on the backdrop.
// `dispose` is the host's own, called when `root` is found to have left the page without it. Returns the teardown. Also
// used by ClipControls.razor.js.
export function bindFullscreen(root, container, video, button, fullscreenClass, controlsStripPx, dispose) {
    const isFullscreen = () => document.fullscreenElement === container;
    let wasFullscreen = false;
    let addedTabindex = false;
    const armResume = () => {
        resumeFullscreenUntil = Date.now() + RESUME_FULLSCREEN_MS;
        resumeFullscreenClass = container?.className ?? null;
    };

    let focusBeforeFullscreen = null;
    // Fullscreen requests the browser hasn't answered yet. Focus stays in the column until the last one is: of two quick
    // toggles the second is refused while the first still goes through, and focus given back in between would be dropped.
    let pendingRequests = 0;
    // The browser drops focus to <body> when the focused element is outside the fullscreen one, where a player modal's
    // own keys (N, P, Esc, handled by a keydown listener on its backdrop, an ancestor of the column) would never arrive.
    // The element to go back to is only taken from outside: a second toggle before the browser has gone fullscreen
    // finds focus on the column already, which can't take it back once its tabindex is gone.
    const focusContainer = () => {
        if (document.activeElement !== container) focusBeforeFullscreen ??= document.activeElement;
        if (!container.hasAttribute('tabindex')) {
            container.setAttribute('tabindex', '-1');
            addedTabindex = true;
        }
        container.style.outline = 'none';
        container.focus({ preventScroll: true });
    };
    const releaseFocus = () => {
        if (addedTabindex) container.removeAttribute('tabindex');
        addedTabindex = false;
        container.style.outline = '';
        if (focusBeforeFullscreen?.isConnected) focusBeforeFullscreen.focus({ preventScroll: true });
        focusBeforeFullscreen = null;
    };
    const requestFullscreen = (options, fallback) => {
        const req = container?.requestFullscreen || container?.webkitRequestFullscreen;
        if (!req) return fallback ? fallback(options) : Promise.resolve();
        // Before asking, not on fullscreenchange: that fires a frame or more after the column went fullscreen, and a key
        // pressed in between was lost.
        focusContainer();
        pendingRequests++;
        return Promise.resolve(req.call(container, options)).then((result) => {
            pendingRequests--;
            return result;
        }, (error) => {
            pendingRequests--;
            if (pendingRequests === 0 && !isFullscreen()) releaseFocus();
            throw error;
        });
    };

    const toggleFullscreen = () => {
        if (isFullscreen()) {
            if (document.exitFullscreen) {
                document.exitFullscreen().catch(() => {});
            }
        } else {
            requestFullscreen().catch(() => {});
        }
    };

    const onFullscreenClick = (event) => {
        event.stopPropagation();
        toggleFullscreen();
    };
    button?.addEventListener('click', onFullscreenClick);

    const onDblClick = (event) => {
        if (!video) return;
        if (event.clientY > video.getBoundingClientRect().bottom - controlsStripPx) return;
        toggleFullscreen();
    };
    video?.addEventListener('dblclick', onDblClick);

    const onKeyDown = whileAttached(root, (event) => {
        if (event.key === 'f' || event.key === 'F') {
            if (isShortcutBlocked(event)) return;
            event.preventDefault();
            toggleFullscreen();
        }
    }, dispose);
    window.addEventListener('keydown', onKeyDown);

    const onFullscreenChange = () => {
        const fs = isFullscreen();
        if (wasFullscreen && !fs && !container?.isConnected) armResume();
        wasFullscreen = fs;
        if (fs) focusContainer();
        root.classList.toggle(fullscreenClass, fs);
        if (button) {
            button.setAttribute('title', fs ? 'Exit fullscreen (Esc, double-click)' : 'Toggle fullscreen (f, double-click video)');
            button.setAttribute('aria-label', fs ? 'Exit fullscreen' : 'Toggle fullscreen');
        }
        if (!fs && container && pendingRequests === 0) releaseFocus();
    };
    document.addEventListener('fullscreenchange', onFullscreenChange);

    // The column this replaces was fullscreen when it went (Review's Next swaps the movie, and its
    // column with it, which drops fullscreen): carry on in this one. Only just after that, while the
    // key press that triggered it still counts as a user gesture.
    if (Date.now() < resumeFullscreenUntil && resumeFullscreenClass === container?.className) {
        requestFullscreen().catch(() => {});
    }
    resumeFullscreenUntil = 0;
    resumeFullscreenClass = null;

    let originalRequestFullscreen = null;
    if (video) {
        originalRequestFullscreen = video.requestFullscreen;
        video.requestFullscreen = (options) => requestFullscreen(options,
            originalRequestFullscreen && ((o) => originalRequestFullscreen.call(video, o)));
    }

    return () => {
        if (wasFullscreen) armResume();
        button?.removeEventListener('click', onFullscreenClick);
        video?.removeEventListener('dblclick', onDblClick);
        window.removeEventListener('keydown', onKeyDown);
        document.removeEventListener('fullscreenchange', onFullscreenChange);
        if (video && originalRequestFullscreen) {
            video.requestFullscreen = originalRequestFullscreen;
        }
    };
}

export function formatTime(totalSeconds) {
    const s = Math.floor(totalSeconds);
    const h = Math.floor(s / 3600);
    const m = Math.floor((s % 3600) / 60);
    const sec = s % 60;
    const pad = (n) => String(n).padStart(2, '0');
    return h > 0 ? `${h}:${pad(m)}:${pad(sec)}` : `${m}:${pad(sec)}`;
}

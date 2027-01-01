// The clip player's controls. The track, the time readout and seeking cover only the
// clip, [start, end] of the video, shown as 0:00 to its length. Reaching the end restarts the clip
// when Loop is on, and otherwise pauses and tells .NET (ClipEndedAsync), which closes the player or,
// in a playlist, moves to the next clip. Previous/Next and P/N also go through .NET.
// Runs in the browser like ScrubBar.razor.js, whose trickplay, preview and fullscreen helpers it
// reuses. Loop is remembered in localStorage, which may be unavailable (private mode, blocked).
import { watchConnection } from '../../js/circuit-connection.js';
import { bindFullscreen, bindTouchScrub, bindTransport, formatTime, highlightAt, placePreview, releaseTrickplayThumbnails, trickplayThumbnails, warmOncePlaying } from './ScrubBar.razor.js';

const LOOP_KEY = 'javbuddy-clip-loop';
// Keyed by a per-component string, not the root element: the component is disposed after its element has left
// the DOM (e.g. enhanced navigation with the player open), where Blazor can no longer resolve the ElementReference,
// so a lookup by root would find nothing and leave the window listeners (and any frame loop) running.
const instances = new Map();

function readLoop() {
    try {
        return localStorage.getItem(LOOP_KEY) === '1';
    } catch {
        return false;
    }
}

// Plays the video; when the browser blocks sound without a fresh tap (a phone, after .NET moves a
// playlist on), plays it muted instead of leaving it paused on its first frame. The mute button then
// shows muted, and a tap on it brings the sound back. Marked, so player-volume.js doesn't remember it
// as the user's choice.
function playOrMute(video) {
    video.play().catch((error) => {
        if (error?.name !== 'NotAllowedError' || video.muted) return;
        video.dataset.mutedByBrowser = '';
        video.muted = true;
        video.play().catch(() => { });
    });
}

function writeLoop(loop) {
    try {
        if (loop) {
            localStorage.setItem(LOOP_KEY, '1');
        } else {
            localStorage.removeItem(LOOP_KEY);
        }
    } catch {
        // Not remembered, but the toggle still works for this clip.
    }
}

// `options`: { videoSelector, startSeconds, endSeconds (null = the video's end), trickplay,
// playlist, hasPrevious, clip (names it to .NET) }. Returns the remembered Loop choice. Called again for each clip,
// and for the same one when its range or place changed, or when the call may have been lost with the connection.
export function init(root, dotnet, options, key) {
    // Told by the clip that was on here, not by .NET, which can't know whether its last call arrived.
    const newClip = !instances.has(key) || instances.get(key).clip !== options.clip;
    dispose(key);
    // `done` once this clip hands over to .NET (its end, Next, Previous): the next clip loads into the
    // same <video> before .NET re-inits, and this clip's range mustn't pull it back meanwhile. Taken back when
    // .NET answers that the clip stays (takeBack).
    const state = { loop: readLoop(), done: false, showThumbnail: null, clip: options.clip };
    const video = root && document.querySelector(options.videoSelector);
    if (!video) return state.loop;

    const q = (selector) => root.querySelector(selector);
    const trackWrap = q('.clip-controls-track-wrap');
    const track = q('.clip-controls-track');
    const progress = q('.clip-controls-progress');
    const preview = q('.clip-controls-preview');
    const thumb = q('.clip-controls-thumb');
    const previewTime = q('.clip-controls-preview-time');
    const time = q('.clip-controls-time');
    const fullscreenBtn = q('.clip-controls-fullscreen');
    const previousBtn = q('.clip-controls-prev');
    const nextBtn = q('.clip-controls-next');

    const start = options.startSeconds;
    const end = () => options.endSeconds ?? (Number.isFinite(video.duration) ? video.duration : null);
    const length = () => {
        const e = end();
        return e == null ? 0 : Math.max(e - start, 0);
    };

    // Standing at the clip's end, near enough.
    const atEnd = () => {
        const e = end();
        return e != null && video.currentTime >= e - 0.05;
    };

    state.setTrickplay = (config) => {
        state.showThumbnail = config && config.width > 0 ? trickplayThumbnails(thumb, config) : null;
        if (!state.showThumbnail) releaseTrickplayThumbnails(thumb);
        thumb.hidden = !state.showThumbnail;
        state.unbindWarm?.();
        state.unbindWarm = state.showThumbnail
            ? warmOncePlaying(video, () => state.showThumbnail.warm(video, start, end() ?? undefined))
            : null;
    };
    state.setTrickplay(options.trickplay);

    // The time readout and progress; the transport's render adds the playing/muted state and volume.
    const renderClip = () => {
        const len = length();
        const at = Math.min(Math.max(video.currentTime - start, 0), len);
        progress.style.width = len > 0 ? `${(at / len) * 100}%` : '0%';
        time.textContent = `${formatTime(at)} / ${len > 0 ? formatTime(len) : '-:--'}`;
    };

    // The call whose answer tells whether the clip was left. Only the last one made counts: an answer to one given up
    // on (onRestored) may still come. `ended`: it is about the clip's end. `asked`: it only asks (onRestored).
    let awaited = null;
    const awaitLeft = (call, ended, asked) => {
        const mine = { ended };
        awaited = mine;
        const answer = (left, failed) => {
            if (awaited !== mine) return;
            awaited = null;
            if (left) return;
            takeBack();
            // The end never got to .NET, so tell it again. Only after a lost connection: an end that was answered, as
            // when the next clip can't be loaded, stays at that.
            if (asked && ended && !failed && video.paused && atEnd()) reachEnd();
        };
        call.then(answer, () => answer(false, true));
    };

    // Names the clip, so .NET never leaves the next one for a call that was about this one.
    const handOver = (method) => {
        state.done = true;
        awaitLeft(dotnet.invokeMethodAsync(method, options.clip), method === 'ClipEndedAsync', false);
    };

    // The connection was lost under the call, which is never answered (see circuit-connection.js), or under .NET's own
    // that starts the next clip here. Either may have arrived all the same, so ask: a clip that stays is taken back, and
    // for one that was left .NET starts the next. A resumed circuit has players of its own, and this one is gone.
    const onRestored = () => {
        if (!root.isConnected) {
            dispose(key);
        } else if (state.done) {
            awaitLeft(dotnet.invokeMethodAsync('HasLeftAsync', options.clip), awaited?.ended ?? false, true);
        }
    };

    // The user started the clip over: .NET takes an error shown over it away.
    const tellRestarted = () => {
        if (options.playlist) dotnet.invokeMethodAsync('RestartedAsync').catch(() => { });
    };

    const reachEnd = () => {
        if (state.done) return;
        if (state.loop) {
            video.currentTime = start;
            playOrMute(video);
            return;
        }
        video.pause();
        handOver('ClipEndedAsync');
    };

    const restart = () => {
        video.currentTime = start;
        playOrMute(video);
        tellRestarted();
    };

    // More than 3 s in, Previous restarts this clip, as in most players; otherwise it goes back one.
    const previous = () => {
        if (!options.playlist || state.done) return;
        if (video.currentTime - start > 3 || !options.hasPrevious) {
            restart();
        } else {
            handOver('PreviousAsync');
        }
    };

    const next = () => {
        if (options.playlist && !state.done) handOver('NextAsync');
    };

    // Set by the play event (onPlay), cleared on pause. play() clears video.paused at once but fires its event later, so
    // a timeupdate or a frame in between would take a clip started from its end for one that just played to it, and end
    // it before onPlay could restart it.
    let playing = false;

    // While playing, keeps the playhead inside the clip. Not before the video's metadata is in or while a
    // seek is under way: the playhead then still reads 0 (or the last clip's spot), and setting it every
    // frame would restart the seek's range request each time and stall playback.
    const checkRange = () => {
        if (video.readyState < 1 || video.seeking) return;
        const e = end();
        if (e != null && video.currentTime >= e) {
            reachEnd();
        } else if (video.currentTime < start - 0.25) {
            video.currentTime = start;
        }
    };

    // Checked every frame while playing, so the clip stops close to its end and the progress moves
    // smoothly. timeupdate (about 4 per second) checks too, because a background tab pauses
    // animation frames while the video plays on.
    let frame = 0;
    const tick = () => {
        frame = 0;
        if (state.done) return;
        // A frame still pending after a pause mustn't end the clip, e.g. when paused and then seeked
        // to its end.
        if (playing && !video.paused) checkRange();
        render();
        if (!video.paused) frame = requestAnimationFrame(tick);
    };
    const onTimeUpdate = () => {
        if (state.done) return;
        if (playing && !video.paused) checkRange();
        render();
    };
    const onPause = () => {
        playing = false;
    };
    // Playing from the clip's end (seeked there while paused) restarts the clip, as a native player
    // restarts a finished video, rather than ending it straight away. `event`: only when the video just started.
    const onPlay = (event) => {
        if (state.done) return;
        if (atEnd()) {
            video.currentTime = start;
            if (event) tellRestarted();
        }
        playing = true;
        if (!frame) frame = requestAnimationFrame(tick);
        render();
    };

    // The clip stays after all: the next one couldn't be loaded, or there is none that way. One paused at its end
    // stays paused there, so it doesn't end again.
    const takeBack = () => {
        state.done = false;
        if (video.paused) {
            render();
        } else if (playing) {
            if (!frame) frame = requestAnimationFrame(tick);
        } else {
            // Play was pressed meanwhile, which onPlay left alone.
            onPlay();
        }
    };

    const secondsAt = (clientX) => {
        const rect = track.getBoundingClientRect();
        const fraction = rect.width > 0 ? (clientX - rect.left) / rect.width : 0;
        return start + Math.min(Math.max(fraction, 0), 1) * length();
    };

    // A highlight span under the pointer: hovering previews, and clicking seeks to, the
    // highlight's start rather than the pointer's position. Its data-start is from the clip's start.
    const secondsFor = (event) => {
        const highlight = highlightAt(event);
        return highlight ? start + Number(highlight.dataset.start) : secondsAt(event.clientX);
    };

    const showPreview = (event) => {
        const seconds = secondsFor(event);
        state.showThumbnail?.(seconds);
        const name = highlightAt(event)?.dataset.highlightName;
        previewTime.textContent = name ? `${formatTime(seconds - start)} · ${name}` : formatTime(seconds - start);
        placePreview(preview, track, event.clientX);
        preview.classList.add('clip-controls-preview-visible');
    };
    const hidePreview = () => preview.classList.remove('clip-controls-preview-visible');
    const preloadSheets = (event) => state.showThumbnail?.preload(secondsFor(event), start, end() ?? undefined);

    const seek = (event) => {
        video.currentTime = secondsFor(event);
        if (video.paused) playOrMute(video);
    };

    // Space plays/pauses like the native controls did, and in a playlist N / P go to the next or
    // previous clip, unless a field or button has focus (a focused button's own Space already clicks
    // it) or a dialog is open over the player.
    const transport = bindTransport({
        root,
        video,
        classPrefix: 'clip-controls',
        playBtn: q('.clip-controls-play'),
        muteBtn: q('.clip-controls-mute'),
        volume: q('.clip-controls-volume'),
        renderEvents: ['pause', 'volumechange', 'loadedmetadata', 'durationchange', 'seeked'],
        renderExtra: renderClip,
        extraKeys: options.playlist ? { n: next, p: previous } : {},
        dispose: () => dispose(key),
    });
    const render = transport.render;

    const listeners = [
        [video, 'play', onPlay],
        [video, 'pause', onPause],
        [video, 'timeupdate', onTimeUpdate],
        [video, 'ended', reachEnd],
        ...(previousBtn ? [[previousBtn, 'click', previous]] : []),
        ...(nextBtn ? [[nextBtn, 'click', next]] : []),
        [trackWrap, 'pointerenter', preloadSheets],
        [trackWrap, 'pointermove', showPreview],
        [trackWrap, 'pointerleave', hidePreview],
        [trackWrap, 'click', seek],
    ];
    for (const [target, type, handler] of listeners) target.addEventListener(type, handler);
    // A drag only moves the playhead: unlike a tap, letting go doesn't start a paused clip.
    const seekOnly = (event) => {
        video.currentTime = secondsFor(event);
    };
    const unbindTouchScrub = bindTouchScrub(trackWrap, { onMove: showPreview, onSeek: seekOnly, onEnd: hidePreview });

    const container = root.closest('.video-player-column') || root.parentElement;
    const unbindFullscreen = bindFullscreen(root, container, video, fullscreenBtn, 'clip-controls-is-fullscreen', 0, () => dispose(key));

    // Starts a new clip. A clip of the same movie keeps the <video>, and its src changes only in the #t=
    // fragment, or not at all when both clips start at the same point, so it neither reliably seeks nor
    // plays again (the last clip paused it at its end): seek to the start and play explicitly. A video
    // that is still loading gets its #t= and autoplay, so it's only checked once the metadata is in.
    // The same clip re-inited (its range or place changed) is left as it is, paused or not.
    const startClip = (seek) => {
        if (state.done) return;
        if (seek) video.currentTime = start;
        if (video.paused) playOrMute(video);
    };
    if (newClip && video.readyState >= 1) {
        startClip(true);
    } else if (newClip) {
        const onMetadata = () => {
            startClip(video.currentTime < start - 0.25 || atEnd());
        };
        listeners.push([video, 'loadedmetadata', onMetadata]);
        video.addEventListener('loadedmetadata', onMetadata, { once: true });
    }

    const stopWatchingConnection = watchConnection(() => { }, onRestored);

    render();
    if (!video.paused) onPlay();

    state.teardown = () => {
        awaited = null;
        stopWatchingConnection();
        for (const [target, type, handler] of listeners) target.removeEventListener(type, handler);
        unbindTouchScrub();
        transport.unbind();
        unbindFullscreen();
        state.unbindWarm?.();
        if (frame) cancelAnimationFrame(frame);
        if (thumb) releaseTrickplayThumbnails(thumb);
    };
    instances.set(key, state);
    return state.loop;
}

export function setLoop(key, loop) {
    writeLoop(loop);
    const state = instances.get(key);
    if (state) state.loop = loop;
}

export function setTrickplay(key, config) {
    instances.get(key)?.setTrickplay?.(config);
}

export function dispose(key) {
    const state = instances.get(key);
    if (state) {
        state.teardown?.();
        instances.delete(key);
    }
}

// Plays on past a damaged part of a player's video. Some browsers (Chrome) give a video up for good at the first damaged
// frame, where others play on. The video is then loaded again a little further on.
//
// All of it happens in the browser, in the error event itself: a round trip to .NET would leave a moment in which a pause
// or a seek by the user gets lost.

const MAX_STEP_SECONDS = 32;
// An error this close before a known damaged part, or this soon after the place it was left at, is about that part.
const NEAR_SECONDS = 2;
// Less than this is not worth playing: neither what is left of a clip after the damage, nor what came before it.
const WORTH_PLAYING_SECONDS = 1;

// By video: { stream, spots, handled, hadData, notice, gaveUpOn, target }.
const states = new WeakMap();
// The videos the user paused. A failing video is paused too by some browsers, so a pause with an error doesn't count.
const pausedByUser = new WeakSet();

// Watches the videos that match `selector`, on the whole page and for good.
export function watchDamage(selector) {
    const on = (type, handler) => document.addEventListener(type, (event) => {
        if (event.target instanceof HTMLVideoElement && event.target.matches(selector)) handler(event.target);
    }, true);
    on('error', handleDamage);
    on('loadeddata', (video) => { stateOf(video).hadData = true; });
    on('pause', (video) => { if (!video.error) pausedByUser.add(video); });
    on('play', (video) => {
        pausedByUser.delete(video);
        stateOf(video).gaveUpOn = null;
    });
}

// "skipped" once after a damaged part was left behind, "damaged" or "unsupported" while the video is given up, else null.
export function damageReport(video) {
    // One that failed before the page was watched.
    handleDamage(video);
    const state = stateOf(video);
    if (state.gaveUpOn === partOf(video)) return state.hadData ? 'damaged' : 'unsupported';
    if (!state.notice || video.error || video.readyState < HTMLMediaElement.HAVE_CURRENT_DATA) return null;
    state.notice = false;
    return 'skipped';
}

// Whether the video is where a skip put it, rather than the user.
export function isAtSkipTarget(video) {
    const target = states.get(video)?.target;
    return target != null && Math.abs(video.currentTime - target) < 0.05;
}

// What is known about a file's damage holds for all its clips, whose URLs differ in the #t= only.
function stateOf(video) {
    const stream = video.src.split('#')[0];
    let state = states.get(video);
    if (state?.stream !== stream) {
        state = { stream, spots: [], handled: null, hadData: false, notice: false, gaveUpOn: null, target: null };
        states.set(video, state);
    }
    return state;
}

// The part of the file the video plays: a clip's, from VideoPlayerColumn's attributes, or all of it.
function rangeOf(video) {
    const { rangeStart, rangeEnd } = video.dataset;
    const duration = Number.isFinite(video.duration) ? video.duration : Infinity;
    return { isClip: rangeStart !== undefined, start: Number(rangeStart ?? 0), end: Number(rangeEnd ?? duration) };
}

// Names the stream and the part of it. Clips that start at the same point have the same URL.
function partOf(video) {
    return [video.src, video.dataset.rangeStart, video.dataset.rangeEnd].join('|');
}

function handleDamage(video) {
    if (video.error?.code !== MediaError.MEDIA_ERR_DECODE) return;
    const state = stateOf(video);
    // Given up on: it waits before the damage, and couldn't even show that place.
    if (state.handled === video.error || state.gaveUpOn === partOf(video)) return;
    state.handled = video.error;
    if (video.readyState >= HTMLMediaElement.HAVE_CURRENT_DATA) state.hadData = true;

    const at = video.currentTime;
    const range = rangeOf(video);
    const last = range.end - WORTH_PLAYING_SECONDS;
    const spot = findSpot(state, at, last);
    if (spot.failed || spot.to > last) {
        giveUp(video, state, Math.min(at, spot.from), range);
        return;
    }
    state.target = spot.to;
    loadAt(video, spot.to, pausedByUser.has(video));
}

// The damaged part that stopped the video at `at`, with `to`, the place to go on from. A browser decodes from the keyframe
// before that place, which can be before the damage, so each one that fails is followed by one twice as far on. The place
// that worked is kept, for a clip that loops or a user who goes back. `last` is the last place worth trying: it gets its try
// before a longer step goes past it.
function findSpot(state, at, last) {
    let spot = state.spots.find((s) => at >= s.from - NEAR_SECONDS && at < s.to + NEAR_SECONDS);
    if (!spot) {
        spot = { from: at, to: at + 1, step: 1, failed: false };
        state.spots.push(spot);
    } else if (at < spot.to - 0.5) {
        return spot;
    } else if (spot.step >= MAX_STEP_SECONDS) {
        spot.failed = true;
        return spot;
    } else {
        spot.step *= 2;
        const next = spot.to + spot.step;
        spot.to = spot.to < last - 0.5 ? Math.min(next, last) : next;
    }
    state.notice = true;
    return spot;
}

// Leaves the video paused just before the damage, so what comes before it can still be played. A clip that played up to
// the damage has ended there: its player loops it, closes or goes on to the next.
function giveUp(video, state, from, range) {
    const paused = pausedByUser.has(video);
    state.notice = false;
    state.target = null;
    state.gaveUpOn = partOf(video);
    loadAt(video, Math.max(from - 1, range.start), true);
    if (range.isClip && !paused && from - range.start >= WORTH_PLAYING_SECONDS) video.dispatchEvent(new Event('ended'));
}

function loadAt(video, seconds, paused) {
    const rate = video.playbackRate;
    video.load();
    video.playbackRate = rate;
    // Before the metadata is in, this is where the video starts, also when its URL has a #t=. A seek by the user while it
    // loads simply replaces it.
    video.currentTime = seconds;
    // pause() also stops the autoplay that load() would start again.
    if (paused) video.pause();
    else video.play().catch(() => { });
}

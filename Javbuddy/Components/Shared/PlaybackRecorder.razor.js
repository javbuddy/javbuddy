// Measures how long a player's <video> really runs, and reports it to PlaybackRecorder. The video is looked up at every
// sample, because switching versions replaces it.
const SAMPLE_MS = 250;
const REPORT_MS = 15000;
// The first report comes sooner, or a short clip would only count when its player is closed properly.
const FIRST_REPORT_SECONDS = 3;
const GONE_MS = 10000;
const recorders = new Map();

export function start(key, selector, target) {
    stop(key);
    const recorder = { seconds: 0, reported: 0, last: null, seenAt: performance.now(), started: false };
    const measure = () => sample(recorder, document.querySelector(selector));
    recorder.sampler = setInterval(() => {
        measure();
        if (recorder.started || recorder.seconds < FIRST_REPORT_SECONDS) return;
        recorder.started = true;
        report(key, recorder, target);
    }, SAMPLE_MS);
    recorder.reporter = setInterval(() => report(key, recorder, target), REPORT_MS);
    // The tab is closed or goes to another page. Best effort: the report may not get out any more. Not on 'pagehide'
    // itself, as Blazor's listener for that comes first and ends the circuit (see app-shell.js).
    recorder.leave = () => {
        measure();
        report(key, recorder, target);
    };
    window.addEventListener('javbuddy:leave', recorder.leave);
    recorders.set(key, recorder);
}

// Returns all the seconds measured.
export function stop(key) {
    const recorder = recorders.get(key);
    if (!recorder) return 0;
    halt(recorder);
    recorders.delete(key);
    return recorder.seconds;
}

function halt(recorder) {
    clearInterval(recorder.sampler);
    clearInterval(recorder.reporter);
    window.removeEventListener('javbuddy:leave', recorder.leave);
}

function sample(recorder, video) {
    if (video !== null) {
        recorder.seenAt = performance.now();
    } else if (performance.now() - recorder.seenAt > GONE_MS) {
        // The circuit went without calling stop, and a resumed one doesn't know this recorder.
        halt(recorder);
    }
    const last = recorder.last;
    const running = video !== null && !video.paused && !video.ended && !video.seeking;
    recorder.last = running ? { video, position: video.currentTime, at: performance.now() } : null;
    if (!running || last?.video !== video) return;

    // The smaller of the two: the position jumps ahead on a skip, and the clock runs on while the video loads or the
    // computer sleeps.
    const elapsed = (recorder.last.at - last.at) / 1000;
    const moved = recorder.last.position - last.position;
    // Back is a jump, such as a looping clip's. It ran until then, but a background tab's late sample can't tell how long.
    recorder.seconds += moved < 0 ? Math.min(elapsed, 1) : Math.min(elapsed, moved / (video.playbackRate || 1));
}

// The total, not what is new: a report sent while the connection is down is lost without an error.
async function report(key, recorder, target) {
    const seconds = recorder.seconds;
    if (seconds <= recorder.reported) return;
    try {
        await target.invokeMethodAsync('RecordAsync', key, seconds);
        recorder.reported = seconds;
    } catch {
        // The connection is gone; the next report has these seconds too.
    }
}

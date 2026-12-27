// Measures how long a player's <video> really runs, and reports it to PlaybackRecorder. The video is looked up at every
// sample, because switching versions replaces it.
const SAMPLE_MS = 250;
const REPORT_MS = 15000;
const recorders = new Map();

export function start(key, selector, target) {
    stop(key);
    const recorder = { seconds: 0, last: null };
    recorder.sampler = setInterval(() => sample(recorder, document.querySelector(selector)), SAMPLE_MS);
    recorder.reporter = setInterval(() => report(recorder, target), REPORT_MS);
    recorders.set(key, recorder);
}

// Returns the seconds not reported yet.
export function stop(key) {
    const recorder = recorders.get(key);
    if (!recorder) return 0;
    clearInterval(recorder.sampler);
    clearInterval(recorder.reporter);
    recorders.delete(key);
    return recorder.seconds;
}

function sample(recorder, video) {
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

async function report(recorder, target) {
    const seconds = recorder.seconds;
    if (seconds <= 0) return;
    recorder.seconds = 0;
    try {
        await target.invokeMethodAsync('RecordAsync', seconds);
    } catch {
        // The connection is gone; it goes with the next report.
        recorder.seconds += seconds;
    }
}

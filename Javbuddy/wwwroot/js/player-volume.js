// Remembers the volume, and whether the sound is off, for every player: the movie and clip players and the Review and
// Cleanup pages. Each new video starts with what was last set in any of them, whichever control set it.
//
// Loaded with the page (App.razor) rather than by the player, whose own scripts arrive a round trip after its video
// and would let the first one start at full volume. Kept in localStorage, which may be unavailable (private mode,
// blocked).

const KEY = 'javbuddy-player-volume';
const PLAYER_VIDEO = 'video.video-player-media';

function read() {
    try {
        const saved = JSON.parse(localStorage.getItem(KEY));
        return typeof saved?.volume === 'number' && saved.volume >= 0 && saved.volume <= 1 ? saved : null;
    } catch {
        return null;
    }
}

// Muted because the browser blocked the sound (playOrMute in ClipControls.razor.js), not by the user.
const mutedByBrowser = (video) => video.muted && video.dataset.mutedByBrowser !== undefined;

function apply(video) {
    const saved = read();
    if (!saved || mutedByBrowser(video)) return;
    video.volume = saved.volume;
    video.muted = saved.muted === true;
}

function save(video) {
    if (mutedByBrowser(video)) return;
    delete video.dataset.mutedByBrowser;
    try {
        localStorage.setItem(KEY, JSON.stringify({ volume: video.volume, muted: video.muted }));
    } catch {
        // Not remembered, but it still applies to this player.
    }
}

// Neither event bubbles, hence the capture phase. loadstart comes before the video has any data to play.
const on = (type, handler) => document.addEventListener(type, (event) => {
    if (event.target instanceof HTMLVideoElement && event.target.matches(PLAYER_VIDEO)) handler(event.target);
}, true);
on('loadstart', apply);
on('volumechange', save);
// A video in the page's own HTML may have started to load already.
document.querySelectorAll(PLAYER_VIDEO).forEach(apply);

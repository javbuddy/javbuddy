// VideoPlayerColumn's own script: the video's length, why it doesn't play, its menus' Escape, its subtitle tracks and their remembered look, and the
// release of removed videos.
//
// Lets go of a player's <video> once it leaves the page: when another movie or version gets a fresh
// one, or the player closes. Taking a <video> out of the page only pauses it; it keeps its stream's
// HTTP request open, and its buffered media, for as long as it isn't garbage-collected. The browser
// allows only 6 connections to a server over HTTP/1.1, so after a few movies of a playlist every new
// stream, image and trickplay sheet queued behind the old videos' streams. Clearing the src and calling
// load() aborts the request and drops the media.
//
// One observer for the whole page, started by the first player and kept: it sees every removal however
// it happens (Next, N, a version switch, closing, Review mode's next movie), however quickly renders
// follow each other, without a round trip per video.

import { damageReport, watchDamage } from '../../js/damaged-video.js';
import { releaseVideo } from './ScrubBar.razor.js';

const PLAYER_VIDEO = 'video.video-player-media';

let observer = null;

export function watch() {
    if (observer) return;
    observer = new MutationObserver((mutations) => {
        for (const mutation of mutations) {
            for (const node of mutation.removedNodes) {
                if (node.nodeType !== Node.ELEMENT_NODE) continue;
                if (node.matches(PLAYER_VIDEO)) release(node);
                else for (const video of node.getElementsByTagName('video')) {
                    if (video.matches(PLAYER_VIDEO)) release(video);
                }
            }
        }
    });
    observer.observe(document.body, { childList: true, subtree: true });
    watchDamage(PLAYER_VIDEO);
    document.addEventListener('keydown', closePlayerMenu, true);
}

// Escape closes an open player menu (PlayerMenu) and nothing else, so the player around it stays open. Heard page-wide, before the
// player's own Escape: a mouse click on the menu's button leaves the focus where it was, so the key needn't come from the menu.
function closePlayerMenu(event) {
    if (event.key !== 'Escape') return;
    const backdrop = document.querySelector('.player-menu-backdrop');
    if (!backdrop || backdrop.closest('[inert]')) return;
    event.stopPropagation();
    const control = backdrop.parentElement;
    // The menu goes away, so the focus goes back to its button.
    if (control.contains(document.activeElement)) control.querySelector('button').focus();
    backdrop.click();
}

function release(video) {
    // Back in the page by now means it was moved rather than removed.
    if (video.isConnected || !video.hasAttribute('src')) return;
    releaseVideo(video);
}

export function duration(selector) {
    const video = document.querySelector(selector);
    return video && Number.isFinite(video.duration) && video.duration > 0 ? video.duration : null;
}

const PICTURE_WAIT_MS = 1000;

// Why the video doesn't play ("network": the connection to the file was lost, "unsupported", "damaged": it can't get past
// a damaged part), or that it plays its sound only ("noPicture"); null when nothing is wrong, and "skipped" once when it goes on
// after a damaged part (see damaged-video.js). A browser that can't decode the picture but can the sound (HEVC without a
// decoder) reports no error, only a video without a size. Some browsers know the size a little later than the first data,
// so a missing one is waited for.
export async function videoFailure(selector) {
    const video = document.querySelector(selector);
    if (!video) return null;
    if (!video.error && video.videoWidth === 0) await sizeOrTimeout(video);
    if (!video.isConnected) return null;
    const damage = damageReport(video);
    if (damage) return damage;
    if (video.error) return video.error.code === MediaError.MEDIA_ERR_NETWORK ? 'network' : 'unsupported';
    return video.readyState >= HTMLMediaElement.HAVE_CURRENT_DATA && video.videoWidth === 0 ? 'noPicture' : null;
}

function sizeOrTimeout(video) {
    return new Promise((resolve) => {
        const events = ['resize', 'error', 'emptied'];
        const done = () => {
            clearTimeout(timer);
            events.forEach((name) => video.removeEventListener(name, done));
            resolve();
        };
        const timer = setTimeout(done, PICTURE_WAIT_MS);
        events.forEach((name) => video.addEventListener(name, done));
    });
}

// Shows the video's index-th subtitle track and hides the rest; null hides them all, clearing any
// cue still on screen (Blink/WebKit can leave the last one frozen over the next video).
export function setSubtitleTrack(selector, index) {
    const video = document.querySelector(selector);
    if (!video) return;
    Array.from(video.textTracks).forEach((track, i) => {
        if (i === index) {
            track.mode = "showing";
            return;
        }
        // A disabled track exposes no cues, so remove them while it is merely hidden.
        if (track.mode === "showing") {
            track.mode = "hidden";
            Array.from(track.activeCues ?? []).forEach(cue => track.removeCue(cue));
        }
        track.mode = "disabled";
    });
}

const SUBTITLE_PREFS_KEY = "javbuddy-subtitles";
const SUBTITLE_DEFAULTS = { enabled: true, size: "medium", background: "transparent" };
const SUBTITLE_SIZES = { small: "75%", medium: "100%", large: "150%", xlarge: "200%" };
const SUBTITLE_BACKGROUNDS = { transparent: "transparent", translucent: "rgba(0, 0, 0, 0.55)", solid: "#000" };

// The remembered subtitle preferences; localStorage may be unavailable (private mode, blocked).
export function subtitlePrefs() {
    try {
        const saved = JSON.parse(localStorage.getItem(SUBTITLE_PREFS_KEY) ?? "{}");
        return {
            enabled: typeof saved.enabled === "boolean" ? saved.enabled : SUBTITLE_DEFAULTS.enabled,
            size: Object.hasOwn(SUBTITLE_SIZES, saved.size) ? saved.size : SUBTITLE_DEFAULTS.size,
            background: Object.hasOwn(SUBTITLE_BACKGROUNDS, saved.background) ? saved.background : SUBTITLE_DEFAULTS.background,
        };
    } catch {
        return { ...SUBTITLE_DEFAULTS };
    }
}

export function saveSubtitlePrefs(prefs) {
    try {
        localStorage.setItem(SUBTITLE_PREFS_KEY, JSON.stringify(prefs));
    } catch {
        // Not remembered, but the choice still applies to this player.
    }
}

// Sets the custom properties the video's ::cue rule reads.
export function applySubtitleStyle(selector, size, background) {
    const video = document.querySelector(selector);
    if (!video) return;
    video.style.setProperty("--video-subtitle-font-size", SUBTITLE_SIZES[size] ?? SUBTITLE_SIZES.medium);
    video.style.setProperty("--video-subtitle-background", SUBTITLE_BACKGROUNDS[background] ?? "transparent");
}

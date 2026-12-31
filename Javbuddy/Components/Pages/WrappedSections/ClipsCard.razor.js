import { releaseVideo } from '../../Shared/ScrubBar.razor.js';

// Off until it is asked for, then for the clips after it, too.
let sound = false;

// Plays a part of the movie over and over in the picture's place. Nothing records it, so it doesn't count as watched.
export function play(video, source, start, end) {
    // The host left the card while this call was on its way.
    if (!video) return;
    const restart = () => { video.currentTime = start; };
    video.muted = !sound;
    video.addEventListener('loadedmetadata', () => {
        // The file was replaced by a shorter one.
        if (start >= video.duration) video.dispatchEvent(new Event('error'));
    });
    video.addEventListener('playing', () => { video.dataset.playing = ''; }, { once: true });
    video.addEventListener('ended', () => { restart(); video.play().catch(() => { }); });

    const button = video.parentElement.querySelector('.wr-sound');
    const tell = () => button.setAttribute('aria-pressed', String(sound));
    button.addEventListener('click', () => {
        sound = !sound;
        video.muted = !sound;
        tell();
    });
    tell();

    // timeupdate comes a few times a second only, which would show some of what follows the clip.
    const watch = () => {
        if (!video.isConnected) return releaseVideo(video);
        if (end && video.currentTime >= end && !video.seeking) restart();
        requestAnimationFrame(watch);
    };
    video.src = `${source}#t=${start}`;
    video.play().catch(() => { });
    watch();
}

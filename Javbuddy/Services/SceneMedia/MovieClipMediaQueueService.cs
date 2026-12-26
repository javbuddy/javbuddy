using Javbuddy.Models;
using Javbuddy.Services.Scenes;
using Javbuddy.Services.Trickplay;

namespace Javbuddy.Services.SceneMedia;

public interface IMovieClipMediaQueueService
{
    /// <summary>Queues the generation of the screenshots and hover previews of the movie's scenes, highlights and
    /// apexes that still lack media this image-cache mode keeps, and of its highlights' trickplay sets. Works from
    /// what was just loaded — the movie with its files, and its clips, whose media versions are set only for media
    /// that is current — so it reads no clips again.</summary>
    Task EnsureQueuedAsync(Movie movie, MovieClips clips, CancellationToken ct = default);
}

/// <summary>What Movie Detail asks for after reading a movie's clips: the media of the clips shown is generated in
/// the background (<see cref="SceneMediaQueue"/>), and the cards reload as each piece is written.</summary>
public sealed class MovieClipMediaQueueService(
    ISceneMediaService sceneMedia,
    IHighlightMediaService highlightMedia,
    IApexMediaService apexMedia,
    IHighlightTrickplayService highlightTrickplay,
    SceneMediaQueue queue) : IMovieClipMediaQueueService
{
    public async Task EnsureQueuedAsync(Movie movie, MovieClips clips, CancellationToken ct = default)
    {
        var source = ClipMediaSource.From(movie.MovieFiles);

        foreach (var scene in clips.Scenes.Where(s => sceneMedia.IsMissingMedia(s.ThumbVersion, s.PreviewVersion)))
        {
            queue.Enqueue(scene.Id, movie.Id, SceneMediaService.Window(scene.StartSeconds, scene.EffectiveEndSeconds, source));
        }

        // Trickplay is not image cache, so no mode switches it off: any highlight lacking media asks for it.
        if (clips.Highlights.Any(h => h.ThumbVersion is null || h.PreviewVersion is null))
        {
            if (!string.IsNullOrEmpty(movie.Code))
            {
                await highlightTrickplay.EnsureQueuedForHighlightsAsync(movie.Id, movie.Code, source, clips.Highlights, ct);
            }
            foreach (var highlight in clips.Highlights.Where(h => highlightMedia.IsMissingMedia(h.ThumbVersion, h.PreviewVersion)))
            {
                queue.EnqueueHighlight(highlight.Id, movie.Id, HighlightMediaService.Window(highlight.StartSeconds, highlight.EndSeconds, source));
            }
        }

        foreach (var apex in clips.Apexes.Where(a => apexMedia.IsMissingMedia(a.ThumbVersion, a.PreviewVersion)))
        {
            queue.EnqueueApex(apex.Id, movie.Id, ApexMediaService.Window(apex.Seconds, source));
        }
    }
}

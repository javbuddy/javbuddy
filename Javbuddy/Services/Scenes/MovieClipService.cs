using Javbuddy.Data;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Scenes;

/// <summary>A movie's scenes, highlights and apexes, loaded together.</summary>
public sealed record MovieClips(IReadOnlyList<SceneItem> Scenes, IReadOnlyList<HighlightItem> Highlights, IReadOnlyList<ApexItem> Apexes);

/// <summary>A clip's tags in three groups that never share a tag, as the Scenes wall shows them: its own; those it
/// inherits from a parent that passes them down (<see cref="ClipTagInheritance"/>), less any it opted out of or holds
/// itself; and, for a scene or highlight, those rolled up from the clips inside it (<see cref="ClipRollup"/>) that it
/// neither holds nor inherits.</summary>
public sealed record ClipTagSet(IReadOnlyList<SceneTagItem> Own, IReadOnlyList<SceneTagItem> Inherited, IReadOnlyList<SceneTagItem> RolledUp);

/// <summary>A movie's clips with each one's tags resolved into a <see cref="ClipTagSet"/>, keyed by clip id.</summary>
public sealed record MovieClipsWithTags(
    MovieClips Clips,
    IReadOnlyDictionary<int, ClipTagSet> SceneTags,
    IReadOnlyDictionary<int, ClipTagSet> HighlightTags,
    IReadOnlyDictionary<int, ClipTagSet> ApexTags);

/// <summary>Pure: resolves a movie's clips' own, inherited and rolled-up tags (<see cref="ClipTagSet"/>) by the rules
/// the clip editor and the Scenes wall use.</summary>
public static class ClipTagSets
{
    /// <param name="movieTags">The movie's own tags that pass down to its clips.</param>
    public static MovieClipsWithTags Resolve(MovieClips clips, IReadOnlyList<SceneTagItem> movieTags)
    {
        var rollup = ClipRollup.Compute(clips.Scenes, clips.Highlights, clips.Apexes);
        var inherited = ClipTagInheritance.Compute(movieTags, clips.Scenes, clips.Highlights, clips.Apexes);
        return new MovieClipsWithTags(
            clips,
            clips.Scenes.ToDictionary(s => s.Id, s => Set(s.Tags, inherited.Scenes.GetValueOrDefault(s.Id, []), rollup.Scenes.GetValueOrDefault(s.Id, []))),
            clips.Highlights.ToDictionary(h => h.Id, h => Set(h.Tags, inherited.Highlights.GetValueOrDefault(h.Id, []), rollup.Highlights.GetValueOrDefault(h.Id, []))),
            clips.Apexes.ToDictionary(a => a.Id, a => Set(a.Tags, inherited.Apexes.GetValueOrDefault(a.Id, []), [])));
    }

    private static ClipTagSet Set(IReadOnlyList<SceneTagItem> own, IReadOnlyList<InheritedTag> inherited, IReadOnlyList<ImplicitTag> rolledUp)
    {
        var inheritedTags = inherited
            .Where(t => !t.IsExcluded && own.All(o => o.TagId != t.Tag.TagId))
            .Select(t => t.Tag)
            .ToList();
        var rolledUpTags = rolledUp
            .Select(t => t.Tag)
            .Where(t => own.All(o => o.TagId != t.TagId) && inheritedTags.All(i => i.TagId != t.TagId))
            .ToList();
        return new ClipTagSet(own, inheritedTags, rolledUpTags);
    }
}

public interface IMovieClipService
{
    /// <summary>The movie's scenes, highlights and apexes as the three services return them, from one load of the
    /// movie's effective actors instead of one per service (Movie Detail reads all three on every load).</summary>
    Task<MovieClips> GetClipsAsync(int movieId, CancellationToken ct = default);

    /// <summary><see cref="GetClipsAsync"/> with each clip's own, inherited and rolled-up tags resolved
    /// (<see cref="ClipTagSets"/>). Empty for a movie that doesn't exist.</summary>
    Task<MovieClipsWithTags> GetClipsWithTagsAsync(int movieId, CancellationToken ct = default);
}

public class MovieClipService(IDbContextFactory<AppDbContext> dbFactory, IMovieSceneService sceneService, IMovieHighlightService highlightService, IMovieApexService apexService) : IMovieClipService
{
    public async Task<MovieClips> GetClipsAsync(int movieId, CancellationToken ct = default)
    {
        int[] ids = [movieId];
        IReadOnlyDictionary<int, ClipActorsResult> effective;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            effective = await ClipAssignments.LoadEffectiveActorsAsync(db, ids, ct);
        }

        return new MovieClips(
            (await sceneService.GetScenesForMoviesAsync(ids, effective, ct))[movieId],
            (await highlightService.GetHighlightsForMoviesAsync(ids, effective, ct))[movieId],
            (await apexService.GetApexesForMoviesAsync(ids, effective, ct))[movieId]);
    }

    public async Task<MovieClipsWithTags> GetClipsWithTagsAsync(int movieId, CancellationToken ct = default)
    {
        IReadOnlyList<SceneTagItem> movieTags;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            movieTags = await ClipAssignments.LoadPropagatingMovieTagsAsync(db, movieId, ct);
        }
        return ClipTagSets.Resolve(await GetClipsAsync(movieId, ct), movieTags);
    }
}

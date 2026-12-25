using Javbuddy.Data;
using Javbuddy.Services.Scenes;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.SceneRemoval;

public enum SceneKeepKind
{
    Actor,
    Favorites,
    Marked,
    Tag,
}

/// <summary>One "Keep only" choice: the scenes that stay when it is picked.</summary>
/// <param name="Id">The actor's or tag's id; 0 for the other kinds.</param>
public sealed record SceneKeepChoice(SceneKeepKind Kind, int Id, string Label, IReadOnlySet<int> SceneIds);

/// <summary>What the Remove scenes dialog says about a scene beside its time.</summary>
/// <param name="Actors">The scene's own actors; empty when none are set, and it counts as having the whole cast.</param>
public sealed record SceneKeepInfo(IReadOnlyList<string> Actors, bool IsFavorite);

/// <summary>A clip, reduced to what the choices go by. Scenes have their effective end; an apex starts where it ends.</summary>
public sealed record SceneKeepClip(double StartSeconds, double EndSeconds, bool IsFavorite, IReadOnlyCollection<int> ActorIds, IReadOnlyCollection<int> TagIds);

/// <summary>A tag, and the parent tag it counts for as well.</summary>
public sealed record SceneKeepTag(string Name, int? ParentId = null);

/// <summary>The "Keep only" choices of the Remove scenes dialog: they preselect the scenes to remove, by what those that stay
/// have. In doubt a scene stays: one with a highlight or apex that matches does too, and picking an actor never selects a
/// scene whose actors aren't set, which may well have that actor in it.</summary>
public sealed record SceneKeepChoices(IReadOnlyList<SceneKeepChoice> Choices, IReadOnlyDictionary<int, SceneKeepInfo> Scenes)
{
    public static SceneKeepChoices None { get; } = new([], new Dictionary<int, SceneKeepInfo>());

    /// <summary>Whether scenes can be kept by actor, and so whether a scene without any is worth pointing out.</summary>
    public bool ByActor => Choices.Any(c => c.Kind == SceneKeepKind.Actor);

    public static async Task<SceneKeepChoices> LoadAsync(AppDbContext db, int movieId, IReadOnlyList<ResolvedScene> scenes, double durationSeconds, CancellationToken ct)
    {
        var ofScenes = (await db.Scenes.AsNoTracking().Where(s => s.MovieId == movieId)
            .Select(s => new { s.Id, Actors = s.SceneActors.Select(a => a.ActorId).ToList(), Tags = s.SceneTags.Select(t => t.TagId).ToList() })
            .ToListAsync(ct)).ToDictionary(s => s.Id);
        // Computed, not read from the stored rows: a background job updates those, so after an edit they can be out of date.
        var inherited = (await ClipAssignments.LoadInheritedTagsAsync(db, movieId, ct)).Scenes;
        var highlights = await db.MovieHighlights.AsNoTracking().Where(h => h.MovieId == movieId)
            .Select(h => new { h.StartSeconds, h.EndSeconds, h.IsFavorite, Actors = h.HighlightActors.Select(a => a.ActorId).ToList(), Tags = h.HighlightTags.Select(t => t.TagId).ToList() })
            .ToListAsync(ct);
        var apexes = await db.MovieApexes.AsNoTracking().Where(a => a.MovieId == movieId)
            .Select(a => new { a.Seconds, a.IsFavorite, Actors = a.ApexActors.Select(x => x.ActorId).ToList(), Tags = a.ApexTags.Select(t => t.TagId).ToList() })
            .ToListAsync(ct);
        var cast = await db.MovieActors.AsNoTracking().Where(a => a.MovieId == movieId).Select(a => a.Actor).ToListAsync(ct);

        var clips = scenes.Where(s => ofScenes.ContainsKey(s.Scene.Id)).ToDictionary(
            s => s.Scene.Id,
            s => new SceneKeepClip(
                s.Scene.StartSeconds,
                // A highlight or apex can be marked a little past where the file's streams end; it belongs to the last scene.
                s.EffectiveEndSeconds is { } end && end < durationSeconds ? end : double.PositiveInfinity,
                s.Scene.IsFavorite,
                ofScenes[s.Scene.Id].Actors,
                [.. ofScenes[s.Scene.Id].Tags, .. inherited.GetValueOrDefault(s.Scene.Id, []).Where(t => !t.IsExcluded).Select(t => t.Tag.TagId)]));
        IReadOnlyList<SceneKeepClip> inside =
        [
            .. highlights.Select(h => new SceneKeepClip(h.StartSeconds, h.EndSeconds, h.IsFavorite, h.Actors, h.Tags)),
            .. apexes.Select(a => new SceneKeepClip(a.Seconds, a.Seconds, a.IsFavorite, a.Actors, a.Tags)),
        ];
        var tagIds = clips.Values.Concat(inside).SelectMany(c => c.TagIds).Distinct().ToList();
        var tags = await db.Tags.AsNoTracking().Where(t => tagIds.Contains(t.Id)).Select(t => new { t.Id, t.Name, t.ParentTagId }).ToListAsync(ct);
        return Compute(clips, inside, cast.ToDictionary(a => a.Id, a => a.DisplayName), tags.ToDictionary(t => t.Id, t => new SceneKeepTag(t.Name, t.ParentTagId)));
    }

    /// <summary>The choices, most useful first: actors and tags by how many scenes they keep. Left out are those no scene has
    /// and those every scene has, which would select nothing.</summary>
    /// <param name="scenes">The movie's scenes by id.</param>
    /// <param name="inside">Its highlights and apexes.</param>
    /// <param name="tags">Every tag they have. A parent tag also keeps the scenes with one of its subtags, as in the tag filters
    /// (TagFilterQueries).</param>
    public static SceneKeepChoices Compute(
        IReadOnlyDictionary<int, SceneKeepClip> scenes, IReadOnlyList<SceneKeepClip> inside, IReadOnlyDictionary<int, string> cast, IReadOnlyDictionary<int, SceneKeepTag> tags)
    {
        var contents = scenes.ToDictionary(s => s.Key, s => inside.Where(c => IsInside(s.Value, c)).ToList());

        SceneKeepChoice Choice(SceneKeepKind kind, int id, string label, Func<SceneKeepClip, bool> matches, Func<SceneKeepClip, bool>? insideMatches = null) =>
            new(kind, id, label, scenes.Where(s => matches(s.Value) || contents[s.Key].Any(insideMatches ?? matches)).Select(s => s.Key).ToHashSet());

        List<SceneKeepChoice> choices = [];
        // With one actor there is nothing to choose, and before any scene has its own, nothing to go by.
        if (cast.Count > 1 && scenes.Values.Any(s => s.ActorIds.Count > 0))
        {
            choices.AddRange(MostScenesFirst(cast.Select(a => Choice(SceneKeepKind.Actor, a.Key, a.Value, c => c.ActorIds.Contains(a.Key)))));
        }
        choices.Add(Choice(SceneKeepKind.Favorites, 0, "Favorites", c => c.IsFavorite));
        choices.Add(Choice(SceneKeepKind.Marked, 0, "With highlights or apexes", _ => false, _ => true));
        choices.AddRange(MostScenesFirst(tags.Select(t => Choice(SceneKeepKind.Tag, t.Key, t.Value.Name, c => c.TagIds.Any(id => id == t.Key || tags.GetValueOrDefault(id)?.ParentId == t.Key)))));

        return new SceneKeepChoices(
            [.. choices.Where(c => c.SceneIds.Count > 0 && c.SceneIds.Count < scenes.Count)],
            scenes.ToDictionary(
                s => s.Key,
                s => new SceneKeepInfo([.. s.Value.ActorIds.Where(cast.ContainsKey).Select(id => cast[id]).Order(StringComparer.OrdinalIgnoreCase)], s.Value.IsFavorite)));
    }

    /// <summary>The parts to remove so that only scenes matching one of <paramref name="picked"/> stay, and how many others stay
    /// because their actors aren't set. Footage outside scenes is never among them. Nothing picked selects nothing.</summary>
    public (IReadOnlyList<SceneRemovalPart> Remove, int WithoutActors) Preselect(IReadOnlyList<SceneRemovalPart> parts, IReadOnlyCollection<SceneKeepChoice> picked)
    {
        if (picked.Count == 0) return ([], 0);
        var others = parts.Where(p => p.SceneId is { } id && !picked.Any(c => c.SceneIds.Contains(id))).ToList();
        if (picked.All(c => c.Kind != SceneKeepKind.Actor)) return (others, 0);
        var remove = others.Where(p => ActorsAreSet(p.SceneId!.Value)).ToList();
        return (remove, others.Count - remove.Count);
    }

    public bool ActorsAreSet(int sceneId) => Scenes.GetValueOrDefault(sceneId) is { Actors.Count: > 0 };

    private static IEnumerable<SceneKeepChoice> MostScenesFirst(IEnumerable<SceneKeepChoice> choices) =>
        choices.OrderByDescending(c => c.SceneIds.Count).ThenBy(c => c.Label, StringComparer.OrdinalIgnoreCase);

    // A highlight by overlap, an apex by its moment; as tags roll up to a scene (ClipRollup).
    private static bool IsInside(SceneKeepClip scene, SceneKeepClip clip) =>
        clip.EndSeconds > clip.StartSeconds
            ? clip.StartSeconds < scene.EndSeconds && clip.EndSeconds > scene.StartSeconds
            : ApexRanges.IsWithin(scene.StartSeconds, scene.EndSeconds, clip.StartSeconds);
}

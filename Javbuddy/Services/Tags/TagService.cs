using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Common;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Nfo;
using Javbuddy.Services.Scenes;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Tags;

public enum TagSortOrder
{
    NameAsc,
    UsageDesc,
    UsageAsc,
    DateAddedDesc
}

public sealed record TagOperationResult(bool Success, string? ErrorMessage = null, Tag? Tag = null)
{
    /// <summary>Set when the change was refused because another tag already has the name: that tag's id.</summary>
    public int? DuplicateOfId { get; init; }

    /// <summary>Set when the change was refused because the movie was changed elsewhere since it was read.</summary>
    public bool IsConflict { get; init; }

    /// <summary>Set when the tag was created and its name came off the ignore list.</summary>
    public bool IgnoreLifted { get; init; }

    /// <summary>Set when the tag was created but metadata still won't add it: why.</summary>
    public string? Warning { get; init; }

    /// <summary>Whether <see cref="ITagService.AddTagToMovieAsync"/> gave the movie the tag. False: refused because the
    /// movie already has it as its own. Null for any other refusal, and for anything but that call.</summary>
    public bool? Changed { get; init; }

    /// <summary>What the tag was taken off. Set when it was ignored, deleted or merged into another (each merged tag
    /// then).</summary>
    public TagsTakenOff? TakenOff { get; init; }

    /// <summary><see cref="IgnoreLifted"/> and <see cref="Warning"/> as sentences to put after "Tag created.", with a space
    /// before each; empty when there's nothing to add.</summary>
    public static string CreatedNotes(bool ignoreLifted, string? warning) =>
        $"{(ignoreLifted ? " Its name was on the ignore list and has been taken off it." : "")}{(warning is null ? "" : $" {warning}")}";

    public static TagOperationResult Ok(Tag tag) => new(true, null, tag);
    public static TagOperationResult Fail(string error) => new(false, error, null);
    public static TagOperationResult Duplicate(int existingTagId, string error) => new(false, error, null) { DuplicateOfId = existingTagId };
}

/// <summary>What <see cref="ITagService.RemoveTagFromMovieAsync"/> did. <paramref name="Changed"/>: this call took the movie's
/// own tag off it. False for a tag the movie doesn't have, which is refused, and for one it only has through its
/// clips, which isn't.</summary>
public sealed record MovieTagRemoval(bool Success, bool Changed, string? ErrorMessage = null) : OperationResult(Success, ErrorMessage);

/// <summary>What an edit of a movie's own tags did: whether it changed the movie, and what of it couldn't be applied.</summary>
public sealed record MovieTagsEditResult(bool Changed, string? ErrorMessage = null)
{
    /// <summary>The tags this edit made the movie's own. One it only had through its clips is among them: taking it off again
    /// leaves it to the clips.</summary>
    public IReadOnlyList<int> AddedTagIds { get; init; } = [];

    /// <summary>The movie's own tags this edit took off it, also one the movie keeps through its clips.</summary>
    public IReadOnlyList<int> RemovedTagIds { get; init; } = [];
}

/// <summary>What ignoring several tags did: how many were ignored, and each of the others with the reason.</summary>
public sealed record TagsIgnoredResult(int Ignored, IReadOnlyList<SkippedTag> Skipped)
{
    /// <summary>What the ignored tags were taken off.</summary>
    public TagsTakenOff TakenOff { get; init; } = TagsTakenOff.Nothing;
}

/// <summary>What one tag that is gone was taken off. The counts are those of <see cref="TagListItem"/>: the movies that had it,
/// also only through a clip, and the scenes. <paramref name="OwnMovieIds"/> are the movies that had it as their own, the
/// lowest ids first and at most <see cref="TagService.MaxOwnMovieIds"/>; a merge leaves them empty, since those movies have
/// the target instead.</summary>
public sealed record TagTakenOff(int Id, string Name, int MovieCount, int SceneCount, IReadOnlyList<int> OwnMovieIds);

/// <summary>What the tags that are gone were taken off, in the order of their ids. <paramref name="Movies"/> and
/// <paramref name="Scenes"/> count one that had several of them once.</summary>
public sealed record TagsTakenOff(IReadOnlyList<TagTakenOff> Tags, int Movies, int Scenes)
{
    public static readonly TagsTakenOff Nothing = new([], 0, 0);
}

public sealed record SkippedTag(int Id, string Reason);

public sealed record TagListItem(
    int Id,
    string Name,
    int MovieCount,
    bool NeedsReview,
    DateTime CreatedAt,
    int? ParentTagId = null,
    string? ParentTagName = null,
    int SubtagCount = 0)
{
    /// <summary>Scenes carrying this tag directly. Shown next to MovieCount but kept
    /// out of it, so usage sorting stays movie-based.</summary>
    public int SceneCount { get; init; }
}

public sealed record TagTreeNode(
    int Id,
    string Name,
    int DirectMovieCount,
    int TotalMovieCount,
    bool NeedsReview,
    DateTime CreatedAt,
    IReadOnlyList<TagListItem> Subtags);

public sealed record TagMergeCandidate(int Id, string Name, int MovieCount, bool IsSuggested, int? ParentTagId = null, string? ParentTagName = null);

public sealed record TagReplacementRuleItem(int Id, string SourceValue, TagMatchMode MatchMode, int TargetTagId, string TargetTagName, DateTime CreatedAt);

public sealed record IgnoredTagItem(int Id, string Value, TagMatchMode MatchMode, DateTime CreatedAt);

public interface ITagService
{
    Task<IReadOnlyList<TagListItem>> GetTagsAsync(string? search = null, TagSortOrder sort = TagSortOrder.NameAsc, CancellationToken ct = default);

    /// <summary>The same, of only the tags awaiting review (<paramref name="needsReview"/> true, the Tags page's Needs
    /// Review) or only the others (false); null for all.</summary>
    Task<IReadOnlyList<TagListItem>> GetTagsAsync(string? search, TagSortOrder sort, bool? needsReview, CancellationToken ct = default);
    Task<IReadOnlyList<TagTreeNode>> GetTagTreeAsync(string? search = null, CancellationToken ct = default);
    Task<Tag?> GetByIdAsync(int id, CancellationToken ct = default);

    /// <summary>Those of <paramref name="ids"/> no actor tag has (a plain tag's id among them), once each, in the order
    /// given.</summary>
    Task<IReadOnlyList<int>> GetUnknownActorTagIdsAsync(IReadOnlyCollection<int> ids, CancellationToken ct = default);

    /// <summary>Those of <paramref name="ids"/> that name no tag at all, once each, in the order given.</summary>
    Task<IReadOnlyList<int>> GetUnknownTagIdsAsync(IReadOnlyCollection<int> ids, CancellationToken ct = default);

    /// <summary>One tag as <see cref="GetTagsAsync(string?, TagSortOrder, CancellationToken)"/> lists it, with its counts; null when there's no such tag or it's
    /// an actor tag (which the list leaves out).</summary>
    Task<TagListItem?> GetTagItemAsync(int id, CancellationToken ct = default);
    Task<TagOperationResult> CreateTagAsync(string name, CancellationToken ct = default);

    /// <summary>Adds an approved tag, and takes its name off the ignore list
    /// (<see cref="TagOperationResult.IgnoreLifted"/>). A name <see cref="TagNames.Refuse"/> has a reason against is
    /// refused.</summary>
    Task<TagOperationResult> CreateTagAsync(string name, int? parentTagId, CancellationToken ct = default);
    Task<TagOperationResult> SetParentAsync(int tagId, int? parentTagId, CancellationToken ct = default);

    /// <summary>Renames the tag and approves it. A new name <see cref="TagNames.Refuse"/> has a reason against is refused;
    /// the name the tag already has never is.</summary>
    Task<TagOperationResult> RenameAsync(int tagId, string newName, CancellationToken ct = default);
    Task<IReadOnlyList<TagMergeCandidate>> GetMergeCandidatesAsync(int sourceTagId, string? search = null, CancellationToken ct = default);
    Task<TagOperationResult> MergeAsync(int sourceTagId, int targetTagId, bool createReplacementRule = false, CancellationToken ct = default);
    Task<TagOperationResult> DeleteAsync(int tagId, CancellationToken ct = default);
    Task<TagOperationResult> IgnoreAsync(int tagId, CancellationToken ct = default);
    Task<TagOperationResult> ApproveAsync(int tagId, CancellationToken ct = default);
    /// <summary>Approves the tags awaiting review among <paramref name="tagIds"/>: how many changed (one already
    /// approved, or an id that names no tag, isn't counted).</summary>
    Task<int> ApproveManyAsync(IReadOnlyList<int> tagIds, CancellationToken ct = default);

    /// <summary>Ignores the tags, except those with subtags.</summary>
    Task<TagsIgnoredResult> IgnoreManyAsync(IReadOnlyList<int> tagIds, CancellationToken ct = default);
    Task<TagOperationResult> MergeManyAsync(IReadOnlyList<int> sourceTagIds, int targetTagId, bool createReplacementRule = false, CancellationToken ct = default);

    /// <summary>Makes the tag the movie's own. <see cref="TagOperationResult.Changed"/> tells a movie that already has it from
    /// any other refusal.</summary>
    Task<TagOperationResult> AddTagToMovieAsync(int movieId, int tagId, CancellationToken ct = default);

    /// <summary>Takes the movie's own tag off it; its clips keep theirs. The answer is a <see cref="MovieTagRemoval"/>, unless
    /// every try lost to another change.</summary>
    Task<OperationResult> RemoveTagFromMovieAsync(int movieId, int tagId, CancellationToken ct = default);

    /// <summary>Adds and removes tags on many movies, with a result per distinct movie id. A tag a movie already has as
    /// its own, or doesn't have as its own, counts as done. A movie's tags and its genre text are saved together, a chunk of
    /// movies at a time: cancelled halfway, each movie is either done or untouched. The .nfo checks run in the
    /// background.</summary>
    Task<IReadOnlyDictionary<int, MovieTagsEditResult>> EditMovieTagsAsync(
        IReadOnlyCollection<int> movieIds, IReadOnlyCollection<int> addTagIds, IReadOnlyCollection<int> removeTagIds, CancellationToken ct = default);

    /// <summary>Removes the tag from the movie and from every scene, highlight and apex of the
    /// movie that carries it, so a tag the movie only has through its clips goes too.</summary>
    Task<OperationResult> RemoveTagFromMovieAndClipsAsync(int movieId, int tagId, CancellationToken ct = default);

    /// <summary>Turns on or off whether the movie's own (explicit) tag passes down to all its scenes, highlights
    /// and apexes as an inherited tag (ClipTagInheritance).</summary>
    Task<OperationResult> SetMovieTagPropagatesDownAsync(int movieId, int tagId, bool propagatesDown, CancellationToken ct = default);
}

public sealed class TagService(IDbContextFactory<AppDbContext> dbFactory, INfoSyncService nfoSyncService, INfoDriftCheckQueue driftChecks, ClipActorRefreshSignal clipActors, TimeProvider timeProvider) : ITagService
{
    private const string ActorTagsCannotMerge = "Actor tags can't be merged.";

    /// <summary>Movies per chunk of <see cref="ITagService.EditMovieTagsAsync"/>, and so per hold of the catalog lock.</summary>
    private const int MovieTagsChunkSize = 50;

    /// <summary>The most movies <see cref="TagTakenOff.OwnMovieIds"/> names: as many as bulk_update_movies takes.</summary>
    public const int MaxOwnMovieIds = 200;

    public Task<IReadOnlyList<TagListItem>> GetTagsAsync(string? search = null, TagSortOrder sort = TagSortOrder.NameAsc, CancellationToken ct = default) =>
        GetTagsAsync(search, sort, needsReview: null, ct);

    public async Task<IReadOnlyList<TagListItem>> GetTagsAsync(string? search, TagSortOrder sort, bool? needsReview, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var query = db.Tags.AsNoTracking().Where(t => !t.IsActorTag).Include(t => t.ParentTag).AsQueryable();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var pattern = SqlLike.Contains(search.Trim());
            query = query.Where(t => DbText.Like(t.Name, pattern, SqlLike.EscapeChar) || (t.ParentTag != null && DbText.Like(t.ParentTag.Name, pattern, SqlLike.EscapeChar)));
        }
        if (needsReview is { } awaiting)
        {
            query = query.Where(t => t.NeedsReview == awaiting);
        }

        var projected = await ToListItemsAsync(db, query, ct);

        return TagListView.Sort(projected, sort);
    }

    public async Task<IReadOnlyList<int>> GetUnknownActorTagIdsAsync(IReadOnlyCollection<int> ids, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var known = await db.Tags.Where(t => t.IsActorTag && ids.Contains(t.Id)).Select(t => t.Id).ToListAsync(ct);
        return [.. ids.Except(known)];
    }

    public async Task<IReadOnlyList<int>> GetUnknownTagIdsAsync(IReadOnlyCollection<int> ids, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var known = await db.Tags.Where(t => ids.Contains(t.Id)).Select(t => t.Id).ToListAsync(ct);
        return [.. ids.Except(known)];
    }

    public async Task<IReadOnlyList<TagTreeNode>> GetTagTreeAsync(string? search = null, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var allTags = await db.Tags.AsNoTracking()
            .Where(t => !t.IsActorTag)
            .Select(t => new { t.Id, t.Name, t.ParentTagId, t.NeedsReview, t.CreatedAt, MovieCount = t.MovieTags.Count })
            .ToListAsync(ct);

        // A root's distinct movies across itself and its subtags, counted by the database rather than
        // from every MovieTag row. Tags nest at most two levels, so a link's root is its tag's parent or the tag.
        // A root without subtags has only its own links, one per movie, so its MovieCount already is that number.
        var uniqueMoviesByParent = await db.MovieTags
            .Where(mt => mt.Tag.ParentTagId != null || mt.Tag.Subtags.Any())
            .GroupBy(mt => mt.Tag.ParentTagId ?? mt.TagId)
            .Select(g => new { RootId = g.Key, Count = g.Select(mt => mt.MovieId).Distinct().Count() })
            .ToDictionaryAsync(x => x.RootId, x => x.Count, ct);

        var rootTags = allTags.Where(t => t.ParentTagId == null).ToList();
        var subtagsByParent = allTags.Where(t => t.ParentTagId != null)
            .GroupBy(t => t.ParentTagId!.Value)
            .ToDictionary(g => g.Key, g => g.ToList());

        var nodes = new List<TagTreeNode>();

        foreach (var root in rootTags)
        {
            var childItems = subtagsByParent.GetValueOrDefault(root.Id, [])
                .Select(c => new TagListItem(c.Id, c.Name, c.MovieCount, c.NeedsReview, c.CreatedAt, c.ParentTagId, root.Name, 0))
                .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            nodes.Add(new TagTreeNode(
                root.Id,
                root.Name,
                root.MovieCount,
                uniqueMoviesByParent.GetValueOrDefault(root.Id, root.MovieCount),
                root.NeedsReview,
                root.CreatedAt,
                childItems));
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            bool Matches(string name) => name.Contains(term, StringComparison.OrdinalIgnoreCase);
            nodes = nodes
                .Where(n => Matches(n.Name) || n.Subtags.Any(s => Matches(s.Name)))
                .Select(n =>
                {
                    if (Matches(n.Name)) return n;
                    return n with { Subtags = n.Subtags.Where(s => Matches(s.Name)).ToList() };
                })
                .ToList();
        }

        return nodes.OrderBy(n => n.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public async Task<Tag?> GetByIdAsync(int id, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Tags.AsNoTracking().Include(t => t.ParentTag).FirstOrDefaultAsync(t => t.Id == id, ct);
    }

    public async Task<TagListItem?> GetTagItemAsync(int id, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var items = await ToListItemsAsync(db, db.Tags.AsNoTracking().Where(t => t.Id == id && !t.IsActorTag), ct);
        return items.SingleOrDefault();
    }

    /// <summary>The tags <paramref name="query"/> selects as list items: movie and subtag counts from the database,
    /// scene counts from one grouped read.</summary>
    private static async Task<List<TagListItem>> ToListItemsAsync(AppDbContext db, IQueryable<Tag> query, CancellationToken ct)
    {
        var projected = await query
            .Select(t => new TagListItem(
                t.Id,
                t.Name,
                t.MovieTags.Count,
                t.NeedsReview,
                t.CreatedAt,
                t.ParentTagId,
                t.ParentTag != null ? t.ParentTag.Name : null,
                t.Subtags.Count))
            .ToListAsync(ct);

        if (projected.Count == 0) return projected;

        // One tag (GetTagItemAsync) counts its own scenes only.
        var onlyId = projected.Count == 1 ? projected[0].Id : (int?)null;
        var sceneTags = onlyId is { } id ? db.SceneTags.Where(st => st.TagId == id) : db.SceneTags;
        var sceneCounts = await sceneTags
            .GroupBy(st => st.TagId)
            .Select(g => new { TagId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.TagId, x => x.Count, ct);
        return sceneCounts.Count > 0
            ? projected.Select(t => t with { SceneCount = sceneCounts.GetValueOrDefault(t.Id) }).ToList()
            : projected;
    }

    public Task<TagOperationResult> CreateTagAsync(string name, CancellationToken ct = default) =>
        CreateTagAsync(name, parentTagId: null, ct);

    public async Task<TagOperationResult> CreateTagAsync(string name, int? parentTagId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return TagOperationResult.Fail("Tag name is required.");
        }

        var trimmed = name.Trim();
        if (trimmed.Length > 200)
        {
            return TagOperationResult.Fail("Tag name cannot exceed 200 characters.");
        }
        if (TagNames.Refuse(trimmed) is { } refusal)
        {
            return TagOperationResult.Fail(refusal);
        }

        using var catalog = await TagNormalization.LockCatalogAsync(ct);
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        if (await NameTakenAsync(db, trimmed, exceptTagId: null, forActorTag: false, ct) is { } taken)
        {
            return taken;
        }

        Tag? parent = null;
        if (parentTagId.HasValue)
        {
            parent = await db.Tags.FirstOrDefaultAsync(t => t.Id == parentTagId.Value, ct);
            if (parent is null)
            {
                return TagOperationResult.Fail("Parent tag not found.");
            }
            if (parent.NeedsReview)
            {
                return TagOperationResult.Fail("Cannot assign an unapproved tag as a parent category. Approve the tag first.");
            }
            if (parent.IsActorTag)
            {
                return TagOperationResult.Fail("Create it as an actor tag to nest it under one.");
            }
            if (parent.ParentTagId != null)
            {
                return TagOperationResult.Fail("Cannot nest under a subtag (maximum 2 levels supported).");
            }
        }

        var tag = new Tag
        {
            Name = trimmed,
            ParentTagId = parentTagId,
            NeedsReview = false,
            CreatedAt = timeProvider.GetUtcNow().UtcDateTime
        };
        var (ignoreLifted, warning) = await TagNormalization.LiftIgnoreAsync(db, trimmed, parent?.Name, ct);

        try
        {
            db.Tags.Add(tag);
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (DbConstraintErrors.IsDuplicateKey(ex))
        {
            return await DuplicateNameAsync(db, trimmed, exceptTagId: null, forActorTag: false, ct);
        }

        return TagOperationResult.Ok(tag) with { IgnoreLifted = ignoreLifted, Warning = warning };
    }

    public async Task<TagOperationResult> SetParentAsync(int tagId, int? parentTagId, CancellationToken ct = default)
    {
        if (parentTagId == tagId)
        {
            return TagOperationResult.Fail("A tag cannot be its own parent.");
        }

        using var catalog = await TagNormalization.LockCatalogAsync(ct);
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var tag = await db.Tags.Include(t => t.Subtags).FirstOrDefaultAsync(t => t.Id == tagId, ct);
        if (tag is null)
        {
            return TagOperationResult.Fail("Tag not found.");
        }

        if (parentTagId.HasValue)
        {
            if (tag.Subtags.Count > 0)
            {
                return TagOperationResult.Fail("A category that has subtags cannot become a subtag (maximum 2 levels supported).");
            }

            var parent = await db.Tags.FirstOrDefaultAsync(t => t.Id == parentTagId.Value, ct);
            if (parent is null)
            {
                return TagOperationResult.Fail("Parent tag not found.");
            }

            if (parent.NeedsReview)
            {
                return TagOperationResult.Fail("Cannot assign an unapproved tag as a parent category. Approve the tag first.");
            }

            if (parent.ParentTagId != null)
            {
                return TagOperationResult.Fail("Cannot nest under a subtag (maximum 2 levels supported).");
            }

            if (tag.IsActorTag != parent.IsActorTag)
            {
                return TagOperationResult.Fail("Actor tags only nest under actor tags, and plain tags under plain tags.");
            }

            tag.ParentTagId = parent.Id;
        }
        else
        {
            tag.ParentTagId = null;
        }

        var movieIds = await db.MovieTags.Where(mt => mt.TagId == tagId).Select(mt => mt.MovieId).ToListAsync(ct);
        await db.SaveChangesAsync(CancellationToken.None);
        await SyncGenresAsync(db, movieIds);

        return TagOperationResult.Ok(tag);
    }

    public async Task<TagOperationResult> RenameAsync(int tagId, string newName, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(newName))
        {
            return TagOperationResult.Fail("Tag name is required.");
        }

        var trimmed = newName.Trim();
        if (trimmed.Length > 200)
        {
            return TagOperationResult.Fail("Tag name cannot exceed 200 characters.");
        }

        using var catalog = await TagNormalization.LockCatalogAsync(ct);
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var tag = await db.Tags.Include(t => t.Subtags).FirstOrDefaultAsync(t => t.Id == tagId, ct);
        if (tag is null)
        {
            return TagOperationResult.Fail("Tag not found.");
        }
        // Before the duplicate check, whose message repeats the name.
        if (trimmed != tag.Name && TagNames.Refuse(trimmed) is { } refusal)
        {
            return TagOperationResult.Fail(refusal);
        }
        if (await NameTakenAsync(db, trimmed, exceptTagId: tagId, tag.IsActorTag, ct) is { } taken)
        {
            return taken;
        }

        var allAffectedTagIds = new List<int> { tagId };
        allAffectedTagIds.AddRange(tag.Subtags.Select(s => s.Id));
        var movieIds = await db.MovieTags.Where(mt => allAffectedTagIds.Contains(mt.TagId)).Select(mt => mt.MovieId).Distinct().ToListAsync(ct);

        tag.Name = trimmed;
        tag.NeedsReview = false;
        try
        {
            await db.SaveChangesAsync(CancellationToken.None);
        }
        catch (DbUpdateException ex) when (DbConstraintErrors.IsDuplicateKey(ex))
        {
            return await DuplicateNameAsync(db, trimmed, exceptTagId: tagId, tag.IsActorTag, ct);
        }

        await SyncGenresAsync(db, movieIds);

        return TagOperationResult.Ok(tag);
    }

    /// <summary>The second half of an edit of a tag, once the tag and its links are saved: the genre text of the movies it
    /// was or is on, and their .nfo check, in the background since a big tag can be on most of the library. From the first
    /// save on such an edit can't be cancelled, so that save takes no token either: cancelled during the commit, it could be
    /// stored and still throw. Needs the catalog lock held since before that save.</summary>
    private async Task SyncGenresAsync(AppDbContext db, IReadOnlyCollection<int> movieIds)
    {
        // A merge tracks every link it moved, and each of the saves to come would look through them all.
        db.ChangeTracker.Clear();
        await TagNormalization.SyncMetaGenresAsync(db, movieIds);
        driftChecks.Enqueue(movieIds);
    }

    /// <summary>The refusal for a name another writer took between the check and the save, naming that tag.</summary>
    internal static async Task<TagOperationResult> DuplicateNameAsync(AppDbContext db, string name, int? exceptTagId, bool forActorTag, CancellationToken ct) =>
        await NameTakenAsync(db, name, exceptTagId, forActorTag, ct) ?? TagOperationResult.Fail(NameExists(name));

    /// <summary>How the refusal of an actor tag's name for another tag ends. The MCP tools word it differently
    /// (McpErrorWording).</summary>
    public const string ActorTagHasName = "No other tag can have the same name, so use another one.";

    /// <summary>The refusal when a tag other than <paramref name="exceptTagId"/> is already named <paramref name="name"/>, naming
    /// that tag, or null. It says so when that one is an actor tag, which the lists of tags leave out, unless the name is
    /// <paramref name="forActorTag"/>.</summary>
    internal static async Task<TagOperationResult?> NameTakenAsync(AppDbContext db, string name, int? exceptTagId, bool forActorTag, CancellationToken ct)
    {
        var existing = await db.Tags
            .Where(t => t.Name == name && (exceptTagId == null || t.Id != exceptTagId))
            .Select(t => new { t.Id, t.IsActorTag })
            .FirstOrDefaultAsync(ct);
        return existing is null
            ? null
            : TagOperationResult.Duplicate(existing.Id, existing.IsActorTag && !forActorTag ? $"An actor tag named \"{name}\" already exists. {ActorTagHasName}" : NameExists(name));
    }

    private static string NameExists(string name) => $"A tag named \"{name}\" already exists.";

    public async Task<IReadOnlyList<TagMergeCandidate>> GetMergeCandidatesAsync(int sourceTagId, string? search = null, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var source = await db.Tags.AsNoTracking().FirstOrDefaultAsync(t => t.Id == sourceTagId, ct);
        if (source is null) return [];

        if (source.IsActorTag) return [];

        var query = db.Tags.AsNoTracking().Where(t => t.Id != sourceTagId && !t.IsActorTag);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var pattern = SqlLike.Contains(search.Trim());
            query = query.Where(t => DbText.Like(t.Name, pattern, SqlLike.EscapeChar));
        }

        var candidates = await query
            .Select(t => new { t.Id, t.Name, MovieCount = t.MovieTags.Count, t.ParentTagId, ParentTagName = t.ParentTag != null ? t.ParentTag.Name : null })
            .ToListAsync(ct);

        // Cut to 50 only after the suggested ones are first: a likely duplicate is often a rarely used tag.
        return candidates
            .Select(t => new TagMergeCandidate(
                t.Id,
                t.Name,
                t.MovieCount,
                IsSuggested: t.Name.Contains(source.Name, StringComparison.OrdinalIgnoreCase)
                    || source.Name.Contains(t.Name, StringComparison.OrdinalIgnoreCase),
                t.ParentTagId,
                t.ParentTagName))
            .OrderByDescending(c => c.IsSuggested)
            .ThenByDescending(c => c.MovieCount)
            .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .Take(50)
            .ToList();
    }


    public async Task<TagOperationResult> MergeAsync(int sourceTagId, int targetTagId, bool createReplacementRule = false, CancellationToken ct = default)
    {
        if (sourceTagId == targetTagId)
        {
            return TagOperationResult.Fail("Cannot merge a tag into itself.");
        }

        using var catalog = await TagNormalization.LockCatalogAsync(ct);
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var source = await db.Tags.Include(t => t.Subtags).FirstOrDefaultAsync(t => t.Id == sourceTagId, ct);
        var target = await db.Tags.FirstOrDefaultAsync(t => t.Id == targetTagId, ct);
        if (source is null) return TagOperationResult.Fail("Source tag not found.");
        if (target is null) return TagOperationResult.Fail("Target tag not found.");
        if (source.IsActorTag || target.IsActorTag) return TagOperationResult.Fail(ActorTagsCannotMerge);

        return await MergeIntoAsync(db, [source], target, createReplacementRule, ct);
    }

    public async Task<TagOperationResult> DeleteAsync(int tagId, CancellationToken ct = default)
    {
        using var catalog = await TagNormalization.LockCatalogAsync(ct);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var tag = await db.Tags.Include(t => t.Subtags).FirstOrDefaultAsync(t => t.Id == tagId, ct);
        if (tag is null) return TagOperationResult.Fail("Tag not found.");

        if (tag.Subtags.Count > 0)
        {
            return TagOperationResult.Fail("Cannot delete a tag that has subtags. Reparent or delete the subtags first.");
        }

        var takenOff = await RemoveTagsAsync(db, [tag], ct);

        return TagOperationResult.Ok(tag) with { TakenOff = takenOff };
    }

    public async Task<TagOperationResult> IgnoreAsync(int tagId, CancellationToken ct = default)
    {
        using var catalog = await TagNormalization.LockCatalogAsync(ct);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var tag = await db.Tags.Include(t => t.Subtags).FirstOrDefaultAsync(t => t.Id == tagId, ct);
        if (tag is null) return TagOperationResult.Fail("Tag not found.");

        if (tag.Subtags.Count > 0)
        {
            return TagOperationResult.Fail("Cannot ignore a category that has subtags. Reparent or delete the subtags first.");
        }

        // An exact entry doesn't count: it may be for another case, and the tag would come back with the next import.
        var alreadyIgnored = await db.IgnoredTags.AnyAsync(i => i.MatchMode == TagMatchMode.CaseInsensitive && DbText.NoCase(i.Value) == tag.Name, ct);
        if (!alreadyIgnored)
        {
            AddToIgnoreList(db, tag);
        }

        var takenOff = await RemoveTagsAsync(db, [tag], ct);

        return TagOperationResult.Ok(tag) with { TakenOff = takenOff };
    }

    public async Task<TagOperationResult> ApproveAsync(int tagId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var tag = await db.Tags.FirstOrDefaultAsync(t => t.Id == tagId, ct);
        if (tag is null) return TagOperationResult.Fail("Tag not found.");

        tag.NeedsReview = false;
        await db.SaveChangesAsync(ct);
        return TagOperationResult.Ok(tag);
    }

    public async Task<int> ApproveManyAsync(IReadOnlyList<int> tagIds, CancellationToken ct = default)
    {
        if (tagIds.Count == 0) return 0;

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        // Only tags still awaiting review change, so the count is how many were approved now.
        return await db.Tags
            .Where(t => tagIds.Contains(t.Id) && t.NeedsReview)
            .ExecuteUpdateAsync(set => set.SetProperty(t => t.NeedsReview, false), ct);
    }

    public const string SkippedForSubtags = "It has subtags.";
    public const string SkippedAsGone = "It no longer exists.";

    public async Task<TagsIgnoredResult> IgnoreManyAsync(IReadOnlyList<int> tagIds, CancellationToken ct = default)
    {
        if (tagIds.Count == 0) return new TagsIgnoredResult(0, []);

        using var catalog = await TagNormalization.LockCatalogAsync(ct);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var tags = await db.Tags.Include(t => t.Subtags).Where(t => tagIds.Contains(t.Id)).ToListAsync(ct);
        // Do not delete categories that currently have subtags
        var tagsToIgnore = tags.Where(t => t.Subtags.Count == 0).ToList();
        var found = tags.Select(t => t.Id).ToHashSet();
        var skipped = tagIds.Distinct()
            .Except(tagsToIgnore.Select(t => t.Id))
            .Select(id => new SkippedTag(id, found.Contains(id) ? SkippedForSubtags : SkippedAsGone))
            .ToList();
        if (tagsToIgnore.Count == 0) return new TagsIgnoredResult(0, skipped);

        // Exact entries don't count, as in IgnoreAsync.
        // In memory, where IgnoreAsync asks the database: names that differ only in the case of a non-ASCII letter are the
        // same here on SQLite too.
        var ignoredNames = (await db.IgnoredTags.Where(i => i.MatchMode == TagMatchMode.CaseInsensitive).Select(i => i.Value).ToListAsync(ct)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var tag in tagsToIgnore.Where(t => ignoredNames.Add(t.Name)))
        {
            AddToIgnoreList(db, tag);
        }

        var takenOff = await RemoveTagsAsync(db, tagsToIgnore, ct);

        return new TagsIgnoredResult(tagsToIgnore.Count, skipped) { TakenOff = takenOff };
    }

    private static void AddToIgnoreList(AppDbContext db, Tag tag) =>
        db.IgnoredTags.Add(new IgnoredTag { Value = tag.Name, MatchMode = TagMatchMode.CaseInsensitive });

    /// <summary>Deletes the tags, together with what the caller staged on <paramref name="db"/>, and takes their names out
    /// of their movies' genre text. Needs the catalog lock held since before the tags were read. Returns what they were
    /// taken off.</summary>
    private async Task<TagsTakenOff> RemoveTagsAsync(AppDbContext db, IReadOnlyCollection<Tag> tags, CancellationToken ct)
    {
        var tagIds = tags.Select(t => t.Id).ToList();
        db.Tags.RemoveRange(tags);

        // One transaction, as tagging a scene doesn't take the catalog lock: on SQLite nothing can be tagged between the
        // counts and the save. On PostgreSQL a scene tagged in that moment loses the tag without being counted. The strategy
        // runs all of it again after a deadlock, which it wouldn't do for the save alone.
        var (links, sceneCounts, scenes) = await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            // Every link: the genre text needs all the movies.
            var links = await db.MovieTags.Where(mt => tagIds.Contains(mt.TagId))
                .OrderBy(mt => mt.MovieId)
                .Select(mt => new { mt.TagId, mt.MovieId, mt.IsExplicit })
                .ToListAsync(ct);
            var sceneLinks = db.SceneTags.Where(st => tagIds.Contains(st.TagId));
            var sceneCounts = await sceneLinks
                .GroupBy(st => st.TagId)
                .Select(g => new { TagId = g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.TagId, x => x.Count, ct);
            var scenes = sceneCounts.Count > 1
                ? await sceneLinks.Select(st => st.SceneId).Distinct().CountAsync(ct)
                : sceneCounts.Values.Sum();
            await db.SaveChangesAsync(CancellationToken.None);
            await transaction.CommitAsync(CancellationToken.None);
            return (links, sceneCounts, scenes);
        });

        var movieIds = links.Select(link => link.MovieId).Distinct().ToList();
        await SyncGenresAsync(db, movieIds);

        var linksByTag = links.ToLookup(link => link.TagId);
        return new TagsTakenOff(
            [.. tags.OrderBy(t => t.Id).Select(t => new TagTakenOff(
                t.Id,
                t.Name,
                linksByTag[t.Id].Count(),
                sceneCounts.GetValueOrDefault(t.Id),
                [.. linksByTag[t.Id].Where(link => link.IsExplicit).Select(link => link.MovieId).Take(MaxOwnMovieIds)]))],
            movieIds.Count,
            scenes);
    }

    public async Task<TagOperationResult> MergeManyAsync(IReadOnlyList<int> sourceTagIds, int targetTagId, bool createReplacementRule = false, CancellationToken ct = default)
    {
        var sourceIds = sourceTagIds.Where(id => id != targetTagId).Distinct().ToList();
        if (sourceIds.Count == 0)
        {
            return TagOperationResult.Fail("Select at least one tag to merge, other than the target.");
        }

        using var catalog = await TagNormalization.LockCatalogAsync(ct);
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var target = await db.Tags.FirstOrDefaultAsync(t => t.Id == targetTagId, ct);
        if (target is null) return TagOperationResult.Fail("Target tag not found.");

        var sources = await db.Tags.Include(t => t.Subtags).Where(t => sourceIds.Contains(t.Id)).OrderBy(t => t.Id).ToListAsync(ct);
        if (sources.Count == 0) return TagOperationResult.Fail("Source tags not found.");
        if (target.IsActorTag || sources.Any(s => s.IsActorTag)) return TagOperationResult.Fail(ActorTagsCannotMerge);

        return await MergeIntoAsync(db, sources, target, createReplacementRule, ct);
    }

    /// <summary>Merges <paramref name="sources"/> (in id order, with their subtags) into <paramref name="target"/>, once
    /// the caller has checked that they can be. Needs the catalog lock held since before they were read.</summary>
    private async Task<TagOperationResult> MergeIntoAsync(AppDbContext db, IReadOnlyList<Tag> sources, Tag target, bool createReplacementRule, CancellationToken ct)
    {
        var sourceIds = sources.Select(s => s.Id).ToList();
        var targetLinks = await db.MovieTags.Where(mt => mt.TagId == target.Id).ToDictionaryAsync(mt => mt.MovieId, ct);
        var sourceLinks = await db.MovieTags.Where(mt => sourceIds.Contains(mt.TagId)).ToListAsync(ct);
        var affectedMovieIds = targetLinks.Keys.Concat(sourceLinks.Select(link => link.MovieId)).ToHashSet();
        await AddMoviesOfSubtagsAsync(db, sources, affectedMovieIds, ct);

        foreach (var link in sourceLinks)
        {
            db.MovieTags.Remove(link);
            MergeMovieTagInto(db, targetLinks, link, target.Id);
        }
        var sourceSceneLinks = await RepointClipTagsAsync(db, sourceIds, target.Id, ct);
        await RepointRulesAsync(db, sourceIds, target.Id, ct);
        if (createReplacementRule) await AddReplacementRulesAsync(db, sources, target.Id, ct);

        foreach (var source in sources)
        {
            foreach (var subtag in source.Subtags)
            {
                // When the target is itself a sub-tag, reparenting to it would create a
                // 3-level hierarchy (beyond the 2-level limit). Promote orphaned subtags to
                // root level instead so the merge is never blocked by the target's depth.
                subtag.ParentTagId = target.ParentTagId == null ? target.Id : null;
            }
            db.Tags.Remove(source);
        }
        target.NeedsReview = false;

        await db.SaveChangesAsync(CancellationToken.None);
        await SyncGenresAsync(db, affectedMovieIds);

        // From the links the save deleted, so nothing is counted that it didn't move.
        var movieCounts = sourceLinks.CountBy(link => link.TagId).ToDictionary();
        var sceneCounts = sourceSceneLinks.CountBy(link => link.TagId).ToDictionary();
        return TagOperationResult.Ok(target) with
        {
            TakenOff = new TagsTakenOff(
                [.. sources.Select(s => new TagTakenOff(s.Id, s.Name, movieCounts.GetValueOrDefault(s.Id), sceneCounts.GetValueOrDefault(s.Id), []))],
                sourceLinks.DistinctBy(link => link.MovieId).Count(),
                sourceSceneLinks.DistinctBy(link => link.SceneId).Count()),
        };
    }

    /// <summary>Points the merged-away tags' rules at the target, which they would otherwise be deleted with
    /// (TagReplacementRule.TargetTagId cascades). Of several case-insensitive rules for the same name only the oldest stays:
    /// it is the one that wins, and without it a rule of a third tag could. An exact one always stays, since one in another
    /// case doesn't match the same names. The database compares them, so that case folds as it does everywhere else
    /// there.</summary>
    private static async Task RepointRulesAsync(AppDbContext db, IReadOnlyCollection<int> sourceTagIds, int targetTagId, CancellationToken ct)
    {
        var ofBoth = db.TagReplacementRules.Where(r => r.TargetTagId == targetTagId || sourceTagIds.Contains(r.TargetTagId));
        var rules = await ofBoth.ToListAsync(ct);
        if (rules.All(r => r.TargetTagId == targetTagId)) return;

        // Grouped once rather than looked up per rule, which takes seconds for thousands of rules.
        var caseInsensitive = ofBoth.Where(r => r.MatchMode == TagMatchMode.CaseInsensitive);
        var shared = caseInsensitive
            .GroupBy(r => DbText.NoCase(r.SourceValue))
            .Where(g => g.Count() > 1)
            .Select(g => new { Value = g.Key, OldestId = g.Min(r => r.Id) });
        var redundant = (await caseInsensitive
            .Join(shared, r => DbText.NoCase(r.SourceValue), s => s.Value, (r, s) => new { r.Id, s.OldestId })
            .Where(x => x.Id != x.OldestId)
            .Select(x => x.Id)
            .ToListAsync(ct)).ToHashSet();
        foreach (var rule in rules)
        {
            if (redundant.Contains(rule.Id)) db.TagReplacementRules.Remove(rule);
            else rule.TargetTagId = targetTagId;
        }
    }

    /// <summary>Makes metadata naming a merged-away tag add the target, except for a name that has a case-insensitive rule
    /// already (of any tag, by the database's comparison). An exact one may be for another case, and the merged-away tag
    /// would come back with the next import.</summary>
    private static async Task AddReplacementRulesAsync(AppDbContext db, IReadOnlyCollection<Tag> sources, int targetTagId, CancellationToken ct)
    {
        var sourceIds = sources.Select(s => s.Id).ToList();
        // A join, not a lookup per tag, which reads every rule each time.
        var withRule = (await db.TagReplacementRules
            .Where(r => r.MatchMode == TagMatchMode.CaseInsensitive)
            .Join(db.Tags.Where(t => sourceIds.Contains(t.Id)), r => DbText.NoCase(r.SourceValue), t => t.Name, (r, t) => t.Id)
            .ToListAsync(ct)).ToHashSet();
        // On SQLite two sources' names can differ only in the case of a non-ASCII letter. One rule matches both.
        foreach (var source in sources.Where(s => !withRule.Contains(s.Id)).DistinctBy(s => s.Name, StringComparer.OrdinalIgnoreCase))
        {
            db.TagReplacementRules.Add(new TagReplacementRule
            {
                SourceValue = source.Name,
                MatchMode = TagMatchMode.CaseInsensitive,
                TargetTagId = targetTagId
            });
        }
    }

    public async Task<TagOperationResult> AddTagToMovieAsync(int movieId, int tagId, CancellationToken ct = default)
    {
        try
        {
            return await MovieConcurrency.RetryAsync(() => AddTagToMovieCoreAsync(movieId, tagId, ct));
        }
        catch (DbUpdateException ex) when (ex is DbUpdateConcurrencyException || DbConstraintErrors.IsDuplicateKey(ex))
        {
            return TagOperationResult.Fail(OperationResult.ChangedElsewhereMessage) with { IsConflict = true };
        }
    }

    private async Task<TagOperationResult> AddTagToMovieCoreAsync(int movieId, int tagId, CancellationToken ct)
    {
        // Until the genre text is saved too: the library pass goes by the text, so between the two saves it would take the
        // new tag off again (and, below, put a removed one back).
        using var catalog = await TagNormalization.LockCatalogAsync(ct);
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        // Tracked, so the new link raises the movie's version: a rescan working from the older tags then starts over
        // instead of dropping this one.
        if (await db.Movies.FindAsync([movieId], ct) is null)
        {
            return TagOperationResult.Fail("Movie not found.");
        }

        var tag = await db.Tags.FirstOrDefaultAsync(t => t.Id == tagId, ct);
        if (tag is null)
        {
            return TagOperationResult.Fail("Tag not found.");
        }
        if (tag.IsActorTag)
        {
            return TagOperationResult.Fail(IsAnActorTag(tag));
        }

        var existing = await db.MovieTags.FirstOrDefaultAsync(mt => mt.MovieId == movieId && mt.TagId == tagId, ct);
        if (existing is { IsExplicit: true })
        {
            return TagOperationResult.Fail($"\"{tag.Name}\" is already on this movie.") with { Changed = false };
        }

        AddOwnTag(db, movieId, tag, existing);
        await db.SaveChangesAsync(CancellationToken.None); // see SyncGenresAsync
        await TagNormalization.SyncMetaGenresAsync(db, [movieId]);
        catalog.Dispose();

        // Re-checks .nfo drift immediately rather than waiting for the next scheduled Library
        // Rescan (the genre comparison would otherwise only ever catch up on this movie's
        // tag edit hours/days later).
        await nfoSyncService.CheckMovieNfoConflictAsync(movieId, ct);

        return TagOperationResult.Ok(tag) with { Changed = true };
    }

    public Task<OperationResult> RemoveTagFromMovieAsync(int movieId, int tagId, CancellationToken ct = default) =>
        MovieConcurrency.RunAsync(() => RemoveTagFromMovieCoreAsync(movieId, tagId, ct));

    private async Task<OperationResult> RemoveTagFromMovieCoreAsync(int movieId, int tagId, CancellationToken ct)
    {
        // See AddTagToMovieCoreAsync.
        using var catalog = await TagNormalization.LockCatalogAsync(ct);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        // Tracked for its version; see AddTagToMovieAsync.
        await db.Movies.FindAsync([movieId], ct);

        var link = await db.MovieTags.Include(mt => mt.Tag).FirstOrDefaultAsync(mt => mt.MovieId == movieId && mt.TagId == tagId, ct);
        if (link is null)
        {
            return new MovieTagRemoval(false, Changed: false, "Tag is not on this movie.");
        }

        var wasOwn = link.IsExplicit;
        var changed = RemoveOwnTag(db, link) || wasOwn;
        await db.SaveChangesAsync(CancellationToken.None); // see SyncGenresAsync
        await TagNormalization.SyncMetaGenresAsync(db, [movieId]);
        catalog.Dispose();

        // See AddTagToMovieAsync's matching comment: re-check .nfo drift immediately instead of
        // only on the next scheduled Library Rescan.
        await nfoSyncService.CheckMovieNfoConflictAsync(movieId, ct);

        return new MovieTagRemoval(true, changed);
    }

    private static string IsAnActorTag(Tag tag) => $"\"{tag.Name}\" is an actor tag: add it to an actor in the movie, not to the movie.";

    /// <summary>Makes the tag the movie's own, also when the movie so far only has it through its clips
    /// (<paramref name="link"/>). Returns the movie's link to it.</summary>
    private static MovieTag AddOwnTag(AppDbContext db, int movieId, Tag tag, MovieTag? link)
    {
        if (link is null)
        {
            link = new MovieTag { MovieId = movieId, TagId = tag.Id, Tag = tag };
            db.MovieTags.Add(link);
        }
        link.IsExplicit = true;
        return link;
    }

    /// <summary>Takes the movie's own tag off it; its <see cref="MovieTag.Tag"/> has to be loaded. While a scene, highlight
    /// or apex still carries it, the movie keeps it as a clip-only tag. An actor tag's link is one an earlier version left
    /// (clips never give one now), so it just goes. Returns whether the link went.</summary>
    private static bool RemoveOwnTag(AppDbContext db, MovieTag link)
    {
        if (link.FromClips && !link.Tag.IsActorTag)
        {
            link.IsExplicit = false;
            // Only the movie's own tag passes down; adding it again starts with the toggle off.
            link.PropagatesDown = false;
            return false;
        }
        db.MovieTags.Remove(link);
        return true;
    }

    public async Task<IReadOnlyDictionary<int, MovieTagsEditResult>> EditMovieTagsAsync(
        IReadOnlyCollection<int> movieIds, IReadOnlyCollection<int> addTagIds, IReadOnlyCollection<int> removeTagIds, CancellationToken ct = default)
    {
        var results = new Dictionary<int, MovieTagsEditResult>();
        foreach (var chunk in movieIds.Distinct().Order().Chunk(MovieTagsChunkSize))
        {
            // Released in between, so another tag edit or an import doesn't wait for all of them. Nothing read under one
            // hold is used under the next.
            using (await TagNormalization.LockCatalogAsync(ct))
            {
                await EditMovieTagsAsync(chunk, addTagIds, removeTagIds, results, ct);
            }
            var changed = chunk.Where(id => results[id].Changed).ToList();
            if (changed.Count > 0) driftChecks.Enqueue(changed);
        }
        return results;
    }

    /// <summary>One chunk, in one save, and again for the movies that were changed elsewhere since they were read.</summary>
    private async Task EditMovieTagsAsync(
        IReadOnlyList<int> movieIds, IReadOnlyCollection<int> addTagIds, IReadOnlyCollection<int> removeTagIds, Dictionary<int, MovieTagsEditResult> results, CancellationToken ct)
    {
        for (var tries = 1; movieIds.Count > 0; tries++)
        {
            if (tries > MovieConcurrency.MaxAttempts)
            {
                foreach (var id in movieIds) results[id] = new MovieTagsEditResult(false, OperationResult.ChangedElsewhereMessage);
                return;
            }

            await using var db = await dbFactory.CreateDbContextAsync(ct);
            foreach (var (id, result) in await ApplyMovieTagsAsync(db, movieIds, addTagIds, removeTagIds, ct)) results[id] = result;
            try
            {
                movieIds = await db.SaveSkippingConflictsAsync(ct);
            }
            // A movie deleted meanwhile (its new link may be sent before its own update finds it gone), or a link changed by a
            // writer that didn't raise the movie's version. Nothing was saved.
            catch (DbUpdateException ex) when (MovieVersioning.MayBeLostRace(ex) || DbConstraintErrors.IsMissingReference(ex))
            {
            }
        }
    }

    /// <summary>Changes the movies' tags and genre text on <paramref name="db"/>; the caller saves.</summary>
    private static async Task<Dictionary<int, MovieTagsEditResult>> ApplyMovieTagsAsync(
        AppDbContext db, IReadOnlyList<int> movieIds, IReadOnlyCollection<int> addTagIds, IReadOnlyCollection<int> removeTagIds, CancellationToken ct)
    {
        // Tracked, so a changed link raises the movie's version, and read before the links; see AddTagToMovieCoreAsync.
        var movies = await db.Movies.Where(m => movieIds.Contains(m.Id)).ToDictionaryAsync(m => m.Id, ct);
        var tags = await db.Tags.Include(t => t.ParentTag).Where(t => addTagIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, ct);
        var linksByMovie = (await db.MovieTags.Include(mt => mt.Tag).ThenInclude(t => t.ParentTag).Where(mt => movieIds.Contains(mt.MovieId)).ToListAsync(ct))
            .ToLookup(mt => mt.MovieId);

        var results = new Dictionary<int, MovieTagsEditResult>();
        foreach (var movieId in movieIds)
        {
            if (!movies.TryGetValue(movieId, out var movie))
            {
                results[movieId] = new MovieTagsEditResult(false, "Movie not found.");
                continue;
            }

            var links = linksByMovie[movieId].ToDictionary(mt => mt.TagId);
            var errors = new List<string>();
            var added = new List<int>();
            var removed = new List<int>();
            foreach (var tagId in addTagIds)
            {
                var link = links.GetValueOrDefault(tagId);
                if (link is { IsExplicit: true }) continue;
                if (!tags.TryGetValue(tagId, out var tag)) errors.Add("Tag not found.");
                else if (tag.IsActorTag) errors.Add(IsAnActorTag(tag));
                else
                {
                    links[tagId] = AddOwnTag(db, movieId, tag, link);
                    added.Add(tagId);
                }
            }
            foreach (var tagId in removeTagIds)
            {
                if (links.GetValueOrDefault(tagId) is not { IsExplicit: true } link) continue;
                if (RemoveOwnTag(db, link)) links.Remove(tagId);
                removed.Add(tagId);
            }
            var changed = added.Count > 0 || removed.Count > 0;
            if (changed) movie.MetaGenres = TagNormalization.FormatGenres(links.Values.Select(l => l.Tag));
            results[movieId] = new MovieTagsEditResult(changed, errors.Count > 0 ? string.Join(" ", errors) : null) { AddedTagIds = added, RemovedTagIds = removed };
        }
        return results;
    }

    public async Task<OperationResult> RemoveTagFromMovieAndClipsAsync(int movieId, int tagId, CancellationToken ct = default)
    {
        // See AddTagToMovieCoreAsync.
        using var catalog = await TagNormalization.LockCatalogAsync(ct);
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        if (!await db.MovieTags.AnyAsync(mt => mt.MovieId == movieId && mt.TagId == tagId, ct))
        {
            return OperationResult.Fail("Tag is not on this movie.");
        }

        // All or nothing: the clips lose the tag and the movie its explicit flag together.
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            await db.SceneTags.Where(t => t.TagId == tagId && t.Scene.MovieId == movieId).ExecuteDeleteAsync(ct);
            await db.HighlightTags.Where(t => t.TagId == tagId && t.Highlight.MovieId == movieId).ExecuteDeleteAsync(ct);
            await db.ApexTags.Where(t => t.TagId == tagId && t.Apex.MovieId == movieId).ExecuteDeleteAsync(ct);
            await db.MovieTags.Where(mt => mt.MovieId == movieId && mt.TagId == tagId)
                .ExecuteUpdateAsync(s => s.SetProperty(mt => mt.IsExplicit, false).SetProperty(mt => mt.PropagatesDown, false), ct);
            // ExecuteDelete/Update bypass ClipActorStaleInterceptor: what the clips inherit may have changed.
            await ClipActorStale.MarkAsync(db, movieId, ct);
            await transaction.CommitAsync(CancellationToken.None);
        }
        clipActors.Signal();

        // Then let the roll-up delete the now-unreferenced row. After the commit, not inside it: ClipTagSync waits for
        // other refreshes of its own, and one of them may be waiting for this transaction's write lock.
        await ClipTagSync.RefreshAsync(db, movieId, CancellationToken.None);
        // The roll-up only touches a link whose clip flag changes, so a tag the movie had only as its own (no clip
        // carried it) would be left as a link with neither flag.
        await db.MovieTags.Where(mt => mt.MovieId == movieId && mt.TagId == tagId && !mt.IsExplicit && !mt.FromClips).ExecuteDeleteAsync(CancellationToken.None);

        await TagNormalization.SyncMetaGenresAsync(db, [movieId]);
        catalog.Dispose();
        await nfoSyncService.CheckMovieNfoConflictAsync(movieId, ct);

        return OperationResult.Ok();
    }

    /// <summary>A movie's genre text names a subtag with its parent, which a merge of the parent changes, and a movie with
    /// the subtag usually doesn't have the parent as well.</summary>
    private static async Task AddMoviesOfSubtagsAsync(AppDbContext db, IEnumerable<Tag> sources, HashSet<int> movieIds, CancellationToken ct)
    {
        var subtagIds = sources.SelectMany(s => s.Subtags).Select(s => s.Id).ToList();
        if (subtagIds.Count == 0) return;
        movieIds.UnionWith(await db.MovieTags.Where(mt => subtagIds.Contains(mt.TagId)).Select(mt => mt.MovieId).Distinct().ToListAsync(ct));
    }

    /// <summary>Moves a merged-away source tag's movie link onto the target: ORs its flags into the
    /// movie's target link when there is one, else adds a target link carrying the same flags.</summary>
    private static void MergeMovieTagInto(AppDbContext db, Dictionary<int, MovieTag> targetLinks, MovieTag sourceLink, int targetTagId)
    {
        if (targetLinks.TryGetValue(sourceLink.MovieId, out var existing))
        {
            existing.IsExplicit |= sourceLink.IsExplicit;
            existing.FromClips |= sourceLink.FromClips;
            existing.PropagatesDown |= sourceLink.PropagatesDown;
            return;
        }

        var added = new MovieTag { MovieId = sourceLink.MovieId, TagId = targetTagId, IsExplicit = sourceLink.IsExplicit, FromClips = sourceLink.FromClips, PropagatesDown = sourceLink.PropagatesDown };
        db.MovieTags.Add(added);
        targetLinks[sourceLink.MovieId] = added;
    }

    /// <summary>Moves scene, highlight and apex tags from the merged-away
    /// source tags onto the target, the way merges move MovieTags; without this they'd cascade away with
    /// the source, leaving the movie's FromClips flags pointing at tags no clip carries. A clip that
    /// already has the target just loses the source; the "pass down" toggle is ORed over every source the clip had
    /// (several in MergeMany) and the target. Exclusions move the same way. Returns the sources' links to scenes, which the
    /// save deletes.</summary>
    private static async Task<IReadOnlyList<SceneTag>> RepointClipTagsAsync(AppDbContext db, IReadOnlyCollection<int> sourceTagIds, int targetTagId, CancellationToken ct)
    {
        var passingScenes = await db.SceneTags.Where(st => sourceTagIds.Contains(st.TagId) && st.PropagatesDown).Select(st => st.SceneId).ToListAsync(ct);
        var passingHighlights = await db.HighlightTags.Where(ht => sourceTagIds.Contains(ht.TagId) && ht.PropagatesDown).Select(ht => ht.HighlightId).ToListAsync(ct);
        foreach (var kept in await db.SceneTags.Where(st => st.TagId == targetTagId && passingScenes.Contains(st.SceneId)).ToListAsync(ct)) kept.PropagatesDown = true;
        foreach (var kept in await db.HighlightTags.Where(ht => ht.TagId == targetTagId && passingHighlights.Contains(ht.HighlightId)).ToListAsync(ct)) kept.PropagatesDown = true;

        var sceneLinks = await LinkRepointer.RepointAsync(db.SceneTags, st => sourceTagIds.Contains(st.TagId), st => st.TagId == targetTagId,
            st => st.SceneId, st => new SceneTag { SceneId = st.SceneId, TagId = targetTagId, PropagatesDown = passingScenes.Contains(st.SceneId) }, ct);
        await LinkRepointer.RepointAsync(db.HighlightTags, ht => sourceTagIds.Contains(ht.TagId), ht => ht.TagId == targetTagId,
            ht => ht.HighlightId, ht => new HighlightTag { HighlightId = ht.HighlightId, TagId = targetTagId, PropagatesDown = passingHighlights.Contains(ht.HighlightId) }, ct);
        await LinkRepointer.RepointAsync(db.ApexTags, at => sourceTagIds.Contains(at.TagId), at => at.TagId == targetTagId,
            at => at.ApexId, at => new ApexTag { ApexId = at.ApexId, TagId = targetTagId }, ct);
        await LinkRepointer.RepointAsync(db.SceneTagExclusions, e => sourceTagIds.Contains(e.TagId), e => e.TagId == targetTagId,
            e => e.SceneId, e => new SceneTagExclusion { SceneId = e.SceneId, MovieId = e.MovieId, TagId = targetTagId }, ct);
        await LinkRepointer.RepointAsync(db.HighlightTagExclusions, e => sourceTagIds.Contains(e.TagId), e => e.TagId == targetTagId,
            e => e.HighlightId, e => new HighlightTagExclusion { HighlightId = e.HighlightId, MovieId = e.MovieId, TagId = targetTagId }, ct);
        await LinkRepointer.RepointAsync(db.ApexTagExclusions, e => sourceTagIds.Contains(e.TagId), e => e.TagId == targetTagId,
            e => e.ApexId, e => new ApexTagExclusion { ApexId = e.ApexId, MovieId = e.MovieId, TagId = targetTagId }, ct);
        // The watch history of deleted movies and clips.
        await LinkRepointer.RepointAsync(db.MoviePlaybackTags, pt => sourceTagIds.Contains(pt.TagId), pt => pt.TagId == targetTagId,
            pt => pt.PlaybackId, pt => new MoviePlaybackTag { PlaybackId = pt.PlaybackId, TagId = targetTagId }, ct);
        return sceneLinks;
    }

    public async Task<OperationResult> SetMovieTagPropagatesDownAsync(int movieId, int tagId, bool propagatesDown, CancellationToken ct = default)
    {
        // The library pass moves the toggle to a rule's target tag, so this goes before or after it.
        using var catalog = await TagNormalization.LockCatalogAsync(ct);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var link = await db.MovieTags.Include(mt => mt.Tag).FirstOrDefaultAsync(mt => mt.MovieId == movieId && mt.TagId == tagId, ct);
        if (link is not { IsExplicit: true } || link.Tag.IsActorTag)
        {
            return OperationResult.Fail("Only the movie's own tags can pass down to its clips.");
        }
        if (link.PropagatesDown != propagatesDown)
        {
            // A tracked change, so ClipActorStaleInterceptor marks the movie and wakes the refresh.
            link.PropagatesDown = propagatesDown;
            await db.SaveChangesAsync(ct);
        }
        return OperationResult.Ok();
    }
}

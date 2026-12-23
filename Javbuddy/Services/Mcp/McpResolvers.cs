using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Api;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Tags;

namespace Javbuddy.Services.Mcp;

/// <summary>A movie a tool argument named, and the code a fuzzy code match resolved to (null for an id).</summary>
public sealed record ResolvedMovie(Movie Movie, string? MatchedCode);

/// <summary>Turns the tools' "id or name/code" arguments into library items, the way the REST routes match them: a
/// code through <see cref="ILibraryCodeMatcher"/> (any case, hyphens, zero-padding, distributor prefixes), an actor
/// by the name their page is addressed by (display name or alias), else by a search with exactly one hit, and a tag by
/// its exact name. Never creates anything.</summary>
public static class McpResolvers
{
    private const int MaxListedCandidates = 10;

    /// <summary>Exactly one of <paramref name="id"/> and <paramref name="code"/>.</summary>
    public static async Task<ApiOutcome<ResolvedMovie>> ResolveMovieAsync(int? id, string? code, ILibraryCodeMatcher matcher, IMovieDetailQueryService details, CancellationToken ct)
    {
        var hasCode = !string.IsNullOrWhiteSpace(code);
        if (id is null == !hasCode)
        {
            return ApiError.Invalid("", "Send either movieId or code, not both.");
        }
        if (id is { } movieId)
        {
            return await details.GetByIdAsync(movieId, ct) is { } byId
                ? ApiOutcome.Ok(new ResolvedMovie(byId, null))
                : ApiError.MovieNotFound(movieId);
        }

        var match = await matcher.MatchAsync(code!.Trim(), ct);
        if (match.Tracked?.Code is not { } matchedCode || await details.GetByCodeAsync(matchedCode, ct) is not { } byCode)
        {
            return ApiError.NotFound($"The library has no movie matching {code.Trim()}.");
        }
        return ApiOutcome.Ok(new ResolvedMovie(byCode, matchedCode));
    }

    /// <summary>Exactly one of <paramref name="id"/> and <paramref name="name"/>. A name is the actor's display name
    /// or an alias (any ASCII case); failing that, a name search with exactly one hit. Several hits are an error
    /// listing them, so the caller can pick an id.</summary>
    public static async Task<ApiOutcome<Actor>> ResolveActorAsync(int? id, string? name, IActorService actors, CancellationToken ct)
    {
        var hasName = !string.IsNullOrWhiteSpace(name);
        if (id is null == !hasName)
        {
            return ApiError.Invalid("", "Send either actorId or the actor's name, not both.");
        }
        if (id is { } actorId)
        {
            return await actors.GetByIdAsync(actorId, ct) is { } byId ? ApiOutcome.Ok(byId) : ApiError.ActorNotFound(actorId);
        }

        var trimmed = name!.Trim();
        if (await actors.GetByRouteNameAsync(trimmed, ct) is { } exact)
        {
            return ApiOutcome.Ok(exact);
        }
        var hits = await actors.SearchActorsAsync(trimmed, ct);
        switch (hits.Count)
        {
            case 0:
                return ApiError.NotFound($"No actor matches \"{trimmed}\".");
            case 1:
                return await actors.GetByIdAsync(hits[0].Id, ct) is { } single ? ApiOutcome.Ok(single) : ApiError.ActorNotFound(hits[0].Id);
            default:
                return ApiError.Invalid("name", $"\"{trimmed}\" matches several actors: {Listed(hits, h => $"{h.DisplayName} (id {h.Id})")}. Pass the actor's id instead.");
        }
    }

    /// <summary>Exactly one of <paramref name="id"/> and <paramref name="name"/>, as a tag (not an actor tag). A name
    /// matches a tag's name, or a subtag's "Parent › Name" or "Parent##Name", ignoring case; several matches are an error
    /// listing them, so the caller can pick an id. With <paramref name="approvedOnly"/>, a tag still awaiting review is
    /// refused. No tag is ever created.</summary>
    public static async Task<ApiOutcome<TagListItem>> ResolveTagAsync(int? id, string? name, bool approvedOnly, ITagService tags, CancellationToken ct)
    {
        var hasName = !string.IsNullOrWhiteSpace(name);
        if (id is null == !hasName)
        {
            return ApiError.Invalid("", "Send either tagId or the tag's name, not both.");
        }

        TagListItem? tag;
        if (id is { } tagId)
        {
            tag = await tags.GetTagItemAsync(tagId, ct);
            if (tag is null)
            {
                return ApiError.TagNotFound(tagId);
            }
        }
        else
        {
            var trimmed = name!.Trim();
            var matches = FindByName(await tags.GetTagsAsync(LastSegment(trimmed), TagSortOrder.NameAsc, ct), trimmed);
            if (matches.Count == 0)
            {
                return ApiError.NotFound($"No tag is named \"{trimmed}\". list_tags shows the tags; a tag is never created from here.");
            }
            if (matches.Count > 1)
            {
                return ApiError.Invalid("tagName", $"\"{trimmed}\" matches several tags: {Listed(matches, t => $"{TagLabel.Format(t.ParentTagName, t.Name)} (id {t.Id}{(t.ParentTagName is null ? ", a top-level tag" : "")})")}. Pass tagId instead.");
            }
            tag = matches[0];
        }

        if (approvedOnly && tag.NeedsReview)
        {
            return AwaitingReview(tag.ParentTagName, tag.Name);
        }
        return ApiOutcome.Ok(tag);
    }

    /// <summary>Why the tag can't be put on a movie (no such tag, an actor tag, or one awaiting review), else null. As
    /// <see cref="ResolveTagAsync"/> by id with approvedOnly, without counting the tag's movies and scenes.</summary>
    public static async Task<ApiError?> CheckApprovedTagAsync(int id, ITagService tags, CancellationToken ct)
    {
        var tag = await tags.GetByIdAsync(id, ct);
        if (tag is null || tag.IsActorTag)
        {
            return ApiError.TagNotFound(id);
        }
        return tag.NeedsReview ? AwaitingReview(tag.ParentTag?.Name, tag.Name) : null;
    }

    private static ApiError AwaitingReview(string? parentName, string name) =>
        ApiError.Unprocessable($"The tag \"{TagLabel.Format(parentName, name)}\" is awaiting review. Approve it first (approve_tags), or use an approved tag.");

    private static string Listed<T>(IReadOnlyList<T> candidates, Func<T, string> label)
    {
        var listed = string.Join(", ", candidates.Take(MaxListedCandidates).Select(label));
        return candidates.Count > MaxListedCandidates ? $"{listed}, and {candidates.Count - MaxListedCandidates} more" : listed;
    }

    /// <summary>The tags <paramref name="name"/> names among <paramref name="candidates"/>: by their name, or as a
    /// subtag's label ("Parent › Name" or "Parent##Name"), ignoring case. Tag names are unique, so there are several
    /// only when one tag is itself named like another's label.</summary>
    private static List<TagListItem> FindByName(IEnumerable<TagListItem> candidates, string name) =>
        [.. candidates.Where(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase)
            || (t.ParentTagName is { } parent
                && (string.Equals(TagLabel.Format(parent, t.Name), name, StringComparison.OrdinalIgnoreCase)
                    || string.Equals($"{parent}{Tag.HierarchyDelimiter}{t.Name}", name, StringComparison.OrdinalIgnoreCase))))];

    // The tag search matches a tag's own name or its parent's, so a "Parent › Name" label is searched by its name.
    private static string LastSegment(string name)
    {
        foreach (var separator in new[] { TagLabel.Separator, Tag.HierarchyDelimiter })
        {
            var index = name.LastIndexOf(separator, StringComparison.Ordinal);
            if (index >= 0 && index + separator.Length < name.Length)
            {
                return name[(index + separator.Length)..].Trim();
            }
        }
        return name;
    }

    /// <summary>A closed-set argument's wire name, as the shared operation (and the REST route) takes it; null when
    /// the argument was left out.</summary>
    public static string? Name<T>(T? value) where T : struct, Enum => value is { } v ? ApiEnum.Name(v) : null;
}

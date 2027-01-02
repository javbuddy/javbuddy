using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Api;
using Javbuddy.Services.Common;
using Javbuddy.Services.MovieDiscovery;
using Javbuddy.Services.Movies;
using Javbuddy.Services.R18Dev;
using Javbuddy.Services.Tags;

namespace Javbuddy.Services.Mcp;

/// <summary>A movie a tool argument named, and the code a fuzzy code match resolved to (null for an id).</summary>
public sealed record ResolvedMovie(Movie Movie, string? MatchedCode);

/// <summary>The actor and tag a list is filtered by; null for no filter. <paramref name="ActorNote"/> is
/// <see cref="McpResolvers.ActorNote"/>.</summary>
public sealed record ResolvedFilter(int? ActorId, int? TagId, string? ActorNote = null);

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
        if (CheckOneSent(id is not null, hasCode, "movieId", "code") is { } problem)
        {
            return problem;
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
            return ApiError.NotFound($"The library has no movie matching {code.Trim()}. search_library finds movies by title.");
        }
        return ApiOutcome.Ok(new ResolvedMovie(byCode, matchedCode));
    }

    /// <summary>Exactly one of <paramref name="id"/> and <paramref name="name"/>. A name is the actor's display name
    /// or, when nobody has it as that, an alias (any ASCII case); failing that, a name
    /// search with exactly one hit. Several hits are an error listing them, so the caller can pick an id.
    /// <paramref name="nameArgument"/> is what the tool calls <paramref name="name"/>, for the errors.</summary>
    public static async Task<ApiOutcome<Actor>> ResolveActorAsync(int? id, string? name, string nameArgument, IActorService actors, CancellationToken ct)
    {
        var hasName = !string.IsNullOrWhiteSpace(name);
        if (CheckOneSent(id is not null, hasName, "actorId", nameArgument) is { } problem)
        {
            return problem;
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
                var listed = string.Join(", ", hits.Take(MaxListedCandidates).Select(h => $"{h.DisplayName} (id {h.Id})"));
                var more = hits.Count > MaxListedCandidates ? $", and {hits.Count - MaxListedCandidates} more" : "";
                return ApiError.Invalid(nameArgument, $"\"{trimmed}\" matches several actors: {listed}{more}. Send the right one's id as actorId instead.");
        }
    }

    /// <summary>The sentence of a summary that says which actor <paramref name="name"/> found; null when none was sent.</summary>
    public static string? ActorNote(string? name, Actor actor) =>
        string.IsNullOrWhiteSpace(name) ? null : $"The actor is {McpSummary.Name(actor.DisplayName)} (id {actor.Id}).";

    /// <summary>Exactly one of <paramref name="id"/> and <paramref name="name"/>, as a tag (not an actor tag). A name
    /// matches a tag's name, or a subtag's "Parent › Name" or "Parent##Name", ignoring case. With
    /// <paramref name="approvedOnly"/>, a tag still awaiting review is refused. No tag is ever created. The name's
    /// argument is tagName in every tool that has one.</summary>
    public static async Task<ApiOutcome<TagListItem>> ResolveTagAsync(int? id, string? name, bool approvedOnly, ITagService tags, CancellationToken ct)
    {
        var hasName = !string.IsNullOrWhiteSpace(name);
        if (CheckOneSent(id is not null, hasName, "tagId", "tagName") is { } problem)
        {
            return problem;
        }

        TagListItem? tag;
        if (id is { } tagId)
        {
            tag = await tags.GetTagItemAsync(tagId, ct);
            if (tag is null)
            {
                return await CheckNoActorTagAsync([tagId], tags, ct) ?? ApiError.TagNotFound(tagId);
            }
        }
        else
        {
            var trimmed = name!.Trim();
            tag = FindByName(await tags.GetTagsAsync(LastSegment(trimmed), TagSortOrder.NameAsc, ct), trimmed);
            if (tag is null)
            {
                return ApiError.NotFound($"No tag is named \"{trimmed}\". list_tags shows the tags; a tag is never created from here.");
            }
        }

        if (approvedOnly && tag.NeedsReview)
        {
            return AwaitingReview(tag.ParentTagName, tag.Name);
        }
        return ApiOutcome.Ok(tag);
    }

    /// <summary>The ids a list's actor and tag filters name, each given by id or by name (not both), or left out. A
    /// blank name counts as left out. An id is passed on unchecked: only a name is looked up. The list then checks the id, see
    /// <see cref="UnknownIdIsNotFound"/>.</summary>
    public static async Task<ApiOutcome<ResolvedFilter>> ResolveFilterAsync(int? actorId, string? actorName, int? tagId, string? tagName, IActorService actors, ITagService tags, CancellationToken ct)
    {
        string? actorNote = null;
        if (!string.IsNullOrWhiteSpace(actorName))
        {
            var actor = await ResolveActorAsync(actorId, actorName, "actorName", actors, ct);
            if (!actor.IsSuccess) return actor.Error;
            actorId = actor.Value.Id;
            actorNote = ActorNote(actorName, actor.Value);
        }
        if (!string.IsNullOrWhiteSpace(tagName))
        {
            var tag = await ResolveTagAsync(tagId, tagName, approvedOnly: false, tags, ct);
            if (!tag.IsSuccess)
            {
                // The filters take an actor tag too, but only by id.
                return tag.Error.Kind == ApiErrorKind.NotFound
                    ? ApiError.NotFound($"No tag is named \"{tagName.Trim()}\". list_tags shows the tags. An actor tag is filtered by its id: pass the id list_actor_tags gives as tagId.")
                    : tag.Error;
            }
            tagId = tag.Value.Id;
        }
        return ApiOutcome.Ok(new ResolvedFilter(actorId, tagId, actorNote));
    }

    /// <summary>A list's outcome, where an id in a filter that nothing has is not found, as everywhere else in the tools. The
    /// operations shared with REST say that the field is invalid, which stays when another argument is wrong too.</summary>
    public static ApiOutcome<T> UnknownIdIsNotFound<T>(ApiOutcome<T> outcome) =>
        outcome.Error is { Kind: ApiErrorKind.Invalid, FieldErrors: { Count: > 0 } fields } error && fields.Keys.All(IdFilters.Contains)
            ? ApiError.NotFound(error.Message)
            : outcome;

    // All that can be wrong with one of them in a list is that nothing has the id.
    private static readonly HashSet<string> IdFilters = ["movieId", "actorId", "tagId"];

    /// <summary>The error for a studio or genre of list_movies that no movie in the library has, whatever else is filtered,
    /// with the closest names there are; else null. A blank one counts as left out. Whether a movie has it is the filter's own
    /// answer, as it takes more genres than list_filter_options lists.</summary>
    public static async Task<ApiError?> CheckFilterNamesAsync(string? studio, string? genre, IMovieGridQueryService grid, CancellationToken ct)
    {
        var problems = new List<string>();
        if (studio.TrimToNull() is { } studioName && await grid.CountAsync(new MovieGridFilter(Studios: [studioName]), ct) == 0)
        {
            Add("studio", studioName, await ApiMovieOperations.GetStudioValuesAsync(null, grid, ct));
        }
        if (genre.TrimToNull() is { } genreName && await grid.CountAsync(new MovieGridFilter(Genres: [genreName]), ct) == 0)
        {
            Add("genre", genreName, await grid.GetGenreValuesAsync(null, ct));
        }
        return problems.Count > 0 ? ApiError.NotFound(string.Join(" ", problems)) : null;

        void Add(string kind, string name, IEnumerable<MovieFilterValue> values)
        {
            problems.Add($"No movie has the {kind} \"{McpSummary.Name(name)}\".{CloseNames(name, values.Select(v => v.Value))} list_filter_options lists the {kind}s.");
        }
    }

    /// <summary>What the summary of an empty browse_catalog page says about a studio or genre that its filter finds nothing for,
    /// with the closest names there are; null when only all the filters together found nothing. A studio with only a Japanese
    /// name is in the catalog, but the filter doesn't know it, so the sentence is about the filter.</summary>
    public static async Task<string?> CatalogNamesNoteAsync(string? studio, string? genre, IR18DevReleaseBrowseService browse, CancellationToken ct)
    {
        var notes = new List<string>();
        if (studio.TrimToNull() is { } studioName)
        {
            // As the filters compare them: a studio in any case, a genre only as it is spelled.
            Check("studio", studioName, await browse.GetStudiosAsync(ct), StringComparer.OrdinalIgnoreCase);
        }
        if (genre.TrimToNull() is { } genreName)
        {
            Check("genre", genreName, [.. (await browse.GetFilterOptionsAsync(ct)).Categories.Select(c => c.Name)], StringComparer.Ordinal);
        }
        return notes.Count > 0 ? string.Join(" ", notes) : null;

        void Check(string kind, string name, IReadOnlyList<string> names, StringComparer comparer)
        {
            if (!names.Contains(name, comparer)) notes.Add(FilterFindsNothing(kind, name, names));
        }
    }

    /// <summary>The same for an empty list_discovery_candidates page. The studio is its only filter, so it is what finds
    /// nothing.</summary>
    public static async Task<string?> CandidateStudioNoteAsync(string? studio, IMovieDiscoveryService discovery, CancellationToken ct) =>
        studio.TrimToNull() is { } name ? FilterFindsNothing("studio", name, await discovery.GetCandidateStudiosAsync(ct)) : null;

    private static string FilterFindsNothing(string kind, string name, IEnumerable<string> names) =>
        $"The {kind} filter finds nothing for \"{McpSummary.Name(name)}\".{CloseNames(name, names)}";

    /// <summary>The sentence, after a space, that lists which of <paramref name="names"/> are close to the name, or nothing.</summary>
    private static string CloseNames(string name, IEnumerable<string> names)
    {
        var close = McpCloseNames.Find(name, names);
        return close.Count > 0 ? $" Close names: {string.Join(", ", close.Select(c => $"\"{McpSummary.Name(c)}\""))}." : "";
    }

    /// <summary>The error for an either/or pair of which neither or both were sent, else null. The caller counts a
    /// blank text as not sent.</summary>
    private static ApiError? CheckOneSent(bool idSent, bool otherSent, string id, string other) => (idSent, otherSent) switch
    {
        (false, false) => ApiError.Invalid("", $"Send {id} or {other}."),
        (true, true) => ApiError.Invalid("", $"Send either {id} or {other}, not both."),
        _ => null,
    };

    /// <summary>Why the tag can't be put on a movie (no such tag, an actor tag, or one awaiting review), else null. As
    /// <see cref="ResolveTagAsync"/> by id with approvedOnly, without counting the tag's movies and scenes.</summary>
    public static async Task<ApiError?> CheckApprovedTagAsync(int id, ITagService tags, CancellationToken ct)
    {
        var tag = await tags.GetByIdAsync(id, ct);
        if (tag is null)
        {
            return ApiError.TagNotFound(id);
        }
        if (tag.IsActorTag)
        {
            return IsActorTag(tag);
        }
        return tag.NeedsReview ? AwaitingReview(tag.ParentTag?.Name, tag.Name) : null;
    }

    /// <summary>The refusal when one of <paramref name="ids"/> is an actor tag's, which the tools that change movie tags
    /// don't take, else null (also for an id no tag has). Every such tool calls it before it changes anything: the shared
    /// operations say of an actor tag that it doesn't exist, or ignore it.</summary>
    public static async Task<ApiError?> CheckNoActorTagAsync(IReadOnlyCollection<int> ids, ITagService tags, CancellationToken ct)
    {
        // In parts, since not every tool limits the number of ids.
        foreach (var part in ids.Distinct().Chunk(ApiTagOperations.MaxBulkTags))
        {
            var others = await tags.GetUnknownActorTagIdsAsync(part, ct);
            foreach (var id in part.Except(others))
            {
                if (await tags.GetByIdAsync(id, ct) is { IsActorTag: true } tag)
                {
                    return IsActorTag(tag);
                }
            }
        }
        return null;
    }

    /// <summary>The refusal of an actor tag by a tool that changes movie tags.</summary>
    public static ApiError IsActorTag(Tag tag) =>
        ApiError.UnprocessableWithNames($"{tag.Id} is an actor tag ({tag.Name}); these tools only change movie tags.");

    private static ApiError AwaitingReview(string? parentName, string name) =>
        ApiError.UnprocessableWithNames($"The tag \"{TagLabel.Format(parentName, name)}\" is awaiting review. Approve it first (approve_tags), or use an approved tag.");

    /// <summary>The tag <paramref name="name"/> names among <paramref name="candidates"/>: by its name, else as a
    /// subtag's label ("Parent › Name" or "Parent##Name"), ignoring case.</summary>
    public static TagListItem? FindByName(IEnumerable<TagListItem> candidates, string name)
    {
        var list = candidates.ToList();
        return list.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase))
            ?? list.FirstOrDefault(t => t.ParentTagName is { } parent
                && (string.Equals(TagLabel.Format(parent, t.Name), name, StringComparison.OrdinalIgnoreCase)
                    || string.Equals($"{parent}{Tag.HierarchyDelimiter}{t.Name}", name, StringComparison.OrdinalIgnoreCase)));
    }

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

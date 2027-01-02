using System.Text.Json;
using Javbuddy.Services.Tags;

namespace Javbuddy.Services.Api;

/// <summary>The library's tags and the rules for them: the operations behind the REST tag routes and the MCP tag tools.
/// An unknown tag, or an actor tag (which /tags doesn't list), is <see cref="ApiErrorKind.NotFound"/>; a name another tag
/// has is <see cref="ApiErrorKind.Conflict"/> naming that tag (<c>tagId</c>), and a service that refuses
/// <see cref="ApiErrorKind.Unprocessable"/> with its reason.</summary>
public static class ApiTagOperations
{
    /// <summary>The most tags POST /tags/bulk takes.</summary>
    public const int MaxBulkTags = 500;

    public const bool CreateReplacementRuleByDefault = false;
    public const string DefaultSort = "name";

    /// <summary>The Tags page's sorts.</summary>
    public static readonly IReadOnlyDictionary<string, TagSortOrder> Sorts = new Dictionary<string, TagSortOrder>(StringComparer.OrdinalIgnoreCase)
    {
        ["name"] = TagSortOrder.NameAsc,
        ["mostUsed"] = TagSortOrder.UsageDesc,
        ["leastUsed"] = TagSortOrder.UsageAsc,
        ["newest"] = TagSortOrder.DateAddedDesc,
    };

    /// <summary>One page of the tags (not actor tags) whose name or parent's holds <paramref name="q"/>, in the given
    /// sort (default name): only those awaiting review (<paramref name="needsReview"/> true), only the others (false), or
    /// all (null).</summary>
    public static Task<ApiOutcome<Page<TagItem>>> ListAsync(string? q, bool? needsReview, string? sort, int? skip, int? take, ITagService tags, CancellationToken ct) =>
        PageAsync(sort, skip, take, order => tags.GetTagsAsync(Search(q), order, needsReview, ct), ApiMappers.ToTagItem);

    /// <summary>One page of the actor tags, searched and sorted as <see cref="ListAsync"/> does the others.</summary>
    public static Task<ApiOutcome<Page<ActorTagItem>>> ListActorTagsAsync(string? q, string? sort, int? skip, int? take, IActorTagService actorTags, CancellationToken ct) =>
        PageAsync(
            sort,
            skip,
            take,
            async order => TagListView.Sort((await actorTags.GetCountedActorTagsAsync(Search(q), ct)).Select(t => t.ToTagListItem()), order),
            ApiMappers.ToActorTagItem);

    private static string? Search(string? q) => string.IsNullOrWhiteSpace(q) ? null : q.Trim();

    private static async Task<ApiOutcome<Page<T>>> PageAsync<T>(string? sort, int? skip, int? take, Func<TagSortOrder, Task<IReadOnlyList<TagListItem>>> load, Func<TagListItem, T> map)
    {
        ApiPaging.TryResolve(skip, take, out var resolvedSkip, out var resolvedTake, out var errors);
        var sortName = string.IsNullOrWhiteSpace(sort) ? DefaultSort : sort.Trim();
        if (!Sorts.TryGetValue(sortName, out var order))
        {
            errors["sort"] = [$"sort must be one of {string.Join(", ", Sorts.Keys)}."];
        }
        if (errors.Count > 0)
        {
            return ApiError.Invalid(errors);
        }
        var list = await load(order);
        return ApiOutcome.Ok(new Page<T>(
            [.. list.Skip(resolvedSkip).Take(resolvedTake).Select(map)],
            list.Count,
            resolvedSkip,
            resolvedTake));
    }

    /// <summary>The service's refusal: a conflict naming the tag that has the name (<c>tagId</c>), else its
    /// reason.</summary>
    public static ApiError Refused(TagOperationResult result) =>
        result.DuplicateOfId is { } existingId
            ? ApiError.Conflict(result.ErrorMessage ?? "Another tag has that name.", new Dictionary<string, object?> { ["tagId"] = existingId })
            : ApiError.UnprocessableWithNames(result.ErrorMessage);

    /// <summary>The tag as the API answers it.</summary>
    public static async Task<ApiOutcome<TagItem>> GetItemAsync(int id, ITagService tags, CancellationToken ct) =>
        await tags.GetTagItemAsync(id, ct) is { } item ? ApiOutcome.Ok(ApiMappers.ToTagItem(item)) : ApiError.TagNotFound(id);

    /// <summary>Adds an approved tag; with <paramref name="parentTagId"/>, as a subtag of that approved top-level
    /// tag. A parent id that names no tag /tags lists is not found; an unapproved parent or a subtag is refused. The tag,
    /// with <see cref="TagItem.IgnoreLifted"/> and <see cref="TagItem.Warning"/>.</summary>
    public static async Task<ApiOutcome<TagItem>> CreateAsync(string? name, int? parentTagId, ITagService tags, CancellationToken ct)
    {
        if (ApiMappers.ValidateTagName(name) is { } nameError)
        {
            return ApiError.Invalid("name", nameError);
        }
        if (parentTagId is { } parentId && await tags.GetTagItemAsync(parentId, ct) is null)
        {
            return ApiError.TagNotFound(parentId);
        }
        var result = await tags.CreateTagAsync(name!, parentTagId, ct);
        if (!result.Success || result.Tag is not { } tag)
        {
            return Refused(result);
        }
        return await tags.GetTagItemAsync(tag.Id, ct) is { } item
            ? ApiOutcome.Ok(ApiMappers.ToTagItem(item) with { IgnoreLifted = result.IgnoreLifted ? true : null, Warning = result.Warning })
            : ApiError.TagNotFound(tag.Id);
    }

    /// <summary>Applies a PATCH /tags/{id} body (<see cref="TagPatch"/>) to <paramref name="current"/>, which the caller
    /// has already found: only the parts sent change. An unknown parent id is not found, and nothing changes.</summary>
    public static async Task<ApiOutcome<TagItem>> PatchAsync(TagListItem current, JsonElement body, ITagService tags, CancellationToken ct)
    {
        if (!ApiMappers.TryReadTagPatch(body, current.Name, out var edit, out var errors))
        {
            return ApiError.Invalid(errors);
        }

        if (edit.SetParent && edit.ParentTagId is { } parentId && parentId != current.ParentTagId
            && await tags.GetTagItemAsync(parentId, ct) is null)
        {
            return ApiError.TagNotFound(parentId);
        }

        // The parent first: a refused parent then leaves the name alone too. A part that changes nothing isn't sent,
        // so an unchanged name doesn't approve the tag and an unchanged parent doesn't resync genres.
        if (edit.SetParent && edit.ParentTagId != current.ParentTagId
            && await tags.SetParentAsync(current.Id, edit.ParentTagId, ct) is { Success: false } parentRefused)
        {
            return Refused(parentRefused);
        }
        if (edit.SetName && !string.Equals(edit.Name, current.Name, StringComparison.Ordinal)
            && await tags.RenameAsync(current.Id, edit.Name!, ct) is { Success: false } renameRefused)
        {
            return Refused(renameRefused);
        }
        return await GetItemAsync(current.Id, tags, ct);
    }

    /// <summary>Approves a tag metadata added. The tag afterwards.</summary>
    public static async Task<ApiOutcome<TagItem>> ApproveAsync(int id, ITagService tags, CancellationToken ct)
    {
        if (await tags.GetTagItemAsync(id, ct) is null)
        {
            return ApiError.TagNotFound(id);
        }
        var result = await tags.ApproveAsync(id, ct);
        return result.Success ? await GetItemAsync(id, tags, ct) : Refused(result);
    }

    /// <summary>Deletes the tag, as Delete on the Tags page does: it comes off every movie and scene, whose genres are
    /// updated in Javbuddy (no .nfo is rewritten). A tag with subtags is refused. What it came off, and its label for a
    /// summary.</summary>
    public static async Task<ApiOutcome<(string Label, TagTakenOffItem Tag)>> DeleteAsync(int id, ITagService tags, CancellationToken ct)
    {
        if (await tags.GetTagItemAsync(id, ct) is not { } item)
        {
            return ApiError.TagNotFound(id);
        }
        var result = await tags.DeleteAsync(id, ct);
        return result.Success
            ? ApiOutcome.Ok((ApiMappers.ToTagItem(item).Label, ApiMappers.ToTagTakenOffItem(result.TakenOff!.Tags[0])))
            : Refused(result);
    }

    /// <summary>Ignores the tag, as Ignore on the Tags page does: it's deleted from every movie and scene, and metadata
    /// naming it no longer adds it. A tag with subtags is refused. What it came off.</summary>
    public static async Task<ApiOutcome<TagTakenOffItem>> IgnoreAsync(int id, ITagService tags, CancellationToken ct)
    {
        if (await tags.GetTagItemAsync(id, ct) is null)
        {
            return ApiError.TagNotFound(id);
        }
        var result = await tags.IgnoreAsync(id, ct);
        return result.Success ? ApiOutcome.Ok(ApiMappers.ToTagTakenOffItem(result.TakenOff!.Tags[0])) : Refused(result);
    }

    /// <summary>Merges tag <paramref name="id"/> into <paramref name="targetTagId"/>, as the Merge dialog does: its
    /// movies and scenes get the target instead, its subtags move to the target, and it's deleted.
    /// <paramref name="createReplacementRule"/> also makes metadata naming it add the target from now on. Merging a tag
    /// into itself is refused. The target afterwards, with what the merged tag was on.</summary>
    public static async Task<ApiOutcome<TagMergeResult>> MergeAsync(int id, int? targetTagId, bool createReplacementRule, ITagService tags, CancellationToken ct)
    {
        if (targetTagId is not { } targetId)
        {
            return ApiError.Invalid("targetTagId", "targetTagId is required.");
        }
        if (await tags.GetTagItemAsync(id, ct) is null)
        {
            return ApiError.TagNotFound(id);
        }
        if (await tags.GetTagItemAsync(targetId, ct) is null)
        {
            return ApiError.TagNotFound(targetId);
        }
        var result = await tags.MergeAsync(id, targetId, createReplacementRule, ct);
        if (!result.Success) return Refused(result);
        var target = await GetItemAsync(targetId, tags, ct);
        return target.IsSuccess ? ApiOutcome.Ok(ApiMappers.ToTagMergeResult(target.Value, result.TakenOff!.Tags[0])) : target.Error;
    }

    /// <summary>POST /tags/bulk: approves, ignores or merges up to <paramref name="maxTags"/> tags at once.</summary>
    public static async Task<ApiOutcome<TagBulkResult>> BulkAsync(TagBulkRequest? request, int maxTags, ITagService tags, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        ValidateTagIds(request?.TagIds, maxTags, errors);
        if (request?.Action is not { } action || !Enum.IsDefined(action))
        {
            errors["action"] = ["action must be approve, ignore or merge."];
        }
        else if (action == TagBulkAction.Merge && request.TargetTagId is null)
        {
            errors["targetTagId"] = ["targetTagId is required to merge."];
        }
        if (errors.Count > 0)
        {
            return ApiError.Invalid(errors);
        }
        return request!.Action switch
        {
            TagBulkAction.Ignore => WithoutTotals(await IgnoreManyAsync(request.TagIds, maxTags, tags, ct)),
            TagBulkAction.Merge => WithoutTotals(await MergeManyAsync(request.TagIds, request.TargetTagId, request.CreateReplacementRule ?? CreateReplacementRuleByDefault, maxTags, tags, ct)),
            _ => await ApproveManyAsync(request.TagIds, maxTags, tags, ct),
        };

        static ApiOutcome<TagBulkResult> WithoutTotals(ApiOutcome<(TagBulkResult Result, TagsTakenOff TakenOff)> outcome) =>
            outcome.IsSuccess ? ApiOutcome.Ok(outcome.Value.Result) : outcome.Error;
    }

    /// <summary>Approves up to <paramref name="maxTags"/> tags at once (repeated ids count once): how many were
    /// awaiting review and are approved now. Every id must name a tag /tags lists, or nothing is approved.</summary>
    public static async Task<ApiOutcome<TagBulkResult>> ApproveManyAsync(IReadOnlyList<int>? tagIds, int maxTags, ITagService tags, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        ValidateTagIds(tagIds, maxTags, errors);
        if (errors.Count > 0)
        {
            return ApiError.Invalid(errors);
        }
        var ids = tagIds!.Distinct().ToList();
        if (await FirstUnknownAsync(ids, tags, ct) is { } unknown)
        {
            return ApiError.TagNotFound(unknown);
        }
        var updated = await tags.ApproveManyAsync(ids, ct);
        return ApiOutcome.Ok(new TagBulkResult(TagBulkAction.Approve, updated));
    }

    /// <summary>Ignores up to <paramref name="maxTags"/> tags at once (repeated ids count once), as the Tags page's bulk
    /// Ignore does: how many were ignored. A tag with subtags is skipped: it isn't counted, and is listed with the reason.
    /// Every id must name a tag /tags lists, or nothing is ignored. <c>TakenOff</c> has the totals, for a summary.</summary>
    public static async Task<ApiOutcome<(TagBulkResult Result, TagsTakenOff TakenOff)>> IgnoreManyAsync(IReadOnlyList<int>? tagIds, int maxTags, ITagService tags, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        ValidateTagIds(tagIds, maxTags, errors);
        if (errors.Count > 0)
        {
            return ApiError.Invalid(errors);
        }
        var ids = tagIds!.Distinct().ToList();
        if (await FirstUnknownAsync(ids, tags, ct) is { } unknown)
        {
            return ApiError.TagNotFound(unknown);
        }
        var ignored = await tags.IgnoreManyAsync(ids, ct);
        return ApiOutcome.Ok((
            new TagBulkResult(
                TagBulkAction.Ignore,
                ignored.Ignored,
                Skipped: [.. ignored.Skipped.Select(s => new TagBulkSkipped(s.Id, s.Reason))],
                Tags: [.. ignored.TakenOff.Tags.Select(ApiMappers.ToTagTakenOffItem)]),
            ignored.TakenOff));
    }

    /// <summary>Merges up to <paramref name="maxTags"/> tags into <paramref name="targetTagId"/> at once (repeated ids
    /// count once), as the Merge dialog does for several: how many were merged. The target among them is skipped, since
    /// a tag isn't merged into itself; when it's the only one, the merge is refused. Every id must name a tag /tags
    /// lists, or nothing is merged. <c>TakenOff</c> has the totals, for a summary.</summary>
    public static async Task<ApiOutcome<(TagBulkResult Result, TagsTakenOff TakenOff)>> MergeManyAsync(IReadOnlyList<int>? tagIds, int? targetTagId, bool createReplacementRule, int maxTags, ITagService tags, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        ValidateTagIds(tagIds, maxTags, errors);
        if (targetTagId is null)
        {
            errors["targetTagId"] = ["targetTagId is required to merge."];
        }
        if (errors.Count > 0)
        {
            return ApiError.Invalid(errors);
        }
        var targetId = targetTagId!.Value;
        if (await tags.GetTagItemAsync(targetId, ct) is null)
        {
            return ApiError.TagNotFound(targetId);
        }
        var sourceIds = tagIds!.Where(id => id != targetId).Distinct().ToList();
        if (await FirstUnknownAsync(sourceIds, tags, ct) is { } unknown)
        {
            return ApiError.TagNotFound(unknown);
        }
        var result = await tags.MergeManyAsync(sourceIds, targetId, createReplacementRule, ct);
        if (!result.Success) return Refused(result);
        var takenOff = result.TakenOff!;
        return ApiOutcome.Ok((
            new TagBulkResult(TagBulkAction.Merge, sourceIds.Count, targetId, Tags: [.. takenOff.Tags.Select(ApiMappers.ToMergedTagItem)]),
            takenOff));
    }

    /// <summary>The first of <paramref name="ids"/> that names no tag /tags lists (none, or an actor tag), or
    /// null.</summary>
    private static async Task<int?> FirstUnknownAsync(IReadOnlyList<int> ids, ITagService tags, CancellationToken ct)
    {
        if (ids.Count == 0) return null;
        var known = (await tags.GetTagsAsync(ct: ct)).Select(t => t.Id).ToHashSet();
        return ids.Where(id => !known.Contains(id)).Select(id => (int?)id).FirstOrDefault();
    }

    /// <summary>One page of the tag rules (<see cref="ITagRuleService.GetRulesPageAsync"/>), of one
    /// <paramref name="kind"/> or, without it, of both.</summary>
    public static async Task<ApiOutcome<Page<TagRuleItem>>> ListRulesAsync(string? kind, string? q, int? skip, int? take, ITagRuleService rules, CancellationToken ct)
    {
        ApiPaging.TryResolve(skip, take, out var resolvedSkip, out var resolvedTake, out var errors);
        var filter = TagRuleFilter.All;
        if (!string.IsNullOrWhiteSpace(kind))
        {
            if (ApiEnum.TryParse(kind, out TagRuleKind known))
            {
                filter = known == TagRuleKind.Ignored ? TagRuleFilter.Ignored : TagRuleFilter.Replacement;
            }
            else
            {
                errors["kind"] = [$"kind must be {string.Join(" or ", ApiEnum.Names<TagRuleKind>())}."];
            }
        }
        if (errors.Count > 0)
        {
            return ApiError.Invalid(errors);
        }
        var page = await rules.GetRulesPageAsync(filter, Search(q), resolvedSkip, resolvedTake, ct);
        return ApiOutcome.Ok(new Page<TagRuleItem>([.. page.Rules.Select(ApiMappers.ToTagRuleItem)], page.TotalCount, resolvedSkip, resolvedTake));
    }

    /// <summary><see cref="RemoveRuleAsync(TagRuleKind, int, ITagRuleService, CancellationToken)"/> of the kind named
    /// <paramref name="kind"/>, spelled exactly; any other name is not found.</summary>
    public static async Task<ApiOutcome<TagRuleItem>> RemoveRuleAsync(string kind, int ruleId, ITagRuleService rules, CancellationToken ct) =>
        ApiEnum.TryParseExact(kind, out TagRuleKind known)
            ? await RemoveRuleAsync(known, ruleId, rules, ct)
            : ApiError.NotFound($"No kind of tag rule has the name \"{kind}\". The kinds are {string.Join(" and ", ApiEnum.Names<TagRuleKind>())}.");

    /// <summary>Removes the rule, which changes no tag and no movie: only metadata read from then on goes without it. An id the
    /// kind doesn't have, or no longer, is not found. The rule that was removed.</summary>
    public static async Task<ApiOutcome<TagRuleItem>> RemoveRuleAsync(TagRuleKind kind, int ruleId, ITagRuleService rules, CancellationToken ct)
    {
        var removed = kind == TagRuleKind.Ignored
            ? await rules.RemoveIgnoredTagAsync(ruleId, ct)
            : await rules.DeleteReplacementRuleAsync(ruleId, ct);
        return removed is not null
            ? ApiOutcome.Ok(ApiMappers.ToTagRuleItem(removed))
            : ApiError.NotFound($"No rule of the kind \"{ApiEnum.Name(kind)}\" has the id {ruleId}. Each kind has its own ids.");
    }

    /// <summary>Adds an error unless <paramref name="tagIds"/> holds 1 to <paramref name="maxTags"/> ids.</summary>
    public static void ValidateTagIds(IReadOnlyList<int>? tagIds, int maxTags, Dictionary<string, string[]> errors)
    {
        if (tagIds is not { Count: > 0 } || tagIds.Count > maxTags)
        {
            errors["tagIds"] = [$"tagIds must hold between 1 and {maxTags} ids."];
        }
    }
}

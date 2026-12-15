using Javbuddy.Services.Tags;

namespace Javbuddy.Services.Api;

/// <summary>The library's tags: the operations behind the REST tag routes and the MCP tag tools.</summary>
public static class ApiTagOperations
{
    /// <summary>The Tags page's sorts.</summary>
    public static readonly IReadOnlyDictionary<string, TagSortOrder> Sorts = new Dictionary<string, TagSortOrder>(StringComparer.Ordinal)
    {
        ["name"] = TagSortOrder.NameAsc,
        ["most-used"] = TagSortOrder.UsageDesc,
        ["least-used"] = TagSortOrder.UsageAsc,
        ["newest"] = TagSortOrder.DateAddedDesc,
    };

    /// <summary>Every tag (not actor tags) whose name or parent's holds <paramref name="q"/>, in the given sort (default
    /// name).</summary>
    public static async Task<ApiOutcome<List<TagItem>>> ListAsync(string? q, string? sort, ITagService tags, CancellationToken ct)
    {
        var sortName = string.IsNullOrWhiteSpace(sort) ? "name" : sort.Trim().ToLowerInvariant();
        if (!Sorts.TryGetValue(sortName, out var order))
        {
            return ApiError.Invalid("sort", $"sort must be one of {string.Join(", ", Sorts.Keys)}.");
        }
        var list = await tags.GetTagsAsync(string.IsNullOrWhiteSpace(q) ? null : q.Trim(), order, ct);
        return ApiOutcome.Ok(list.Select(ApiMappers.ToTagItem).ToList());
    }

    /// <summary>Approves up to <paramref name="maxTags"/> tags at once (repeated ids count once): how many were
    /// approved.</summary>
    public static async Task<ApiOutcome<TagBulkResult>> ApproveManyAsync(IReadOnlyList<int>? tagIds, int maxTags, ITagService tags, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        ValidateTagIds(tagIds, maxTags, errors);
        if (errors.Count > 0)
        {
            return ApiError.Invalid(errors);
        }
        var updated = await tags.ApproveManyAsync([.. tagIds!.Distinct()], ct);
        return ApiOutcome.Ok(new TagBulkResult(TagBulkAction.Approve, updated));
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

namespace Javbuddy.Services.Tags;

/// <summary>The Tags page's search, review filter and sort over the tag catalog it already holds, so
/// typing or changing the order never goes back to the database. <see cref="ITagService.GetTagsAsync(string?, TagSortOrder, CancellationToken)"/>
/// sorts through the same <see cref="Sort"/>, so the two orders can't drift apart.</summary>
public static class TagListView
{
    /// <summary>The tags whose name, or whose parent's name, contains the search text (case-insensitive;
    /// a blank search keeps all), optionally only those awaiting review, in the chosen order.</summary>
    public static List<TagListItem> Apply(IEnumerable<TagListItem> catalog, string? search, TagSortOrder sort, bool needsReviewOnly = false)
    {
        var matches = catalog;
        if (needsReviewOnly)
        {
            matches = matches.Where(t => t.NeedsReview);
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            matches = matches.Where(t => t.Name.Contains(term, StringComparison.OrdinalIgnoreCase)
                || (t.ParentTagName?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false));
        }

        return Sort(matches, sort);
    }

    public static List<TagListItem> Sort(IEnumerable<TagListItem> tags, TagSortOrder sort) => sort switch
    {
        TagSortOrder.UsageDesc => [.. tags.OrderByDescending(t => t.MovieCount).ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ThenBy(t => t.Id)],
        TagSortOrder.UsageAsc => [.. tags.OrderBy(t => t.MovieCount).ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ThenBy(t => t.Id)],
        TagSortOrder.DateAddedDesc => [.. tags.OrderByDescending(t => t.CreatedAt).ThenBy(t => t.Id)],
        _ => [.. tags.OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ThenBy(t => t.Id)]
    };
}

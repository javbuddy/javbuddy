using Javbuddy.Services.Torrents.SortQueue;

namespace Javbuddy.Components.Pages.ActivityQueueSections;

/// <summary>Which groups of the Queue page are folded, kept per browser in a cookie. By name, so that a new group in between
/// doesn't fold another one.</summary>
public sealed record QueueViewState(List<string>? Folded)
{
    public const string CookieName = "activity-queue-view";

    public static QueueViewState Of(IEnumerable<SortQueueGroup> folded) => new([.. folded.Order().Select(g => g.ToString())]);

    public HashSet<SortQueueGroup> ToGroups() =>
        [.. Enum.GetValues<SortQueueGroup>().Where(g => Folded?.Contains(g.ToString()) == true)];
}

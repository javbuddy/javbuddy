namespace Javbuddy.Components.Pages.SystemStatisticsSections;

/// <summary>Tells the Statistics page when a tab it opened has something to show.</summary>
public sealed class TabLoad
{
    private readonly TaskCompletionSource loaded = new();

    /// <summary>Completes once the tab has loaded, or failed to.</summary>
    public Task Loaded => loaded.Task;

    public void SetLoaded() => loaded.TrySetResult();
}

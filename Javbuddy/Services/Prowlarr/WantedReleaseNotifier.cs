using Javbuddy.Services.Infrastructure;

namespace Javbuddy.Services.Prowlarr;

/// <summary>Tells the sidebar and Missing in every open tab that the releases found for wanted movies changed, or
/// that the search for them was turned on or off. Singleton, same shape as MovieChangeNotifier.</summary>
public sealed class WantedReleaseNotifier(ILogger<WantedReleaseNotifier> logger)
{
    /// <summary>Handlers run on whatever thread called NotifyChanged: a component must marshal back onto its own circuit.</summary>
    public event Action? Changed;

    public void NotifyChanged() => SafeEvent.Raise(Changed, logger, "WantedReleaseNotifier.Changed");
}

/// <summary>Whether the search for wanted movies is on (<see cref="IWantedReleaseService.IsEnabledAsync"/>), which the sidebar
/// asks on every navigation in every open tab.</summary>
public sealed class WantedReleaseEnabledCache : EnabledFlagCache;

using Javbuddy.Services.Infrastructure;

namespace Javbuddy.Services.MovieDiscovery;

/// <summary>Whether discovery is on (<see cref="IDiscoverySettingsService.IsAnyEnabledAsync"/>), which the sidebar asks on
/// every navigation in every open tab.</summary>
public sealed class DiscoveryEnabledCache : EnabledFlagCache;

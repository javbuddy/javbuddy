namespace Javbuddy.Tests.TestSupport;

/// <summary>Test classes that change the process's time zone, which every DateTime.ToLocalTime call reads. Parallelization
/// is off, so xUnit runs them on their own after every parallel collection has finished.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class LocalTimeZoneIsolatedCollection
{
    public const string Name = "local time zone (isolated)";
}

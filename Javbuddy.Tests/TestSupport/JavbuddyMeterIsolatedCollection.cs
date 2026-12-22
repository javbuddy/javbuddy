namespace Javbuddy.Tests.TestSupport;

/// <summary>Test classes that scrape the real app's /metrics endpoint and need every Javbuddy series it exposes to
/// come from their own app's JavbuddyMetrics. The app's OpenTelemetry MeterProvider subscribes by meter name, and a
/// MeterListener sees every "Javbuddy" Meter in the process, so it also picks up the instances other test classes
/// create (<c>new JavbuddyMetrics()</c>, or another ApiAppFactory's singleton). The SDK merges instruments with the same
/// name, unit and description into one shared metric stream, and disposing any one of them (a test's <c>using</c>, a
/// fixture's teardown) deactivates that stream for all of them: after the next collect, the app's own recordings land
/// in a stream that is no longer exported, and only a still-live foreign instance's values (its seeded gauges) show up.
/// Parallelization is off, so xUnit runs these classes on their own after every parallel collection has finished, with
/// nothing else able to create or dispose a JavbuddyMetrics mid-scrape.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class JavbuddyMeterIsolatedCollection
{
    public const string Name = "javbuddy meter (isolated)";
}

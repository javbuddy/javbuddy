namespace Javbuddy.Tests.TestSupport;

/// <summary>Test classes that depend on a pooled SQLite connection staying pooled between a close and the next open.
/// <see cref="SqlitePoolCollection"/> can't guarantee that: SqliteConnection.ClearAllPools is process-wide, and
/// classes outside it call it too, e.g. every ApiAppFactory endpoint test class when its fixture is disposed (and
/// the real Program's BackupRestoreApplier on a staged restore). Parallelization is off, so xUnit runs these classes
/// on their own after every parallel collection has finished, with nothing else able to clear the pools.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class SqlitePoolIsolatedCollection
{
    public const string Name = "sqlite connection pools (isolated)";
}

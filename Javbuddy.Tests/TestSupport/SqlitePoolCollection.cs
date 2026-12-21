namespace Javbuddy.Tests.TestSupport;

/// <summary>Test classes that call SqliteConnection.ClearAllPools (directly or via a fixture that does).
/// ClearAllPools is process-wide, so it would drop another test's pooled handle mid-run; R18DevDumpImporter.ImportAsync
/// also fails a second concurrent import outright through its process-wide lock. Either way these classes must not run
/// in parallel. A class that depends on a pooled connection staying pooled belongs in
/// <see cref="SqlitePoolIsolatedCollection"/> instead, since ClearAllPools callers outside this collection exist too.</summary>
[CollectionDefinition(Name)]
public sealed class SqlitePoolCollection
{
    public const string Name = "sqlite connection pools";
}

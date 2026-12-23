using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Monitoring;
using Javbuddy.Services.Tasks;

namespace Javbuddy.Services.Actors;

/// <summary>The notices about the last scan and import on the Import actors page. An import can show several at once, so
/// each is closed on its own.</summary>
[Flags]
public enum ActorImportNotices
{
    None = 0,
    Scan = 1,
    Imported = 2,
    Failures = 4,
    ImageFailures = 8,
    Import = Imported | Failures | ImageFailures,
}

/// <summary>Runs the Import actors page's library scan and its imports, and keeps their results (the candidates still
/// to review, the last import's outcome) until the next scan, so leaving the page neither stops a job halfway nor
/// loses what it found.</summary>
public sealed class ActorDiscoveryLauncher(
    BackgroundJobRunner jobs, TaskActivityTracker activities, TimeProvider timeProvider, ILogger<ActorDiscoveryLauncher> logger)
    : UserJobLauncher(jobs, activities, timeProvider, logger)
{
    private bool importing;
    private ActorImportNotices dismissed;

    public bool IsScanning => IsRunning && !importing;

    public bool IsImporting => IsRunning && importing;

    /// <summary>The last completed scan's counts. Its own candidate list is emptied, so imported candidates (and their
    /// thumbnails) aren't kept in memory: <see cref="Candidates"/> has what is left of them.</summary>
    public ActorScanResult? ScanResult { get; private set; }

    /// <summary>The scanned candidates not imported yet. Replaced, never changed in place.</summary>
    public IReadOnlyList<DiscoveredActorCandidate> Candidates { get; private set; } = [];

    /// <summary>The last import's outcome, until another job starts.</summary>
    public ActorImportResult? LastImport { get; private set; }

    /// <summary>Everyone imported since the last scan. Replaced, never changed in place.</summary>
    public IReadOnlyList<string> ImportedNames { get; private set; } = [];

    public bool IsDismissed(ActorImportNotices notice) => dismissed.HasFlag(notice);

    /// <summary>Closes a notice until the next scan, or for an import's the next import. What it told about stays.</summary>
    public void Dismiss(ActorImportNotices notice) => Update(() => dismissed |= notice);

    /// <summary>Starts a scan; false when a scan or import is already running.</summary>
    public bool TryScan(ActorDiscoverySource source) => TryStart(
        "Actor scan", "Scan", "Failed to scan local library for actors",
        new TaskProgress(0, null, "Scanning movies"),
        (services, progress, ct) => services.GetRequiredService<IActorDiscoveryService>().ScanAsync(source, progress, ct),
        () =>
        {
            importing = false;
            LastImport = null;
            dismissed = ActorImportNotices.None;
        },
        result =>
        {
            ScanResult = result with { Candidates = [] };
            Candidates = [.. result.Candidates];
            ImportedNames = [];
            return $"Found {result.Candidates.Count} actor{(result.Candidates.Count == 1 ? "" : "s")} to review.";
        });

    /// <summary>Starts importing the candidates; false when there are none or a scan or import is already running.</summary>
    public bool TryImport(IReadOnlyList<DiscoveredActorCandidate> candidates) => candidates.Count > 0 && TryStart(
        "Actor import", "Import", "Failed to import actors",
        new TaskProgress(0, candidates.Count, "Importing actors"),
        (services, progress, ct) => services.GetRequiredService<IActorDiscoveryService>().ImportCandidatesAsync(candidates, progress, ct),
        () =>
        {
            importing = true;
            LastImport = null;
            dismissed &= ~ActorImportNotices.Import;
        },
        result =>
        {
            LastImport = result;
            var done = candidates.Select(c => c.Key).ToHashSet();
            Candidates = [.. Candidates.Where(c => !done.Contains(c.Key))];
            ImportedNames = [.. ImportedNames.Union(result.ImportedNames, StringComparer.OrdinalIgnoreCase)];
            return $"Imported {result.ImportedCount} actor{(result.ImportedCount == 1 ? "" : "s")}.";
        });
}

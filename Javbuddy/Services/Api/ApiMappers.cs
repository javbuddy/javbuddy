using Javbuddy.Models;
using Javbuddy.Services.Monitoring;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Tasks;

namespace Javbuddy.Services.Api;

/// <summary>Entity and view-model → API contract mapping (see ApiContracts.cs). Pure: URLs are built from the
/// request's path base, passed in, so they keep working behind a reverse-proxy sub-path.</summary>
public static partial class ApiMappers
{
    /// <summary>The app version without the source revision the SDK appends to the informational version
    /// ("0.13.2+abc123" → "0.13.2"), else the assembly version.</summary>
    public static string ToVersion(string? informationalVersion, Version? assemblyVersion)
    {
        if (!string.IsNullOrWhiteSpace(informationalVersion))
        {
            var plus = informationalVersion.IndexOf('+', StringComparison.Ordinal);
            return plus < 0 ? informationalVersion : informationalVersion[..plus];
        }
        return assemblyVersion?.ToString(3) ?? "unknown";
    }

    /// <summary>Marks a stored time as UTC. The database keeps UTC times, which come back with an unspecified kind; a
    /// local time is converted.</summary>
    public static DateTime Utc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
    };

    public static DateTime? Utc(DateTime? value) => value is { } v ? Utc(v) : null;

    public static SystemStatus ToSystemStatus(string version, DateTime startedAt, SystemHealthReport report, IEnumerable<SubServiceHealth> integrations) =>
        new(
            version,
            Utc(startedAt),
            new MigrationStatus(report.AppliedMigrations, report.PendingMigrations ?? []),
            report.Messages,
            [.. integrations.Select(i => new IntegrationHealth(i.Name, i.Configured, i.Configured && i.Success, i.Message, i.Url, i.Version))]);

    public static TaskList ToTaskList(ScheduledTaskOverview overview, ApiTaskSlugs slugs) =>
        new([.. overview.Rows.Select(row => ToTaskItem(row, slugs.SlugOf(row.Name)))],
            [.. overview.History.Select(run => ToTaskRun(run, slugs.SlugOf(run.TaskName)))]);

    public static TaskItem ToTaskItem(ScheduledTaskRow row, string slug) => new(
        slug,
        row.Name,
        row.Description,
        (long)row.Interval.TotalSeconds,
        Utc(row.LastExecution),
        row.LastDuration?.TotalSeconds,
        Utc(row.NextExecution),
        ToTaskRunOutcome(row.LastOutcome));

    public static TaskRun ToTaskRun(ScheduledTaskRun run, string slug) => new(
        run.Id,
        slug,
        run.TaskName,
        ToTaskRunStatus(run),
        Utc(run.QueuedAt),
        Utc(run.StartedAt),
        Utc(run.EndedAt),
        run.ProgressCurrent,
        run.ProgressTotal,
        run.ProgressStage,
        RedactPaths(run.ResultSummary),
        RedactPaths(run.ErrorMessage),
        ToTaskRunOutcome(ScheduledTaskOutcomes.Of(run)));

    public static TaskRunStatus ToTaskRunStatus(ScheduledTaskRun run) =>
        run.EndedAt is not null ? (run.Success ? TaskRunStatus.Succeeded : TaskRunStatus.Failed)
        : run.StartedAt is not null ? TaskRunStatus.Running
        : TaskRunStatus.Queued;

    public static TaskRunOutcome? ToTaskRunOutcome(ScheduledTaskOutcome? outcome) => outcome switch
    {
        null => null,
        ScheduledTaskOutcome.Succeeded => TaskRunOutcome.Succeeded,
        ScheduledTaskOutcome.Cancelled => TaskRunOutcome.Cancelled,
        ScheduledTaskOutcome.Interrupted => TaskRunOutcome.Interrupted,
        _ => TaskRunOutcome.Failed,
    };

    public static TaskDetail ToTaskDetail(string slug, string taskName, ScheduledTaskRunState state) => new(
        slug,
        taskName,
        state.Latest is { } latest ? ToTaskRun(latest, slug) : null,
        state.LastCompleted is { } lastCompleted ? ToTaskRun(lastCompleted, slug) : null);

    public static DiskSpaceItem ToDiskSpaceItem(DiskSpaceInfo info) =>
        new(info.Name ?? info.Label ?? "Storage", info.FreeBytes, info.TotalBytes, info.UsedBytes);

    /// <summary>Same rules as the header search box: a movie has a poster once metadata named its source, and an actor
    /// an image once a thumbnail is stored.</summary>
    public static SearchResponse ToSearchResponse(SearchResults results, string pathBase) => new(
        [.. results.Movies.Where(m => !string.IsNullOrWhiteSpace(m.Code)).Select(m => ToSearchMovie(m, pathBase))],
        [.. results.Actors.Select(a => new SearchActor(
            a.Id,
            a.DisplayName,
            a.HasImage ? ActorThumbUrl(pathBase, a.Id) : null,
            ActorWebUrl(pathBase, a.DisplayName)))]);

    private static SearchMovie ToSearchMovie(Movie movie, string pathBase) => new(
        movie.Id,
        movie.Code!,
        movie.MetaTitle ?? movie.Title,
        ToApiMovieStatus(movie.Status),
        movie.IsFavorite,
        string.IsNullOrWhiteSpace(movie.MetaSourceName) ? null : PosterThumbUrl(pathBase, movie.Code!, movie.PosterVersion),
        MovieWebUrl(pathBase, movie.Code!));

    public static string MovieWebUrl(string pathBase, string code) => $"{pathBase}/movies/{Uri.EscapeDataString(code)}";

    // The version makes a changed poster a new URL, as on the Movies grid.
    public static string PosterThumbUrl(string pathBase, string code, string? posterVersion) =>
        $"{pathBase}/image-cache/{Uri.EscapeDataString(code)}/poster/thumb{(posterVersion is null ? "" : $"?v={posterVersion}")}";

    public static string ActorWebUrl(string pathBase, string displayName) => $"{pathBase}/actors/{Uri.EscapeDataString(displayName)}";

    public static string ActorThumbUrl(string pathBase, int actorId) => $"{pathBase}/actor-image/{actorId}/thumb";

    /// <summary>One of an actor photo's images as /actor-photo serves it: thumb, full or original.</summary>
    public static string ActorPhotoUrl(string pathBase, int photoId, string variant) => $"{pathBase}/actor-photo/{photoId}/{variant}";
}

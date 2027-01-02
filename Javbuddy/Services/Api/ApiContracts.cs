using System.ComponentModel;
using System.Text.Json.Serialization;

namespace Javbuddy.Services.Api;

// The public API's response records (/api/v1): its stable contract, built from entities and view models by ApiMappers
// and never an EF entity itself. Properties serialize camelCase (the minimal-API default). Every enum on the wire is
// API-owned (never one of the app's own enums, which ApiMappers maps explicitly) and carries ApiEnumConverter on its
// type: camelCase names ("wanted", "succeeded"), and only the exact name is read. So the API and its OpenAPI schema
// show names while the app's global JSON options (used by Blazor and DeoVR) stay as they are. Dates are UTC and
// serialize as ISO-8601 with a "Z". A request body with a field its record doesn't have is a 400 naming the field. A
// breaking change goes to /api/v2; additive changes stay on v1.
// What a field means is in its record's summary. The MCP tools' output schemas don't show those, so a field whose name
// doesn't explain it also has a [Description]. Keep them few and short: a record's are repeated in every tool that
// returns it.

/// <summary>One page of a list: <c>items</c> from <c>skip</c>, at most <c>take</c> of them, out of <c>total</c>.</summary>
public sealed record Page<T>(IReadOnlyList<T> Items, int Total, int Skip, int Take);

// Not a bare JSON array, which could never gain a field.
/// <summary>A whole list, not paged: <c>items</c>, in order.</summary>
public sealed record ItemList<T>(IReadOnlyList<T> Items);

/// <summary>The body of every route that sets one on/off flag (PUT /movies/{id}/favorite,
/// /review/blacklisted, PUT /actors/{id}/favorite): <c>{"value": true}</c> or <c>false</c>. Leaving it out is a 400.
/// Setting the value a flag already has changes nothing.</summary>
public sealed record FlagRequest([ApiNotNull] bool? Value);

/// <summary>GET /system/status: the running version and since when it runs, the database migrations, the health messages and
/// each integration.</summary>
public sealed record SystemStatus(
    string Version,
    DateTime StartedAt,
    MigrationStatus Migrations,
    IReadOnlyList<string> HealthMessages,
    IReadOnlyList<IntegrationHealth> Integrations);

public sealed record MigrationStatus(int Applied, IReadOnlyList<string> Pending);

/// <summary>One integration's connection test, at most 30 seconds old. <c>healthy</c> is false for one that isn't
/// configured.</summary>
public sealed record IntegrationHealth(string Name, bool Configured, bool Healthy, string Message, string? Url, string? Version);

/// <summary>GET /system/tasks: the tasks System › Tasks shows, and their most recently queued runs.</summary>
public sealed record TaskList(IReadOnlyList<TaskItem> Tasks, IReadOnlyList<TaskRun> History);

/// <summary><c>lastRunAt</c> is when the task's latest finished run ended, however it ended; <c>lastOutcome</c> says
/// how (null when it has never run).</summary>
public sealed record TaskItem(
    string Slug,
    string Name,
    string Description,
    long IntervalSeconds,
    DateTime? LastRunAt,
    double? LastDurationSeconds,
    DateTime NextRunAt,
    TaskRunOutcome? LastOutcome);

[JsonConverter(typeof(ApiEnumConverter<TaskRunStatus>))]
public enum TaskRunStatus
{
    [JsonStringEnumMemberName("queued")] Queued,
    [JsonStringEnumMemberName("running")] Running,
    [JsonStringEnumMemberName("succeeded")] Succeeded,
    [JsonStringEnumMemberName("failed")] Failed,
}

/// <summary>How a finished run ended. <c>status</c> is <c>failed</c> for every outcome but <c>succeeded</c>:
/// <c>cancelled</c> from System › Tasks, <c>interrupted</c> by the app stopping under it.</summary>
[JsonConverter(typeof(ApiEnumConverter<TaskRunOutcome>))]
public enum TaskRunOutcome
{
    [JsonStringEnumMemberName("succeeded")] Succeeded,
    [JsonStringEnumMemberName("failed")] Failed,
    [JsonStringEnumMemberName("cancelled")] Cancelled,
    [JsonStringEnumMemberName("interrupted")] Interrupted,
}

/// <summary><c>outcome</c> is null until the run has ended.</summary>
public sealed record TaskRun(
    int Id,
    string Slug,
    string TaskName,
    [property: Description("failed also when cancelled or interrupted.")] TaskRunStatus Status,
    DateTime QueuedAt,
    DateTime? StartedAt,
    DateTime? EndedAt,
    int? ProgressCurrent,
    int? ProgressTotal,
    string? ProgressStage,
    string? Summary,
    string? Error,
    [property: Description("How the run ended, null until then.")] TaskRunOutcome? Outcome);

/// <summary>GET /system/tasks/{slug}: the task's most recently queued run and its most recently finished one.</summary>
public sealed record TaskDetail(string Slug, string Name, TaskRun? Latest, TaskRun? LastCompleted);

/// <summary>GET /system/diskspace: one location Javbuddy reads or writes ("Data", "Library", "Image Cache", ...), with
/// its drive's space. Only a name, never the server path.</summary>
public sealed record DiskSpaceItem(string Label, long FreeBytes, long TotalBytes, long UsedBytes);

/// <summary>GET /search: the header search's ranked movie and actor matches, at most <c>take</c> of each.
/// <c>movieTotal</c> and <c>actorTotal</c> count all matches.</summary>
public sealed record SearchResponse(
    IReadOnlyList<SearchMovie> Movies,
    IReadOnlyList<SearchActor> Actors,
    int MovieTotal,
    int ActorTotal);

/// <summary><c>webUrl</c> is the movie's Javbuddy page; <c>posterUrl</c> its poster thumbnail, or null when it has no
/// metadata.</summary>
public sealed record SearchMovie(
    int Id,
    string Code,
    string? Title,
    ApiMovieStatus Status,
    bool IsFavorite,
    string? PosterUrl,
    string WebUrl);

/// <summary><c>webUrl</c> is the actor's Javbuddy page; <c>imageUrl</c> their thumbnail, or null when they have
/// none.</summary>
public sealed record SearchActor(int Id, string Name, string? ImageUrl, string WebUrl);

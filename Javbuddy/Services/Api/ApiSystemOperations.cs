using System.Diagnostics;
using System.Reflection;
using Javbuddy.Services.Monitoring;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Tasks;

namespace Javbuddy.Services.Api;

/// <summary>System status, scheduled tasks, the header search and release-name parsing: the operations behind the REST
/// system and search routes and the matching MCP tools.</summary>
public static class ApiSystemOperations
{
    public const int DefaultSearchTake = 10;
    public const int MaxSearchTake = 50;

    public static readonly string Version = ApiMappers.ToVersion(
        typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
        typeof(Program).Assembly.GetName().Version);

    public static readonly DateTime StartedAt = Process.GetCurrentProcess().StartTime.ToUniversalTime();

    /// <summary>Version, start time, migrations and each integration's health, as tested at most
    /// <see cref="SystemStatusCache.Lifetime"/> ago.</summary>
    public static Task<SystemStatus> GetStatusAsync(SystemStatusCache cache, CancellationToken ct) => cache.GetAsync(ct);

    /// <summary>Version, start time, migrations and a live connection test of each integration.</summary>
    public static async Task<SystemStatus> ComputeStatusAsync(ISystemStatusService systemStatus, CancellationToken ct)
    {
        var report = await systemStatus.GetHealthReportAsync(ct);
        var integrations = await systemStatus.GetSubServiceHealthAsync(report.Configured, ct);
        return ApiMappers.ToSystemStatus(Version, StartedAt, report, integrations);
    }

    public static ApiError TaskNotFound(string slug) => ApiError.NotFound($"No task has the slug \"{slug}\".");

    public static async Task<ApiOutcome<TaskDetail>> GetTaskAsync(string slug, ApiTaskSlugs slugs, IScheduledTaskOverviewService overview, CancellationToken ct)
    {
        if (slugs.FindName(slug) is not { } name)
        {
            return TaskNotFound(slug);
        }
        return ApiOutcome.Ok(ApiMappers.ToTaskDetail(slug, name, await overview.GetRunStateAsync(name, ct)));
    }

    /// <summary>Queues a run of the task and answers it once recorded (or, during a database vacuum, at once: the
    /// run is recorded after it, so the answer doesn't show it yet). An unknown slug is not found; a task already
    /// running is a conflict.</summary>
    public static async Task<ApiOutcome<TaskDetail>> RunTaskAsync(string slug, ApiTaskSlugs slugs, ScheduledTaskLauncher launcher, IScheduledTaskOverviewService overview, CancellationToken ct)
    {
        var trimmed = slug?.Trim() ?? "";
        if (slugs.FindName(trimmed) is not { } name)
        {
            return TaskNotFound(slug ?? "");
        }
        if (!await launcher.QueueAndWaitUntilRecordedAsync(name))
        {
            return ApiError.Conflict($"{name} is already running.");
        }
        return ApiOutcome.Ok(ApiMappers.ToTaskDetail(trimmed, name, await overview.GetRunStateAsync(name, ct)));
    }

    /// <summary>The header search's movie and actor matches for <paramref name="q"/>, at most
    /// <paramref name="take"/> of each (1–50, default 10), and how many there are in all.</summary>
    public static async Task<ApiOutcome<SearchResponse>> SearchAsync(string? q, int? take, ISearchService search, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(q))
        {
            errors["q"] = ["q is required."];
        }
        var resolvedTake = take ?? DefaultSearchTake;
        if (resolvedTake is < 1 or > MaxSearchTake)
        {
            errors["take"] = [$"take must be between 1 and {MaxSearchTake}."];
        }
        if (errors.Count > 0)
        {
            return ApiError.Invalid(errors);
        }

        var results = await search.SearchAndCountAsync(q!.Trim(), resolvedTake, ct);
        return ApiOutcome.Ok(ApiMappers.ToSearchResponse(results));
    }

    /// <summary>The release code in a release or file name and its library status, as /movies/status gives it.</summary>
    public static async Task<ApiOutcome<ParseResult>> ParseAsync(string? title, ILibraryCodeStatusService statuses, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return ApiError.Invalid("title", "title is required.");
        }

        var code = CodeNormalization.ExtractMovieCode(title);
        var status = code is null ? null : (await statuses.GetStatusesAsync([code], ct))[0];
        return ApiOutcome.Ok(ApiMappers.ToParseResult(code, status));
    }
}

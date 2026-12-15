using System.Diagnostics;
using System.Reflection;
using Javbuddy.Services.Api;
using Javbuddy.Services.Monitoring;
using Javbuddy.Services.Tasks;

namespace Javbuddy.Startup.Api;

/// <summary><c>/api/v1/system</c>: status, scheduled tasks and disk space.</summary>
public static class SystemApiEndpoints
{
    private static readonly string Version = ApiMappers.ToVersion(
        typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
        typeof(Program).Assembly.GetName().Version);

    private static readonly DateTime StartedAt = Process.GetCurrentProcess().StartTime.ToUniversalTime();

    public static void MapSystemApiEndpoints(this RouteGroupBuilder api)
    {
        var system = api.MapGroup("/system").WithTags("System");

        system.MapGet("/status", GetStatusAsync)
            .WithSummary("Version, start time, migration state and each integration's health")
            .WithDescription("Tests the connection to every configured integration, so it takes as long as the slowest of them.")
            .Produces<SystemStatus>();

        system.MapGet("/tasks", GetTasksAsync)
            .WithSummary("Scheduled tasks with their last and next run, and the most recent runs")
            .Produces<TaskList>();

        system.MapGet("/tasks/{slug}", GetTaskAsync)
            .WithSummary("One task's most recently queued run and its last finished run")
            .Produces<TaskDetail>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        system.MapGet("/diskspace", GetDiskSpaceAsync)
            .WithSummary("Free and total space for the data directory, library roots, image cache and object store")
            .Produces<IReadOnlyList<DiskSpaceItem>>();
    }

    public static async Task<IResult> GetStatusAsync(ISystemStatusService systemStatus, CancellationToken ct)
    {
        var report = await systemStatus.GetHealthReportAsync(ct);
        var integrations = await systemStatus.GetSubServiceHealthAsync(report.Configured, ct);
        return TypedResults.Ok(ApiMappers.ToSystemStatus(Version, StartedAt, report, integrations));
    }

    public static async Task<IResult> GetTasksAsync(IScheduledTaskOverviewService overview, CancellationToken ct) =>
        TypedResults.Ok(ApiMappers.ToTaskList(await overview.GetOverviewAsync(ct)));

    public static async Task<IResult> GetTaskAsync(string slug, ApiTaskSlugs slugs, IScheduledTaskOverviewService overview, CancellationToken ct)
    {
        if (slugs.FindName(slug) is not { } name)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, detail: $"No task has the slug \"{slug}\".");
        }
        return TypedResults.Ok(ApiMappers.ToTaskDetail(name, await overview.GetRunStateAsync(name, ct)));
    }

    public static async Task<IResult> GetDiskSpaceAsync(IDiskSpaceService diskSpace, CancellationToken ct) =>
        TypedResults.Ok((await diskSpace.GetDiskSpaceAsync(ct)).Select(ApiMappers.ToDiskSpaceItem).ToList());
}

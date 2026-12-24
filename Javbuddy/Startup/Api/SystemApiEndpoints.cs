using Javbuddy.Services.Api;
using Javbuddy.Services.Monitoring;
using Javbuddy.Services.Tasks;

namespace Javbuddy.Startup.Api;

/// <summary><c>/api/v1/system</c>: status, scheduled tasks and disk space.</summary>
public static class SystemApiEndpoints
{
    public static void MapSystemApiEndpoints(this RouteGroupBuilder api)
    {
        var system = api.MapGroup("/system").WithTags("System");

        system.MapGet("/status", GetStatusAsync)
            .WithSummary("Version, start time, migration state and each integration's health")
            .WithDescription("Tests the connection to every configured integration, so it takes as long as the slowest of them. The result is reused for 30 seconds: calls within that window get the same answer without testing again.")
            .Produces<SystemStatus>();

        system.MapGet("/tasks", GetTasksAsync)
            .WithSummary("Scheduled tasks with their last and next run, and the most recent runs")
            .Produces<TaskList>();

        system.MapGet("/tasks/{slug}", GetTaskAsync)
            .WithSummary("One task's most recently queued run and its last finished run")
            .Produces<TaskDetail>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        system.MapPost("/tasks/{slug}/run", RunTaskAsync)
            .WithSummary("Run a task now, as System > Tasks' Run now does")
            .WithDescription("Answers 202 once the run is queued, with Location pointing at the task to poll; a task already running is a 409. A run queued during a database vacuum starts, and shows up in the task's runs, once the vacuum is over.")
            .Produces<TaskDetail>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        system.MapGet("/diskspace", GetDiskSpaceAsync)
            .WithSummary("Free and total space for the data directory, library roots, image cache and object store")
            .Produces<IReadOnlyList<DiskSpaceItem>>();
    }

    public static async Task<IResult> GetStatusAsync(SystemStatusCache statusCache, CancellationToken ct) =>
        TypedResults.Ok(await ApiSystemOperations.GetStatusAsync(statusCache, ct));

    public static async Task<IResult> GetTasksAsync(ApiTaskSlugs slugs, IScheduledTaskOverviewService overview, CancellationToken ct) =>
        TypedResults.Ok(ApiMappers.ToTaskList(await overview.GetOverviewAsync(ct), slugs));

    public static Task<IResult> GetTaskAsync(string slug, ApiTaskSlugs slugs, IScheduledTaskOverviewService overview, CancellationToken ct) =>
        ApiSystemOperations.GetTaskAsync(slug, slugs, overview, ct).ToResultAsync(TypedResults.Ok);

    public static async Task<IResult> RunTaskAsync(HttpContext http, string slug, ApiTaskSlugs slugs, ScheduledTaskLauncher launcher, IScheduledTaskOverviewService overview, CancellationToken ct)
    {
        var location = $"{http.ApiPathBase()}{ApiEndpoints.Root}/system/tasks/{slug}";
        return await ApiSystemOperations.RunTaskAsync(slug, slugs, launcher, overview, ct)
            .ToResultAsync(detail => TypedResults.Accepted(location, detail));
    }

    public static async Task<IResult> GetDiskSpaceAsync(IDiskSpaceService diskSpace, CancellationToken ct) =>
        TypedResults.Ok((await diskSpace.GetDiskSpaceAsync(ct)).Select(ApiMappers.ToDiskSpaceItem).ToList());
}

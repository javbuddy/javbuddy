using System.ComponentModel;
using Javbuddy.Services.Api;
using Javbuddy.Services.Monitoring;
using Javbuddy.Services.Tasks;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Javbuddy.Services.Mcp;

/// <summary>MCP tools for Javbuddy itself: health, scheduled tasks and disk space. Thin over the services and
/// <see cref="ApiSystemOperations"/> the REST system routes use.</summary>
[McpServerToolType]
public sealed class McpSystemTools(
    SystemStatusCache statusCache,
    IScheduledTaskOverviewService overview,
    ApiTaskSlugs slugs,
    ScheduledTaskLauncher launcher,
    IDiskSpaceService diskSpace)
{
    [McpServerTool(Name = "get_system_status", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = true,
        UseStructuredContent = true, OutputSchemaType = typeof(SystemStatus))]
    [Description("Javbuddy's version, start time, database migration state and each integration's health (javinizer-go, Prowlarr, qBittorrent, Jellyfin, ...). Tests every configured connection, so it takes as long as the slowest; the result is reused for 30 seconds.")]
    public async Task<CallToolResult> GetSystemStatus(CancellationToken ct = default)
    {
        var status = await ApiSystemOperations.GetStatusAsync(statusCache, ct);
        var unhealthy = status.Integrations.Count(i => i.Configured && !i.Healthy);
        return McpToolResults.Ok(status, $"Javbuddy {status.Version}: {McpSummary.Count(status.Integrations.Count(i => i.Configured), "integration")} configured, {unhealthy} unhealthy, {McpSummary.Count(status.Migrations.Pending.Count, "migration")} pending.");
    }

    [McpServerTool(Name = "list_tasks", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(TaskList))]
    [Description("The scheduled tasks (slug, name, interval, last and next run) and their most recent runs with status and progress. With slug, only that task and its last 2 runs: poll that after run_task.")]
    public async Task<CallToolResult> ListTasks(
        [Description("One task's slug, as this tool lists it; leave out for all tasks.")] string? slug = null,
        CancellationToken ct = default) =>
        McpToolResults.From(
            await ApiSystemOperations.ListTasksAsync(slug, slugs, overview, ct),
            tasks => $"{McpSummary.Count(tasks.Tasks.Count, "task")}, {McpSummary.Count(tasks.History.Count(r => r.Status is TaskRunStatus.Queued or TaskRunStatus.Running), "run")} queued or running.");

    [McpServerTool(Name = "run_task", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = true,
        UseStructuredContent = true, OutputSchemaType = typeof(TaskDetail))]
    [Description("Run a scheduled task now, as System > Tasks' Run now does (e.g. library-rescan, image-cache, movie-discovery-scan, r18dev-dump-import). Returns once queued; follow the run with list_tasks and the same slug. A task already running is an error. Some tasks also remove or write files: database-backup removes automatic backups past their retention, library-maintenance, image-cache and trickplay-backfill remove stored images nothing uses any more, and library-rescan sets movies whose folder is gone back to wanted, removes their version records, and can have missing artwork generated into the folders of movies it imports, and .nfo files written if the setting Resolve .nfo drift automatically allows it.")]
    public async Task<CallToolResult> RunTask(
        [Description("The task's slug, as list_tasks shows it.")] string slug,
        CancellationToken ct = default) =>
        McpToolResults.From(
            await ApiSystemOperations.RunTaskAsync(slug, slugs, launcher, overview, ct),
            task => $"Queued {McpSummary.Name(task.Name)}.");

    [McpServerTool(Name = "get_disk_space", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(ItemList<DiskSpaceItem>))]
    [Description("Free and total space for the data directory, library roots, image cache and object store, by name (never the server path).")]
    public async Task<CallToolResult> GetDiskSpace(CancellationToken ct = default)
    {
        var items = (await diskSpace.GetDiskSpaceAsync(ct)).Select(ApiMappers.ToDiskSpaceItem).ToList();
        var lowest = items.Where(i => i.TotalBytes > 0).OrderBy(i => (double)i.FreeBytes / i.TotalBytes).FirstOrDefault();
        return McpToolResults.Ok(new ItemList<DiskSpaceItem>(items), lowest is null
            ? $"{McpSummary.Count(items.Count, "location")}."
            : $"{McpSummary.Count(items.Count, "location")}; the fullest is {McpSummary.Name(lowest.Label)} with {McpSummary.Size(lowest.FreeBytes)} free of {McpSummary.Size(lowest.TotalBytes)}.");
    }
}

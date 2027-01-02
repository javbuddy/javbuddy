using Javbuddy.Components;
using Javbuddy.Data;
using Javbuddy.Services.Backups;
using Javbuddy.Services.Images;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Metrics;
using Javbuddy.Services.Prowlarr;
using Javbuddy.Services.Scenes;
using Javbuddy.Services.Tasks;
using Javbuddy.Startup;
using Javbuddy.Startup.Api;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.EntityFrameworkCore;
using OpenTelemetry.Metrics;

// The local-library scan (LibraryImport.razor, and the image-cache tasks) does thousands of
// small blocking filesystem calls in a row — over a network share these each cost a real
// round-trip, and the CLR's ThreadPool only grows by about one thread per ~1s once starved, so a
// long scan can leave every *other* concurrent request (including another browser tab's SignalR
// keep-alive) queued long enough to look unresponsive or time out. Raising the minimum worker
// thread count means the pool doesn't need to slow-ramp under that kind of sudden, sustained
// blocking-I/O load in the first place.
ThreadPool.SetMinThreads(Math.Max(Environment.ProcessorCount * 4, 32), Environment.ProcessorCount);

var builder = WebApplication.CreateBuilder(args);

// Cache maintenance deletes files under the image cache root, so refuse to start, before anything writes a file, when
// that root holds (or is) the object store, data directory, backup folder or content root.
ImageCachePathGuard.Validate(builder.Configuration, builder.Environment.ContentRootPath);

// The Docker image's program folder is read-only for the app: refuse a storage path that ends up in it.
AppFolderStorageGuard.Validate(builder.Configuration, builder.Environment.ContentRootPath);

builder.AddJavbuddyServices();

var app = builder.Build();

// A malformed setting falls back to its saved value or default; say so once, rather than leave it silently ignored.
ConfigurationDiagnostics.LogProblems(app.Configuration, app.Logger);
if (ImageCachePathGuard.FindWarning(app.Configuration, app.Environment.ContentRootPath) is { } cacheWarning)
{
    app.Logger.LogWarning("{Warning}", cacheWarning);
}

// Make sure SQLITE_TMPDIR exists and drop temp leftovers from a crashed or killed earlier run.
StartupTempFiles.Prepare(
    Environment.GetEnvironmentVariable(StartupTempFiles.SqliteTmpDirVariable), Path.GetTempPath(), TimeProvider.System.GetUtcNow().UtcDateTime, app.Logger);

// Apply pending migrations and clean up any orphaned task runs from prior shutdowns/crashes at startup.
using (var scope = app.Services.CreateScope())
{
    // Applies a restore staged on System > Backups, keeps a pre-upgrade backup when there are migrations to apply to an
    // existing database, then migrates; refuses to start on a database from a newer build or when that backup failed.
    var ready = await DatabaseStartup.PrepareAsync(
        scope.ServiceProvider.GetRequiredService<IDbContextFactory<AppDbContext>>(),
        BackupLocation.Resolve(app.Configuration), TimeProvider.System, app.Logger);
    if (!ready)
    {
        // Disposing the app flushes the logged reason before the process exits with an error.
        scope.Dispose();
        await app.DisposeAsync();
        return 1;
    }

    // OpenTelemetry would otherwise start listening only with the host, and what is recorded below would be lost.
    scope.ServiceProvider.GetRequiredService<MeterProvider>();
    var metrics = scope.ServiceProvider.GetRequiredService<JavbuddyMetrics>();
    var tasks = scope.ServiceProvider.GetServices<IScheduledTask>().ToList();
    foreach (var task in tasks)
    {
        metrics.ExposeScheduledTaskOutcomes(task.Slug);
    }
    var runner = scope.ServiceProvider.GetRequiredService<ScheduledTaskRunner>();
    await runner.CleanUpOrphanedRunsAsync(tasks);

    // Seeds the settings the scheduler reads from memory, so it never has to query the database itself.
    await scope.ServiceProvider.GetRequiredService<IBackupSettingsService>().GetEffectiveAsync();
    await scope.ServiceProvider.GetRequiredService<WantedReleaseOptionsCache>().GetAsync();

    // An ApexPlayback__* override changed since the last run moves every apex's window; regroup by it.
    await scope.ServiceProvider.GetRequiredService<IApexPlaybackSettingsService>().RecomputeApexGroupsAsync();
}

// Configure the HTTP request pipeline.
// First, so the scheme and host a TLS-terminating proxy forwards are in place before HSTS, redirects and link building.
// With ASPNETCORE_FORWARDEDHEADERS_ENABLED=true the framework has already added it, with the same options.
if (ForwardedHeadersSetup.IsEnabled(app.Configuration) && !ForwardedHeadersSetup.IsAddedByFramework(app.Configuration))
{
    app.UseForwardedHeaders();
}
app.UseSecurityHeaders();
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}
app.UseResponseCompression();
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);

// The public API answers its errors (an unknown route, a wrong method, an exception) as ProblemDetails JSON rather
// than with the HTML not-found or error page. Inside the re-execute above, so its body is written first and the outer
// middleware leaves the response alone.
app.UseWhen(context => ApiEndpoints.IsApiRequest(context.Request), api =>
{
    if (!app.Environment.IsDevelopment())
    {
        api.UseExceptionHandler();
    }
    api.UseStatusCodePages();
    // A binding failure (bad JSON, an unknown enum name, ?take=abc) is a ValidationProblem naming the field.
    api.UseApiBindingErrors();
    // A save that database maintenance (the SQLite vacuum) kept waiting too long is a 503 with Retry-After.
    api.UseApiMaintenanceErrors();
});
// Minimal APIs throw on a binding failure (RouteHandlerOptions.ThrowOnBadRequest, for the API branch above); every
// other route keeps answering a bare 400 outside Development, as before.
if (!app.Environment.IsDevelopment())
{
    app.UseWhen(context => !ApiEndpoints.IsApiRequest(context.Request), other => other.UseBareBadRequests());
}

// A request to /mcp with the Origin of another address gets a 403, before its key is looked at.
app.UseMcpOriginFilter();

// Only the public API's routes ask for authentication (the "Api" policy on /api/v1, the "Mcp" policy on /mcp); there's
// no default scheme or fallback policy, so every other route stays anonymous as before.
app.UseAuthentication();
app.UseAuthorization();

app.UseAntiforgery();

// Unauthenticated like the image-cache endpoints below — single-user, self-hosted app with no
// existing auth layer, scraped by the user's own Prometheus/Grafana infra.
app.MapPrometheusScrapingEndpoint();

// K8s probes. Liveness never runs a check (Predicate: false) so a briefly slow/
// locked SQLite file can't trigger a restart loop; readiness runs only checks tagged "ready"
// (currently just DB connectivity) and correctly takes the pod out of rotation instead.
app.MapHealthChecks("/healthz/live", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/healthz/ready", new HealthCheckOptions { Predicate = c => c.Tags.Contains("ready") });

app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.MapMediaEndpoints();
app.MapDeoVrEndpoints();
app.MapBackupEndpoints();
app.MapClipExportEndpoints();
app.MapApiEndpoints();
app.MapMcpEndpoints();

app.Run();
return 0;

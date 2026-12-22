using Javbuddy.Components;
using Javbuddy.Data;
using Javbuddy.Services.Backups;
using Javbuddy.Services.Images;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Scenes;
using Javbuddy.Services.Tasks;
using Javbuddy.Startup;
using Javbuddy.Startup.Api;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.EntityFrameworkCore;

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

// Add services to the container.
//
// CircuitOptions' defaults (retain up to 100 disconnected circuits for 3 minutes each) assume many
// concurrent users. A rendering exception is fatal to a circuit, and until its retention window
// elapses a disconnected circuit keeps pinning its component tree and query results in memory. This
// is a single-/few-user app, so bounding both numbers keeps stale tabs or a client-side bug from
// accumulating dead circuits' memory, without hurting a real reconnect (a brief blip resolves in
// well under 30s).
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents(options =>
    {
        options.DisconnectedCircuitMaxRetained = 5;
        options.DisconnectedCircuitRetentionPeriod = TimeSpan.FromSeconds(30);
    });

// Lets Movies.razor read its poster-display-options cookie during OnInitializedAsync (both the
// prerendered request and the interactive circuit's own reconnect request carry it) instead of
// waiting for a JS-interop round trip after the circuit connects.
builder.Services.AddHttpContextAccessor();

// Blazor Server's default circuit timeout (30s ClientTimeoutInterval / 15s KeepAliveInterval) is
// tuned for a responsive server: a thread-pool hiccup during a long local-library scan (see
// ThreadPool.SetMinThreads above) can delay a keep-alive pong past it and silently dispose the
// circuit, so it just stops receiving live updates. A more tolerant client timeout gives transient
// load room to recover. KeepAliveInterval stays at its 15s default: the browser drops the connection
// when it hears nothing from the server for its own 30s serverTimeout, and Microsoft's guidance is
// that this be at least twice the keep-alive interval, so a longer interval would leave less slack
// for the very stalls this is meant to ride out.
//
// MaximumReceiveMessageSize's default (32KB) also needs raising: a component that persists
// prerendered state via PersistentComponentState hands it back as one protected, base64-encoded
// message when the circuit starts, which inflates it well past its raw JSON (a page of 60 movies was
// ~19KB raw, ~34KB encoded). SignalR rejects the oversized message before any component code runs,
// so the circuit died on every reconnect with no server-side exception ("Connection disconnected ...
// Server returned an error on close."). 128KB is headroom for real-world titles without being
// unbounded.
builder.Services.Configure<Microsoft.AspNetCore.SignalR.HubOptions>(options =>
{
    options.ClientTimeoutInterval = TimeSpan.FromSeconds(60);
    options.MaximumReceiveMessageSize = 128 * 1024;
});

// Compresses the prerendered HTML document and other dynamic text responses —
// static assets are already served pre-compressed by MapStaticAssets, which the middleware leaves
// alone because they carry their own Content-Encoding. The default MIME list covers HTML/JSON/
// text but not video, images or text/event-stream, so media streaming and range requests are
// untouched; SignalR's WebSocket transport bypasses HTTP response bodies entirely. EnableForHttps
// is a deliberate opt-in: BREACH needs an attacker able to inject chosen text into a response
// alongside a secret and observe its size many times over, which is not a realistic threat for
// this single-user self-hosted app.
builder.Services.AddResponseCompression(options => options.EnableForHttps = true);

// DataProtection keys default to an ephemeral path inside the container — every restart would
// generate a fresh key ring and invalidate antiforgery tokens on any already-rendered page.
// DataProtection:KeysPath (env "DataProtection__KeysPath") lets the container image point this
// at the same persisted volume as the DB/image cache; unset (the local dev default) leaves the
// framework's own default behavior untouched.
var dataProtectionKeysPath = builder.Configuration["DataProtection:KeysPath"];
if (!string.IsNullOrWhiteSpace(dataProtectionKeysPath))
{
    builder.Services.AddDataProtection()
        .PersistKeysToFileSystem(new DirectoryInfo(dataProtectionKeysPath));
}

// Believes X-Forwarded-Proto/Host/For only from a trusted reverse proxy (see ForwardedHeadersSetup).
if (ForwardedHeadersSetup.IsEnabled(builder.Configuration))
{
    builder.Services.AddOptions<Microsoft.AspNetCore.Builder.ForwardedHeadersOptions>()
        .Configure<ILoggerFactory>((options, loggers) =>
            ForwardedHeadersSetup.Configure(options, builder.Configuration, loggers.CreateLogger(typeof(ForwardedHeadersSetup))));
}

// Database: SQLite (default, a file next to the app) or PostgreSQL, chosen with Database:Provider.
var provider = JavbuddyDatabase.GetProvider(builder.Configuration);
var connectionString = JavbuddyDatabase.GetConnectionString(builder.Configuration, provider);

builder.Services.AddAppDbContextFactory(provider, connectionString, (sp, options) =>
{
    if (provider == DatabaseProvider.Sqlite)
        options.AddInterceptors(new SqlitePragmaInterceptor());
    // Keeps the stored effective actors' stale flag in step with every tracked write.
    options.AddInterceptors(sp.GetRequiredService<ClipActorStaleInterceptor>());
    // Drops the Movies grid's cached library facets after a save that changes what they list.
    options.AddInterceptors(sp.GetRequiredService<LibraryFacetsInvalidationInterceptor>());
});

builder.Services
    .AddJavbuddyHttpClients(builder.Configuration)
    .AddIntegrationAndMovieServices(builder.Configuration)
    .AddImageServices(builder.Configuration)
    .AddMetadataServices(builder.Configuration)
    .AddBackgroundServices(builder.Configuration)
    .AddJavbuddyApi(builder.Configuration)
    .AddJavbuddyObservability(builder.Configuration);

var app = builder.Build();

// A malformed setting falls back to its saved value or default; say so once, rather than leave it silently ignored.
ConfigurationDiagnostics.LogProblems(app.Configuration, app.Logger);

// Make sure SQLITE_TMPDIR exists and drop temp leftovers from a crashed or killed earlier run.
StartupTempFiles.Prepare(
    Environment.GetEnvironmentVariable(StartupTempFiles.SqliteTmpDirVariable), Path.GetTempPath(), DateTime.UtcNow, app.Logger);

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

    var runner = scope.ServiceProvider.GetRequiredService<ScheduledTaskRunner>();
    await runner.CleanUpOrphanedRunsAsync();

    // Seeds the backup settings the scheduler reads from memory, so it never has to query the database itself.
    await scope.ServiceProvider.GetRequiredService<IBackupSettingsService>().GetEffectiveAsync();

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
});
// Minimal APIs throw on a binding failure (RouteHandlerOptions.ThrowOnBadRequest, for the API branch above); every
// other route keeps answering a bare 400 outside Development, as before.
if (!app.Environment.IsDevelopment())
{
    app.UseWhen(context => !ApiEndpoints.IsApiRequest(context.Request), other => other.UseBareBadRequests());
}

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

using System.Buffers.Binary;
using System.Reflection;
using Javbuddy.Components.Shared;
using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Api;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.MediaInfo;
using Javbuddy.Services.MovieDiscovery;
using Javbuddy.Services.Tasks;
using Javbuddy.Startup;
using Javbuddy.Tests.TestSupport;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Javbuddy.Tests.Startup;

/// <summary>Builds the app's own container (<see cref="ServiceRegistration.AddJavbuddyServices"/>) without starting the
/// app: no hosted service runs, no database is opened and nothing goes over the network.</summary>
public sealed class ServiceRegistrationTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), $"javbuddy-registration-tests-{Guid.NewGuid():N}");

    public void Dispose()
    {
        // Only its own pool, not every test's: this class runs next to others.
        using (var own = new SqliteConnection($"Data Source={Path.Combine(root, "javbuddy.db")}")) SqliteConnection.ClearPool(own);
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
    }

    private (WebApplication App, IReadOnlyList<ServiceDescriptor> Services) Build(string databaseProvider = "Sqlite")
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = Directory.CreateDirectory(root).FullName });
        IsolatedAppSettings.Apply(builder.WebHost, root);
        if (databaseProvider == "Postgres")
        {
            // Resolving a context doesn't connect.
            builder.WebHost.UseSetting("Database:Provider", databaseProvider);
            builder.WebHost.UseSetting("ConnectionStrings:Default", "Host=postgres.invalid;Database=javbuddy");
        }
        builder.Host.UseServiceProviderFactory(new DefaultServiceProviderFactory(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true }));
        builder.AddJavbuddyServices();
        return (builder.Build(), [.. builder.Services]);
    }

    [Theory]
    [InlineData("Sqlite")]
    [InlineData("Postgres")]
    public async Task EveryRegisteredService_Resolves(string databaseProvider)
    {
        var (app, services) = Build(databaseProvider);
        await using var _ = app;
        await using var scope = app.Services.CreateAsyncScope();

        // GetServices, so every registration of a type is built and not just the last one.
        var failures = services
            .Where(d => !d.IsKeyedService && !d.ServiceType.IsGenericTypeDefinition)
            .Select(d => d.ServiceType)
            .Distinct()
            .Select(type => (Type: type, Error: Record.Exception(() => scope.ServiceProvider.GetServices(type).Count())))
            .Where(r => r.Error is not null)
            .Select(r => $"{r.Type}: {r.Error!.Message}")
            .ToList();

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
        Assert.False(File.Exists(Path.Combine(root, "javbuddy.db")), "Resolving the services opened the database.");
    }

    [Fact]
    public async Task EveryServiceAComponentInjects_IsRegistered()
    {
        var (app, _) = Build();
        await using var __ = app;
        var registered = app.Services.GetRequiredService<IServiceProviderIsService>();

        var missing = AppTypes
            .Where(t => t.IsAssignableTo(typeof(IComponent)))
            .SelectMany(t => t.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            .Where(p => p.IsDefined(typeof(InjectAttribute)) && !registered.IsService(p.PropertyType))
            .Select(p => $"{p.DeclaringType!.Name}.{p.Name}: {p.PropertyType}")
            .ToList();

        Assert.True(missing.Count == 0, string.Join(Environment.NewLine, missing));
    }

    [Fact]
    public async Task EveryImplementationOfAnAppInterface_IsRegistered()
    {
        var (app, _) = Build();
        await using var __ = app;
        await using var scope = app.Services.CreateAsyncScope();

        var missing = AppTypes
            .Where(t => t is { IsClass: true, IsAbstract: false, IsNested: false, IsGenericTypeDefinition: false })
            .SelectMany(t => t.GetInterfaces()
                .Where(i => (i.Assembly == t.Assembly || i == typeof(IHostedService)) && !NotServices.Contains(i))
                .Select(i => (Implementation: t, Interface: i)))
            .Where(p => scope.ServiceProvider.GetServices(p.Interface).All(s => s!.GetType() != p.Implementation))
            .Select(p => $"{p.Interface.Name} <- {p.Implementation.Name}")
            .ToList();

        Assert.True(missing.Count == 0, string.Join(Environment.NewLine, missing));
    }

    /// <summary>Interfaces of settings, entities, photo records and form models, the object store that IObjectStoreProvider hands out,
    /// and the shape two settings services share, which the settings form gets as a parameter (their own interfaces are checked).</summary>
    private static readonly Type[] NotServices =
    [
        typeof(IActorPhotoTile),
        typeof(IClipActorForm),
        typeof(IEnvOverridableSettingsService<NewMovieArtworkSettings>),
        typeof(IEnvOverridableSettingsService<NfoSettings>),
        typeof(IEnvOverridableSettingsService<TrickplaySettings>),
        typeof(IHasConnectionUrls),
        typeof(IMediaTechnicalInfo),
        typeof(IObjectStore),
    ];

    [Fact]
    public async Task EveryStudioDiscoverySource_IsRegistered()
    {
        var (app, _) = Build();
        await using var __ = app;
        await using var scope = app.Services.CreateAsyncScope();

        // One class per site family, so the check above can't tell the studios apart.
        Assert.Equal(
            ["S1", "Moodyz", "Kawaii", "IdeaPocket", "Attackers", "BeFree", "ChijoHeaven", "Das",
             "E-Body", "Fitch", "HajimeKikaku", "HHH", "Honnaka", "Madonna", "MkoLabo", "Muku",
             "MVG", "Oppai", "Premium", "Rookie", "TameikeGoro", "Wanz", "SOD", "Deeps"],
            scope.ServiceProvider.GetServices<IStudioDiscoverySource>().Select(s => s.SourceName));
    }

    [Fact]
    public async Task EveryStudioLogo_IsBundled_WithItsRealPixelSize()
    {
        var (app, _) = Build();
        await using var __ = app;
        await using var scope = app.Services.CreateAsyncScope();
        var webRoot = Path.Combine(RepositoryRoot.Find(), "Javbuddy", "wwwroot");

        foreach (var source in scope.ServiceProvider.GetServices<IStudioDiscoverySource>())
        {
            var logo = Assert.IsType<StudioLogo>(source.Logo);
            var file = Path.Combine(webRoot, logo.Url.TrimStart('/'));
            Assert.True(File.Exists(file), $"{source.SourceName}: {logo.Url} is missing");

            // A PNG's IHDR chunk holds its width and height at bytes 16-23.
            var header = new byte[24];
            await using var stream = File.OpenRead(file);
            await stream.ReadExactlyAsync(header);
            Assert.Equal(
                (source.SourceName, logo.Width, logo.Height),
                (source.SourceName, BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(16)), BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(20))));
        }
    }

    /// <summary>Task slugs are addresses scripts and assistant setups save, so they're pinned: every registered task,
    /// and only those System &gt; Tasks shows are reachable.</summary>
    [Fact]
    public async Task TaskSlugs_AreThePinnedApiContract()
    {
        var (app, _) = Build();
        await using var __ = app;
        await using var scope = app.Services.CreateAsyncScope();

        var actual = scope.ServiceProvider.GetServices<IScheduledTask>()
            .Select(t => $"{t.Slug} ({t.GetType().Name}{(t.ShowInTasksUi ? "" : ", not in the API")})")
            .Order(StringComparer.Ordinal)
            .ToList();
        string[] pinned =
        [
            "database-backup (DatabaseBackupTask)",
            "database-maintenance (DatabaseMaintenanceTask)",
            "image-cache (ImageCacheTask)",
            "jellyfin-link-sync (JellyfinLinkSyncTask)",
            "library-maintenance (LibraryMaintenanceTask)",
            "library-rescan (LibraryRescanTask)",
            "movie-discovery-scan (MovieDiscoveryScanTask)",
            "qbittorrent-sync (QBittorrentSyncTask, not in the API)",
            "r18dev-dump-import (R18DevImportTask)",
            "trickplay-backfill (TrickplayBackfillTask)",
            "wanted-release-search (WantedReleaseSearchTask)",
        ];

        Assert.True(pinned.SequenceEqual(actual),
            "Task slugs are part of the API contract (docs/compatibility.md): /api/v1/system/tasks/{slug}, the MCP run_task tool and the metrics' task label. " +
            "Added a task? Add its line to this list. An existing line must stay as it is: renaming, removing or hiding a task's slug breaks users' scripts and dashboards." +
            $"{Environment.NewLine}Expected: {string.Join(", ", pinned)}{Environment.NewLine}Actual:   {string.Join(", ", actual)}");
        // Resolving the set runs its duplicate check against the real tasks.
        scope.ServiceProvider.GetRequiredService<ApiTaskSlugs>();
    }

    /// <summary>Classes only looked up by type (from a job's scope or as an endpoint's parameter), so no constructor or
    /// component above misses them.</summary>
    [Theory]
    [InlineData(typeof(ApiHandoffCache))]
    [InlineData(typeof(ApiTaskSlugs))]
    [InlineData(typeof(ScheduledTaskRunner))]
    [InlineData(typeof(SystemStatusCache))]
    public async Task ServicesOnlyLookedUpByType_AreRegistered(Type service)
    {
        var (app, _) = Build();
        await using var __ = app;

        Assert.True(app.Services.GetRequiredService<IServiceProviderIsService>().IsService(service));
    }

    /// <summary>The container fills an optional parameter with its default when the service isn't registered, so a
    /// dropped registration would silently turn a feature off instead of failing <see cref="EveryRegisteredService_Resolves"/>.</summary>
    [Fact]
    public async Task NoConstructor_TakesARegisteredServiceAsOptional()
    {
        var (app, _) = Build();
        await using var __ = app;
        var registered = app.Services.GetRequiredService<IServiceProviderIsService>();

        var optional = AppTypes
            .Where(t => t is { IsClass: true, IsAbstract: false } && (registered.IsService(t) || t.GetInterfaces().Any(registered.IsService)))
            .SelectMany(t => t.GetConstructors())
            .SelectMany(c => c.GetParameters())
            .Where(p => p.HasDefaultValue && registered.IsService(p.ParameterType))
            .Select(p => $"{p.Member.DeclaringType!.Name}({p.ParameterType.Name} {p.Name})")
            .ToList();

        Assert.True(optional.Count == 0, string.Join(Environment.NewLine, optional));
    }

    private static IEnumerable<Type> AppTypes => typeof(ServiceRegistration).Assembly.GetTypes();
}

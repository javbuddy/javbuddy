using Bunit;
using Javbuddy.Components.Pages;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Images;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Jellyfin;
using Javbuddy.Services.MediaServer;
using Javbuddy.Services.Monitoring;
using Javbuddy.Services.Prowlarr;
using Javbuddy.Services.QBittorrent;
using Javbuddy.Services.Settings;
using Javbuddy.Services.Torrents;
using Javbuddy.Tests.TestSupport;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace Javbuddy.Tests.Components.Pages;

/// <summary>Covers the System &gt; Status page's "Sub-services" health section: an unconfigured
/// integration is reported as such without ever calling out to it, and a configured one is
/// actually pinged via TestConnectionAsync and its result rendered.</summary>
public class SystemStatusTests : InteractiveBunitContext
{
    private readonly TestDbContextFactory factory = TestDbContextFactory.ForComponents();

    protected override void Dispose(bool disposing)
    {
        if (disposing) factory.Dispose();
        base.Dispose(disposing);
    }

    private (IJavinizerClient Javinizer, IProwlarrClient Prowlarr, IQBittorrentClient QBittorrent, IJellyfinClient Jellyfin) SetUpServices(
        string? connectionString = null, string contentRootPath = "", ImageCacheSettings? imageCacheSettings = null)
    {
        Services.AddSingleton(TimeProvider.System);
        Services.AddSingleton<IDbContextFactory<AppDbContext>>(factory);
        JSInterop.SetupModule("./Components/Pages/SystemStatusSections/UptimeClock.razor.js").Mode = JSRuntimeMode.Loose;

        var javinizer = Substitute.For<IJavinizerClient>();
        var prowlarr = Substitute.For<IProwlarrClient>();
        var qbittorrent = Substitute.For<IQBittorrentClient>();
        var jellyfin = Substitute.For<IJellyfinClient>();

        var imageCacheMaintenance = Substitute.For<IImageCacheMaintenanceService>();
        imageCacheMaintenance.GetStatsAsync(Arg.Any<CancellationToken>())
            .Returns(new ImageCacheStats(0, 0, 0, 0, 0, 0));

        var diskSpace = Substitute.For<IDiskSpaceService>();
        diskSpace.GetDiskSpaceAsync(Arg.Any<CancellationToken>())
            .Returns([]);
        diskSpace.GetLocationsAsync(Arg.Any<CancellationToken>()).Returns([]);

        var pathMappings = Substitute.For<IPathMappingService>();
        pathMappings.GetAllAsync(Arg.Any<CancellationToken>()).Returns([]);
        Services.AddSingleton(pathMappings);
        Services.AddScoped<IConnectionStatusService, ConnectionStatusService>();
        Services.AddScoped<ISystemStatusService, SystemStatusService>();

        Services.AddSingleton(javinizer);
        Services.AddSingleton(prowlarr);
        Services.AddSingleton(qbittorrent);
        Services.AddSingleton(jellyfin);
        Services.AddSingleton(Substitute.For<IChallengeSolverClient>());
        Services.AddSingleton(imageCacheMaintenance);
        Services.AddSingleton(diskSpace);

        var imageCache = Substitute.For<ILocalImageCache>();
        imageCache.Settings.Returns(imageCacheSettings ?? ImageCacheSettings.Default);
        Services.AddSingleton(imageCache);

        var configBuilder = new ConfigurationBuilder();
        if (connectionString is not null)
        {
            configBuilder.AddInMemoryCollection([new("ConnectionStrings:Default", connectionString)]);
        }
        Services.AddSingleton<IConfiguration>(configBuilder.Build());

        var env = Substitute.For<IWebHostEnvironment>();
        env.ContentRootPath.Returns(contentRootPath);
        Services.AddSingleton(env);

        return (javinizer, prowlarr, qbittorrent, jellyfin);
    }

    [Fact]
    public void AllServicesUnconfigured_ShowsNoSubServicesConfigured_AndNeverCallsTestConnection()
    {
        var (javinizer, prowlarr, qbittorrent, jellyfin) = SetUpServices();

        var cut = Render<SystemStatus>();

        Assert.Contains("javinizer-go", cut.Markup);
        Assert.Contains("not configured", cut.Markup);
        Assert.Contains("No sub-services configured.", cut.Markup);
        Assert.DoesNotContain("Connected successfully", cut.Markup);

        javinizer.DidNotReceive().TestConnectionAsync(Arg.Any<CancellationToken>());
        prowlarr.DidNotReceive().TestConnectionAsync(Arg.Any<CancellationToken>());
        qbittorrent.DidNotReceive().TestConnectionAsync(Arg.Any<CancellationToken>());
        jellyfin.DidNotReceive().TestConnectionAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task LeavingThePage_AfterTheSlowSectionsLoaded_DoesNotThrow()
    {
        SetUpServices();

        var cut = Render<SystemStatus>();
        cut.WaitForAssertion(() => Assert.Contains("No sub-services configured.", cut.Markup));
        await Task.Delay(300); // let the whole background load finish, not just its first section

        var exception = Record.Exception(() => cut.Instance.Dispose());

        Assert.Null(exception);
    }

    [Fact]
    public void SlowHealthReport_DoesNotShowNoSubServicesConfigured_ButChecksTheServicesOnceItLoads()
    {
        SetUpServices();
        var report = new TaskCompletionSource<SystemHealthReport>();
        var configured = ConfiguredIntegrations.None with { Javinizer = true };
        var status = Substitute.For<ISystemStatusService>();
        status.GetHealthReportAsync(Arg.Any<CancellationToken>()).Returns(report.Task);
        status.GetSubServiceHealthAsync(configured, Arg.Any<CancellationToken>())
            .Returns([new SubServiceHealth("javinizer-go", true, true, "Connected successfully.", null)]);
        Services.AddScoped(_ => status);

        var cut = Render<SystemStatus>();
        Assert.DoesNotContain("No sub-services configured.", cut.Markup);

        report.SetResult(new SystemHealthReport("1", [], configured));

        cut.WaitForAssertion(() => Assert.Contains("javinizer-go", cut.FindAll(".health-table").Last().TextContent));
        Assert.DoesNotContain("No sub-services configured.", cut.Markup);
    }

    [Fact]
    public void UntilTheSectionsLoad_TheyStandWithSlots_NotNoIssuesOrNoLocations()
    {
        SetUpServices();
        var report = new TaskCompletionSource<SystemHealthReport>();
        var status = Substitute.For<ISystemStatusService>();
        status.GetHealthReportAsync(Arg.Any<CancellationToken>()).Returns(report.Task);
        status.GetSubServiceHealthAsync(Arg.Any<ConfiguredIntegrations>(), Arg.Any<CancellationToken>()).Returns([]);
        Services.AddScoped(_ => status);

        var cut = Render<SystemStatus>();

        Assert.NotNull(cut.Find(".health-table[aria-busy] .skeleton"));
        Assert.Equal(5, cut.FindAll(".about-table[aria-busy] .about-row .skeleton").Count);
        Assert.Contains("Used Space", cut.Find(".disk-space-table[aria-busy]").TextContent);
        Assert.DoesNotContain("No issues found.", cut.Markup);
        Assert.DoesNotContain("No locations to report.", cut.Markup);
        Assert.DoesNotContain("Loading…", cut.Markup);

        report.SetResult(new SystemHealthReport("1", [], ConfiguredIntegrations.None));

        cut.WaitForAssertion(() => Assert.Contains("No locations to report.", cut.Markup));
        Assert.Contains("No issues found.", cut.Markup);
        Assert.Empty(cut.FindAll("[aria-busy]"));
    }

    [Fact]
    public void ThePrerender_HandsOverTheHealthReportAndTheDiskLocations_ThatRoundTripThroughJson()
    {
        Interactive = false;
        SetUpServices();
        var configured = ConfiguredIntegrations.None with { Javinizer = true };
        var status = Substitute.For<ISystemStatusService>();
        status.GetHealthReportAsync(Arg.Any<CancellationToken>()).Returns(new SystemHealthReport("3", ["Prowlarr is not configured"], configured));
        Services.AddScoped(_ => status);
        Services.GetRequiredService<IDiskSpaceService>().GetLocationsAsync(Arg.Any<CancellationToken>()).Returns([new DiskLocation("/cache", "Image Cache", "Image Cache")]);

        var cut = Render<SystemStatus>();

        var screen = HandoverJson.RoundTrip(cut.Instance.PrerenderedFirstScreen!);
        Assert.Equal(new DiskLocation("/cache", "Image Cache", "Image Cache"), Assert.Single(screen.DiskLocations));
        var back = screen.Health;
        Assert.Equal("3", back.MigrationVersion);
        Assert.Equal("Prowlarr is not configured", Assert.Single(back.Messages));
        Assert.Equal(configured, back.Configured);
    }

    [Fact]
    public void HealthyConfiguredService_LinksToItsExternalUrl_WithoutTheRedundantSuccessMessage()
    {
        var (javinizer, _, _, _) = SetUpServices();
        factory.Add(new JavinizerSettings { BaseUrl = "http://127.0.0.1:50730", ApiToken = "jv_test" });
        javinizer.TestConnectionAsync(Arg.Any<CancellationToken>())
            .Returns(new ConnectionTestResult(true, "Connected successfully."));
        javinizer.GetExternalUrlAsync(Arg.Any<CancellationToken>()).Returns("https://javinizer.example.test");

        var cut = Render<SystemStatus>();

        var link = cut.Find(".health-service-link");
        Assert.Equal("javinizer-go", link.TextContent);
        Assert.Equal("https://javinizer.example.test", link.GetAttribute("href"));
        Assert.DoesNotContain("Connected successfully.", cut.Markup);
        javinizer.Received(1).TestConnectionAsync(Arg.Any<CancellationToken>());
        javinizer.Received(1).GetExternalUrlAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public void HealthyConfiguredServices_RendersVersions_WhenAvailable()
    {
        var (javinizer, prowlarr, qbittorrent, jellyfin) = SetUpServices();
        factory.AddRange(
            new JavinizerSettings { BaseUrl = "http://127.0.0.1:50730", ApiToken = "jv_test" },
            new ProwlarrSettings { BaseUrl = "http://127.0.0.1:9696", ApiKey = "prowlarr_key" },
            new QBittorrentSettings { BaseUrl = "http://127.0.0.1:8080", ApiKey = "qbt_key" },
            new JellyfinSettings { BaseUrl = "http://127.0.0.1:8096", ApiKey = "jf_key", Enabled = true });

        javinizer.TestConnectionAsync(Arg.Any<CancellationToken>())
            .Returns(new ConnectionTestResult(true, "Connected successfully.", "v0.5.2"));
        prowlarr.TestConnectionAsync(Arg.Any<CancellationToken>())
            .Returns(new ConnectionTestResult(true, "Connected successfully.", "1.31.2.4975"));
        qbittorrent.TestConnectionAsync(Arg.Any<CancellationToken>())
            .Returns(new ConnectionTestResult(true, "Connected successfully.", "v4.6.0"));
        jellyfin.TestConnectionAsync(Arg.Any<CancellationToken>())
            .Returns(new MediaServerTestResult(true, "Connected successfully.", "10.10.6", "jf_srv_id"));

        var cut = Render<SystemStatus>();

        var subServicesTable = cut.FindAll(".health-table").Last();
        Assert.Contains("(v0.5.2)", subServicesTable.TextContent);
        Assert.Contains("(1.31.2.4975)", subServicesTable.TextContent);
        Assert.Contains("(v4.6.0)", subServicesTable.TextContent);
        Assert.Contains("(10.10.6)", subServicesTable.TextContent);

        var versions = cut.FindAll(".health-service-version");
        Assert.Equal(4, versions.Count);
        Assert.Equal("(v0.5.2)", versions[0].TextContent.Trim());
        Assert.Equal("(1.31.2.4975)", versions[1].TextContent.Trim());
        Assert.Equal("(v4.6.0)", versions[2].TextContent.Trim());
        Assert.Equal("(10.10.6)", versions[3].TextContent.Trim());
    }

    [Fact]
    public void HealthyConfiguredService_OmitsVersion_WhenVersionIsNull()
    {
        var (javinizer, _, qbittorrent, _) = SetUpServices();
        factory.AddRange(
            new JavinizerSettings { BaseUrl = "http://127.0.0.1:50730", ApiToken = "jv_test" },
            new QBittorrentSettings { BaseUrl = "http://127.0.0.1:8080", ApiKey = "qbt_key" });
        javinizer.TestConnectionAsync(Arg.Any<CancellationToken>())
            .Returns(new ConnectionTestResult(true, "Connected successfully.", null));
        qbittorrent.TestConnectionAsync(Arg.Any<CancellationToken>())
            .Returns(new ConnectionTestResult(true, "Connected successfully.", null));

        var cut = Render<SystemStatus>();

        var subServicesTable = cut.FindAll(".health-table").Last();
        Assert.Contains("javinizer-go", subServicesTable.TextContent);
        Assert.Contains("qBittorrent", subServicesTable.TextContent);
        Assert.Empty(cut.FindAll(".health-service-version"));
    }

    [Fact]
    public void UnconfiguredService_IsOmittedFromSubServicesList_WhenOthersAreConfigured()
    {
        var (javinizer, _, _, _) = SetUpServices();
        factory.Add(new JavinizerSettings { BaseUrl = "http://127.0.0.1:50730", ApiToken = "jv_test" });
        javinizer.TestConnectionAsync(Arg.Any<CancellationToken>())
            .Returns(new ConnectionTestResult(true, "Connected successfully."));

        var cut = Render<SystemStatus>();

        // The Health section above also renders a "health-table" div, so the Sub-services
        // list (which only lists configured integrations) is the last one in DOM order.
        var subServicesTable = cut.FindAll(".health-table").Last();
        Assert.DoesNotContain("Prowlarr", subServicesTable.TextContent);
        Assert.DoesNotContain("qBittorrent", subServicesTable.TextContent);
        Assert.Contains("javinizer-go", subServicesTable.TextContent);
    }

    [Fact]
    public async Task PurgeCache_ThatThrows_ReleasesThePurgingFlag()
    {
        SetUpServices();
        Services.GetRequiredService<IImageCacheMaintenanceService>().PurgeAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromException(new IOException("disk gone")));
        var cut = Render<SystemStatus>();
        await cut.Find("button.btn-outline-danger").ClickAsync(new());
        var confirm = cut.Find("button.btn-danger");

        await confirm.ClickAsync(new());

        var purge = cut.Find("button.btn-outline-danger");
        Assert.False(purge.HasAttribute("disabled"));
        Assert.Contains("Purge Cache", purge.TextContent);
        Assert.Contains("Could not purge the image cache: disk gone", cut.Markup);
    }

    [Fact]
    public void ImageCacheStatsThatThrow_ShowTheSectionsError_AndTheOtherSectionsStillLoad()
    {
        SetUpServices();
        Services.GetRequiredService<IImageCacheMaintenanceService>().GetStatsAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromException<ImageCacheStats>(new IOException("cache unreadable")));
        Services.GetRequiredService<IDiskSpaceService>().GetDiskSpaceAsync(Arg.Any<CancellationToken>())
            .Returns([new DiskSpaceInfo("/data", 50L * 1024 * 1024 * 1024, 200L * 1024 * 1024 * 1024)]);

        var cut = Render<SystemStatus>();

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Could not read the image cache statistics: cache unreadable", cut.Markup);
            Assert.Contains("/data", cut.Markup);
        });
        Assert.Empty(cut.FindAll(".about-table[aria-busy]"));
    }

    [Fact]
    public async Task ClickingRefresh_ReRunsTheChecks()
    {
        var (javinizer, _, _, _) = SetUpServices();
        await factory.AddAsync(new JavinizerSettings { BaseUrl = "http://127.0.0.1:50730", ApiToken = "jv_test" });
        javinizer.TestConnectionAsync(Arg.Any<CancellationToken>())
            .Returns(new ConnectionTestResult(true, "Connected successfully."));

        var cut = Render<SystemStatus>();
        await javinizer.Received(1).TestConnectionAsync(Arg.Any<CancellationToken>());

        var refreshButton = cut.FindAll("button").Single(b => b.TextContent.Contains("Refresh"));
        // Awaited so the check below runs after the refresh did.
        await refreshButton.ClickAsync(new());

        await javinizer.Received(2).TestConnectionAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public void DataDirectory_ResolvesFromConnectionString_WhenDataSourceIsAbsolute()
    {
        var dbPath = OperatingSystem.IsWindows() ? @"C:\data\Javbuddy.db" : "/data/Javbuddy.db";
        var expectedDirectory = OperatingSystem.IsWindows() ? @"C:\data" : "/data";
        SetUpServices(connectionString: $"Data Source={dbPath}");

        var cut = Render<SystemStatus>();

        Assert.Contains("Data Directory", cut.Markup);
        Assert.Contains(expectedDirectory, cut.Markup);
    }

    [Fact]
    public void DataDirectory_FallsBackToContentRoot_WhenConnectionStringHasNoDirectory()
    {
        SetUpServices(connectionString: "Data Source=Javbuddy.db", contentRootPath: "/app");

        var cut = Render<SystemStatus>();

        Assert.Contains("Data Directory", cut.Markup);
        Assert.Contains("/app", cut.Markup);
    }

    [Fact]
    public void DiskSpace_RendersLocationsFromTheService()
    {
        SetUpServices();
        var diskSpace = Services.GetRequiredService<IDiskSpaceService>();
        diskSpace.GetDiskSpaceAsync(Arg.Any<CancellationToken>())
            .Returns([new DiskSpaceInfo("/data", 50L * 1024 * 1024 * 1024, 200L * 1024 * 1024 * 1024)]);

        var cut = Render<SystemStatus>();

        Assert.Contains("Disk Space", cut.Markup);
        Assert.Contains("/data", cut.Markup);
        Assert.Contains("50 GB", cut.Markup);
        Assert.Contains("200 GB", cut.Markup);
    }

    // The section's height depends on the paths themselves, which wrap (SystemStatusHealthFlowTests measures it).
    [Fact]
    public void UntilTheDiskFiguresAreIn_EveryLocationHasItsRow()
    {
        SetUpServices();
        var diskSpace = Services.GetRequiredService<IDiskSpaceService>();
        diskSpace.GetLocationsAsync(Arg.Any<CancellationToken>()).Returns([new("/data", null, "Data"), new("/cache", "Image Cache", "Image Cache")]);
        diskSpace.GetDiskSpaceAsync(Arg.Any<CancellationToken>()).Returns(new TaskCompletionSource<List<DiskSpaceInfo>>().Task);

        var cut = Render<SystemStatus>();

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".about-table[aria-busy]")));
        var rows = cut.FindAll(".disk-space-table[aria-busy] .disk-space-row").Skip(1).ToList();
        Assert.Equal(["/data", "Image Cache/cache"], rows.Select(r => string.Concat(r.TextContent.Where(c => c != '\n' && c != '\r')).Replace("  ", "")));
        Assert.All(rows, r => Assert.Equal(3, r.QuerySelectorAll(".skeleton").Length));
    }

    [Fact]
    public void DiskSpace_ShowsUsedSpaceBeforeFreeSpace()
    {
        SetUpServices();
        var diskSpace = Services.GetRequiredService<IDiskSpaceService>();
        diskSpace.GetDiskSpaceAsync(Arg.Any<CancellationToken>())
            .Returns([new DiskSpaceInfo("/data", 50L * 1024 * 1024 * 1024, 200L * 1024 * 1024 * 1024)]);

        var cut = Render<SystemStatus>();

        var header = cut.Find(".disk-space-header").Children.Select(c => c.TextContent).ToList();
        Assert.Equal(["Location", "Used Space", "Free Space", "Total Space", ""], header);
        var row = cut.FindAll(".disk-space-row")[1].Children.Select(c => c.TextContent.Trim()).ToList();
        Assert.Equal(["/data", "150 GB", "50 GB", "200 GB", ""], row);
    }

    [Fact]
    public void DiskSpace_RendersLabelForImageCacheAndActorImagesLocations()
    {
        SetUpServices();
        var diskSpace = Services.GetRequiredService<IDiskSpaceService>();
        diskSpace.GetDiskSpaceAsync(Arg.Any<CancellationToken>())
            .Returns([
                new DiskSpaceInfo("/cache", 1L * 1024 * 1024 * 1024, 10L * 1024 * 1024 * 1024, "Image Cache"),
                new DiskSpaceInfo("/images", 2L * 1024 * 1024 * 1024, 20L * 1024 * 1024 * 1024, "Actor Images"),
            ]);

        var cut = Render<SystemStatus>();

        Assert.Contains("Image Cache", cut.Markup);
        Assert.Contains("/cache", cut.Markup);
        Assert.Contains("Actor Images", cut.Markup);
        Assert.Contains("/images", cut.Markup);
    }

    [Fact]
    public void DiskSpace_AsksTheServiceForTheLocationsInEffect()
    {
        SetUpServices();
        var diskSpace = Services.GetRequiredService<IDiskSpaceService>();

        Render<SystemStatus>();

        diskSpace.Received().GetDiskSpaceAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public void ImageCacheSettings_AreShownOnTheStatusPage()
    {
        SetUpServices(imageCacheSettings: new ImageCacheSettings(ImageCacheMode.Thumbnails, TimeSpan.FromHours(24), 512L * 1024 * 1024));

        var cut = Render<SystemStatus>();

        Assert.Contains("Cache Mode", cut.Markup);
        Assert.Contains("Thumbnails", cut.Markup);
        Assert.Contains("Cache TTL", cut.Markup);
        Assert.Contains("24 hours", cut.Markup);
        Assert.Contains("Cache Limit", cut.Markup);
        Assert.Contains("512 MB", cut.Markup);
    }

    [Fact]
    public void ImageCacheStats_BreakDownStillImagesWebMPreviewsAndTimelines()
    {
        SetUpServices();
        var imageCacheMaintenance = Services.GetRequiredService<IImageCacheMaintenanceService>();
        imageCacheMaintenance.GetStatsAsync(Arg.Any<CancellationToken>())
            .Returns(new ImageCacheStats(7, 0,
                StillImageFileCount: 3_000, StillImageBytes: 512L * 1024 * 1024,
                PreviewFileCount: 1_420, PreviewBytes: 8L * 1024 * 1024 * 1024,
                TimelineFileCount: 10, TimelineBytes: 24L * 1024 * 1024));

        var cut = Render<SystemStatus>();

        var rows = cut.FindAll(".about-row")
            .Select(row => row.Children.Select(c => c.TextContent.Trim()).ToList())
            .ToDictionary(cells => cells[0], cells => cells[1]);
        Assert.Equal("4,430 (8.5 GB)", rows["Cached Files"]);
        Assert.Equal("3,000 (512 MB)", rows["Still Images"]);
        Assert.Equal("1,420 (8 GB)", rows["WebM Previews"]);
        Assert.Equal("10 (24 MB)", rows["DeoVR Timelines"]);
    }

    [Fact]
    public void WhileTheSubServicesAreChecked_EachConfiguredOneHasItsSlot()
    {
        SetUpServices();
        var pending = new TaskCompletionSource<List<SubServiceHealth>>();
        var status = Substitute.For<ISystemStatusService>();
        status.GetHealthReportAsync(Arg.Any<CancellationToken>())
            .Returns(new SystemHealthReport("1", [], ConfiguredIntegrations.None with { Javinizer = true, Prowlarr = true, Jellyfin = true }));
        status.GetSubServiceHealthAsync(Arg.Any<ConfiguredIntegrations>(), Arg.Any<CancellationToken>()).Returns(pending.Task);
        Services.AddScoped(_ => status);

        var cut = Render<SystemStatus>();

        Assert.Equal(3, cut.FindAll(".health-table[aria-busy] .health-row .skeleton").Count);
    }

    [Fact]
    public void About_ShowsTheDatabasesVersionAndSize()
    {
        SetUpServices();
        var status = Substitute.For<ISystemStatusService>();
        status.GetHealthReportAsync(Arg.Any<CancellationToken>())
            .Returns(new SystemHealthReport("1", [], ConfiguredIntegrations.None, Database: "PostgreSQL 18.6", DatabaseSizeBytes: 24L * 1024 * 1024));
        status.GetSubServiceHealthAsync(Arg.Any<ConfiguredIntegrations>(), Arg.Any<CancellationToken>()).Returns([]);
        Services.AddScoped(_ => status);

        var cut = Render<SystemStatus>();

        string Value(string label) => cut.FindAll(".about-row").Single(r => r.Children[0].TextContent == label).Children[1].TextContent;
        Assert.Equal("PostgreSQL 18.6", Value("Database"));
        Assert.Equal("24 MB", Value("Database Size"));
    }

    /// <summary>The version the API reports, with the commit behind it, not the four-part assembly version.</summary>
    [Fact]
    public void About_ShowsTheVersionTheApiReports()
    {
        SetUpServices();
        var status = Substitute.For<ISystemStatusService>();
        status.GetHealthReportAsync(Arg.Any<CancellationToken>()).Returns(new SystemHealthReport("1", [], ConfiguredIntegrations.None));
        status.GetSubServiceHealthAsync(Arg.Any<ConfiguredIntegrations>(), Arg.Any<CancellationToken>()).Returns([]);
        Services.AddScoped(_ => status);

        var cut = Render<SystemStatus>();

        var shown = cut.FindAll(".about-row").Single(r => r.Children[0].TextContent == "Version").Children[1].TextContent;
        Assert.Equal(Javbuddy.Services.Api.ApiSystemOperations.Version, shown.Split(" (")[0]);
    }
}

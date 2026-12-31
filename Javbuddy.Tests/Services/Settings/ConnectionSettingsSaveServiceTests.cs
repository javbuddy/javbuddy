using Javbuddy.Models;
using Javbuddy.Services.Prowlarr;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Tests.Services.Settings;

public class ConnectionSettingsServiceTests
{
    [Fact]
    public async Task SaveJavinizerAsync_PersistsBaseUrlExternalUrlAndApiToken()
    {
        using var factory = new TestDbContextFactory();
        var service = TestServices.ConnectionSettingsSaveService(factory);

        await service.SaveJavinizerAsync(new JavinizerSettings { BaseUrl = "http://jv.test", ExternalUrl = "http://jv-ext.test", ApiToken = "tok" });

        await using var db = await factory.CreateDbContextAsync();
        var row = await db.JavinizerSettings.SingleAsync();
        Assert.Equal("http://jv.test", row.BaseUrl);
        Assert.Equal("http://jv-ext.test", row.ExternalUrl);
        Assert.Equal("tok", row.ApiToken);
    }

    [Fact]
    public async Task SaveProwlarrAsync_PersistsBaseUrlExternalUrlAndApiKey()
    {
        using var factory = new TestDbContextFactory();
        var service = TestServices.ConnectionSettingsSaveService(factory);

        await service.SaveProwlarrAsync(new ProwlarrSettings { BaseUrl = "http://pw.test", ExternalUrl = "http://pw-ext.test", ApiKey = "key" });

        await using var db = await factory.CreateDbContextAsync();
        var row = await db.ProwlarrSettings.SingleAsync();
        Assert.Equal("http://pw.test", row.BaseUrl);
        Assert.Equal("http://pw-ext.test", row.ExternalUrl);
        Assert.Equal("key", row.ApiKey);
    }

    [Fact]
    public async Task SaveProwlarrAsync_TurnsTheSearchForWantedMoviesOnAndOffAtOnce()
    {
        using var factory = new TestDbContextFactory();
        var cache = new WantedReleaseOptionsCache(factory, TestConfig.Empty);
        var service = TestServices.ConnectionSettingsSaveService(factory, wantedReleaseOptions: cache);
        var wanted = new WantedReleaseService(factory, cache, TestServices.WantedReleaseNotifier(), TimeProvider.System);
        Assert.False(await wanted.IsEnabledAsync());

        await service.SaveProwlarrAsync(new ProwlarrSettings { BaseUrl = "http://pw.test", ApiKey = "key", SearchWantedMovies = true });
        Assert.True(await wanted.IsEnabledAsync());

        await service.SaveProwlarrAsync(new ProwlarrSettings { BaseUrl = "http://pw.test", ApiKey = "key", SearchWantedMovies = false });
        Assert.False(await wanted.IsEnabledAsync());
    }

    [Fact]
    public async Task SaveProwlarrAsync_KeepsHowTheSearchWorks_AndTheSchedulerSeesItAtOnce()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddAsync(new ProwlarrSettings { BaseUrl = "http://old.test" });
        var cache = new WantedReleaseOptionsCache(factory, TestConfig.Empty);
        Assert.Equal(TimeSpan.FromHours(1), cache.Interval);

        await TestServices.ConnectionSettingsSaveService(factory, wantedReleaseOptions: cache).SaveProwlarrAsync(new ProwlarrSettings
        {
            BaseUrl = "http://pw.test",
            ApiKey = "key",
            SearchWantedMovies = true,
            SearchIntervalHours = 6,
            SearchesPerRun = 3,
            MinimumSeeders = 4,
            SearchIndexers = ["Alpha"],
            SearchAgain = WantedSearchAgain.Weekly,
        });

        Assert.Equal(TimeSpan.FromHours(6), cache.Interval);
        var options = (await new WantedReleaseOptionsCache(factory, TestConfig.Empty).GetAsync())!;
        Assert.Equal((3, 4, "Alpha", WantedSearchAgain.Weekly), (options.SearchesPerRun, options.MinimumSeeders, Assert.Single(options.Indexers), options.Again));
    }

    [Fact]
    public async Task SaveJellyfinConnectionAsync_PersistsBaseUrlExternalUrlAndApiKey()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddAsync(new JellyfinSettings { BaseUrl = "http://old.test" });

        var service = TestServices.ConnectionSettingsSaveService(factory);
        await service.SaveJellyfinConnectionAsync(new JellyfinSettings { BaseUrl = "http://jf.test", ExternalUrl = "http://jf-ext.test", ApiKey = "key" });

        await using var db = await factory.CreateDbContextAsync();
        var row = await db.JellyfinSettings.SingleAsync();
        Assert.Equal("http://jf.test", row.BaseUrl);
        Assert.Equal("http://jf-ext.test", row.ExternalUrl);
        Assert.Equal("key", row.ApiKey);
    }

    [Fact]
    public async Task SaveLocalLibraryAsync_PersistsRootPaths()
    {
        using var factory = new TestDbContextFactory();
        var service = TestServices.ConnectionSettingsSaveService(factory);

        await service.SaveLocalLibraryAsync(new LocalLibrarySettings { RootPaths = @"D:\media\jav" });

        await using var db = await factory.CreateDbContextAsync();
        var row = await db.LocalLibrarySettings.SingleAsync();
        Assert.Equal(@"D:\media\jav", row.RootPaths);
    }

    [Fact]
    public async Task SaveQBittorrentAsync_PersistsAllConnectionFields()
    {
        using var factory = new TestDbContextFactory();
        var service = TestServices.ConnectionSettingsSaveService(factory);

        await service.SaveQBittorrentAsync(new QBittorrentSettings
        {
            BaseUrl = "http://qb.test",
            ExternalUrl = "http://qb-ext.test",
            ApiKey = "qbt_key",
            Category = "javbuddy"
        });

        await using var db = await factory.CreateDbContextAsync();
        var row = await db.QBittorrentSettings.SingleAsync();
        Assert.Equal("http://qb.test", row.BaseUrl);
        Assert.Equal("http://qb-ext.test", row.ExternalUrl);
        Assert.Equal("qbt_key", row.ApiKey);
        Assert.Equal("javbuddy", row.Category);
    }

    [Fact]
    public async Task GetAsync_EmptyTables_ReturnUnsavedDefaults()
    {
        using var factory = new TestDbContextFactory();
        var service = TestServices.ConnectionSettingsSaveService(factory);

        Assert.Equal(0, (await service.GetJavinizerAsync()).Id);
        Assert.Equal(0, (await service.GetProwlarrAsync()).Id);
        Assert.Equal(0, (await service.GetJellyfinAsync()).Id);
        Assert.Equal(0, (await service.GetLocalLibraryAsync()).Id);
        Assert.Equal(0, (await service.GetQBittorrentAsync()).Id);
        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal(0, await db.JellyfinSettings.CountAsync());
    }

    [Fact]
    public async Task GetQBittorrentAsync_ReturnsTheSavedRow()
    {
        using var factory = new TestDbContextFactory();
        var service = TestServices.ConnectionSettingsSaveService(factory);
        await service.SaveQBittorrentAsync(new QBittorrentSettings { BaseUrl = "http://qb.test", ApiKey = "qbt_key", Category = "javbuddy" });

        var row = await service.GetQBittorrentAsync();

        Assert.Equal("http://qb.test", row.BaseUrl);
        Assert.Equal("javbuddy", row.Category);
    }

}

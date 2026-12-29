using Javbuddy.Services.QBittorrent;
using Javbuddy.Services.Torrents;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using NSubstitute;

namespace Javbuddy.Tests.Services.Torrents;

public class PathMappingServiceTests
{
    private static readonly IConfiguration EmptyConfiguration = TestConfig.Empty;

    private static IQBittorrentClient QBittorrentWithCategory(string? category)
    {
        var client = Substitute.For<IQBittorrentClient>();
        client.GetCategoryAsync(Arg.Any<CancellationToken>()).Returns(category);
        return client;
    }

    [Fact]
    public async Task UpdateAsync_RewritesAllThreePrefixes_TrimmingTrailingSlashes()
    {
        using var factory = new TestDbContextFactory();
        var service = new PathMappingService(factory, EmptyConfiguration, QBittorrentWithCategory(null));
        var mapping = await service.AddAsync("/downloads", "/scratch", appPrefix: null);

        await service.UpdateAsync(mapping.Id, "/downloads/javbuddy/", "/scratch/javbuddy/", @"D:\scratch\javbuddy\");

        var updated = Assert.Single(await service.GetAllAsync());
        Assert.Equal("/downloads/javbuddy", updated.QBittorrentPrefix);
        Assert.Equal("/scratch/javbuddy", updated.JavinizerPrefix);
        Assert.Equal(@"D:\scratch\javbuddy", updated.AppPrefix);
    }

    [Theory]
    [InlineData("/", "/data", "/downloads/x", "/data/downloads/x")]
    [InlineData("/downloads", "/", "/downloads/x", "/x")]
    [InlineData("/downloads", "/", "/downloads", "/")]
    [InlineData("/", "/", "/downloads/x", "/downloads/x")]
    [InlineData("/", "/data", "/", "/data/")]
    [InlineData("/", "/data", "/films/x", "/scratch/x")] // the longer prefix wins
    [InlineData("/", "/data", @"D:\films\x", @"D:\films\x")]
    public async Task TheRoot_WorksAsAPrefix_OnEitherSide(string qBittorrentPrefix, string otherPrefix, string path, string expected)
    {
        using var factory = new TestDbContextFactory();
        var service = new PathMappingService(factory, EmptyConfiguration, QBittorrentWithCategory(null));
        await service.AddAsync("/films", "/scratch", "/scratch");
        var added = await service.AddAsync("/placeholder", "/placeholder", null);
        await service.UpdateAsync(added.Id, qBittorrentPrefix, otherPrefix, otherPrefix);

        Assert.Equal(expected, await service.TranslateAsync(path));
        Assert.Equal(expected, await service.TranslateToAppPathAsync(path));
        Assert.Contains(await service.GetAllAsync(), m => m.QBittorrentPrefix == qBittorrentPrefix && m.JavinizerPrefix == otherPrefix && m.AppPrefix == otherPrefix);
    }

    [Fact]
    public async Task UpdateAsync_BlankAppPrefix_ClearsIt()
    {
        using var factory = new TestDbContextFactory();
        var service = new PathMappingService(factory, EmptyConfiguration, QBittorrentWithCategory(null));
        var mapping = await service.AddAsync("/downloads", "/scratch", @"D:\scratch");

        await service.UpdateAsync(mapping.Id, "/downloads", "/scratch", "  ");

        Assert.Null(Assert.Single(await service.GetAllAsync()).AppPrefix);
    }

    [Fact]
    public async Task UpdateAsync_DuplicateQBittorrentPrefix_Throws()
    {
        using var factory = new TestDbContextFactory();
        var service = new PathMappingService(factory, EmptyConfiguration, QBittorrentWithCategory(null));
        await service.AddAsync("/downloads/a", "/scratch/a", appPrefix: null);
        var second = await service.AddAsync("/downloads/b", "/scratch/b", appPrefix: null);

        await Assert.ThrowsAsync<DbUpdateException>(() => service.UpdateAsync(second.Id, "/downloads/a", "/scratch/b", null));
    }

    [Fact]
    public async Task DeleteAsync_RemovesOnlyThatMapping_AndIgnoresOneThatIsGone()
    {
        using var factory = new TestDbContextFactory();
        var service = new PathMappingService(factory, EmptyConfiguration, QBittorrentWithCategory(null));
        var deleted = await service.AddAsync("/downloads/a", "/scratch/a", appPrefix: null);
        var kept = await service.AddAsync("/downloads/b", "/scratch/b", appPrefix: null);

        await service.DeleteAsync(deleted.Id);
        await service.DeleteAsync(deleted.Id);

        Assert.Equal(kept.Id, Assert.Single(await service.GetAllAsync()).Id);
    }

    [Fact]
    public async Task TranslateFromJavinizerAsync_LeadsToJavbuddysPath_ElseToQBittorrents()
    {
        using var factory = new TestDbContextFactory();
        var service = new PathMappingService(factory, EmptyConfiguration, QBittorrentWithCategory(null));
        await service.AddAsync("/downloads/jav", "/scratch/jav", "/app/jav");
        await service.AddAsync("/downloads/vr", "/scratch/vr", appPrefix: null);

        Assert.Equal("/app/jav/x", await service.TranslateFromJavinizerAsync("/scratch/jav/x"));
        Assert.Equal("/downloads/vr/x", await service.TranslateFromJavinizerAsync("/scratch/vr/x"));
        Assert.Equal("/other/x", await service.TranslateFromJavinizerAsync("/other/x"));
    }

    [Fact]
    public async Task TranslateToAppPathAsync_UsesLongestMatchingPrefix()
    {
        using var factory = new TestDbContextFactory();
        var service = new PathMappingService(factory, EmptyConfiguration, QBittorrentWithCategory(null));

        await service.AddAsync("/downloads", "/scratch", @"D:\scratch");
        await service.AddAsync("/downloads/javbuddy", "/scratch/javbuddy", @"D:\scratch\torrent\javbuddy");

        var result = await service.TranslateToAppPathAsync("/downloads/javbuddy/devr-041");

        Assert.Equal(@"D:\scratch\torrent\javbuddy/devr-041", result);
    }

    [Fact]
    public async Task TranslateToAppPathAsync_RequiresSegmentBoundaryMatch()
    {
        using var factory = new TestDbContextFactory();
        var service = new PathMappingService(factory, EmptyConfiguration, QBittorrentWithCategory(null));

        await service.AddAsync("/downloads/javbuddy", "/scratch/javbuddy", @"D:\scratch\javbuddy");

        var result = await service.TranslateToAppPathAsync("/downloads/javbuddy2/devr-041");

        Assert.Equal("/downloads/javbuddy2/devr-041", result);
    }

    [Fact]
    public async Task TranslateToAppPathAsync_NoMappingHasAppPrefix_ReturnsInputUnchanged()
    {
        using var factory = new TestDbContextFactory();
        var service = new PathMappingService(factory, EmptyConfiguration, QBittorrentWithCategory(null));

        await service.AddAsync("/downloads", "/scratch", appPrefix: null);

        var result = await service.TranslateToAppPathAsync("/downloads/devr-041");

        Assert.Equal("/downloads/devr-041", result);
    }

    [Fact]
    public async Task TranslateToAppPathAsync_IgnoresQBittorrentOnlyMapping_FallsThroughToOneWithAppPrefix()
    {
        using var factory = new TestDbContextFactory();
        var service = new PathMappingService(factory, EmptyConfiguration, QBittorrentWithCategory(null));

        await service.AddAsync("/downloads/javbuddy/sub", "/scratch/javbuddy/sub", appPrefix: null);
        await service.AddAsync("/downloads", "/scratch", @"D:\scratch");

        var result = await service.TranslateToAppPathAsync("/downloads/javbuddy/sub/devr-041");

        Assert.Equal(@"D:\scratch/javbuddy/sub/devr-041", result);
    }

    [Fact]
    public async Task TranslateAsync_StillWorksForJavinizerPrefix_UnaffectedByAppPrefix()
    {
        using var factory = new TestDbContextFactory();
        var service = new PathMappingService(factory, EmptyConfiguration, QBittorrentWithCategory(null));

        await service.AddAsync("/downloads", "/scratch", @"D:\scratch");

        var result = await service.TranslateAsync("/downloads/devr-041");

        Assert.Equal("/scratch/devr-041", result);
    }

    [Fact]
    public void PathMappingEnvConfig_GetMapping_ReadsAllThreePrefixes()
    {
        var inMemory = new Dictionary<string, string?>
        {
            ["PathMapping:QBittorrentPrefix"] = "/downloads",
            ["PathMapping:JavinizerPrefix"] = "/scratch",
            ["PathMapping:AppPrefix"] = @"D:\scratch"
        };
        var config = TestConfig.Of(inMemory);

        var mapping = PathMappingEnvConfig.GetMapping(config);

        Assert.NotNull(mapping);
        Assert.Equal("/downloads", mapping.QBittorrentPrefix);
        Assert.Equal("/scratch", mapping.JavinizerPrefix);
        Assert.Equal(@"D:\scratch", mapping.AppPrefix);
    }

    [Fact]
    public void PathMappingEnvConfig_GetMapping_AppPrefixOptional()
    {
        var inMemory = new Dictionary<string, string?>
        {
            ["PathMapping:QBittorrentPrefix"] = "/downloads",
            ["PathMapping:JavinizerPrefix"] = "/scratch"
        };
        var config = TestConfig.Of(inMemory);

        var mapping = PathMappingEnvConfig.GetMapping(config);

        Assert.NotNull(mapping);
        Assert.Null(mapping.AppPrefix);
    }

    [Fact]
    public void PathMappingEnvConfig_GetMapping_MissingRequiredPrefix_ReturnsNull()
    {
        var inMemory = new Dictionary<string, string?>
        {
            ["PathMapping:QBittorrentPrefix"] = "/downloads"
        };
        var config = TestConfig.Of(inMemory);

        var mapping = PathMappingEnvConfig.GetMapping(config);

        Assert.Null(mapping);
    }

    [Fact]
    public void PathMappingEnvConfig_GetMapping_EmptyReturnsNull()
    {
        var mapping = PathMappingEnvConfig.GetMapping(EmptyConfiguration);

        Assert.Null(mapping);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void PathMappingEnvConfig_GetMapping_EmptyAppPrefixNormalizesToNull(string? appPrefix)
    {
        var inMemory = new Dictionary<string, string?>
        {
            ["PathMapping:QBittorrentPrefix"] = "/downloads",
            ["PathMapping:JavinizerPrefix"] = "/scratch",
            ["PathMapping:AppPrefix"] = appPrefix,
        };
        var config = TestConfig.Of(inMemory);

        var mapping = PathMappingEnvConfig.GetMapping(config);

        Assert.NotNull(mapping);
        Assert.Null(mapping.AppPrefix);
    }

    [Fact]
    public async Task GetAllAsync_EnvConfigured_OverridesDbMappings()
    {
        using var factory = new TestDbContextFactory();
        var service = new PathMappingService(factory, EmptyConfiguration, QBittorrentWithCategory(null));
        await service.AddAsync("/downloads", "/scratch", @"D:\scratch");

        var inMemory = new Dictionary<string, string?>
        {
            ["PathMapping:QBittorrentPrefix"] = "/env-downloads",
            ["PathMapping:JavinizerPrefix"] = "/env-scratch"
        };
        var envConfig = TestConfig.Of(inMemory);
        var envService = new PathMappingService(factory, envConfig, QBittorrentWithCategory(null));

        var mappings = await envService.GetAllAsync();

        Assert.Single(mappings);
        Assert.Equal("/env-downloads", mappings[0].QBittorrentPrefix);
        Assert.Equal("/env-scratch", mappings[0].JavinizerPrefix);
    }

    [Fact]
    public async Task TranslateAsync_EnvConfigured_UsesEnvMappingInsteadOfDb()
    {
        using var factory = new TestDbContextFactory();
        var dbService = new PathMappingService(factory, EmptyConfiguration, QBittorrentWithCategory(null));
        await dbService.AddAsync("/downloads", "/db-scratch", appPrefix: null);

        var inMemory = new Dictionary<string, string?>
        {
            ["PathMapping:QBittorrentPrefix"] = "/downloads",
            ["PathMapping:JavinizerPrefix"] = "/env-scratch"
        };
        var envConfig = TestConfig.Of(inMemory);
        var envService = new PathMappingService(factory, envConfig, QBittorrentWithCategory(null));

        var result = await envService.TranslateAsync("/downloads/devr-041");

        Assert.Equal("/env-scratch/devr-041", result);
    }

    [Fact]
    public async Task TranslateAsync_PathInAnotherCategory_MapsThroughTheCategoryFolderParents()
    {
        using var factory = new TestDbContextFactory();
        var service = new PathMappingService(factory, EmptyConfiguration, QBittorrentWithCategory("javbuddy"));
        await service.AddAsync("/downloads/javbuddy", "/scratch/torrent/javbuddy", "/mnt/torrent/javbuddy");

        Assert.Equal("/scratch/torrent/tv/SNOS-509", await service.TranslateAsync("/downloads/tv/SNOS-509"));
        Assert.Equal("/mnt/torrent/tv/SNOS-509", await service.TranslateToAppPathAsync("/downloads/tv/SNOS-509"));
        Assert.Equal("/scratch/torrent/javbuddy/SNOS-509", await service.TranslateAsync("/downloads/javbuddy/SNOS-509"));
    }

    [Fact]
    public async Task TranslateAsync_CategoryMatchIgnoresCaseAndSiblingFolderNames()
    {
        using var factory = new TestDbContextFactory();
        var service = new PathMappingService(factory, EmptyConfiguration, QBittorrentWithCategory("JavBuddy"));
        await service.AddAsync("/downloads/javbuddy", "/scratch/torrent/javbuddy", appPrefix: null);

        // "javbuddy2" is a sibling folder, not inside the mapping: the parent fallback maps it.
        Assert.Equal("/scratch/torrent/javbuddy2/x", await service.TranslateAsync("/downloads/javbuddy2/x"));
    }

    [Fact]
    public async Task TranslateAsync_ExplicitMappingWinsOverTheCategoryParent()
    {
        using var factory = new TestDbContextFactory();
        var service = new PathMappingService(factory, EmptyConfiguration, QBittorrentWithCategory("javbuddy"));
        await service.AddAsync("/downloads/javbuddy", "/scratch/torrent/javbuddy", appPrefix: null);
        await service.AddAsync("/downloads/tv", "/media/tv", appPrefix: null);

        Assert.Equal("/media/tv/SNOS-509", await service.TranslateAsync("/downloads/tv/SNOS-509"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("movies")]
    public async Task TranslateAsync_NoCategoryOrMappingNotEndingInIt_LeavesOtherPathsUnchanged(string? category)
    {
        using var factory = new TestDbContextFactory();
        var service = new PathMappingService(factory, EmptyConfiguration, QBittorrentWithCategory(category));
        await service.AddAsync("/downloads/javbuddy", "/scratch/torrent/javbuddy", appPrefix: null);

        Assert.Equal("/downloads/tv/SNOS-509", await service.TranslateAsync("/downloads/tv/SNOS-509"));
    }

    [Fact]
    public async Task TranslateToAppPathAsync_AppPrefixNotEndingInCategory_LeavesOtherPathsUnchanged()
    {
        using var factory = new TestDbContextFactory();
        var service = new PathMappingService(factory, EmptyConfiguration, QBittorrentWithCategory("javbuddy"));
        await service.AddAsync("/downloads/javbuddy", "/scratch/torrent/javbuddy", "/mnt/jb");

        Assert.Equal("/scratch/torrent/tv/SNOS-509", await service.TranslateAsync("/downloads/tv/SNOS-509"));
        Assert.Equal("/downloads/tv/SNOS-509", await service.TranslateToAppPathAsync("/downloads/tv/SNOS-509"));
    }

    [Fact]
    public async Task TranslateToAppPathAsync_PathCoveredByAMappingWithoutAppPrefix_DoesNotFallBackToTheCategoryParent()
    {
        using var factory = new TestDbContextFactory();
        var service = new PathMappingService(factory, EmptyConfiguration, QBittorrentWithCategory("javbuddy"));
        await service.AddAsync("/downloads/javbuddy", "/scratch/torrent/javbuddy", "/mnt/t/javbuddy");
        await service.AddAsync("/downloads/tv", "/media/tv", appPrefix: null);

        Assert.Equal("/media/tv/X", await service.TranslateAsync("/downloads/tv/X"));
        Assert.Equal("/downloads/tv/X", await service.TranslateToAppPathAsync("/downloads/tv/X"));
    }

    [Fact]
    public async Task TranslateAsync_EnvConfiguredMapping_AlsoFallsBackToTheCategoryParent()
    {
        using var factory = new TestDbContextFactory();
        var envConfig = TestConfig.Of(
            ("PathMapping:QBittorrentPrefix", "/downloads/javbuddy/"),
            ("PathMapping:JavinizerPrefix", "/scratch/torrent/javbuddy"));
        var service = new PathMappingService(factory, envConfig, QBittorrentWithCategory("javbuddy"));

        Assert.Equal("/scratch/torrent/tv/X", await service.TranslateAsync("/downloads/tv/X"));
    }

    [Theory]
    [InlineData("/scratch/torrent/javbuddy", "javbuddy", "/scratch/torrent")]
    [InlineData(@"D:\torrent\javbuddy", "javbuddy", @"D:\torrent")]
    [InlineData("/downloads/jav/vr", "jav/vr", "/downloads")]
    [InlineData("/downloads/javbuddy", "movies", null)]
    [InlineData("/downloads/xjavbuddy", "javbuddy", null)]
    [InlineData("/javbuddy", "javbuddy", null)]
    public void ParentOfCategoryFolder_StripsOnlyAWholeTrailingCategoryFolder(string prefix, string category, string? expected) =>
        Assert.Equal(expected, PathMappingService.ParentOfCategoryFolder(prefix, category));
}

using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Jellyfin;
using Javbuddy.Services.MediaServer;
using Javbuddy.Services.Tasks;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using NSubstitute;

namespace Javbuddy.Tests.Services.Jellyfin;

public class JellyfinLinkServiceTests
{
    private static readonly DateTime CheckedAt = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime FarAway = new(2099, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static async Task<TestDbContextFactory> SeedAsync()
    {
        var factory = new TestDbContextFactory();
        await factory.AddRangeAsync(
            new Movie { Code = "AAA-001", Status = MovieStatus.Got, JellyfinItemId = "old-1", JellyfinServerId = "old", JellyfinLinkVerified = true, JellyfinCheckedAt = CheckedAt },
            new Movie { Code = "AAA-002", Status = MovieStatus.Got, JellyfinCheckedAt = CheckedAt, JellyfinRetryAt = FarAway },
            new Movie { Code = "AAA-003", Status = MovieStatus.Missing },
            new Actor { FirstName = "Yua", LastName = "Mikami", JellyfinPersonId = "old-p", JellyfinServerId = "old", JellyfinCheckedAt = CheckedAt },
            new Actor { FirstName = "Aoi", LastName = "Sora", JellyfinPersonId = "by-hand" },
            new Actor { FirstName = "Yui", LastName = "Hatano", JellyfinCheckedAt = CheckedAt, JellyfinRetryAt = FarAway });
        return factory;
    }

    [Fact]
    public async Task RemoveAllAsync_ClearsEveryLinkAndLookupTime_AndReturnsHowManyWereLinked()
    {
        using var factory = await SeedAsync();
        var service = TestServices.JellyfinLinkService(factory);
        Assert.Equal(new JellyfinLinkCounts(1, 2), await service.CountAsync());

        Assert.Equal(new JellyfinLinkCounts(1, 2), await service.RemoveAllAsync());

        Assert.Equal(new JellyfinLinkCounts(0, 0), await service.CountAsync());
        await using var db = await factory.CreateDbContextAsync();
        Assert.All(await db.Movies.ToListAsync(), m =>
            Assert.Equal((null, null, false, null, null), (m.JellyfinItemId, m.JellyfinServerId, m.JellyfinLinkVerified, m.JellyfinCheckedAt, m.JellyfinRetryAt)));
        Assert.All(await db.Actors.ToListAsync(), a =>
            Assert.Equal((null, null, null, null), (a.JellyfinPersonId, a.JellyfinServerId, a.JellyfinCheckedAt, a.JellyfinRetryAt)));
    }

    [Fact]
    public async Task ASyncAfterwards_LinksToTheNewServer_WithoutWaitingForARetry()
    {
        using var factory = await SeedAsync();
        await TestServices.JellyfinLinkService(factory).RemoveAllAsync();
        var client = Substitute.For<IJellyfinClient>();
        client.GetLookupSettingsAsync(Arg.Any<CancellationToken>()).Returns(new JellyfinSettings());
        client.TestConnectionAsync(Arg.Any<CancellationToken>()).Returns(new MediaServerTestResult(true, "ok", ServerId: "new"));
        client.LookupMovieAsync(Arg.Any<string>(), Arg.Any<JellyfinSettings>(), Arg.Any<CancellationToken>())
            .Returns(call => new MediaServerLookupResult(true, [new MediaServerItemDto { Id = $"new-{call.Arg<string>()}", Name = call.Arg<string>(), ServerId = "new" }], null));
        client.LookupPersonAsync(Arg.Any<string>(), Arg.Any<JellyfinSettings>(), Arg.Any<CancellationToken>())
            .Returns(new JellyfinPersonLookupResult(true, new JellyfinPersonDto { Id = "new-p", ServerId = "new" }));

        await TestServices.JellyfinLinkSyncTask(client, factory, TestConfig.Empty).RunAsync(CancellationToken.None, new Progress<TaskProgress>());

        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal(["new-AAA-001", "new-AAA-002", null], await db.Movies.OrderBy(m => m.Code).Select(m => m.JellyfinItemId).ToListAsync());
        Assert.All(await db.Actors.ToListAsync(), a => Assert.Equal(("new-p", "new"), (a.JellyfinPersonId, a.JellyfinServerId)));
    }

    [Fact]
    public async Task RemoveAllAsync_WaitsForAnActorMergeToFinish()
    {
        using var factory = await SeedAsync();
        var actorLock = new ActorEditLock();
        var service = TestServices.JellyfinLinkService(factory, actorLock: actorLock);
        Task<JellyfinLinkCounts> removing;
        using (await actorLock.TakeAsync(CancellationToken.None))
        {
            removing = service.RemoveAllAsync();
            Assert.False(removing.IsCompleted);
        }

        Assert.Equal(new JellyfinLinkCounts(1, 2), await removing);
    }

    [Fact]
    public async Task RemoveAllAsync_TellsOpenPages()
    {
        using var factory = await SeedAsync();
        var notifier = TestServices.MovieChangeNotifier();
        var notified = 0;
        notifier.Changed += () => notified++;

        await TestServices.JellyfinLinkService(factory, notifier).RemoveAllAsync();

        Assert.Equal(1, notified);
    }

    [Theory]
    [InlineData("movie match")]
    [InlineData("movie miss")]
    [InlineData("server id")]
    [InlineData("actor match")]
    [InlineData("actor miss")]
    public async Task RemoveAllAsync_WhileASyncAsksTheOldServer_StopsIt_AndItStoresNothingMore(string removedDuring)
    {
        using var factory = await SeedAsync();
        var removals = new JellyfinLinkRemovals();
        var service = TestServices.JellyfinLinkService(factory, linkRemovals: removals);
        var removed = false;
        async Task RemoveOnceAsync(bool now)
        {
            if (!now || removed) return;
            removed = true;
            await service.RemoveAllAsync();
        }

        await using (var db = await factory.CreateDbContextAsync())
        {
            // Everything unlinked is due.
            await db.Movies.ExecuteUpdateAsync(s => s.SetProperty(m => m.JellyfinRetryAt, (DateTime?)null));
            await db.Actors.ExecuteUpdateAsync(s => s.SetProperty(a => a.JellyfinRetryAt, (DateTime?)null));
        }
        var client = Substitute.For<IJellyfinClient>();
        client.GetLookupSettingsAsync(Arg.Any<CancellationToken>()).Returns(new JellyfinSettings());
        client.TestConnectionAsync(Arg.Any<CancellationToken>()).Returns(new MediaServerTestResult(true, "ok", ServerId: "old"));
        client.LookupMovieAsync(Arg.Any<string>(), Arg.Any<JellyfinSettings>(), Arg.Any<CancellationToken>()).Returns(async call =>
        {
            await RemoveOnceAsync(removedDuring.StartsWith("movie", StringComparison.Ordinal));
            var code = call.Arg<string>();
            List<MediaServerItemDto> items = removedDuring == "movie miss" ? [] : [new MediaServerItemDto { Id = $"old-{code}", Name = code, ServerId = "old" }];
            return new MediaServerLookupResult(true, items, null);
        });
        client.GetServerIdAsync(Arg.Any<CancellationToken>()).Returns(async _ =>
        {
            await RemoveOnceAsync(removedDuring == "server id");
            return (string?)"old";
        });
        client.LookupPersonAsync(Arg.Any<string>(), Arg.Any<JellyfinSettings>(), Arg.Any<CancellationToken>()).Returns(async _ =>
        {
            await RemoveOnceAsync(removedDuring.StartsWith("actor", StringComparison.Ordinal));
            return new JellyfinPersonLookupResult(true, removedDuring == "actor miss" ? null : new JellyfinPersonDto { Id = "old-p2", ServerId = "old" });
        });

        var summary = await TestServices.JellyfinLinkSyncTask(client, factory, TestConfig.Empty, linkRemovals: removals)
            .RunAsync(CancellationToken.None, new Progress<TaskProgress>());

        Assert.True(removed);
        Assert.Contains("links were removed meanwhile", summary);
        await using var check = await factory.CreateDbContextAsync();
        Assert.All(await check.Movies.ToListAsync(), m =>
            Assert.Equal((null, null, null, null), (m.JellyfinItemId, m.JellyfinServerId, m.JellyfinCheckedAt, m.JellyfinRetryAt)));
        Assert.All(await check.Actors.ToListAsync(), a =>
            Assert.Equal((null, null, null, null), (a.JellyfinPersonId, a.JellyfinServerId, a.JellyfinCheckedAt, a.JellyfinRetryAt)));
    }
}

using Javbuddy.Models;
using Javbuddy.Services.Jellyfin;
using Javbuddy.Services.MediaServer;
using Javbuddy.Services.Tasks;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace Javbuddy.Tests.Services.Tasks;

/// <summary>Coverage for progress reporting added so System &gt; Tasks (and the sidebar's
/// active-task indicator) show live "checked X / Y" progress instead of a silent
/// "running" row for the whole sync.</summary>
public class JellyfinLinkSyncTaskTests
{
    private sealed class RecordingProgress : IProgress<TaskProgress>
    {
        public List<TaskProgress> Reports { get; } = new();
        public void Report(TaskProgress value) => Reports.Add(value);
    }

    private static IJellyfinClient ReachableJellyfin()
    {
        var client = Substitute.For<IJellyfinClient>();
        client.GetLookupSettingsAsync(Arg.Any<CancellationToken>()).Returns(new JellyfinSettings());
        client.TestConnectionAsync(Arg.Any<CancellationToken>()).Returns(new MediaServerTestResult(true, "ok", ServerId: "srv"));
        client.LookupMovieAsync(Arg.Any<string>(), Arg.Any<JellyfinSettings>(), Arg.Any<CancellationToken>())
            .Returns(new MediaServerLookupResult(true, [], null));
        client.LookupPersonAsync(Arg.Any<string>(), Arg.Any<JellyfinSettings>(), Arg.Any<CancellationToken>())
            .Returns(new JellyfinPersonLookupResult(true, null));
        return client;
    }

    private static async Task<string?> RunAsync(IJellyfinClient client, TestDbContextFactory factory) =>
        await TestServices.JellyfinLinkSyncTask(client, factory, EmptyConfiguration()).RunAsync(CancellationToken.None, new RecordingProgress());

    private static IConfiguration EmptyConfiguration() => TestConfig.Empty;

    [Fact]
    public async Task RunAsync_ReportsProgressForEachMovieChecked()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddRangeAsync(
            new Movie { Code = "AAA-001", Status = MovieStatus.Got },
            new Movie { Code = "AAA-002", Status = MovieStatus.Got },
            new Movie { Code = "AAA-003", Status = MovieStatus.Got });

        var jellyfinClient = ReachableJellyfin();
        jellyfinClient.LookupMovieAsync(Arg.Any<string>(), Arg.Any<JellyfinSettings>(), Arg.Any<CancellationToken>())
            .Returns(new MediaServerLookupResult(true, new List<MediaServerItemDto>(), null));

        var task = TestServices.JellyfinLinkSyncTask(jellyfinClient, factory, EmptyConfiguration());
        var progress = new RecordingProgress();

        await task.RunAsync(CancellationToken.None, progress);

        Assert.Equal(3, progress.Reports.Count);
        Assert.Equal(new[] { 1, 2, 3 }, progress.Reports.Select(r => r.Current));
        Assert.All(progress.Reports, r => Assert.Equal(3, r.Total));
        Assert.All(progress.Reports, r => Assert.Equal("Checking Jellyfin", r.Stage));
    }

    [Fact]
    public async Task RunAsync_ConnectionFirstSavedWhileTheStatsAre_KeepsBothInOneRow()
    {
        var before = new BeforeNextSave();
        using var factory = TestDbContextFactory.WithConnectionPerContext(before);
        Task? save = null;
        before.Do(async () =>
        {
            save = TestServices.ConnectionSettingsSaveService(factory).SaveJellyfinConnectionAsync(new JellyfinSettings { BaseUrl = "http://jellyfin.test" });
            await Task.WhenAny(save, Task.Delay(TimeSpan.FromSeconds(1)));
        });

        await RunAsync(ReachableJellyfin(), factory);
        await save!;

        await using var db = await factory.CreateDbContextAsync();
        var row = await db.JellyfinSettings.SingleAsync();
        Assert.Equal("http://jellyfin.test", row.BaseUrl);
        Assert.NotNull(row.LastLinkSyncAt);
    }

    [Fact]
    public async Task RunAsync_JellyfinDisabled_ReturnsSkippedSummary()
    {
        using var factory = new TestDbContextFactory();
        var jellyfinClient = Substitute.For<IJellyfinClient>();
        jellyfinClient.GetLookupSettingsAsync(Arg.Any<CancellationToken>()).Returns((JellyfinSettings?)null);

        var task = TestServices.JellyfinLinkSyncTask(jellyfinClient, factory, EmptyConfiguration());
        var progress = new RecordingProgress();

        var summary = await task.RunAsync(CancellationToken.None, progress);

        Assert.Empty(progress.Reports);
        Assert.Equal("skipped — Jellyfin integration is disabled", summary);
    }

    [Fact]
    public async Task RunAsync_LinksUnlinkedActors_WhenFoundInJellyfin()
    {
        using var factory = new TestDbContextFactory();
        var actor1 = new Actor { FirstName = "Mikami Yua", JellyfinPersonId = null };
        var actor2 = new Actor { FirstName = "Remu", JellyfinPersonId = "existing-id" };
        await factory.AddRangeAsync(actor1, actor2);
        var actor1Id = actor1.Id;
        var actor2Id = actor2.Id;

        var jellyfinClient = ReachableJellyfin();
        jellyfinClient.LookupPersonAsync("Mikami Yua", Arg.Any<JellyfinSettings>(), Arg.Any<CancellationToken>())
            .Returns(new JellyfinPersonLookupResult(true, new JellyfinPersonDto { Id = "jf-person-123", Name = "Mikami Yua" }));

        var task = TestServices.JellyfinLinkSyncTask(jellyfinClient, factory, EmptyConfiguration());
        var progress = new RecordingProgress();

        var summary = await task.RunAsync(CancellationToken.None, progress);

        await using (var db = await factory.CreateDbContextAsync())
        {
            var updatedActor1 = await db.Actors.FindAsync(actor1Id);
            var updatedActor2 = await db.Actors.FindAsync(actor2Id);
            Assert.NotNull(updatedActor1);
            Assert.Equal("jf-person-123", updatedActor1.JellyfinPersonId);
            Assert.NotNull(updatedActor2);
            Assert.Equal("existing-id", updatedActor2.JellyfinPersonId);

            var settings = await db.JellyfinSettings.FirstOrDefaultAsync();
            Assert.NotNull(settings);
            Assert.Equal(1, settings.LastLinkSyncChecked);
            Assert.Equal(1, settings.LastLinkSyncMatched);
        }

        Assert.NotNull(summary);
        Assert.Contains("actors: 1/1", summary);
        await jellyfinClient.DidNotReceive().LookupPersonAsync("Remu", Arg.Any<JellyfinSettings>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RunAsync_StoresThePersonsServerId_WhenLinkingAnActor()
    {
        using var factory = new TestDbContextFactory();
        var actorId = (await factory.AddAsync(new Actor { FirstName = "Mikami Yua" })).Id;

        var jellyfinClient = ReachableJellyfin();
        jellyfinClient.LookupPersonAsync("Mikami Yua", Arg.Any<JellyfinSettings>(), Arg.Any<CancellationToken>())
            .Returns(new JellyfinPersonLookupResult(true, new JellyfinPersonDto { Id = "jf-person-123", ServerId = "server-from-person" }));

        await TestServices.JellyfinLinkSyncTask(jellyfinClient, factory, EmptyConfiguration()).RunAsync(CancellationToken.None, new RecordingProgress());

        await using var verify = await factory.CreateDbContextAsync();
        Assert.Equal("server-from-person", (await verify.Actors.FindAsync(actorId))!.JellyfinServerId);
        await jellyfinClient.DidNotReceive().GetServerIdAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RunAsync_FallsBackToTheServersId_WhenThePersonHasNoServerId()
    {
        using var factory = new TestDbContextFactory();
        var actorId = (await factory.AddAsync(new Actor { FirstName = "Mikami Yua" })).Id;

        var jellyfinClient = ReachableJellyfin();
        jellyfinClient.GetServerIdAsync(Arg.Any<CancellationToken>()).Returns("server-from-system-info");
        jellyfinClient.LookupPersonAsync("Mikami Yua", Arg.Any<JellyfinSettings>(), Arg.Any<CancellationToken>())
            .Returns(new JellyfinPersonLookupResult(true, new JellyfinPersonDto { Id = "jf-person-123" }));

        await TestServices.JellyfinLinkSyncTask(jellyfinClient, factory, EmptyConfiguration()).RunAsync(CancellationToken.None, new RecordingProgress());

        await using var verify = await factory.CreateDbContextAsync();
        Assert.Equal("server-from-system-info", (await verify.Actors.FindAsync(actorId))!.JellyfinServerId);
    }

    [Fact]
    public async Task RunAsync_BackfillsTheServerId_OfLinkedActorsMissingOne_WithASingleServerIdRead()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddRangeAsync(
            new Actor { FirstName = "A", JellyfinPersonId = "p-a" },
            new Actor { FirstName = "B", JellyfinPersonId = "p-b" },
            new Actor { FirstName = "C", JellyfinPersonId = "p-c", JellyfinServerId = "kept-server" },
            new Actor { FirstName = "D" });

        var jellyfinClient = ReachableJellyfin();
        jellyfinClient.GetServerIdAsync(Arg.Any<CancellationToken>()).Returns("server-1");

        await TestServices.JellyfinLinkSyncTask(jellyfinClient, factory, EmptyConfiguration()).RunAsync(CancellationToken.None, new RecordingProgress());

        await using var verify = await factory.CreateDbContextAsync();
        var byName = await verify.Actors.ToDictionaryAsync(a => a.FirstName, a => a.JellyfinServerId);
        Assert.Equal("server-1", byName["A"]);
        Assert.Equal("server-1", byName["B"]);
        Assert.Equal("kept-server", byName["C"]);
        Assert.Null(byName["D"]);
        await jellyfinClient.Received(1).GetServerIdAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RunAsync_DoesNotReadTheServerId_WhenNoLinkedActorNeedsOne()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddAsync(new Actor { FirstName = "C", JellyfinPersonId = "p-c", JellyfinServerId = "s" });

        var jellyfinClient = ReachableJellyfin();

        await TestServices.JellyfinLinkSyncTask(jellyfinClient, factory, EmptyConfiguration()).RunAsync(CancellationToken.None, new RecordingProgress());

        await jellyfinClient.DidNotReceive().GetServerIdAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RunAsync_MatchesActorByAlias_WhenDisplayNameNotFound()
    {
        using var factory = new TestDbContextFactory();
        var actor = new Actor
        {
            FirstName = "Primary Name"
        };
        actor.Aliases.Add(new ActorAlias { Name = "Known Alias" });
        await factory.AddAsync(actor);
        var actorId = actor.Id;

        var jellyfinClient = ReachableJellyfin();
        jellyfinClient.LookupPersonAsync("Primary Name", Arg.Any<JellyfinSettings>(), Arg.Any<CancellationToken>()).Returns(new JellyfinPersonLookupResult(true, null));
        jellyfinClient.LookupPersonAsync("Known Alias", Arg.Any<JellyfinSettings>(), Arg.Any<CancellationToken>())
            .Returns(new JellyfinPersonLookupResult(true, new JellyfinPersonDto { Id = "jf-alias-456", Name = "Known Alias" }));

        var task = TestServices.JellyfinLinkSyncTask(jellyfinClient, factory, EmptyConfiguration());
        var progress = new RecordingProgress();

        await task.RunAsync(CancellationToken.None, progress);

        await using (var db = await factory.CreateDbContextAsync())
        {
            var updated = await db.Actors.FindAsync(actorId);
            Assert.NotNull(updated);
            Assert.Equal("jf-alias-456", updated.JellyfinPersonId);
        }
    }

    [Fact]
    public async Task RunAsync_WhenMoviesMatched_NotifiesMovieChangeNotifier()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddAsync(new Movie { Code = "AAA-001", Status = MovieStatus.Got });

        var jellyfinClient = ReachableJellyfin();
        jellyfinClient.LookupMovieAsync("AAA-001", Arg.Any<JellyfinSettings>(), Arg.Any<CancellationToken>())
            .Returns(new MediaServerLookupResult(true, new List<MediaServerItemDto>
            {
                new() { Id = "jf-1", Name = "AAA-001 Match", ServerId = "srv-1" }
            }, null));

        var notifier = TestServices.MovieChangeNotifier();
        var notified = false;
        notifier.Changed += () => notified = true;

        var task = TestServices.JellyfinLinkSyncTask(jellyfinClient, factory, EmptyConfiguration(), notifier);
        var progress = new RecordingProgress();

        await task.RunAsync(CancellationToken.None, progress);

        Assert.True(notified);
        await using (var verifyDb = await factory.CreateDbContextAsync())
        {
            var movie = await verifyDb.Movies.SingleAsync();
            Assert.Equal("jf-1", movie.JellyfinItemId);
        }
    }

    [Fact]
    public async Task RunAsync_JellyfinUnreachable_SkipsWithoutLookingAnythingUp()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddAsync(new Movie { Code = "AAA-001", Status = MovieStatus.Got });
        var jellyfinClient = Substitute.For<IJellyfinClient>();
        jellyfinClient.GetLookupSettingsAsync(Arg.Any<CancellationToken>()).Returns(new JellyfinSettings());
        jellyfinClient.TestConnectionAsync(Arg.Any<CancellationToken>()).Returns(new MediaServerTestResult(false, "timed out"));

        var summary = await TestServices.JellyfinLinkSyncTask(jellyfinClient, factory, EmptyConfiguration()).RunAsync(CancellationToken.None, new RecordingProgress());

        Assert.Contains("not reachable", summary);
        await jellyfinClient.DidNotReceive().LookupMovieAsync(Arg.Any<string>(), Arg.Any<JellyfinSettings>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RunAsync_ConsecutiveLookupFailures_StopTheRunAndSkipActors()
    {
        using var factory = new TestDbContextFactory();
        await using (var db = await factory.CreateDbContextAsync())
        {
            for (var i = 1; i <= 6; i++) db.Movies.Add(new Movie { Code = $"AAA-00{i}", Status = MovieStatus.Got });
            db.Actors.Add(new Actor { FirstName = "Yua", LastName = "Mikami" });
            await db.SaveChangesAsync();
        }
        var jellyfinClient = ReachableJellyfin();
        jellyfinClient.LookupMovieAsync(Arg.Any<string>(), Arg.Any<JellyfinSettings>(), Arg.Any<CancellationToken>())
            .Returns(new MediaServerLookupResult(false, null, "timed out"));

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(jellyfinClient, factory));

        Assert.Contains("stopped after 3 consecutive failed lookups", failure.Message);
        await jellyfinClient.Received(3).LookupMovieAsync(Arg.Any<string>(), Arg.Any<JellyfinSettings>(), Arg.Any<CancellationToken>());
        await jellyfinClient.DidNotReceive().LookupPersonAsync(Arg.Any<string>(), Arg.Any<JellyfinSettings>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunAsync_StoppedByFailedLookups_IsAFailedRun_AndKeepsTheLinksFoundBefore(bool duringActors)
    {
        using var factory = new TestDbContextFactory();
        await factory.AddRangeAsync(Enumerable.Range(1, 4).Select(i => new Movie { Code = $"AAA-00{i}", Status = MovieStatus.Got }).ToArray<object>());
        await factory.AddRangeAsync(Enumerable.Range(1, 4).Select(i => new Actor { FirstName = $"First{i}" }).ToArray<object>());
        var lookups = 0;
        var jellyfinClient = ReachableJellyfin();
        jellyfinClient.LookupMovieAsync(Arg.Any<string>(), Arg.Any<JellyfinSettings>(), Arg.Any<CancellationToken>())
            .Returns(call => duringActors || ++lookups == 1
                ? new MediaServerLookupResult(true, [new MediaServerItemDto { Id = "item", ServerId = "srv", Name = call.ArgAt<string>(0) }], null)
                : new MediaServerLookupResult(false, null, "timed out"));
        jellyfinClient.LookupPersonAsync(Arg.Any<string>(), Arg.Any<JellyfinSettings>(), Arg.Any<CancellationToken>())
            .Returns(_ => ++lookups == 1
                ? new JellyfinPersonLookupResult(true, new JellyfinPersonDto { Id = "person", ServerId = "srv" })
                : new JellyfinPersonLookupResult(false, null));
        using var metrics = TestServices.JavbuddyMetrics();
        var runner = TestServices.ScheduledTaskRunner(factory, metrics, TestServices.ScheduledTaskChangeNotifier(),
            new ScheduledTaskCancellationRegistry(), new ScheduledTaskRunTracker(TimeProvider.System), NullLogger<ScheduledTaskRunner>.Instance);

        await runner.RunAsync(TestServices.JellyfinLinkSyncTask(jellyfinClient, factory, EmptyConfiguration()), CancellationToken.None);

        await using var db = await factory.CreateDbContextAsync();
        var run = await db.ScheduledTaskRuns.SingleAsync();
        var counts = duringActors ? "checked 8, linked 5" : "checked 4, linked 1";
        Assert.Equal((false, ScheduledTaskOutcome.Failed, null), (run.Success, run.Outcome, run.ResultSummary));
        Assert.Equal($"stopped after 3 consecutive failed lookups — Jellyfin stopped responding; {counts}", run.ErrorMessage);
        Assert.Equal(duringActors ? 4 : 1, await db.Movies.CountAsync(m => m.JellyfinItemId == "item"));
        Assert.Equal(duringActors ? 1 : 0, await db.Actors.CountAsync(a => a.JellyfinPersonId == "person"));
    }

    [Fact]
    public async Task RunAsync_ASuccessfulLookupResetsTheFailureStreak()
    {
        using var factory = new TestDbContextFactory();
        await using (var db = await factory.CreateDbContextAsync())
        {
            for (var i = 1; i <= 6; i++) db.Movies.Add(new Movie { Code = $"AAA-00{i}", Status = MovieStatus.Got });
            await db.SaveChangesAsync();
        }
        var jellyfinClient = ReachableJellyfin();
        var fail = new MediaServerLookupResult(false, null, "x");
        var ok = new MediaServerLookupResult(true, new List<MediaServerItemDto>(), null);
        jellyfinClient.LookupMovieAsync(Arg.Any<string>(), Arg.Any<JellyfinSettings>(), Arg.Any<CancellationToken>())
            .Returns(fail, fail, ok, fail, fail, ok);

        var summary = await TestServices.JellyfinLinkSyncTask(jellyfinClient, factory, EmptyConfiguration()).RunAsync(CancellationToken.None, new RecordingProgress());

        Assert.DoesNotContain("stopped", summary);
        await jellyfinClient.Received(6).LookupMovieAsync(Arg.Any<string>(), Arg.Any<JellyfinSettings>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RunAsync_NeverLooksUpAnUnidentifiedPerformer_InJellyfin()
    {
        using var factory = new TestDbContextFactory();
        await using (var db = await factory.CreateDbContextAsync())
        {
            var movie = new Movie { Code = "AAA-001", Status = MovieStatus.Got };
            db.Movies.Add(movie);
            await db.SaveChangesAsync();
            db.Actors.Add(new Actor { FirstName = "Redhead", LastName = "AAA-001", PlaceholderMovieId = movie.Id });
            await db.SaveChangesAsync();
        }
        var jellyfinClient = ReachableJellyfin();
        jellyfinClient.LookupMovieAsync(Arg.Any<string>(), Arg.Any<JellyfinSettings>(), Arg.Any<CancellationToken>())
            .Returns(new MediaServerLookupResult(true, new List<MediaServerItemDto>(), null));

        await TestServices.JellyfinLinkSyncTask(jellyfinClient, factory, EmptyConfiguration()).RunAsync(CancellationToken.None, new RecordingProgress());

        await jellyfinClient.DidNotReceive().LookupPersonAsync(Arg.Any<string>(), Arg.Any<JellyfinSettings>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RunAsync_LooksUpOnlyGotMovies()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddRangeAsync(
            new Movie { Code = "AAA-001", Status = MovieStatus.Got },
            new Movie { Code = "AAA-002", Status = MovieStatus.Missing });
        var jellyfinClient = ReachableJellyfin();

        Assert.Equal("checked 1, linked 0", await RunAsync(jellyfinClient, factory));

        await jellyfinClient.Received(1).LookupMovieAsync("AAA-001", Arg.Any<JellyfinSettings>(), Arg.Any<CancellationToken>());
        await jellyfinClient.DidNotReceive().LookupMovieAsync("AAA-002", Arg.Any<JellyfinSettings>(), Arg.Any<CancellationToken>());
        await jellyfinClient.Received(1).GetLookupSettingsAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RunAsync_SkipsAHitForAnotherCode_AndLinksTheRealOne()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddRangeAsync(
            new Movie { Code = "ABP-123", Status = MovieStatus.Got },
            new Movie { Code = "XYZ-10", Status = MovieStatus.Got });
        var jellyfinClient = ReachableJellyfin();
        jellyfinClient.LookupMovieAsync("ABP-123", Arg.Any<JellyfinSettings>(), Arg.Any<CancellationToken>())
            .Returns(new MediaServerLookupResult(true,
                [new() { Id = "wrong", Name = "ABP-1234 Other" }, new() { Id = "right", Name = "ABP-123 Title" }], null));
        jellyfinClient.LookupMovieAsync("XYZ-10", Arg.Any<JellyfinSettings>(), Arg.Any<CancellationToken>())
            .Returns(new MediaServerLookupResult(true, [new() { Id = "wrong", Name = "XYZ-100 Other" }], null));

        await RunAsync(jellyfinClient, factory);

        await using var verify = await factory.CreateDbContextAsync();
        var movies = await verify.Movies.ToDictionaryAsync(m => m.Code);
        Assert.Equal("right", movies["ABP-123"].JellyfinItemId);
        Assert.Null(movies["ABP-123"].JellyfinRetryAt);
        Assert.Null(movies["XYZ-10"].JellyfinItemId);
        Assert.NotNull(movies["XYZ-10"].JellyfinCheckedAt);
        Assert.NotNull(movies["XYZ-10"].JellyfinRetryAt);
    }

    // previousWaitHours null: never looked up. The default interval is 6 hours, the longest wait 7 days.
    [Theory]
    [InlineData(null, 6)]
    [InlineData(6, 12)]
    [InlineData(48, 96)]
    [InlineData(96, 168)]
    [InlineData(168, 168)]
    public async Task RunAsync_AMiss_DoublesTheWait_ForMoviesAndActors(int? previousWaitHours, int expectedHours)
    {
        using var factory = new TestDbContextFactory();
        var retryAt = DateTime.UtcNow.AddMinutes(-1);
        DateTime? previousRetry = previousWaitHours is null ? null : retryAt;
        DateTime? previousCheck = previousWaitHours is { } hours ? retryAt.AddHours(-hours) : null;
        await factory.AddRangeAsync(
            new Movie { Code = "AAA-001", Status = MovieStatus.Got, JellyfinCheckedAt = previousCheck, JellyfinRetryAt = previousRetry },
            new Actor { FirstName = "Yua", JellyfinCheckedAt = previousCheck, JellyfinRetryAt = previousRetry });
        var jellyfinClient = ReachableJellyfin();
        var before = DateTime.UtcNow;

        await RunAsync(jellyfinClient, factory);
        await using (var verify = await factory.CreateDbContextAsync())
        {
            var expected = before.AddHours(expectedHours);
            Assert.Equal(expected, (await verify.Movies.SingleAsync()).JellyfinRetryAt!.Value, TimeSpan.FromMinutes(1));
            Assert.Equal(expected, (await verify.Actors.SingleAsync()).JellyfinRetryAt!.Value, TimeSpan.FromMinutes(1));
        }

        // Not due yet, so the next run asks Jellyfin nothing.
        jellyfinClient.ClearReceivedCalls();
        await RunAsync(jellyfinClient, factory);
        await jellyfinClient.DidNotReceive().LookupMovieAsync(Arg.Any<string>(), Arg.Any<JellyfinSettings>(), Arg.Any<CancellationToken>());
        await jellyfinClient.DidNotReceive().LookupPersonAsync(Arg.Any<string>(), Arg.Any<JellyfinSettings>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task RunAsync_ABackedOffActor_IsLookedUpEarly_AfterANewAliasOrALinkedMovie(bool newAlias, bool movieLinked)
    {
        using var factory = new TestDbContextFactory();
        var now = DateTime.UtcNow;
        await using (var db = await factory.CreateDbContextAsync())
        {
            Actor BackedOff(string name) => new() { FirstName = name, JellyfinCheckedAt = now.AddDays(-1), JellyfinRetryAt = now.AddDays(3) };
            var changed = BackedOff("Changed");
            var unchanged = BackedOff("Unchanged");
            foreach (var actor in new[] { changed, unchanged })
            {
                actor.Aliases.Add(new ActorAlias { Name = $"Old {actor.FirstName}", CreatedAt = now.AddDays(-2) });
            }
            if (newAlias) changed.Aliases.Add(new ActorAlias { Name = "New alias", CreatedAt = now.AddHours(-1) });
            var movie = new Movie
            {
                Code = "AAA-001",
                Status = MovieStatus.Got,
                JellyfinItemId = "item",
                JellyfinLinkVerified = true,
                JellyfinCheckedAt = movieLinked ? now.AddHours(-1) : now.AddDays(-2),
            };
            db.AddRange(changed, unchanged, movie);
            await db.SaveChangesAsync();
            db.MovieActors.Add(new MovieActor { MovieId = movie.Id, ActorId = changed.Id });
            await db.SaveChangesAsync();
        }
        var jellyfinClient = ReachableJellyfin();

        await RunAsync(jellyfinClient, factory);

        await jellyfinClient.Received(1).LookupPersonAsync("Changed", Arg.Any<JellyfinSettings>(), Arg.Any<CancellationToken>());
        await jellyfinClient.DidNotReceive().LookupPersonAsync("Unchanged", Arg.Any<JellyfinSettings>(), Arg.Any<CancellationToken>());
        await using var verify = await factory.CreateDbContextAsync();
        var retry = (await verify.Actors.SingleAsync(a => a.FirstName == "Changed")).JellyfinRetryAt!.Value;
        Assert.Equal(now.AddHours(6), retry, TimeSpan.FromMinutes(1)); // the back-off starts over
    }

    [Fact]
    public async Task RunAsync_AMiss_StoresTheFullWait_HoweverLongTheRunTook()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddRangeAsync(new Movie { Code = "AAA-001", Status = MovieStatus.Got }, new Actor { FirstName = "Yua" });
        var jellyfinClient = ReachableJellyfin();
        jellyfinClient.LookupMovieAsync(Arg.Any<string>(), Arg.Any<JellyfinSettings>(), Arg.Any<CancellationToken>())
            .Returns(async _ => { await Task.Delay(50); return new MediaServerLookupResult(true, [], null); });
        jellyfinClient.LookupPersonAsync(Arg.Any<string>(), Arg.Any<JellyfinSettings>(), Arg.Any<CancellationToken>())
            .Returns(async _ => { await Task.Delay(50); return new JellyfinPersonLookupResult(true, null); });

        await RunAsync(jellyfinClient, factory);

        // The next miss doubles the time between the two, so it must not lose what the lookups took.
        await using var verify = await factory.CreateDbContextAsync();
        var movie = await verify.Movies.SingleAsync();
        var actor = await verify.Actors.SingleAsync();
        Assert.Equal(TimeSpan.FromHours(6), movie.JellyfinRetryAt!.Value - movie.JellyfinCheckedAt!.Value);
        Assert.Equal(TimeSpan.FromHours(6), actor.JellyfinRetryAt!.Value - actor.JellyfinCheckedAt!.Value);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RunAsync_AnActorChangedDuringTheirLookup_IsLookedUpAgainNextRun(bool renamed)
    {
        using var factory = new TestDbContextFactory();
        await factory.AddAsync(new Actor { FirstName = "Before" });
        var jellyfinClient = ReachableJellyfin();
        jellyfinClient.LookupPersonAsync("Before", Arg.Any<JellyfinSettings>(), Arg.Any<CancellationToken>())
            .Returns(async _ =>
            {
                await using var db = await factory.CreateDbContextAsync();
                var actor = await db.Actors.Include(a => a.Aliases).SingleAsync();
                if (renamed) actor.FirstName = "After";
                else if (actor.Aliases.Count == 0) actor.Aliases.Add(new ActorAlias { Name = "After" });
                await db.SaveChangesAsync();
                return new JellyfinPersonLookupResult(true, null);
            });

        await RunAsync(jellyfinClient, factory);
        await jellyfinClient.DidNotReceive().LookupPersonAsync("After", Arg.Any<JellyfinSettings>(), Arg.Any<CancellationToken>());
        await RunAsync(jellyfinClient, factory);

        await jellyfinClient.Received(1).LookupPersonAsync("After", Arg.Any<JellyfinSettings>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RunAsync_FailedLookups_AreNotRecordedAsMisses_AndStopTheActorPass()
    {
        using var factory = new TestDbContextFactory();
        await using (var db = await factory.CreateDbContextAsync())
        {
            db.Movies.Add(new Movie { Code = "AAA-001", Status = MovieStatus.Got });
            for (var i = 1; i <= 5; i++) db.Actors.Add(new Actor { FirstName = $"First{i}", LastName = $"Last{i}" });
            await db.SaveChangesAsync();
        }
        var jellyfinClient = ReachableJellyfin();
        jellyfinClient.LookupMovieAsync(Arg.Any<string>(), Arg.Any<JellyfinSettings>(), Arg.Any<CancellationToken>())
            .Returns(new MediaServerLookupResult(false, null, "timed out"));
        jellyfinClient.LookupPersonAsync(Arg.Any<string>(), Arg.Any<JellyfinSettings>(), Arg.Any<CancellationToken>())
            .Returns(new JellyfinPersonLookupResult(false, null));

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(jellyfinClient, factory));

        Assert.Contains("stopped after 3 consecutive failed lookups", failure.Message);
        await jellyfinClient.Received(3).LookupPersonAsync(Arg.Any<string>(), Arg.Any<JellyfinSettings>(), Arg.Any<CancellationToken>());
        await using var verify = await factory.CreateDbContextAsync();
        Assert.Null((await verify.Movies.SingleAsync()).JellyfinCheckedAt);
        Assert.All(await verify.Actors.ToListAsync(), a => Assert.Null(a.JellyfinCheckedAt));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // JSON, but without Jellyfin's server id
    public async Task RunAsync_NoAnswerFromJellyfin_KeepsTheLinksOfOlderVersions(bool answered)
    {
        using var factory = new TestDbContextFactory();
        await SeedLinkedAsync(factory, verified: false, "AAA-001");
        var jellyfinClient = ReachableJellyfin();
        jellyfinClient.TestConnectionAsync(Arg.Any<CancellationToken>()).Returns(new MediaServerTestResult(answered, ""));

        await RunAsync(jellyfinClient, factory);

        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal("old", (await db.Movies.SingleAsync()).JellyfinItemId);
    }

    [Fact]
    public async Task RunAsync_JellyfinStopsAfterTheOldLinksWereCleared_TheNextRunLinksThem()
    {
        string[] codes = ["AAA-001", "AAA-002", "AAA-003", "AAA-004"];
        using var factory = new TestDbContextFactory();
        await SeedLinkedAsync(factory, verified: false, codes);
        var jellyfinClient = ReachableJellyfin();
        jellyfinClient.LookupMovieAsync(Arg.Any<string>(), Arg.Any<JellyfinSettings>(), Arg.Any<CancellationToken>())
            .Returns(new MediaServerLookupResult(false, [], "down"));

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(jellyfinClient, factory));
        Assert.StartsWith("cleared 4 movie links made by an older version; stopped after ", failure.Message);

        jellyfinClient.LookupMovieAsync(Arg.Any<string>(), Arg.Any<JellyfinSettings>(), Arg.Any<CancellationToken>())
            .Returns(call => new MediaServerLookupResult(true, [new MediaServerItemDto { Id = "new", ServerId = "srv", Name = call.ArgAt<string>(0) }], null));
        Assert.Equal("checked 4, linked 4", await RunAsync(jellyfinClient, factory));

        await using var db = await factory.CreateDbContextAsync();
        Assert.All(await db.Movies.ToListAsync(), m => Assert.Equal(("new", true), (m.JellyfinItemId, m.JellyfinLinkVerified)));
    }

    [Fact]
    public async Task RunAsync_LinksOfThisVersion_AreNotClearedOrLookedUp()
    {
        using var factory = new TestDbContextFactory();
        await SeedLinkedAsync(factory, verified: true, "AAA-001");
        var jellyfinClient = ReachableJellyfin();

        Assert.Equal("checked 0, linked 0", await RunAsync(jellyfinClient, factory));

        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal("old", (await db.Movies.SingleAsync()).JellyfinItemId);
    }

    private static async Task SeedLinkedAsync(TestDbContextFactory factory, bool verified, params string[] codes)
    {
        await using var db = await factory.CreateDbContextAsync();
        db.Movies.AddRange(codes.Select(code => new Movie
        {
            Code = code,
            Status = MovieStatus.Got,
            JellyfinItemId = "old",
            JellyfinServerId = "srv",
            JellyfinLinkVerified = verified,
        }));
        await db.SaveChangesAsync();
    }
}

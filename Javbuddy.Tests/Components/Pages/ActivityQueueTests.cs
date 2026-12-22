using Bunit;
using Javbuddy.Components.Pages;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Common;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.QBittorrent;
using Javbuddy.Services.Tasks;
using Javbuddy.Services.Torrents;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace Javbuddy.Tests.Components.Pages;

/// <summary>Covers the Sort icon link's per-row visibility on Activity &gt; Queue:
/// it must show for a torrent that's Completed (regression guard) or still Seeding, but not for
/// one still actively Downloading.</summary>
public class ActivityQueueTests : InteractiveBunitContext
{
    private readonly FakeTimeProvider clock = new();
    private IQBittorrentClient qbittorrent = null!;

    private TestDbContextFactory SetUpServices()
    {
        var factory = TestDbContextFactory.ForComponents();
        Services.AddSingleton<IDbContextFactory<AppDbContext>>(factory);
        Services.AddSingleton(TestServices.TorrentChangeNotifier());

        Services.AddSingleton<TimeProvider>(clock);
        qbittorrent = Substitute.For<IQBittorrentClient>();
        Services.AddSingleton(qbittorrent);
        Services.AddSingleton<ScheduledTaskRunTracker>();
        Services.AddSingleton(Substitute.For<ILogger<BackgroundJobRunner>>());
        Services.AddSingleton<DatabaseMaintenanceGate>();
        Services.AddSingleton<BackgroundJobRunner>();
        Services.AddSingleton<ScheduledTaskLauncher>();
        Services.AddScoped<ITorrentQueueService, TorrentQueueService>();

        return factory;
    }

    private static TorrentDownload SeedTorrent(TestDbContextFactory factory, TorrentDownloadStatus status, string? hash = null)
    {
        using var db = factory.CreateDbContext();
        var movie = new Movie { Code = $"AAA-{status}", Status = MovieStatus.Missing };
        db.Movies.Add(movie);
        db.SaveChanges();

        var download = new TorrentDownload
        {
            MovieId = movie.Id,
            MovieCode = movie.Code,
            ReleaseTitle = $"{status} Release",
            Status = status,
            Hash = hash,
            // Deliberately no Hash: the live-poll loop (OnAfterRender) skips calling
            // IQBittorrentClient.GetTorrentsAsync entirely when no row has a Hash, so these tests
            // don't need to coordinate with that background timer.
        };
        db.TorrentDownloads.Add(download);
        db.SaveChanges();
        return download;
    }

    [Fact]
    public void UntilTheQueueLoads_TheTableStandsWithSlots_NotQueueIsEmpty()
    {
        SetUpServices();
        var pending = new TaskCompletionSource<List<TorrentDownload>>();
        var queue = Substitute.For<ITorrentQueueService>();
        queue.GetActiveAsync(Arg.Any<CancellationToken>()).Returns(pending.Task);
        Services.AddSingleton(queue);

        var cut = Render<ActivityQueue>();

        Assert.Contains("Release", cut.Find(".activity-table[aria-busy] .activity-header").TextContent);
        Assert.NotEmpty(cut.FindAll(".activity-table[aria-busy] .skeleton"));
        Assert.True(cut.Find(".activity-toolbar-btn").HasAttribute("disabled"));
        Assert.DoesNotContain("Queue is empty", cut.Markup);
        Assert.DoesNotContain("Loading…", cut.Markup);

        pending.SetResult([]);

        cut.WaitForAssertion(() => Assert.Contains("Queue is empty", cut.Markup));
        Assert.Empty(cut.FindAll(".skeleton"));
        Assert.False(cut.Find(".activity-toolbar-btn").HasAttribute("disabled"));
    }

    [Fact]
    public void ThePrerender_HandsOverTheRows_WithOnlyWhatTheTableAndLivePollUse()
    {
        Interactive = false;
        var factory = SetUpServices();
        qbittorrent.GetExternalUrlAsync(Arg.Any<CancellationToken>()).Returns("http://qbit.local:8080");
        var seeded = SeedTorrent(factory, TorrentDownloadStatus.Downloading, hash: "abc");
        using (var db = factory.CreateDbContext())
        {
            var stored = db.TorrentDownloads.Single(d => d.Id == seeded.Id);
            stored.SourceUrl = "magnet:?xt=urn:btih:abc";
            stored.ErrorMessage = "stalled";
            db.SaveChanges();
        }

        var cut = Render<ActivityQueue>();

        var handedOver = cut.Instance.PrerenderedFirstScreen;
        Assert.NotNull(handedOver);
        Assert.Equal("http://qbit.local:8080", handedOver.QBittorrentUrl);
        var row = Assert.Single(handedOver.Rows);
        Assert.Equal(("abc", TorrentDownloadStatus.Downloading, "Downloading Release"), (row.Hash, row.Status, row.ReleaseTitle));
        Assert.Null(row.SourceUrl);
        Assert.Null(row.ErrorMessage);
    }

    [Fact]
    public void SeedingTorrent_ShowsSortLink()
    {
        using var factory = SetUpServices();
        SeedTorrent(factory, TorrentDownloadStatus.Seeding);

        var cut = Render<ActivityQueue>();

        Assert.NotNull(cut.Find("a.activity-sort-link"));
    }

    [Fact]
    public void CompletedTorrent_ShowsSortLink()
    {
        using var factory = SetUpServices();
        SeedTorrent(factory, TorrentDownloadStatus.Completed);

        var cut = Render<ActivityQueue>();

        Assert.NotNull(cut.Find("a.activity-sort-link"));
    }

    [Fact]
    public void DownloadingTorrent_DoesNotShowSortLink()
    {
        using var factory = SetUpServices();
        SeedTorrent(factory, TorrentDownloadStatus.Downloading);

        var cut = Render<ActivityQueue>();

        Assert.Empty(cut.FindAll("a.activity-sort-link"));
    }

    [Theory]
    [InlineData(TorrentDownloadStatus.Downloading, true)]
    [InlineData(TorrentDownloadStatus.Queued, true)]
    [InlineData(TorrentDownloadStatus.Seeding, false)]
    [InlineData(TorrentDownloadStatus.Completed, false)]
    [InlineData(TorrentDownloadStatus.Error, false)]
    public void NeedsLivePoll_OnlyForRowsStillDownloading(TorrentDownloadStatus status, bool expected)
    {
        var row = new TorrentDownload { Status = status, Hash = "abc" };

        Assert.Equal(expected, ActivityQueue.NeedsLivePoll([row]));
    }

    [Fact]
    public void NeedsLivePoll_FalseWithoutHashOrOnceFullyDownloaded()
    {
        Assert.False(ActivityQueue.NeedsLivePoll([new TorrentDownload { Status = TorrentDownloadStatus.Downloading }]));
        Assert.False(ActivityQueue.NeedsLivePoll([new TorrentDownload { Status = TorrentDownloadStatus.Downloading, Hash = "abc", Progress = 1 }]));
        Assert.True(ActivityQueue.NeedsLivePoll([new TorrentDownload { Status = TorrentDownloadStatus.Downloading, Hash = "abc", Progress = 0.4 }]));
    }

    [Fact]
    public async Task SeedingOnlyQueue_DoesNotPollQBittorrent()
    {
        using var factory = SetUpServices();
        SeedTorrent(factory, TorrentDownloadStatus.Seeding, hash: "abc");

        var cut = Render<ActivityQueue>();
        clock.Advance(TimeSpan.FromSeconds(4));
        await cut.InvokeAsync(() => { });
        clock.Advance(TimeSpan.FromSeconds(4));
        await cut.InvokeAsync(() => { });

        await qbittorrent.DidNotReceiveWithAnyArgs().GetTorrentsAsync(default);
    }

    [Fact]
    public async Task DownloadingRow_IsPolledEveryTick()
    {
        using var factory = SetUpServices();
        SeedTorrent(factory, TorrentDownloadStatus.Downloading, hash: "abc");
        qbittorrent.GetTorrentsAsync(Arg.Any<CancellationToken>()).Returns(new QBittorrentTorrentsResult(true, []));

        var cut = Render<ActivityQueue>();
        clock.Advance(TimeSpan.FromSeconds(4));

        await cut.WaitForAssertionAsync(() => qbittorrent.Received(1).GetTorrentsAsync(Arg.Any<CancellationToken>()));
    }

    private ITorrentQueueService SetUpFailingQueue()
    {
        var queue = Substitute.For<ITorrentQueueService>();
        queue.GetActiveAsync(Arg.Any<CancellationToken>()).Returns(
            Task.FromResult(new List<TorrentDownload> { new() { Id = 1, MovieCode = "AAA-001", ReleaseTitle = "Release", Status = TorrentDownloadStatus.Completed } }),
            Task.FromException<List<TorrentDownload>>(new InvalidOperationException("reload failed")));
        queue.RemoveAsync(Arg.Any<IReadOnlyCollection<int>>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<OperationResult>(new InvalidOperationException("remove failed")));
        Services.AddSingleton(TestServices.TorrentChangeNotifier());
        Services.AddSingleton<TimeProvider>(clock);
        Services.AddSingleton(Substitute.For<IQBittorrentClient>());
        Services.AddSingleton(queue);
        return queue;
    }

    [Fact]
    public async Task Refresh_ThatThrows_ReleasesTheRefreshingFlag()
    {
        SetUpFailingQueue();
        var cut = Render<ActivityQueue>();
        var refresh = cut.Find("button.activity-toolbar-btn");

        await Record.ExceptionAsync(() => refresh.ClickAsync());

        refresh = cut.Find("button.activity-toolbar-btn");
        Assert.False(refresh.HasAttribute("disabled"));
        Assert.Contains("Refresh", refresh.TextContent);
        Assert.DoesNotContain("Refreshing", refresh.TextContent);
    }

    [Fact]
    public async Task RemoveSelected_ThatThrows_ReleasesTheRemovingFlag()
    {
        SetUpFailingQueue();
        var cut = Render<ActivityQueue>();
        await cut.FindAll("input[type=checkbox]")[1].ChangeAsync(new Microsoft.AspNetCore.Components.ChangeEventArgs { Value = true });
        var remove = cut.Find("button.activity-toolbar-btn-danger");
        Assert.False(remove.HasAttribute("disabled"));

        await Record.ExceptionAsync(() => remove.ClickAsync());

        Assert.False(cut.Find("button.activity-toolbar-btn-danger").HasAttribute("disabled"));
    }

    [Fact]
    public async Task RemoveSelected_WhenQBittorrentDidNotRemoveATorrent_ShowsTheError()
    {
        var queue = SetUpFailingQueue();
        queue.GetActiveAsync(Arg.Any<CancellationToken>()).Returns(
            new List<TorrentDownload> { new() { Id = 1, MovieCode = "AAA-001", ReleaseTitle = "Release", Status = TorrentDownloadStatus.Completed } });
        queue.RemoveAsync(Arg.Any<IReadOnlyCollection<int>>(), Arg.Any<CancellationToken>())
            .Returns(new OperationResult(false, "qBittorrent didn't remove 1 of 1 torrents (is it reachable?); they are still in the queue."));
        var cut = Render<ActivityQueue>();
        await cut.FindAll("input[type=checkbox]")[1].ChangeAsync(new Microsoft.AspNetCore.Components.ChangeEventArgs { Value = true });

        await Record.ExceptionAsync(() => cut.Find("button.activity-toolbar-btn-danger").ClickAsync());

        Assert.Contains("didn't remove 1 of 1", cut.Find("div.alert-danger").TextContent);
    }

    [Fact]
    public void TheHandedOverFirstScreen_RoundTripsThroughJson()
    {
        var screen = new ActivityQueue.QueueFirstScreen("http://qbittorrent:8080",
            [new TorrentDownload { Id = 4, MovieId = 5, MovieCode = "SSIS-001", ReleaseTitle = "SSIS-001 4K", Status = TorrentDownloadStatus.Queued, Progress = 0.5 }]);

        var back = HandoverJson.RoundTrip(screen);

        Assert.Equal("http://qbittorrent:8080", back.QBittorrentUrl);
        Assert.Equal(("SSIS-001 4K", 0.5), (Assert.Single(back.Rows).ReleaseTitle, back.Rows[0].Progress));
    }
}

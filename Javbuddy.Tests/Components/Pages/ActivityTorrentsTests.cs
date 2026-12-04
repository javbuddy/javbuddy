using Bunit;
using Javbuddy.Components.Pages;
using Javbuddy.Services.QBittorrent;
using Javbuddy.Services.Torrents;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace Javbuddy.Tests.Components.Pages;

/// <summary>Activity &gt; Torrents: the per-row action (open a tracked torrent's movie and sort page, ask an untracked
/// finished torrent for its movie code, nothing for one still downloading), the category toggle, and taking a torrent
/// over then opening the sort wizard.</summary>
public class ActivityTorrentsTests : BunitContext
{
    private readonly ITorrentTakeoverService takeover = Substitute.For<ITorrentTakeoverService>();

    public ActivityTorrentsTests()
    {
        Services.AddSingleton(takeover);
        Services.AddSingleton(Substitute.For<IQBittorrentClient>());
        Services.AddSingleton(new TorrentChangeNotifier());
    }

    private static ClientTorrent Item(string hash, string name, double progress = 1, int? trackedId = null, string? trackedCode = null, string? suggested = null) =>
        new(new QBittorrentTorrentDto { Hash = hash, Name = name, Progress = progress, Category = "", SavePath = "/dl" }, trackedId, trackedCode, suggested);

    private void List(string? category, params ClientTorrent[] items) =>
        takeover.ListAsync(Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(new ClientTorrentList(true, null, category, [.. items]));

    [Fact]
    public void Rows_ShowTheRightActionPerTorrent()
    {
        List(null,
            Item("t", "Tracked", trackedId: 7, trackedCode: "ABP-123"),
            Item("u", "[site] SIVR-505", suggested: "SIVR-505"),
            Item("d", "Downloading", progress: 0.5));

        var cut = Render<ActivityTorrents>();

        var rows = cut.FindAll(".activity-row-torrents:not(.activity-header)");
        Assert.Equal("/activity/sort/7", rows[0].QuerySelector("a.activity-sort-link")!.GetAttribute("href"));
        Assert.Equal("/movies/ABP-123", rows[0].QuerySelector("a.activity-movie-link")!.GetAttribute("href"));
        Assert.NotNull(rows[1].QuerySelector("button.activity-sort-link"));
        Assert.Null(rows[2].QuerySelector(".activity-sort-link"));
        Assert.Contains("Downloading", rows[2].TextContent);
    }

    [Fact]
    public void NoCategory_HidesTheCategoryToggle()
    {
        List(null, Item("u", "x"));

        var cut = Render<ActivityTorrents>();

        Assert.Empty(cut.FindAll(".btn-group"));
    }

    [Fact]
    public void CategoryToggle_ReloadsWithEveryTorrent()
    {
        List("javbuddy", Item("u", "x"));

        var cut = Render<ActivityTorrents>();
        cut.FindAll(".btn-group button").Single(b => b.TextContent.Trim() == "All torrents").Click();

        takeover.Received(1).ListAsync(false, Arg.Any<CancellationToken>());
        takeover.Received(1).ListAsync(true, Arg.Any<CancellationToken>());
    }

    [Fact]
    public void Sort_PrefillsTheSuggestedCode_TakesTheTorrentOver_AndOpensTheWizard()
    {
        List(null, Item("u", "[site] SIVR-505", suggested: "SIVR-505"));
        takeover.TakeOverAsync("u", "SIVR-505", Arg.Any<CancellationToken>()).Returns(new TorrentTakeoverResult(true, null, 42));

        var cut = Render<ActivityTorrents>();
        cut.Find("button.activity-sort-link").Click();
        Assert.Equal("SIVR-505", cut.Find(".activity-takeover-form input").GetAttribute("value"));
        cut.Find(".activity-takeover-form").Submit();

        Assert.EndsWith("/activity/sort/42", Services.GetRequiredService<NavigationManager>().Uri);
    }

    [Fact]
    public void Sort_Failure_ShowsTheErrorAndStaysOnThePage()
    {
        List(null, Item("u", "x", suggested: "ABP-123"));
        takeover.TakeOverAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(TorrentTakeoverResult.Failure("qBittorrent no longer has this torrent."));

        var cut = Render<ActivityTorrents>();
        cut.Find("button.activity-sort-link").Click();
        cut.Find(".activity-takeover-form").Submit();

        Assert.Contains("qBittorrent no longer has this torrent.", cut.Markup);
        Assert.DoesNotContain("/activity/sort/", Services.GetRequiredService<NavigationManager>().Uri);
    }

    [Fact]
    public void ListFailure_ShowsTheError()
    {
        takeover.ListAsync(Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(new ClientTorrentList(false, "down", null, []));

        var cut = Render<ActivityTorrents>();

        Assert.Contains("Couldn't list qBittorrent's torrents: down", cut.Markup);
    }
}

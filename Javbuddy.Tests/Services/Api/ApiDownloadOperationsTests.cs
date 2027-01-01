using Javbuddy.Models;
using Javbuddy.Services.Api;
using Javbuddy.Services.Common;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Prowlarr;
using Javbuddy.Services.QBittorrent;
using Javbuddy.Services.Torrents;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace Javbuddy.Tests.Services.Api;

/// <summary>The release and download operations the REST routes and MCP tools share, over substituted services: which
/// error each failure is, the handoff of a release from search to grab, and what reaches the services.</summary>
public sealed class ApiDownloadOperationsTests
{
    private readonly FakeTimeProvider time = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
    private readonly IMovieDetailQueryService details = Substitute.For<IMovieDetailQueryService>();
    private readonly IProwlarrClient prowlarr = Substitute.For<IProwlarrClient>();
    private readonly IQBittorrentClient qBittorrent = Substitute.For<IQBittorrentClient>();
    private readonly ITorrentGrabService grabs = Substitute.For<ITorrentGrabService>();
    private readonly ITorrentQueueService queue = Substitute.For<ITorrentQueueService>();
    private readonly ITorrentHistoryService history = Substitute.For<ITorrentHistoryService>();
    private readonly ITorrentTakeoverService takeover = Substitute.For<ITorrentTakeoverService>();
    private readonly ILibraryCodeMatcher matcher = Substitute.For<ILibraryCodeMatcher>();
    private readonly ApiHandoffCache handoffs;

    public ApiDownloadOperationsTests()
    {
        handoffs = new ApiHandoffCache(time);
        prowlarr.GetBaseUrlAsync(Arg.Any<CancellationToken>()).Returns("http://prowlarr.test");
        prowlarr.GetDisabledIndexersAsync(Arg.Any<CancellationToken>()).Returns([]);
        qBittorrent.GetBaseUrlAsync(Arg.Any<CancellationToken>()).Returns("http://qbittorrent.test");
        queue.GetActiveAsync(Arg.Any<CancellationToken>()).Returns([]);
        queue.RemoveAsync(Arg.Any<IReadOnlyCollection<int>>(), Arg.Any<CancellationToken>()).Returns(call => new TorrentQueueRemovalResult([.. call.Arg<IReadOnlyCollection<int>>()], []));
        matcher.MatchAsync(Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(call => new LibraryCodeMatch(call.Arg<string>(), call.Arg<string>(), null, null));
    }

    private Movie GivenMovie(int id, string? code)
    {
        var movie = new Movie { Id = id, Code = code! };
        details.GetByIdAsync(id, Arg.Any<CancellationToken>()).Returns(movie);
        return movie;
    }

    private void GivenTracked(string code) =>
        matcher.MatchAsync(code, Arg.Any<CancellationToken>()).Returns(new LibraryCodeMatch(code, code, new TrackedMovieRef(3, code, MovieStatus.Missing), null));

    private static ReleaseResourceDto Release(string title, int? seeders) =>
        new() { Guid = $"guid-{title}", Title = title, Indexer = "Nyaa", IndexerId = 3, Size = 1000, Seeders = seeders, MagnetUrl = "magnet:?xt=urn:btih:abc", DownloadUrl = "http://prowlarr.test/download?apikey=secret" };

    private void GivenSearch(string code, params ReleaseResourceDto[] releases) =>
        prowlarr.SearchAsync(code, Arg.Any<CancellationToken>()).Returns(new ProwlarrSearchResult(true, [.. releases], null));

    // ---- search ----

    [Fact]
    public async Task SearchReleases_MostSeedersFirst_EachHeldForTheMovieUnderItsId()
    {
        GivenMovie(7, "ABP-123");
        GivenSearch("ABP-123", Release("few", 2), Release("none", null), Release("many", 40));
        prowlarr.GetDisabledIndexersAsync(Arg.Any<CancellationToken>()).Returns([new ProwlarrDisabledIndexer(9, "Broken", new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc))]);

        var outcome = await ApiDownloadOperations.SearchReleasesAsync(7, details, TestServices.ReleaseSearchService(prowlarr), handoffs, CancellationToken.None);

        var search = Assert.IsType<ReleaseSearch>(outcome.Value);
        Assert.Equal(["many", "few", "none"], search.Releases.Select(r => r.Title));
        Assert.Equal("ABP-123", search.Code);
        Assert.Equal((time.GetUtcNow() + ApiHandoffCache.Lifetime).UtcDateTime, search.ExpiresAt);
        Assert.All(search.Releases, r => Assert.Matches("^[0-9a-f]{32}$", r.ReleaseId));
        Assert.Equal("many", handoffs.Find<ReleaseResourceDto>(search.Releases[0].ReleaseId, 7)?.Title);
        Assert.Null(handoffs.Find<ReleaseResourceDto>(search.Releases[0].ReleaseId, 8));
        var indexer = Assert.Single(search.DisabledIndexers);
        Assert.Equal(("Broken", "temporarily disabled by Prowlarr after repeated failures"), (indexer.Name, indexer.Reason));
    }

    [Fact]
    public async Task SearchReleases_Again_ReplacesTheMoviesEarlierReleaseIds_AndNoOthers()
    {
        GivenMovie(7, "ABP-123");
        GivenMovie(8, "ABP-124");
        GivenSearch("ABP-123", Release("a", 2));
        GivenSearch("ABP-124", Release("b", 2));
        var first = (await ApiDownloadOperations.SearchReleasesAsync(7, details, TestServices.ReleaseSearchService(prowlarr), handoffs, CancellationToken.None)).Value!;
        var other = (await ApiDownloadOperations.SearchReleasesAsync(8, details, TestServices.ReleaseSearchService(prowlarr), handoffs, CancellationToken.None)).Value!;

        var second = (await ApiDownloadOperations.SearchReleasesAsync(7, details, TestServices.ReleaseSearchService(prowlarr), handoffs, CancellationToken.None)).Value!;

        Assert.Null(handoffs.Find<ReleaseResourceDto>(first.Releases[0].ReleaseId, 7));
        Assert.NotNull(handoffs.Find<ReleaseResourceDto>(second.Releases[0].ReleaseId, 7));
        Assert.NotNull(handoffs.Find<ReleaseResourceDto>(other.Releases[0].ReleaseId, 8));
    }

    [Fact]
    public async Task SearchReleases_NothingFound_HasNoExpiry()
    {
        GivenMovie(7, "ABP-123");
        GivenSearch("ABP-123");

        var search = (await ApiDownloadOperations.SearchReleasesAsync(7, details, TestServices.ReleaseSearchService(prowlarr), handoffs, CancellationToken.None)).Value!;

        Assert.Empty(search.Releases);
        Assert.Null(search.ExpiresAt);
    }

    [Fact]
    public async Task SearchReleases_UnknownMovie_IsNotFound_WithoutSearching()
    {
        var outcome = await ApiDownloadOperations.SearchReleasesAsync(7, details, TestServices.ReleaseSearchService(prowlarr), handoffs, CancellationToken.None);

        Assert.Equal(ApiErrorKind.NotFound, outcome.Error?.Kind);
        await prowlarr.DidNotReceiveWithAnyArgs().SearchAsync(default!, default);
    }

    [Fact]
    public async Task SearchReleases_ProwlarrNotConfigured_IsUnavailable()
    {
        GivenMovie(7, "ABP-123");
        prowlarr.GetBaseUrlAsync(Arg.Any<CancellationToken>()).Returns((string?)null);

        var outcome = await ApiDownloadOperations.SearchReleasesAsync(7, details, TestServices.ReleaseSearchService(prowlarr), handoffs, CancellationToken.None);

        Assert.Equal(ApiErrorKind.Unavailable, outcome.Error?.Kind);
        await prowlarr.DidNotReceiveWithAnyArgs().SearchAsync(default!, default);
    }

    [Fact]
    public async Task SearchReleases_ProwlarrFails_IsBadGateway_WithItsReasonRedacted()
    {
        GivenMovie(7, "ABP-123");
        prowlarr.SearchAsync("ABP-123", Arg.Any<CancellationToken>()).Returns(new ProwlarrSearchResult(false, null, "Prowlarr returned 500: /srv/prowlarr/config.xml broken"));

        var outcome = await ApiDownloadOperations.SearchReleasesAsync(7, details, TestServices.ReleaseSearchService(prowlarr), handoffs, CancellationToken.None);

        Assert.Equal(ApiErrorKind.BadGateway, outcome.Error?.Kind);
        Assert.DoesNotContain("/srv/prowlarr", outcome.Error!.Message);
    }

    [Fact]
    public async Task SearchReleases_MovieWithoutACode_IsUnprocessable()
    {
        GivenMovie(7, null);

        Assert.Equal(ApiErrorKind.Unprocessable, (await ApiDownloadOperations.SearchReleasesAsync(7, details, TestServices.ReleaseSearchService(prowlarr), handoffs, CancellationToken.None)).Error?.Kind);
    }

    // ---- grab ----

    [Fact]
    public async Task Grab_SendsTheHeldRelease_ThenUsesItsIdUp()
    {
        var movie = GivenMovie(7, "ABP-123");
        var release = Release("one", 5);
        var id = handoffs.Add(7, release).Id;
        grabs.GrabAsync(movie, release, Arg.Any<CancellationToken>(), Arg.Any<Action?>()).Returns(new OperationResult(true));

        var outcome = await ApiDownloadOperations.GrabAsync(7, id, details, qBittorrent, grabs, handoffs, CancellationToken.None);
        var again = await ApiDownloadOperations.GrabAsync(7, id, details, qBittorrent, grabs, handoffs, CancellationToken.None);

        Assert.Equal(new ReleaseGrab(7, "ABP-123", "one", "Nyaa", 1000), outcome.Value);
        Assert.Equal(ApiErrorKind.Gone, again.Error?.Kind);
        await grabs.Received(1).GrabAsync(movie, release, Arg.Any<CancellationToken>(), Arg.Any<Action?>());
    }

    [Fact]
    public async Task Grab_TwoConcurrentCallsWithOneId_SendTheReleaseOnce()
    {
        var movie = GivenMovie(7, "ABP-123");
        var release = Release("one", 5);
        var id = handoffs.Add(7, release).Id;
        var gate = new TaskCompletionSource<OperationResult>();
        grabs.GrabAsync(movie, release, Arg.Any<CancellationToken>(), Arg.Any<Action?>()).Returns(gate.Task);

        var first = ApiDownloadOperations.GrabAsync(7, id, details, qBittorrent, grabs, handoffs, CancellationToken.None);
        // The first call is now inside the grab; the second must not get past the claim.
        var second = await ApiDownloadOperations.GrabAsync(7, id, details, qBittorrent, grabs, handoffs, CancellationToken.None);
        gate.SetResult(new OperationResult(true));
        var firstOutcome = await first;

        Assert.Equal(ApiErrorKind.Gone, second.Error?.Kind);
        Assert.NotNull(firstOutcome.Value);
        await grabs.Received(1).GrabAsync(movie, release, Arg.Any<CancellationToken>(), Arg.Any<Action?>());
    }

    [Fact]
    public async Task Grab_ThatIsRefused_PutsTheReleaseBack_SoTheIdCanBeRetried()
    {
        var movie = GivenMovie(7, "ABP-123");
        var release = Release("one", 5);
        var id = handoffs.Add(7, release).Id;
        grabs.GrabAsync(movie, release, Arg.Any<CancellationToken>(), Arg.Any<Action?>()).Returns(new OperationResult(false, "qBittorrent said no"), new OperationResult(true));

        var refused = await ApiDownloadOperations.GrabAsync(7, id, details, qBittorrent, grabs, handoffs, CancellationToken.None);
        var retried = await ApiDownloadOperations.GrabAsync(7, id, details, qBittorrent, grabs, handoffs, CancellationToken.None);
        var third = await ApiDownloadOperations.GrabAsync(7, id, details, qBittorrent, grabs, handoffs, CancellationToken.None);

        Assert.Equal(ApiErrorKind.Unprocessable, refused.Error?.Kind);
        Assert.NotNull(retried.Value);
        Assert.Equal(ApiErrorKind.Gone, third.Error?.Kind);
    }

    [Fact]
    public async Task Grab_AnotherMoviesRelease_IsGone()
    {
        GivenMovie(7, "ABP-123");
        var id = handoffs.Add(8, Release("other", 1)).Id;

        var outcome = await ApiDownloadOperations.GrabAsync(7, id, details, qBittorrent, grabs, handoffs, CancellationToken.None);

        Assert.Equal(ApiErrorKind.Gone, outcome.Error?.Kind);
        await grabs.DidNotReceiveWithAnyArgs().GrabAsync(default!, default!, default);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    public async Task Grab_NoReleaseId_IsInvalid(string? releaseId) =>
        Assert.Equal(ApiErrorKind.Invalid, (await ApiDownloadOperations.GrabAsync(7, releaseId, details, qBittorrent, grabs, handoffs, CancellationToken.None)).Error?.Kind);

    [Fact]
    public async Task Grab_UnknownMovie_IsNotFound() =>
        Assert.Equal(ApiErrorKind.NotFound, (await ApiDownloadOperations.GrabAsync(7, "abc", details, qBittorrent, grabs, handoffs, CancellationToken.None)).Error?.Kind);

    [Fact]
    public async Task Grab_QBittorrentNotConfigured_IsUnavailable_AndKeepsTheRelease()
    {
        GivenMovie(7, "ABP-123");
        var id = handoffs.Add(7, Release("one", 5)).Id;
        qBittorrent.GetBaseUrlAsync(Arg.Any<CancellationToken>()).Returns((string?)null);

        var outcome = await ApiDownloadOperations.GrabAsync(7, id, details, qBittorrent, grabs, handoffs, CancellationToken.None);

        Assert.Equal(ApiErrorKind.Unavailable, outcome.Error?.Kind);
        Assert.NotNull(handoffs.Find<ReleaseResourceDto>(id, 7));
        await grabs.DidNotReceiveWithAnyArgs().GrabAsync(default!, default!, default);
    }

    [Fact]
    public async Task Grab_Refused_IsUnprocessable_AndKeepsTheRelease()
    {
        var movie = GivenMovie(7, "ABP-123");
        var release = Release("one", 5);
        var id = handoffs.Add(7, release).Id;
        grabs.GrabAsync(movie, release, Arg.Any<CancellationToken>(), Arg.Any<Action?>()).Returns(new OperationResult(false, "qBittorrent rejected the torrent."));

        var outcome = await ApiDownloadOperations.GrabAsync(7, id, details, qBittorrent, grabs, handoffs, CancellationToken.None);

        Assert.Equal(ApiErrorKind.Unprocessable, outcome.Error?.Kind);
        Assert.Equal("qBittorrent rejected the torrent.", outcome.Error!.Message);
        Assert.NotNull(handoffs.Find<ReleaseResourceDto>(id, 7));
    }

    [Fact]
    public async Task Grab_AnIntegrationFails_IsBadGateway_RedactedAndKeepingTheRelease()
    {
        var movie = GivenMovie(7, "ABP-123");
        var release = Release("one", 5);
        var id = handoffs.Add(7, release).Id;
        grabs.GrabAsync(movie, release, Arg.Any<CancellationToken>(), Arg.Any<Action?>()).Returns(OperationResult.IntegrationFailure("qBittorrent returned 500: /srv/torrents/x is read-only"));

        var outcome = await ApiDownloadOperations.GrabAsync(7, id, details, qBittorrent, grabs, handoffs, CancellationToken.None);

        Assert.Equal(ApiErrorKind.BadGateway, outcome.Error?.Kind);
        Assert.DoesNotContain("/srv/torrents", outcome.Error!.Message);
        Assert.NotNull(handoffs.Find<ReleaseResourceDto>(id, 7));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Grab_ThatThrows_KeepsTheReleaseOnlyWhenQBittorrentWasNotAskedYet(bool asked)
    {
        var movie = GivenMovie(7, "ABP-123");
        var release = Release("one", 5);
        var id = handoffs.Add(7, release).Id;
        grabs.GrabAsync(movie, release, Arg.Any<CancellationToken>(), Arg.Any<Action?>()).Returns(call =>
        {
            if (asked) call.Arg<Action?>()!();
            return Task.FromException<OperationResult>(new OperationCanceledException());
        });

        await Assert.ThrowsAsync<OperationCanceledException>(() => ApiDownloadOperations.GrabAsync(7, id, details, qBittorrent, grabs, handoffs, CancellationToken.None));

        Assert.Equal(!asked, handoffs.Find<ReleaseResourceDto>(id, 7) is not null);
    }

    // ---- queue ----

    private void GivenQueue(params int[] ids) =>
        queue.GetActiveAsync(Arg.Any<CancellationToken>()).Returns([.. ids.Select(id => new TorrentDownload { Id = id, MovieId = 1, MovieCode = "ABP-1" })]);

    [Fact]
    public async Task Remove_DistinctQueueIds_ReachTheService()
    {
        GivenQueue(1, 2, 3);

        var outcome = await ApiDownloadOperations.RemoveAsync([2, 1, 2], 500, queue, qBittorrent, CancellationToken.None);

        Assert.Equal([2, 1], outcome.Value!.Removed);
        Assert.Empty(outcome.Value.Unfollowed);
        await queue.Received(1).RemoveAsync(Arg.Is<IReadOnlyCollection<int>>(ids => ids.SequenceEqual(new[] { 2, 1 })), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Remove_WhenSomeTorrentsFail_IsABadGatewayNamingRemovedAndFailed()
    {
        GivenQueue(1, 2, 3);
        queue.RemoveAsync(Arg.Any<IReadOnlyCollection<int>>(), Arg.Any<CancellationToken>())
            .Returns(new TorrentQueueRemovalResult([1, 3], [new TorrentQueueRemovalFailure(2, "Request to qBittorrent timed out.")]));

        var outcome = await ApiDownloadOperations.RemoveAsync([1, 2, 3], 500, queue, qBittorrent, CancellationToken.None);

        Assert.Equal(ApiErrorKind.BadGateway, outcome.Error?.Kind);
        Assert.Equal(
            "qBittorrent didn't remove 1 of 3 downloads; they are still in the queue: 2 (Request to qBittorrent timed out.) Removed: 1, 3.",
            outcome.Error!.Message);
        Assert.Equal([1, 3], Assert.IsAssignableFrom<IReadOnlyList<int>>(outcome.Error.Extensions!["removed"]));
        Assert.Equal(
            [new QueueRemovalFailure(2, "Request to qBittorrent timed out.")],
            Assert.IsAssignableFrom<IReadOnlyList<QueueRemovalFailure>>(outcome.Error.Extensions["failed"]));
    }

    [Fact]
    public async Task Remove_ATakenOverTorrent_IsListedAsUnfollowedToo_AlsoWhenOthersFail()
    {
        GivenQueue(1, 2, 3);
        var removal = new TorrentQueueRemovalResult([1, 3], []) { Unfollowed = [3] };
        queue.RemoveAsync(Arg.Any<IReadOnlyCollection<int>>(), Arg.Any<CancellationToken>())
            .Returns(removal, removal with { Failed = [new TorrentQueueRemovalFailure(2, "Nope.")] });

        var all = await ApiDownloadOperations.RemoveAsync([1, 3], 500, queue, qBittorrent, CancellationToken.None);
        var some = await ApiDownloadOperations.RemoveAsync([1, 2, 3], 500, queue, qBittorrent, CancellationToken.None);

        Assert.Equal([1, 3], all.Value!.Removed);
        Assert.Equal([3], all.Value.Unfollowed);
        Assert.Equal([3], Assert.IsAssignableFrom<IReadOnlyList<int>>(some.Error!.Extensions!["unfollowed"]));
        Assert.EndsWith("Removed: 1, 3. Of these, taken over and so still in qBittorrent, only no longer followed: 3.", some.Error.Message);
    }

    [Fact]
    public async Task Remove_WhenEveryTorrentFails_ListsThemAllAsFailed_WithNoneRemoved()
    {
        GivenQueue(1, 2);
        queue.RemoveAsync(Arg.Any<IReadOnlyCollection<int>>(), Arg.Any<CancellationToken>())
            .Returns(new TorrentQueueRemovalResult([], [new TorrentQueueRemovalFailure(1, "Nope."), new TorrentQueueRemovalFailure(2, "Nope.")]));

        var outcome = await ApiDownloadOperations.RemoveAsync([1, 2], 500, queue, qBittorrent, CancellationToken.None);

        Assert.Equal("qBittorrent didn't remove 2 of 2 downloads; they are still in the queue: 1, 2 (Nope.)", outcome.Error?.Message);
        Assert.Empty(Assert.IsAssignableFrom<IReadOnlyList<int>>(outcome.Error!.Extensions!["removed"]));
        Assert.Equal(2, Assert.IsAssignableFrom<IReadOnlyList<QueueRemovalFailure>>(outcome.Error.Extensions["failed"]).Count);
    }

    [Fact]
    public async Task Remove_AnIdNotInTheQueue_IsNotFound_AndRemovesNothing()
    {
        GivenQueue(1);

        var outcome = await ApiDownloadOperations.RemoveAsync([1, 9], 500, queue, qBittorrent, CancellationToken.None);

        Assert.Equal(ApiErrorKind.NotFound, outcome.Error?.Kind);
        Assert.Contains("9", outcome.Error!.Message);
        await queue.DidNotReceiveWithAnyArgs().RemoveAsync(default!, default);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    public async Task Remove_NoIdsOrOverTheCap_IsInvalid(int count)
    {
        var outcome = await ApiDownloadOperations.RemoveAsync([.. Enumerable.Range(1, count)], 3, queue, qBittorrent, CancellationToken.None);

        Assert.Equal(ApiErrorKind.Invalid, outcome.Error?.Kind);
        await queue.DidNotReceiveWithAnyArgs().RemoveAsync(default!, default);
    }

    [Fact]
    public async Task Remove_QBittorrentNotConfigured_IsUnavailable()
    {
        GivenQueue(1);
        qBittorrent.GetBaseUrlAsync(Arg.Any<CancellationToken>()).Returns((string?)null);

        var outcome = await ApiDownloadOperations.RemoveAsync([1], 500, queue, qBittorrent, CancellationToken.None);

        Assert.Equal(ApiErrorKind.Unavailable, outcome.Error?.Kind);
        await queue.DidNotReceiveWithAnyArgs().RemoveAsync(default!, default);
    }

    [Fact]
    public async Task GetQueue_SaysWhetherLiveProgressWasApplied()
    {
        GivenQueue(1);
        queue.ApplyLiveProgressAsync(Arg.Any<IEnumerable<TorrentDownload>>(), Arg.Any<CancellationToken>()).Returns(false);

        var list = await ApiDownloadOperations.GetQueueAsync(queue, CancellationToken.None);

        Assert.False(list.LiveProgress);
        Assert.Equal("/movies/ABP-1", Assert.Single(list.Items).WebUrl);
    }

    // ---- history ----

    [Theory]
    [InlineData("2026-01-02T03:04:05Z", "2026-01-02T03:04:05")]
    [InlineData("2026-01-02T05:04:05+02:00", "2026-01-02T03:04:05")]
    [InlineData("2026-01-02T03:04:05", "2026-01-02T03:04:05")]
    [InlineData("2026-01-02", "2026-01-02T00:00:00")]
    public void ParseSince_IsUtc_AnOffsetlessTimeTakenAsUtc(string since, string expected)
    {
        var parsed = ApiDownloadOperations.ParseSince(since).Value!.Value;

        Assert.Equal(DateTimeKind.Utc, parsed.Kind);
        Assert.Equal(DateTime.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), parsed);
    }

    [Fact]
    public void ParseSince_BlankIsNone_AndGarbageIsInvalid()
    {
        Assert.Null(ApiDownloadOperations.ParseSince(" ").Value);
        Assert.Equal(ApiErrorKind.Invalid, ApiDownloadOperations.ParseSince("yesterday").Error?.Kind);
    }

    [Fact]
    public async Task GetHistory_PassesSkipTakeAndSince_AndPagesTheTotal()
    {
        history.GetRangeAsync(3, 2, new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc), Arg.Any<CancellationToken>())
            .Returns(new TorrentHistoryRange([new TorrentDownload { Id = 4, MovieCode = "ABP-1", RemovedFromClientAt = DateTime.UtcNow }], 9));

        var page = (await ApiDownloadOperations.GetHistoryAsync("2026-01-02T00:00:00Z", 3, 2, history, CancellationToken.None)).Value!;

        Assert.Equal((9, 3, 2), (page.Total, page.Skip, page.Take));
        Assert.Equal(4, Assert.Single(page.Items).Id);
    }

    [Fact]
    public async Task GetHistory_BadSinceAndBadPaging_ReportEveryField()
    {
        var error = (await ApiDownloadOperations.GetHistoryAsync("soon", -1, 0, history, CancellationToken.None)).Error!;

        Assert.Equal(ApiErrorKind.Invalid, error.Kind);
        Assert.Equal(["since", "skip", "take"], error.FieldErrors!.Keys.Order());
        await history.DidNotReceiveWithAnyArgs().GetRangeAsync(default, default, default, default);
    }

    // ---- client torrents ----

    private static ClientTorrent Torrent(string hash, string state, long addedOn, int? trackedId = null) =>
        new(new QBittorrentTorrentDto { Hash = hash, Name = hash, State = state, AddedOn = addedOn, Progress = state == "downloading" ? 0.5 : 1 }, trackedId, trackedId is null ? null : "ABP-1", null);

    [Fact]
    public async Task ListTorrents_FiltersByStatusAndTracking_ThenPages_NewestFirst()
    {
        takeover.ListAsync(Arg.Any<CancellationToken>()).Returns(new ClientTorrentList(true, null,
        [
            Torrent("a", "downloading", 1), Torrent("b", "stalledUP", 2), Torrent("c", "uploading", 3, trackedId: 5),
            Torrent("d", "pausedUP", 4), Torrent("e", "error", 5),
        ]));

        var finished = (await ApiDownloadOperations.ListTorrentsAsync("Finished", null, 1, 1, takeover, qBittorrent, CancellationToken.None)).Value!;
        var untracked = (await ApiDownloadOperations.ListTorrentsAsync(null, false, null, null, takeover, qBittorrent, CancellationToken.None)).Value!;

        Assert.Equal(3, finished.Total);
        Assert.Equal("c", Assert.Single(finished.Items).Hash);
        Assert.Equal(["e", "d", "b", "a"], untracked.Items.Select(t => t.Hash));
    }

    [Fact]
    public async Task ListTorrents_UnknownStatus_IsInvalid() =>
        Assert.Equal(ApiErrorKind.Invalid, (await ApiDownloadOperations.ListTorrentsAsync("seeding", null, null, null, takeover, qBittorrent, CancellationToken.None)).Error?.Kind);

    [Fact]
    public async Task ListTorrents_NotConfiguredOrFailing_IsUnavailableOrBadGateway()
    {
        takeover.ListAsync(Arg.Any<CancellationToken>()).Returns(new ClientTorrentList(false, "qBittorrent returned 500.", []));

        Assert.Equal(ApiErrorKind.BadGateway, (await ApiDownloadOperations.ListTorrentsAsync(null, null, null, null, takeover, qBittorrent, CancellationToken.None)).Error?.Kind);

        qBittorrent.GetBaseUrlAsync(Arg.Any<CancellationToken>()).Returns((string?)null);
        Assert.Equal(ApiErrorKind.Unavailable, (await ApiDownloadOperations.ListTorrentsAsync(null, null, null, null, takeover, qBittorrent, CancellationToken.None)).Error?.Kind);
    }

    // ---- takeover ----

    [Fact]
    public async Task TakeOver_AnswersTheQueueRow()
    {
        takeover.TakeOverAsync("abc", "ABP-001", Arg.Any<CancellationToken>()).Returns(new TorrentTakeoverResult(true, null, 11));
        queue.GetActiveAsync(Arg.Any<CancellationToken>()).Returns([new TorrentDownload { Id = 11, MovieId = 3, MovieCode = "ABP-1", AddedOutsideJavbuddy = true }]);

        var item = (await ApiDownloadOperations.TakeOverAsync(" abc ", " ABP-001 ", matcher, takeover, qBittorrent, queue, CancellationToken.None)).Value!;

        Assert.Equal((11, "ABP-1", true), (item.Id, item.MovieCode, item.AddedOutsideJavbuddy));
    }

    [Fact]
    public async Task TakeOver_PassesTheCodeAsSent()
    {
        takeover.TakeOverAsync("abc", "new-005", Arg.Any<CancellationToken>()).Returns(new TorrentTakeoverResult(true, null, 11));
        GivenQueue(11);

        Assert.NotNull((await ApiDownloadOperations.TakeOverAsync("abc", "new-005", matcher, takeover, qBittorrent, queue, CancellationToken.None)).Value);
        await takeover.Received(1).TakeOverAsync("abc", "new-005", Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(TorrentTakeoverFailure.Unreachable, ApiErrorKind.BadGateway)]
    [InlineData(TorrentTakeoverFailure.NotFound, ApiErrorKind.NotFound)]
    [InlineData(TorrentTakeoverFailure.NotFinished, ApiErrorKind.Unprocessable)]
    [InlineData(TorrentTakeoverFailure.Invalid, ApiErrorKind.Invalid)]
    public async Task TakeOver_EachFailure_IsItsError(TorrentTakeoverFailure failure, ApiErrorKind kind)
    {
        GivenTracked("ABP-1");
        takeover.TakeOverAsync("abc", "ABP-1", Arg.Any<CancellationToken>()).Returns(TorrentTakeoverResult.Failure("no", failure));

        Assert.Equal(kind, (await ApiDownloadOperations.TakeOverAsync("abc", "ABP-1", matcher, takeover, qBittorrent, queue, CancellationToken.None)).Error?.Kind);
    }

    [Fact]
    public async Task TakeOver_BadArguments_AreInvalid_AndNotConfiguredIsUnavailable()
    {
        var invalid = (await ApiDownloadOperations.TakeOverAsync(" ", " ", matcher, takeover, qBittorrent, queue, CancellationToken.None)).Error!;
        Assert.Equal(["code", "hash"], invalid.FieldErrors!.Keys.Order());
        var notACode = (await ApiDownloadOperations.TakeOverAsync("abc", "hello world", matcher, takeover, qBittorrent, queue, CancellationToken.None)).Error!;
        Assert.Contains("isn't a release code", Assert.Single(notACode.FieldErrors!["code"]));

        GivenTracked("ABP-1");
        qBittorrent.GetBaseUrlAsync(Arg.Any<CancellationToken>()).Returns((string?)null);
        Assert.Equal(ApiErrorKind.Unavailable, (await ApiDownloadOperations.TakeOverAsync("abc", "ABP-1", matcher, takeover, qBittorrent, queue, CancellationToken.None)).Error?.Kind);
        await takeover.DidNotReceiveWithAnyArgs().TakeOverAsync(default!, default!, default);
    }
}

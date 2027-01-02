using Javbuddy.Models;
using Javbuddy.Services.Api;
using Javbuddy.Services.Common;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Prowlarr;
using Javbuddy.Services.QBittorrent;
using Javbuddy.Services.Torrents;
using Javbuddy.Services.Torrents.SortQueue;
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
        queue.GetDownloadingIdsAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns([]);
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

        var outcome = await ApiDownloadOperations.SearchReleasesAsync(7, details, TestServices.ReleaseSearchService(prowlarr), queue, handoffs, CancellationToken.None);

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
        var first = (await ApiDownloadOperations.SearchReleasesAsync(7, details, TestServices.ReleaseSearchService(prowlarr), queue, handoffs, CancellationToken.None)).Value!;
        var other = (await ApiDownloadOperations.SearchReleasesAsync(8, details, TestServices.ReleaseSearchService(prowlarr), queue, handoffs, CancellationToken.None)).Value!;

        var second = (await ApiDownloadOperations.SearchReleasesAsync(7, details, TestServices.ReleaseSearchService(prowlarr), queue, handoffs, CancellationToken.None)).Value!;

        Assert.Null(handoffs.Find<ReleaseResourceDto>(first.Releases[0].ReleaseId, 7));
        Assert.NotNull(handoffs.Find<ReleaseResourceDto>(second.Releases[0].ReleaseId, 7));
        Assert.NotNull(handoffs.Find<ReleaseResourceDto>(other.Releases[0].ReleaseId, 8));
    }

    [Fact]
    public async Task SearchReleases_NothingFound_HasNoExpiry()
    {
        GivenMovie(7, "ABP-123");
        GivenSearch("ABP-123");

        var search = (await ApiDownloadOperations.SearchReleasesAsync(7, details, TestServices.ReleaseSearchService(prowlarr), queue, handoffs, CancellationToken.None)).Value!;

        Assert.Empty(search.Releases);
        Assert.Null(search.ExpiresAt);
    }

    [Fact]
    public async Task SearchReleases_UnknownMovie_IsNotFound_WithoutSearching()
    {
        var outcome = await ApiDownloadOperations.SearchReleasesAsync(7, details, TestServices.ReleaseSearchService(prowlarr), queue, handoffs, CancellationToken.None);

        Assert.Equal(ApiErrorKind.NotFound, outcome.Error?.Kind);
        await prowlarr.DidNotReceiveWithAnyArgs().SearchAsync(default!, default);
    }

    [Fact]
    public async Task SearchReleases_ProwlarrNotConfigured_IsUnavailable()
    {
        GivenMovie(7, "ABP-123");
        prowlarr.GetBaseUrlAsync(Arg.Any<CancellationToken>()).Returns((string?)null);

        var outcome = await ApiDownloadOperations.SearchReleasesAsync(7, details, TestServices.ReleaseSearchService(prowlarr), queue, handoffs, CancellationToken.None);

        Assert.Equal(ApiErrorKind.Unavailable, outcome.Error?.Kind);
        await prowlarr.DidNotReceiveWithAnyArgs().SearchAsync(default!, default);
    }

    [Fact]
    public async Task SearchReleases_ProwlarrFails_IsBadGateway_WithItsReasonRedacted()
    {
        GivenMovie(7, "ABP-123");
        prowlarr.SearchAsync("ABP-123", Arg.Any<CancellationToken>()).Returns(new ProwlarrSearchResult(false, null, "Prowlarr returned 500: /srv/prowlarr/config.xml broken"));

        var outcome = await ApiDownloadOperations.SearchReleasesAsync(7, details, TestServices.ReleaseSearchService(prowlarr), queue, handoffs, CancellationToken.None);

        Assert.Equal(ApiErrorKind.BadGateway, outcome.Error?.Kind);
        Assert.DoesNotContain("/srv/prowlarr", outcome.Error!.Message);
    }

    [Fact]
    public async Task SearchReleases_MovieWithoutACode_IsUnprocessable()
    {
        GivenMovie(7, null);

        Assert.Equal(ApiErrorKind.Unprocessable, (await ApiDownloadOperations.SearchReleasesAsync(7, details, TestServices.ReleaseSearchService(prowlarr), queue, handoffs, CancellationToken.None)).Error?.Kind);
    }

    [Theory]
    [InlineData(MovieStatus.Missing, ApiMovieStatus.Wanted)]
    [InlineData(MovieStatus.Got, ApiMovieStatus.Got)]
    public async Task SearchReleases_SaysOnceWhatTheMovieHas_AndForEachReleaseWhoseItIs(MovieStatus status, ApiMovieStatus expected)
    {
        GivenMovie(7, "ABP-123").Status = status;
        GivenSearch("ABP-123", Release("[FHD] abp00123", 3), Release("ABP-124 720p", 2), Release("A title", 1));
        queue.GetDownloadingIdsAsync(7, Arg.Any<CancellationToken>()).Returns([14, 12]);

        var search = (await ApiDownloadOperations.SearchReleasesAsync(7, details, TestServices.ReleaseSearchService(prowlarr), queue, handoffs, CancellationToken.None)).Value!;

        Assert.Equal(expected, search.MovieStatus);
        Assert.Equal([14, 12], search.ActiveDownloadIds);
        Assert.Equal(
            [("ABP-123", true, ReleaseResolution.P1080), ("ABP-124", false, ReleaseResolution.P720), (null, null, null)],
            search.Releases.Select(r => (r.ParsedCode, r.MatchesMovie, r.Resolution)));
    }

    // ---- grab ----

    [Theory]
    [InlineData("ABP-123 1080p", MovieStatus.Missing, new int[0], null)]
    [InlineData("A title without a code", MovieStatus.Missing, new int[0], null)]
    [InlineData(null, MovieStatus.Missing, new int[0], null)]
    [InlineData("LUMW-212 1080p", MovieStatus.Missing, new int[0], "The release's title names LUMW-212, not ABP-123.")]
    [InlineData("abp00123", MovieStatus.Got, new int[0], "ABP-123 was already owned.")]
    [InlineData("ABP-123", MovieStatus.Missing, new[] { 11 }, "ABP-123 already had an active download (id 11).")]
    [InlineData("LUMW-212", MovieStatus.Got, new[] { 11, 9 }, "The release's title names LUMW-212, not ABP-123. ABP-123 was already owned and already had active downloads (ids 11, 9).")]
    public async Task Grab_ThatSeemsNotWanted_IsSentWithAWarning(string? title, MovieStatus status, int[] active, string? warning)
    {
        var movie = GivenMovie(7, "ABP-123");
        movie.Status = status;
        var release = Release("", 5);
        release.Title = title;
        // From its own grab on, the movie has one more.
        var downloads = active.ToList();
        queue.GetDownloadingIdsAsync(7, Arg.Any<CancellationToken>()).Returns(_ => downloads.ToList());
        grabs.GrabAsync(movie, release, Arg.Any<CancellationToken>(), Arg.Any<Action?>()).Returns(_ =>
        {
            downloads.Insert(0, 12);
            return new TorrentGrabbed(12);
        });

        var grab = (await ApiDownloadOperations.GrabAsync(7, handoffs.Add(7, release).Id, details, qBittorrent, grabs, queue, handoffs, CancellationToken.None)).Value!;

        Assert.Equal((12, warning), (grab.DownloadId, grab.Warning));
    }

    [Fact]
    public async Task Grab_WhenTheCheckFails_SendsNothing_AndKeepsTheRelease()
    {
        GivenMovie(7, "ABP-123");
        var id = handoffs.Add(7, Release("one", 5)).Id;
        queue.GetDownloadingIdsAsync(7, Arg.Any<CancellationToken>()).Returns(Task.FromException<IReadOnlyList<int>>(new InvalidOperationException("database is locked")));

        await Assert.ThrowsAsync<InvalidOperationException>(() => ApiDownloadOperations.GrabAsync(7, id, details, qBittorrent, grabs, queue, handoffs, CancellationToken.None));

        Assert.NotNull(handoffs.Find<ReleaseResourceDto>(id, 7));
        await grabs.DidNotReceiveWithAnyArgs().GrabAsync(default!, default!, default);
    }

    /// <summary>Of two grabs at the same time neither sees the other's download before it sends its own.</summary>
    [Theory]
    [InlineData(new int[0], new[] { 12 }, null)]
    [InlineData(new int[0], new[] { 12, 11 }, "Another download of ABP-123 was added at the same time (id 11).")]
    [InlineData(new int[0], new[] { 14, 13, 12 }, "Other downloads of ABP-123 were added at the same time (ids 14, 13).")]
    [InlineData(new[] { 9 }, new[] { 12, 11, 9 }, "ABP-123 already had an active download (id 9). Another download of ABP-123 was added at the same time (id 11).")]
    // One that finished meanwhile was there all the same.
    [InlineData(new[] { 9 }, new[] { 12 }, "ABP-123 already had an active download (id 9).")]
    // The second read fails.
    [InlineData(new[] { 9 }, null, "ABP-123 already had an active download (id 9).")]
    [InlineData(new int[0], null, null)]
    public async Task Grab_LooksAgainAfterwards_ForADownloadAddedAtTheSameTime(int[] before, int[]? after, string? warning)
    {
        var movie = GivenMovie(7, "ABP-123");
        var release = Release("ABP-123", 5);
        using var caller = new CancellationTokenSource();
        var sent = false;
        queue.GetDownloadingIdsAsync(7, Arg.Any<CancellationToken>()).Returns(call =>
        {
            if (!sent) return before;
            call.Arg<CancellationToken>().ThrowIfCancellationRequested();
            return after ?? throw new InvalidOperationException("database is locked");
        });
        grabs.GrabAsync(movie, release, Arg.Any<CancellationToken>(), Arg.Any<Action?>()).Returns(_ =>
        {
            sent = true;
            // A caller that has gone away doesn't stop it either.
            caller.Cancel();
            return new TorrentGrabbed(12);
        });

        var grab = (await ApiDownloadOperations.GrabAsync(7, handoffs.Add(7, release).Id, details, qBittorrent, grabs, queue, handoffs, caller.Token)).Value!;

        Assert.Equal((12, warning), (grab.DownloadId, grab.Warning));
    }

    [Fact]
    public async Task Grab_SendsTheHeldRelease_ThenUsesItsIdUp()
    {
        var movie = GivenMovie(7, "ABP-123");
        var release = Release("one", 5);
        var id = handoffs.Add(7, release).Id;
        grabs.GrabAsync(movie, release, Arg.Any<CancellationToken>(), Arg.Any<Action?>()).Returns(new TorrentGrabbed(12));

        var outcome = await ApiDownloadOperations.GrabAsync(7, id, details, qBittorrent, grabs, queue, handoffs, CancellationToken.None);
        var again = await ApiDownloadOperations.GrabAsync(7, id, details, qBittorrent, grabs, queue, handoffs, CancellationToken.None);

        Assert.Equal(new ReleaseGrab(7, "ABP-123", "one", "Nyaa", 1000, 12), outcome.Value);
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

        var first = ApiDownloadOperations.GrabAsync(7, id, details, qBittorrent, grabs, queue, handoffs, CancellationToken.None);
        // The first call is now inside the grab; the second must not get past the claim.
        var second = await ApiDownloadOperations.GrabAsync(7, id, details, qBittorrent, grabs, queue, handoffs, CancellationToken.None);
        gate.SetResult(new TorrentGrabbed(12));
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
        grabs.GrabAsync(movie, release, Arg.Any<CancellationToken>(), Arg.Any<Action?>()).Returns(new OperationResult(false, "qBittorrent said no"), new TorrentGrabbed(12));

        var refused = await ApiDownloadOperations.GrabAsync(7, id, details, qBittorrent, grabs, queue, handoffs, CancellationToken.None);
        var retried = await ApiDownloadOperations.GrabAsync(7, id, details, qBittorrent, grabs, queue, handoffs, CancellationToken.None);
        var third = await ApiDownloadOperations.GrabAsync(7, id, details, qBittorrent, grabs, queue, handoffs, CancellationToken.None);

        Assert.Equal(ApiErrorKind.Unprocessable, refused.Error?.Kind);
        Assert.NotNull(retried.Value);
        Assert.Equal(ApiErrorKind.Gone, third.Error?.Kind);
    }

    [Fact]
    public async Task Grab_AnotherMoviesRelease_IsGone()
    {
        GivenMovie(7, "ABP-123");
        var id = handoffs.Add(8, Release("other", 1)).Id;

        var outcome = await ApiDownloadOperations.GrabAsync(7, id, details, qBittorrent, grabs, queue, handoffs, CancellationToken.None);

        Assert.Equal(ApiErrorKind.Gone, outcome.Error?.Kind);
        await grabs.DidNotReceiveWithAnyArgs().GrabAsync(default!, default!, default);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    public async Task Grab_NoReleaseId_IsInvalid(string? releaseId) =>
        Assert.Equal(ApiErrorKind.Invalid, (await ApiDownloadOperations.GrabAsync(7, releaseId, details, qBittorrent, grabs, queue, handoffs, CancellationToken.None)).Error?.Kind);

    [Fact]
    public async Task Grab_UnknownMovie_IsNotFound() =>
        Assert.Equal(ApiErrorKind.NotFound, (await ApiDownloadOperations.GrabAsync(7, "abc", details, qBittorrent, grabs, queue, handoffs, CancellationToken.None)).Error?.Kind);

    [Fact]
    public async Task Grab_QBittorrentNotConfigured_IsUnavailable_AndKeepsTheRelease()
    {
        GivenMovie(7, "ABP-123");
        var id = handoffs.Add(7, Release("one", 5)).Id;
        qBittorrent.GetBaseUrlAsync(Arg.Any<CancellationToken>()).Returns((string?)null);

        var outcome = await ApiDownloadOperations.GrabAsync(7, id, details, qBittorrent, grabs, queue, handoffs, CancellationToken.None);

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

        var outcome = await ApiDownloadOperations.GrabAsync(7, id, details, qBittorrent, grabs, queue, handoffs, CancellationToken.None);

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

        var outcome = await ApiDownloadOperations.GrabAsync(7, id, details, qBittorrent, grabs, queue, handoffs, CancellationToken.None);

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

        await Assert.ThrowsAsync<OperationCanceledException>(() => ApiDownloadOperations.GrabAsync(7, id, details, qBittorrent, grabs, queue, handoffs, CancellationToken.None));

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

        var list = await ApiDownloadOperations.GetQueueAsync(queue, Substitute.For<ISortQueueService>(), TestServices.SortReadinessTracker(), CancellationToken.None);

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
    public async Task TakeOver_AnswersTheDownload()
    {
        takeover.TakeOverAsync("abc", "ABP-001", Arg.Any<CancellationToken>())
            .Returns(new TorrentTakeoverResult(true, null, new TorrentDownload { Id = 11, MovieId = 3, MovieCode = "ABP-1", AddedOutsideJavbuddy = true }) { MovieAdded = true });

        var item = (await ApiDownloadOperations.TakeOverAsync(" abc ", " ABP-001 ", matcher, takeover, qBittorrent, CancellationToken.None)).Value!;

        Assert.Equal((11, "ABP-1", true, true), (item.Id, item.MovieCode, item.AddedOutsideJavbuddy, item.Added));
        Assert.Null(item.SortedAt);
        Assert.Null(item.Warning);
    }

    // The download is of movie 3, ABP-1.
    [Theory]
    [InlineData("ABP-1", 3, null)]
    [InlineData("ABP-2", 4, "The torrent already follows a download of ABP-1, not of ABP-2. Nothing was changed.")]
    [InlineData("LUMW-212", null, "The torrent already follows a download of ABP-1, not of LUMW-212. Nothing was changed.")]
    // The library snapshot the matcher uses doesn't have the movie yet.
    [InlineData("abp00001", null, null)]
    public async Task TakeOver_AFollowedTorrent_WarnsWhenItIsAnotherMovies(string code, int? trackedId, string? warning)
    {
        if (trackedId is { } id) matcher.MatchAsync(code, Arg.Any<CancellationToken>()).Returns(new LibraryCodeMatch(code, code, new TrackedMovieRef(id, code, MovieStatus.Missing), null));
        var sortedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        takeover.TakeOverAsync("abc", code, Arg.Any<CancellationToken>())
            .Returns(new TorrentTakeoverResult(true, null, new TorrentDownload { Id = 11, MovieId = 3, MovieCode = "ABP-1", SortedAt = sortedAt }) { AlreadyFollowed = true });

        var item = (await ApiDownloadOperations.TakeOverAsync("abc", code, matcher, takeover, qBittorrent, CancellationToken.None)).Value!;

        Assert.Equal((3, sortedAt, false, warning), (item.MovieId, item.SortedAt, item.Added, item.Warning));
    }

    // A pack grabbed for movie 3, LUMW-201.
    [Theory]
    [InlineData("LUMW-201", 3, null, true, null)]
    [InlineData("LUMW-202", 4, null, true, "LUMW-202")]
    [InlineData("lumw00202", 4, null, true, "LUMW-202")]
    // Just added, so the library's snapshot doesn't have it yet.
    [InlineData("lumw00202", null, null, true, "LUMW-202")]
    [InlineData("LUMW-203", 5, "The torrent already follows a download of LUMW-201, not of LUMW-203. Nothing was changed.", true, null)]
    [InlineData("LUMW-204", 6, "The torrent already follows a download of LUMW-201, not of LUMW-204. Nothing was changed.", true, null)]
    // Sorted, and its movie deleted since.
    [InlineData("LUMW-205", 7, "The torrent already follows a download of LUMW-201, not of LUMW-205. Nothing was changed.", true, null)]
    public async Task TakeOver_ASortedPack_IsEachOfItsMovies_ButNotOneLeftOut(string code, int? trackedId, string? warning, bool hasOwn, string? packCode)
    {
        var at = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        GivenFollowed(code, trackedId, at,
            new TorrentDownloadMovie { MovieId = 3, MovieCode = "LUMW-201", SortedAt = at },
            new TorrentDownloadMovie { MovieId = 4, MovieCode = "LUMW-202", SortedAt = at },
            new TorrentDownloadMovie { MovieCode = "LUMW-203", LeftOut = true },
            new TorrentDownloadMovie { MovieCode = "LUMW-205", SortedAt = at },
            new TorrentDownloadMovie { LeftOut = true });

        var (item, movies) = (await ApiDownloadOperations.TakeOverWithMoviesAsync("abc", code, matcher, takeover, qBittorrent, CancellationToken.None)).Value;

        Assert.Equal((3, "LUMW-201", warning), (item.MovieId, item.MovieCode, item.Warning));
        Assert.Equal(new ApiDownloadOperations.FollowedMovies(hasOwn, packCode, packCode is null ? null : 4, packCode is not null), movies);
    }

    [Theory]
    [InlineData("LUMW-202", 4, null)]
    [InlineData("LUMW-202", null, null)]
    [InlineData("LUMW-203", 5, "The torrent already follows a download of LUMW-201, not of LUMW-203. Nothing was changed.")]
    public async Task TakeOver_APackStillInTheQueue_IsEachOfItsMovies_ByTheCode(string code, int? trackedId, string? warning)
    {
        GivenFollowed(code, trackedId, null,
            new TorrentDownloadMovie { MovieCode = "LUMW-201" },
            new TorrentDownloadMovie { MovieCode = "LUMW-202" },
            new TorrentDownloadMovie { MovieCode = "LUMW-203", LeftOut = true });

        var (item, movies) = (await ApiDownloadOperations.TakeOverWithMoviesAsync("abc", code, matcher, takeover, qBittorrent, CancellationToken.None)).Value;

        Assert.Equal(warning, item.Warning);
        Assert.Equal(warning is null ? new(true, "LUMW-202", trackedId) : new ApiDownloadOperations.FollowedMovies(true), movies);
    }

    /// <summary>A pack can be sorted without the movie it was grabbed for.</summary>
    [Theory]
    [InlineData(true, true, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    // Not sorted yet, and nothing says it won't be.
    [InlineData(false, false, true)]
    public async Task TakeOver_TheDownloadsOwnMovie_WarnsWhenItWasSortedWithoutIt(bool sorted, bool leftOut, bool hasOwn)
    {
        DateTime? at = sorted ? new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc) : null;
        List<TorrentDownloadMovie> rows = [new() { MovieId = sorted ? 4 : null, MovieCode = "LUMW-202", SortedAt = at }];
        if (leftOut) rows.Add(new() { MovieCode = "LUMW-201", LeftOut = true });
        GivenFollowed("LUMW-201", 3, at, [.. rows]);

        var (item, movies) = (await ApiDownloadOperations.TakeOverWithMoviesAsync("abc", "LUMW-201", matcher, takeover, qBittorrent, CancellationToken.None)).Value;

        Assert.Equal(hasOwn ? null : "LUMW-201 isn't among the movies this download is sorted as. Nothing was changed.", item.Warning);
        Assert.Equal(new ApiDownloadOperations.FollowedMovies(hasOwn), movies);
    }

    private void GivenFollowed(string code, int? trackedId, DateTime? sortedAt, params TorrentDownloadMovie[] movies)
    {
        if (trackedId is { } id) matcher.MatchAsync(code, Arg.Any<CancellationToken>()).Returns(new LibraryCodeMatch(code, code, new TrackedMovieRef(id, CodeNormalization.ToStandardForm(code), MovieStatus.Missing), null));
        takeover.TakeOverAsync("abc", code, Arg.Any<CancellationToken>())
            .Returns(new TorrentTakeoverResult(true, null, new TorrentDownload { Id = 11, MovieId = 3, MovieCode = "LUMW-201", SortedAt = sortedAt }) { AlreadyFollowed = true, Movies = movies });
    }

    [Fact]
    public async Task TakeOver_PassesTheCodeAsSent()
    {
        takeover.TakeOverAsync("abc", "new-005", Arg.Any<CancellationToken>()).Returns(new TorrentTakeoverResult(true, null, new TorrentDownload { Id = 11, MovieId = 3, MovieCode = "NEW-005" }));

        Assert.NotNull((await ApiDownloadOperations.TakeOverAsync("abc", "new-005", matcher, takeover, qBittorrent, CancellationToken.None)).Value);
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

        Assert.Equal(kind, (await ApiDownloadOperations.TakeOverAsync("abc", "ABP-1", matcher, takeover, qBittorrent, CancellationToken.None)).Error?.Kind);
    }

    [Fact]
    public async Task TakeOver_BadArguments_AreInvalid_AndNotConfiguredIsUnavailable()
    {
        var invalid = (await ApiDownloadOperations.TakeOverAsync(" ", " ", matcher, takeover, qBittorrent, CancellationToken.None)).Error!;
        Assert.Equal(["code", "hash"], invalid.FieldErrors!.Keys.Order());
        var notACode = (await ApiDownloadOperations.TakeOverAsync("abc", "hello world", matcher, takeover, qBittorrent, CancellationToken.None)).Error!;
        Assert.Contains("isn't a release code", Assert.Single(notACode.FieldErrors!["code"]));

        GivenTracked("ABP-1");
        qBittorrent.GetBaseUrlAsync(Arg.Any<CancellationToken>()).Returns((string?)null);
        Assert.Equal(ApiErrorKind.Unavailable, (await ApiDownloadOperations.TakeOverAsync("abc", "ABP-1", matcher, takeover, qBittorrent, CancellationToken.None)).Error?.Kind);
        await takeover.DidNotReceiveWithAnyArgs().TakeOverAsync(default!, default!, default);
    }
}

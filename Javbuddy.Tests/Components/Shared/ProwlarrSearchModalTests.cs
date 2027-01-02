using Bunit;
using Javbuddy.Components.Shared;
using Javbuddy.Models;
using Javbuddy.Services.Common;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Prowlarr;
using Javbuddy.Services.Torrents;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace Javbuddy.Tests.Components.Shared;

public class ProwlarrSearchModalTests : InteractiveBunitContext
{
    public ProwlarrSearchModalTests() => JSInterop.AllowModalShell();

    [Fact]
    public async Task UntrackedCode_ShowsAddAndDownloadButton()
    {
        var release = new ReleaseResourceDto { Title = "ABC-123 release", Guid = "release-1", MagnetUrl = "magnet:?xt=urn:btih:abc" };
        var prowlarr = Substitute.For<IProwlarrClient>();
        prowlarr.SearchAsync("ABC-123", Arg.Any<CancellationToken>())
            .Returns(new ProwlarrSearchResult(true, [release], null));
        Services.AddSingleton(prowlarr);
        Services.AddSingleton<IReleaseSearchService, ReleaseSearchService>();
        Services.AddSingleton(Substitute.For<ITorrentGrabService>());
        Services.AddSingleton(Substitute.For<IMovieAddService>());

        var cut = Render<ProwlarrSearchModal>(parameters => parameters
            .Add(x => x.Code, "ABC-123")
            .Add(x => x.Show, true));

        cut.WaitForAssertion(() => Assert.Contains("ABC-123 release", cut.Markup));
        await prowlarr.Received(1).SearchAsync("ABC-123", Arg.Any<CancellationToken>());
        var button = Assert.Single(cut.FindAll("button.btn-primary"));
        Assert.Contains("Add & Download", button.TextContent);
    }

    [Fact]
    public void DisabledIndexers_ShowNamedWarnings_AndNoneWhenAllEnabled()
    {
        var prowlarr = Substitute.For<IProwlarrClient>();
        prowlarr.SearchAsync("ABC-123", Arg.Any<CancellationToken>())
            .Returns(new ProwlarrSearchResult(true, [new ReleaseResourceDto { Title = "ABC-123 release", Guid = "r1" }], null));
        prowlarr.GetDisabledIndexersAsync(Arg.Any<CancellationToken>()).Returns([
            new ProwlarrDisabledIndexer(1, "Beta"),
            new ProwlarrDisabledIndexer(2, "Gamma", DateTime.UtcNow.AddHours(1))]);
        Services.AddSingleton(prowlarr);
        Services.AddSingleton<IReleaseSearchService, ReleaseSearchService>();
        Services.AddSingleton(Substitute.For<ITorrentGrabService>());
        Services.AddSingleton(Substitute.For<IMovieAddService>());

        var cut = Render<ProwlarrSearchModal>(parameters => parameters
            .Add(x => x.Code, "ABC-123")
            .Add(x => x.Show, true));

        cut.WaitForAssertion(() => Assert.Contains("ABC-123 release", cut.Markup));
        var warnings = cut.FindAll(".disabled-indexer-warning");
        Assert.Equal(2, warnings.Count);
        Assert.Contains("Indexer Beta is disabled in Prowlarr and was not searched", warnings[0].TextContent);
        Assert.Contains("Indexer Gamma is temporarily disabled", warnings[1].TextContent);
    }

    [Fact]
    public void NoDisabledIndexers_ShowsNoWarning()
    {
        var prowlarr = Substitute.For<IProwlarrClient>();
        prowlarr.SearchAsync("ABC-123", Arg.Any<CancellationToken>())
            .Returns(new ProwlarrSearchResult(true, [new ReleaseResourceDto { Title = "ABC-123 release", Guid = "r1" }], null));
        prowlarr.GetDisabledIndexersAsync(Arg.Any<CancellationToken>()).Returns([]);
        Services.AddSingleton(prowlarr);
        Services.AddSingleton<IReleaseSearchService, ReleaseSearchService>();
        Services.AddSingleton(Substitute.For<ITorrentGrabService>());
        Services.AddSingleton(Substitute.For<IMovieAddService>());

        var cut = Render<ProwlarrSearchModal>(parameters => parameters
            .Add(x => x.Code, "ABC-123")
            .Add(x => x.Show, true));

        cut.WaitForAssertion(() => Assert.Contains("ABC-123 release", cut.Markup));
        Assert.Empty(cut.FindAll(".disabled-indexer-warning"));
    }

    [Fact]
    public async Task UntrackedCode_ClickAddAndDownload_AddsMovieGrabsReleaseAndNotifiesParent()
    {
        var release = new ReleaseResourceDto { Title = "ABC-123 release", Guid = "release-1", MagnetUrl = "magnet:?xt=urn:btih:abc" };
        var prowlarr = Substitute.For<IProwlarrClient>();
        prowlarr.SearchAsync("ABC-123", Arg.Any<CancellationToken>())
            .Returns(new ProwlarrSearchResult(true, [release], null));
        Services.AddSingleton(prowlarr);
        Services.AddSingleton<IReleaseSearchService, ReleaseSearchService>();

        var addedMovie = new Movie { Id = 42, Code = "ABC-123" };
        var movieAddService = Substitute.For<IMovieAddService>();
        movieAddService.AddIfNotTrackedAsync("ABC-123", Arg.Any<CancellationToken>())
            .Returns(new MovieAddOutcome(new MovieAddResult(addedMovie, true, null), null));
        Services.AddSingleton(movieAddService);

        var torrentGrabService = Substitute.For<ITorrentGrabService>();
        torrentGrabService.GrabAsync(addedMovie, release, Arg.Any<CancellationToken>())
            .Returns(new OperationResult(true, null));
        Services.AddSingleton(torrentGrabService);

        Movie? notifiedMovie = null;
        var cut = Render<ProwlarrSearchModal>(parameters => parameters
            .Add(x => x.Code, "ABC-123")
            .Add(x => x.Show, true)
            .Add(x => x.OnMovieAdded, (MovieAddOutcome outcome) => notifiedMovie = outcome.Movie));

        cut.WaitForAssertion(() => Assert.Contains("ABC-123 release", cut.Markup));

        cut.Find("button.btn-primary").Click();

        cut.WaitForAssertion(() => Assert.Contains("Added ABC-123 to library and grabbed", cut.Markup));
        await movieAddService.Received(1).AddIfNotTrackedAsync("ABC-123", Arg.Any<CancellationToken>());
        await torrentGrabService.Received(1).GrabAsync(addedMovie, release, Arg.Any<CancellationToken>());
        Assert.Same(addedMovie, notifiedMovie);
    }

    [Fact]
    public void AddAndDownload_AMovieWhoseFilesAreThere_SaysThatItIsGot()
    {
        var release = new ReleaseResourceDto { Title = "ABC-123 release", Guid = "release-1", MagnetUrl = "magnet:?xt=urn:btih:abc" };
        var prowlarr = Substitute.For<IProwlarrClient>();
        prowlarr.SearchAsync("ABC-123", Arg.Any<CancellationToken>()).Returns(new ProwlarrSearchResult(true, [release], null));
        Services.AddSingleton(prowlarr);
        Services.AddSingleton<IReleaseSearchService, ReleaseSearchService>();
        var adds = Substitute.For<IMovieAddService>();
        adds.AddIfNotTrackedAsync("ABC-123", Arg.Any<CancellationToken>())
            .Returns(new MovieAddOutcome(new MovieAddResult(new Movie { Id = 42, Code = "ABC-123", Status = MovieStatus.Got }, true, null), null));
        Services.AddSingleton(adds);
        var grabs = Substitute.For<ITorrentGrabService>();
        grabs.GrabAsync(Arg.Any<Movie>(), release, Arg.Any<CancellationToken>()).Returns(new OperationResult(true, null));
        Services.AddSingleton(grabs);
        var cut = Render<ProwlarrSearchModal>(parameters => parameters.Add(x => x.Code, "ABC-123").Add(x => x.Show, true));
        cut.WaitForAssertion(() => Assert.Contains("ABC-123 release", cut.Markup));

        cut.Find("button.btn-primary").Click();

        cut.WaitForAssertion(() => Assert.Contains("The movie is Got, because its files are already in the library.", cut.Markup));
    }

    [Fact]
    public async Task AfterAddAndDownload_ReusedForDifferentCode_SearchesNewCodeInsteadOfStaleMovie()
    {
        var releaseA = new ReleaseResourceDto { Title = "ABC-123 release", Guid = "release-a", MagnetUrl = "magnet:?xt=urn:btih:a" };
        var releaseB = new ReleaseResourceDto { Title = "XYZ-999 release", Guid = "release-b", MagnetUrl = "magnet:?xt=urn:btih:b" };
        var prowlarr = Substitute.For<IProwlarrClient>();
        prowlarr.SearchAsync("ABC-123", Arg.Any<CancellationToken>())
            .Returns(new ProwlarrSearchResult(true, [releaseA], null));
        prowlarr.SearchAsync("XYZ-999", Arg.Any<CancellationToken>())
            .Returns(new ProwlarrSearchResult(true, [releaseB], null));
        Services.AddSingleton(prowlarr);
        Services.AddSingleton<IReleaseSearchService, ReleaseSearchService>();

        var addedMovie = new Movie { Id = 42, Code = "ABC-123" };
        var movieAddService = Substitute.For<IMovieAddService>();
        movieAddService.AddIfNotTrackedAsync("ABC-123", Arg.Any<CancellationToken>())
            .Returns(new MovieAddOutcome(new MovieAddResult(addedMovie, true, null), null));
        Services.AddSingleton(movieAddService);

        var torrentGrabService = Substitute.For<ITorrentGrabService>();
        torrentGrabService.GrabAsync(addedMovie, releaseA, Arg.Any<CancellationToken>())
            .Returns(new OperationResult(true, null));
        Services.AddSingleton(torrentGrabService);

        // ActorMissing.razor keeps one ProwlarrSearchModal instance alive across searches,
        // only ever binding Code (never Movie) — reproduces that reuse pattern directly.
        var cut = Render<ProwlarrSearchModal>(parameters => parameters
            .Add(x => x.Code, "ABC-123")
            .Add(x => x.Show, true));

        cut.WaitForAssertion(() => Assert.Contains("ABC-123 release", cut.Markup));
        cut.Find("button.btn-primary").Click();
        cut.WaitForAssertion(() => Assert.Contains("Added ABC-123 to library and grabbed", cut.Markup));

        cut.Render(parameters => parameters.Add(x => x.Code, "XYZ-999"));

        cut.WaitForAssertion(() => Assert.Contains("XYZ-999 release", cut.Markup));
        await prowlarr.Received(1).SearchAsync("XYZ-999", Arg.Any<CancellationToken>());
        var button = Assert.Single(cut.FindAll("button.btn-primary"));
        Assert.Contains("Add & Download", button.TextContent);
    }

    [Fact]
    public void Search_ThatThrows_ShowsTheError_InsteadOfSpinningForever()
    {
        var prowlarr = Substitute.For<IProwlarrClient>();
        prowlarr.SearchAsync("ABC-123", Arg.Any<CancellationToken>())
            .Returns(Task.FromException<ProwlarrSearchResult>(new InvalidOperationException("prowlarr down")));
        Services.AddSingleton(prowlarr);
        Services.AddSingleton<IReleaseSearchService, ReleaseSearchService>();
        Services.AddSingleton(Substitute.For<ITorrentGrabService>());
        Services.AddSingleton(Substitute.For<IMovieAddService>());

        var cut = Render<ProwlarrSearchModal>(parameters => parameters
            .Add(x => x.Code, "ABC-123")
            .Add(x => x.Show, true));

        cut.WaitForAssertion(() => Assert.Contains("prowlarr down", cut.Find(".alert-danger").TextContent));
    }

    [Fact]
    public void Grab_ThatThrows_ShowsTheError_AndReEnablesTheButton()
    {
        var release = new ReleaseResourceDto { Title = "ABC-123 release", Guid = "release-1", MagnetUrl = "magnet:?xt=urn:btih:abc" };
        var prowlarr = Substitute.For<IProwlarrClient>();
        prowlarr.SearchAsync("ABC-123", Arg.Any<CancellationToken>())
            .Returns(new ProwlarrSearchResult(true, [release], null));
        Services.AddSingleton(prowlarr);
        Services.AddSingleton<IReleaseSearchService, ReleaseSearchService>();
        var movie = new Movie { Id = 1, Code = "ABC-123" };
        var grab = Substitute.For<ITorrentGrabService>();
        grab.GrabAsync(movie, release, Arg.Any<CancellationToken>())
            .Returns(Task.FromException<OperationResult>(new InvalidOperationException("qbittorrent down")));
        Services.AddSingleton(grab);
        Services.AddSingleton(Substitute.For<IMovieAddService>());
        var cut = Render<ProwlarrSearchModal>(parameters => parameters
            .Add(x => x.Movie, movie)
            .Add(x => x.Show, true));
        cut.WaitForAssertion(() => Assert.Contains("ABC-123 release", cut.Markup));

        cut.Find("button.btn-primary").Click();

        cut.WaitForAssertion(() => Assert.Contains("qbittorrent down", cut.Find(".alert-danger").TextContent));
        var button = cut.Find("button.btn-primary");
        Assert.False(button.HasAttribute("disabled"));
        Assert.Contains("Grab", button.TextContent);
    }

    [Fact]
    public async Task SlowSearch_ClosedAndReopenedForAnotherMovie_DoesNotReplaceItsResults()
    {
        var movieB = new Movie { Id = 2, Code = "XYZ-999" };
        var releaseB = Release("XYZ-999");
        var (prowlarr, grab) = AddServices();
        var searchA = PendingSearch(prowlarr, "ABC-123");
        var searchB = PendingSearch(prowlarr, "XYZ-999");
        grab.GrabAsync(Arg.Any<Movie>(), Arg.Any<ReleaseResourceDto>(), Arg.Any<CancellationToken>())
            .Returns(new OperationResult(true, null));
        var cut = Render<ProwlarrSearchModal>(parameters => parameters
            .Add(x => x.Movie, new Movie { Id = 1, Code = "ABC-123" })
            .Add(x => x.Show, true));

        cut.Render(parameters => parameters.Add(x => x.Show, false));
        cut.Render(parameters => parameters.Add(x => x.Movie, movieB).Add(x => x.Show, true));
        await CompleteAsync(cut, searchB, Found(releaseB));
        await CompleteAsync(cut, searchA, Found(Release("ABC-123")));

        Assert.True(searchA.Token.IsCancellationRequested);
        Assert.False(searchB.Token.IsCancellationRequested);
        Assert.Contains("XYZ-999 release", cut.Markup);
        Assert.DoesNotContain("ABC-123 release", cut.Markup);
        cut.Find("button.btn-primary").Click();
        cut.WaitForAssertion(() => Assert.Contains("Grabbed", cut.Markup));
        await grab.Received(1).GrabAsync(movieB, releaseB, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task WhileSearching_ShowsPlaceholderRows_UntilTheResultsReplaceThem()
    {
        var (prowlarr, _) = AddServices();
        var search = PendingSearch(prowlarr, "ABC-123");
        var cut = Render<ProwlarrSearchModal>(parameters => parameters
            .Add(x => x.Code, "ABC-123")
            .Add(x => x.Show, true));

        Assert.NotEmpty(cut.FindAll(".release-skeleton-row"));
        Assert.Equal("true", cut.Find("table").GetAttribute("aria-hidden"));
        Assert.Equal("Searching…", cut.Find("[role=status]").TextContent);

        await CompleteAsync(cut, search, Found(Release("ABC-123")));

        Assert.Empty(cut.FindAll(".release-skeleton-row"));
        Assert.False(cut.Find("table").HasAttribute("aria-hidden"));
        Assert.Empty(cut.FindAll("[role=status]"));
        Assert.Single(cut.FindAll("tbody tr"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SwitchedWhileSearching_TheOldSearchEndingFirst_LeavesTheNewOneSearching(bool oldSearchThrows)
    {
        var (prowlarr, _) = AddServices();
        var searchA = PendingSearch(prowlarr, "ABC-123");
        var searchB = PendingSearch(prowlarr, "XYZ-999");
        var cut = Render<ProwlarrSearchModal>(parameters => parameters
            .Add(x => x.Code, "ABC-123")
            .Add(x => x.Show, true));

        cut.Render(parameters => parameters.Add(x => x.Code, "XYZ-999"));
        await cut.InvokeAsync(() =>
        {
            if (oldSearchThrows) searchA.Source.SetException(new InvalidOperationException("prowlarr down"));
            else searchA.Source.SetResult(new ProwlarrSearchResult(false, null, "prowlarr down"));
        });

        Assert.Contains("Searching…", cut.Markup);
        Assert.DoesNotContain("prowlarr down", cut.Markup);
        await CompleteAsync(cut, searchB, Found(Release("XYZ-999")));
        Assert.Contains("XYZ-999 release", cut.Markup);
    }

    [Fact]
    public async Task ClosedWhileSearching_CancelsTheSearch_AndReopeningSearchesAgain()
    {
        var (prowlarr, _) = AddServices();
        var first = PendingSearch(prowlarr, "ABC-123");
        var cut = Render<ProwlarrSearchModal>(parameters => parameters
            .Add(x => x.Code, "ABC-123")
            .Add(x => x.Show, true));

        cut.Render(parameters => parameters.Add(x => x.Show, false));
        Assert.True(first.Token.IsCancellationRequested);

        var second = PendingSearch(prowlarr, "ABC-123");
        cut.Render(parameters => parameters.Add(x => x.Show, true));
        await CompleteAsync(cut, first, Found(Release("outdated")));

        Assert.Contains("Searching…", cut.Markup);
        await CompleteAsync(cut, second, Found(Release("current")));
        Assert.Contains("current release", cut.Markup);
        Assert.DoesNotContain("outdated release", cut.Markup);
    }

    [Fact]
    public async Task Disposed_CancelsTheSearch()
    {
        var (prowlarr, _) = AddServices();
        var search = PendingSearch(prowlarr, "ABC-123");
        Render<ProwlarrSearchModal>(parameters => parameters
            .Add(x => x.Code, "ABC-123")
            .Add(x => x.Show, true));

        await DisposeComponentsAsync();

        Assert.True(search.Token.IsCancellationRequested);
    }

    [Fact]
    public async Task GrabFailing_AfterTheDialogSwitchedToAnotherMovie_NamesItsMovie()
    {
        var movieA = new Movie { Id = 1, Code = "ABC-123" };
        var releaseA = Release("ABC-123");
        var (prowlarr, grab) = AddServices();
        prowlarr.SearchAsync("ABC-123", Arg.Any<CancellationToken>()).Returns(Found(releaseA));
        prowlarr.SearchAsync("XYZ-999", Arg.Any<CancellationToken>()).Returns(Found(Release("XYZ-999")));
        var grabbing = new TaskCompletionSource<OperationResult>();
        grab.GrabAsync(movieA, releaseA, Arg.Any<CancellationToken>()).Returns(grabbing.Task);
        var cut = Render<ProwlarrSearchModal>(parameters => parameters
            .Add(x => x.Movie, movieA)
            .Add(x => x.Show, true));
        cut.WaitForAssertion(() => Assert.Contains("ABC-123 release", cut.Markup));
        cut.Find("button.btn-primary").Click();

        cut.Render(parameters => parameters.Add(x => x.Movie, new Movie { Id = 2, Code = "XYZ-999" }));
        await cut.InvokeAsync(() => grabbing.SetResult(new OperationResult(false, "qbittorrent down")));

        Assert.Contains("XYZ-999 release", cut.Markup);
        const string message = "Couldn't grab \"ABC-123 release\" for ABC-123: qbittorrent down";
        Assert.Equal(message, Assert.Single(cut.FindAll(".alert-danger")).TextContent);
        await grab.Received(1).GrabAsync(movieA, releaseA, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AddInFlight_DialogSwitchedToAnotherCode_GrabsForTheFirstMovie_AndStaysOnTheSecond()
    {
        var movieA = new Movie { Id = 1, Code = "ABC-123" };
        var releaseA = Release("ABC-123");
        var (prowlarr, grab) = AddServices(out var movieAddService);
        prowlarr.SearchAsync("ABC-123", Arg.Any<CancellationToken>()).Returns(Found(releaseA));
        prowlarr.SearchAsync("XYZ-999", Arg.Any<CancellationToken>()).Returns(Found(Release("XYZ-999")));
        var adding = new TaskCompletionSource<MovieAddOutcome>();
        movieAddService.AddIfNotTrackedAsync("ABC-123", Arg.Any<CancellationToken>()).Returns(adding.Task);
        grab.GrabAsync(movieA, releaseA, Arg.Any<CancellationToken>()).Returns(new OperationResult(true, null));
        Movie? notified = null;
        var cut = Render<ProwlarrSearchModal>(parameters => parameters
            .Add(x => x.Code, "ABC-123")
            .Add(x => x.Show, true)
            .Add(x => x.OnMovieAdded, (MovieAddOutcome outcome) => notified = outcome.Movie));
        cut.WaitForAssertion(() => Assert.Contains("ABC-123 release", cut.Markup));
        cut.Find("button.btn-primary").Click();

        cut.Render(parameters => parameters.Add(x => x.Code, "XYZ-999"));
        await cut.InvokeAsync(() => adding.SetResult(new MovieAddOutcome(new MovieAddResult(movieA, true, null), null)));

        cut.WaitForAssertion(() => Assert.Same(movieA, notified));
        await grab.Received(1).GrabAsync(movieA, releaseA, Arg.Any<CancellationToken>());
        Assert.Contains("XYZ-999 release", cut.Markup);
        Assert.Contains("Add & Download", cut.Find("button.btn-primary").TextContent);
        Assert.Empty(cut.FindAll(".alert-success"));
    }

    [Theory]
    [InlineData("ABC-123")]
    [InlineData("ABC-0123")]
    public async Task AddAndDownload_OfAMovieTheLibraryHas_GrabsForIt_AndLinksToIt(string trackedCode)
    {
        var tracked = new Movie { Id = 42, Code = trackedCode, Status = MovieStatus.Got };
        var release = Release("ABC-123");
        var (prowlarr, grab) = AddServices(out var movieAddService);
        prowlarr.SearchAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Found(release));
        movieAddService.AddIfNotTrackedAsync("ABC-123", Arg.Any<CancellationToken>()).Returns(new MovieAddOutcome(null, tracked));
        grab.GrabAsync(tracked, release, Arg.Any<CancellationToken>()).Returns(new OperationResult(true, null));
        Movie? notified = null;
        var cut = Render<ProwlarrSearchModal>(parameters => parameters
            .Add(x => x.Code, "ABC-123")
            .Add(x => x.Show, true)
            .Add(x => x.OnMovieAdded, (MovieAddOutcome outcome) => notified = outcome.Movie));
        cut.WaitForAssertion(() => Assert.Contains("ABC-123 release", cut.Markup));

        cut.Find("button.btn-primary").Click();
        cut.WaitForAssertion(() => cut.Find(".alert-success"));
        // As the parent does after OnMovieAdded.
        cut.Render(parameters => parameters.Add(x => x.Code, "ABC-123"));

        Assert.Equal($"Grabbed \"ABC-123 release\" for {trackedCode}.", cut.Find(".alert-success").TextContent);
        Assert.Equal($"/movies/{trackedCode}", cut.Find(".already-in-library a").GetAttribute("href"));
        Assert.Contains("(Got)", cut.Find(".already-in-library").TextContent, StringComparison.Ordinal);
        Assert.Same(tracked, notified);
        await grab.Received(1).GrabAsync(tracked, release, Arg.Any<CancellationToken>());
        // The results stay: the other form of the code isn't searched for.
        await prowlarr.Received(1).SearchAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task GrabFailing_AfterTheDialogWasClosed_ShowsADismissibleNotice()
    {
        var movie = new Movie { Id = 1, Code = "ABC-123" };
        var (cut, grabbing) = StartGrab(movie, Release("ABC-123"));

        cut.Render(parameters => parameters.Add(x => x.Show, false));
        await cut.InvokeAsync(() => grabbing.SetResult(new OperationResult(false, "qbittorrent down")));

        cut.WaitForAssertion(() => Assert.Contains(
            "Couldn't grab \"ABC-123 release\" for ABC-123: qbittorrent down", cut.Find(".action-error-notice").TextContent));
        cut.Find(".action-error-notice .btn-close").Click();
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".action-error-notice")));
    }

    [Fact]
    public async Task GrabInFlight_DialogReopenedForTheSameMovie_ShowsItsResultThere()
    {
        var movie = new Movie { Id = 1, Code = "ABC-123" };
        var (cut, grabbing) = StartGrab(movie, Release("ABC-123"));

        cut.Render(parameters => parameters.Add(x => x.Show, false));
        cut.Render(parameters => parameters.Add(x => x.Show, true));
        Assert.True(cut.Find("button.btn-primary").HasAttribute("disabled"));
        await cut.InvokeAsync(() => grabbing.SetResult(new OperationResult(true, null)));

        cut.WaitForAssertion(() => Assert.Contains("Grabbed", cut.Find(".alert-success").TextContent));
    }

    [Fact]
    public void GrabInFlight_SameReleaseListedForAnotherMovie_CanBeGrabbedThere()
    {
        var release = Release("ABC-123");
        var (cut, _) = StartGrab(new Movie { Id = 1, Code = "ABC-123" }, release);

        cut.Render(parameters => parameters.Add(x => x.Movie, new Movie { Id = 2, Code = "XYZ-999" }));

        cut.WaitForAssertion(() => Assert.False(cut.Find("button.btn-primary").HasAttribute("disabled")));
    }

    // Every movie's search finds the release; the grab stays in flight until the returned source completes.
    private (IRenderedComponent<ProwlarrSearchModal>, TaskCompletionSource<OperationResult>) StartGrab(Movie movie, ReleaseResourceDto release)
    {
        var (prowlarr, grab) = AddServices();
        prowlarr.SearchAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Found(release));
        var grabbing = new TaskCompletionSource<OperationResult>();
        grab.GrabAsync(movie, release, Arg.Any<CancellationToken>()).Returns(grabbing.Task);
        var cut = Render<ProwlarrSearchModal>(parameters => parameters.Add(x => x.Movie, movie).Add(x => x.Show, true));
        cut.WaitForAssertion(() => Assert.Contains("Grab", cut.Find("button.btn-primary").TextContent));
        cut.Find("button.btn-primary").Click();
        cut.WaitForAssertion(() => Assert.True(cut.Find("button.btn-primary").HasAttribute("disabled")));
        return (cut, grabbing);
    }

    private sealed class Pending
    {
        public TaskCompletionSource<ProwlarrSearchResult> Source { get; } = new();
        public CancellationToken Token { get; set; }
    }

    private static ReleaseResourceDto Release(string name) => new() { Title = $"{name} release", Guid = name };

    private static ProwlarrSearchResult Found(ReleaseResourceDto release) => new(true, [release], null);

    // Ignores the token, like a response that is already on its way when the search is cancelled.
    private static Pending PendingSearch(IProwlarrClient prowlarr, string code)
    {
        var pending = new Pending();
        prowlarr.SearchAsync(code, Arg.Any<CancellationToken>()).Returns(call =>
        {
            pending.Token = call.Arg<CancellationToken>();
            return pending.Source.Task;
        });
        return pending;
    }

    private static Task CompleteAsync(IRenderedComponent<ProwlarrSearchModal> cut, Pending search, ProwlarrSearchResult result) =>
        cut.InvokeAsync(() => search.Source.SetResult(result));

    private (IProwlarrClient, ITorrentGrabService) AddServices() => AddServices(out _);

    private (IProwlarrClient, ITorrentGrabService) AddServices(out IMovieAddService movieAddService)
    {
        var prowlarr = Substitute.For<IProwlarrClient>();
        var grab = Substitute.For<ITorrentGrabService>();
        movieAddService = Substitute.For<IMovieAddService>();
        Services.AddSingleton(prowlarr);
        Services.AddSingleton<IReleaseSearchService, ReleaseSearchService>();
        Services.AddSingleton(grab);
        Services.AddSingleton(movieAddService);
        return (prowlarr, grab);
    }

    [Fact]
    public void AMoviesSearch_MarksItsReleasesSeen_BeforeAndAfterTheAnswer()
    {
        var answer = new TaskCompletionSource<ReleaseSearchResult>();
        var search = Substitute.For<IReleaseSearchService>();
        search.SearchAsync("ABC-123", Arg.Any<CancellationToken>()).Returns(answer.Task);
        var wanted = Substitute.For<IWantedReleaseService>();
        Services.AddSingleton(search);
        Services.AddSingleton(wanted);
        Services.AddSingleton(Substitute.For<ITorrentGrabService>());
        Services.AddSingleton(Substitute.For<IMovieAddService>());

        var cut = Render<ProwlarrSearchModal>(parameters => parameters
            .Add(x => x.Movie, new Movie { Id = 7, Code = "ABC-123" })
            .Add(x => x.Show, true));
        wanted.Received(1).MarkSeenAsync(7, Arg.Any<CancellationToken>());

        answer.SetResult(new ReleaseSearchResult([new() { Title = "ABC-123 release" }], null, []));
        cut.WaitForAssertion(() => Assert.Contains("ABC-123 release", cut.Markup));
        wanted.Received(2).MarkSeenAsync(7, Arg.Any<CancellationToken>());
    }
}

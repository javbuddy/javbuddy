using Javbuddy.Models;
using Javbuddy.Services.Prowlarr;
using Javbuddy.Tests.TestSupport;
using NSubstitute;

namespace Javbuddy.Tests.Services.Prowlarr;

public class ReleaseSearchServiceTests
{
    private readonly IProwlarrClient prowlarr = Substitute.For<IProwlarrClient>();

    [Fact]
    public async Task SearchAsync_ListsTheMostSeededFirst_AndTheSkippedIndexers()
    {
        var skipped = new ProwlarrDisabledIndexer(9, "Broken");
        prowlarr.GetDisabledIndexersAsync(Arg.Any<CancellationToken>()).Returns([skipped]);
        prowlarr.SearchAsync("ABC-123", Arg.Any<CancellationToken>()).Returns(new ProwlarrSearchResult(true,
            [new() { Title = "unknown" }, new() { Title = "few", Seeders = 2 }, new() { Title = "many", Seeders = 30 }], null));

        var result = await TestServices.ReleaseSearchService(prowlarr).SearchAsync("ABC-123");

        Assert.Equal(["many", "few", "unknown"], result.Releases!.Select(r => r.Title));
        Assert.Equal([skipped], result.DisabledIndexers);
        Assert.Null(result.ErrorMessage);
    }

    [Fact]
    public async Task SearchAsync_AFailure_HasNoReleases_ButItsReasonAndTheSkippedIndexers()
    {
        prowlarr.GetDisabledIndexersAsync(Arg.Any<CancellationToken>()).Returns([new ProwlarrDisabledIndexer(9, "Broken")]);
        prowlarr.SearchAsync("ABC-123", Arg.Any<CancellationToken>()).Returns(new ProwlarrSearchResult(false, null, "Prowlarr returned 500"));

        var result = await TestServices.ReleaseSearchService(prowlarr).SearchAsync("ABC-123");

        Assert.Null(result.Releases);
        Assert.Equal("Prowlarr returned 500", result.ErrorMessage);
        Assert.Single(result.DisabledIndexers);
    }

    [Fact]
    public async Task IsConfigured_WhenProwlarrHasAnAddress()
    {
        var service = TestServices.ReleaseSearchService(prowlarr);
        prowlarr.GetBaseUrlAsync(Arg.Any<CancellationToken>()).Returns((string?)null, "http://prowlarr.test");

        Assert.False(await service.IsConfiguredAsync());
        Assert.True(await service.IsConfiguredAsync());
    }

    [Fact]
    public async Task SearchAsync_RemembersAnAnsweredSearch()
    {
        var wanted = Substitute.For<IWantedReleaseService>();
        prowlarr.SearchAsync("ABC-123", Arg.Any<CancellationToken>()).Returns(new ProwlarrSearchResult(true, [new() { Title = "ABC-123" }], null));

        var result = await TestServices.ReleaseSearchService(prowlarr, wanted).SearchAsync("ABC-123");

        Assert.True(result.AnyIndexerSearched);
        await wanted.Received(1).RecordSearchAsync("ABC-123", Arg.Is<IReadOnlyCollection<ReleaseResourceDto>>(r => r.Count == 1), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, true)]
    public async Task SearchAsync_NothingFound_OnlyCountsWhenAnIndexerWasSearched(bool success, bool searchable, bool remembered)
    {
        var wanted = Substitute.For<IWantedReleaseService>();
        wanted.GetOptionsAsync(Arg.Any<CancellationToken>()).Returns(WantedReleaseOptions.From(new ProwlarrSettings()));
        prowlarr.HasSearchableIndexerAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>()).Returns(searchable);
        prowlarr.SearchAsync("ABC-123", Arg.Any<CancellationToken>()).Returns(new ProwlarrSearchResult(success, success ? [] : null, null));

        await TestServices.ReleaseSearchService(prowlarr, wanted).SearchAsync("ABC-123");

        await wanted.Received(remembered ? 1 : 0).RecordSearchAsync("ABC-123", Arg.Any<IReadOnlyCollection<ReleaseResourceDto>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SearchAsync_NothingFound_AsksNothingMore_WhileTheSearchForWantedMoviesIsOff()
    {
        prowlarr.SearchAsync("ABC-123", Arg.Any<CancellationToken>()).Returns(new ProwlarrSearchResult(true, [], null));

        await TestServices.ReleaseSearchService(prowlarr).SearchAsync("ABC-123");

        await prowlarr.DidNotReceiveWithAnyArgs().HasSearchableIndexerAsync(default!);
    }

    [Theory]
    [InlineData("Alpha", true, true)]
    // What only another indexer has says nothing about the chosen one, which Prowlarr skipped.
    [InlineData("Beta", true, false)]
    [InlineData("Alpha", false, false)]
    public async Task SearchWantedAsync_AsksOnlyTheChosenIndexers(string foundAt, bool anySearched, bool remembered)
    {
        var wanted = Substitute.For<IWantedReleaseService>();
        wanted.GetOptionsAsync(Arg.Any<CancellationToken>()).Returns(WantedReleaseOptions.From(new ProwlarrSettings { SearchIndexers = ["Alpha"] }));
        prowlarr.HasSearchableIndexerAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>()).Returns(false);
        prowlarr.SearchAsync("ABC-123", Arg.Is<IReadOnlyCollection<string>>(i => i.Single() == "Alpha"), Arg.Any<CancellationToken>())
            .Returns(new ProwlarrSearchResult(true, [new() { Title = "ABC-123", Indexer = foundAt }], null) { AnyIndexerSearched = anySearched });

        var result = await TestServices.ReleaseSearchService(prowlarr, wanted).SearchWantedAsync("ABC-123");

        Assert.Equal(remembered, result.AnyIndexerSearched);
        await wanted.Received(remembered ? 1 : 0).RecordSearchAsync("ABC-123", Arg.Any<IReadOnlyCollection<ReleaseResourceDto>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ProwlarrCannotSayWhichIndexersItSearched_FailsOnlyTheBackgroundSearch()
    {
        var wanted = Substitute.For<IWantedReleaseService>();
        wanted.GetOptionsAsync(Arg.Any<CancellationToken>()).Returns(WantedReleaseOptions.From(new ProwlarrSettings()));
        prowlarr.HasSearchableIndexerAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>()).Returns((bool?)null);
        prowlarr.SearchAsync("ABC-123", Arg.Any<CancellationToken>()).Returns(new ProwlarrSearchResult(true, [], null));
        prowlarr.SearchAsync("ABC-123", Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>()).Returns(new ProwlarrSearchResult(true, [], null));
        var service = TestServices.ReleaseSearchService(prowlarr, wanted);

        Assert.Empty((await service.SearchAsync("ABC-123")).Releases!);
        Assert.Null((await service.SearchWantedAsync("ABC-123")).Releases);

        await wanted.DidNotReceiveWithAnyArgs().RecordSearchAsync(default!, default!);
    }
}

using Javbuddy.Services.Prowlarr;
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

        var result = await new ReleaseSearchService(prowlarr).SearchAsync("ABC-123");

        Assert.Equal(["many", "few", "unknown"], result.Releases!.Select(r => r.Title));
        Assert.Equal([skipped], result.DisabledIndexers);
        Assert.Null(result.ErrorMessage);
    }

    [Fact]
    public async Task SearchAsync_AFailure_HasNoReleases_ButItsReasonAndTheSkippedIndexers()
    {
        prowlarr.GetDisabledIndexersAsync(Arg.Any<CancellationToken>()).Returns([new ProwlarrDisabledIndexer(9, "Broken")]);
        prowlarr.SearchAsync("ABC-123", Arg.Any<CancellationToken>()).Returns(new ProwlarrSearchResult(false, null, "Prowlarr returned 500"));

        var result = await new ReleaseSearchService(prowlarr).SearchAsync("ABC-123");

        Assert.Null(result.Releases);
        Assert.Equal("Prowlarr returned 500", result.ErrorMessage);
        Assert.Single(result.DisabledIndexers);
    }

    [Fact]
    public async Task IsConfigured_WhenProwlarrHasAnAddress()
    {
        var service = new ReleaseSearchService(prowlarr);
        prowlarr.GetBaseUrlAsync(Arg.Any<CancellationToken>()).Returns((string?)null, "http://prowlarr.test");

        Assert.False(await service.IsConfiguredAsync());
        Assert.True(await service.IsConfiguredAsync());
    }
}

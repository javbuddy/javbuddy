using Javbuddy.Components.Pages.MoviesSections;
using Javbuddy.Services.R18Dev;
using NSubstitute;

namespace Javbuddy.Tests.Components.Pages.MoviesSections;

public class MovieCatalogBrowseStateTests
{
    private readonly IR18DevReleaseBrowseService service = Substitute.For<IR18DevReleaseBrowseService>();

    [Fact]
    public void EffectiveFilter_AddsTheSharedFilters_AndSendsAPrefixInsteadOfTheTextItFilledIn()
    {
        var browse = new MovieCatalogBrowseState(service);
        browse.Open(new R18DevCatalogFilter { Genres = ["Drama"] });
        var filters = new MovieGridFilterState { Text = "ABC" };
        filters.Studios.Add("Studio");

        var byText = browse.EffectiveFilter(filters);
        filters.CodePrefix = "ABC";
        var byPrefix = browse.EffectiveFilter(filters);

        Assert.True(browse.Active);
        Assert.Equal(["Drama"], byText.Genres);
        Assert.Equal(("ABC", null), (byText.SearchText, byText.CodePrefix));
        Assert.Equal(["Studio"], byText.Studios);
        Assert.Equal((null, "ABC"), (byPrefix.SearchText, byPrefix.CodePrefix));
    }

    [Fact]
    public async Task TheMenuOptions_AreLoadedOnlyOnce()
    {
        var browse = new MovieCatalogBrowseState(service);

        await browse.LoadOptionsAsync();
        await browse.LoadOptionsAsync();

        await service.ReceivedWithAnyArgs(1).GetFilterOptionsAsync(default);
    }
}

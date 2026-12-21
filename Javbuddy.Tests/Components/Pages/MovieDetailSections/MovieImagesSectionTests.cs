using Javbuddy.Components.Pages.MovieDetailSections;
using Javbuddy.Tests.TestSupport;

namespace Javbuddy.Tests.Components.Pages.MovieDetailSections;

public class MovieImagesSectionTests
{
    [Fact]
    public void TheHandedOverListing_RoundTripsThroughJson()
    {
        var listing = new MovieImagesSection.MovieImagesListing(5, ["fanart1.webp", "fanart2.webp"], true);

        var back = HandoverJson.RoundTrip(listing);

        Assert.Equal(5, back.MovieId);
        Assert.Equal(listing.Files, back.Files);
        Assert.True(back.HasLocalFolder);
    }
}

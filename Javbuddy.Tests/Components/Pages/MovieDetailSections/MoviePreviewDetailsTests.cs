using Bunit;
using Javbuddy.Components.Pages.MovieDetailSections;
using Javbuddy.Services.R18Dev;

namespace Javbuddy.Tests.Components.Pages.MovieDetailSections;

public class MoviePreviewDetailsTests : BunitContext
{
    [Theory]
    [InlineData("https://example.com/trailer.mp4", true)]
    [InlineData("http://192.168.1.5/trailer.mp4", true)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("trailer.mp4", false)]
    [InlineData(null, false)]
    public void Trailer_IsOnlyLinkedAtAWebAddress(string? url, bool linked)
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        var preview = new R18DevMovieDetail("ABC-123", "Title", null, null, null, null, null, null, null, null, null, null, [], [], url, []);

        var cut = Render<MoviePreviewDetails>(p => p.Add(x => x.Preview, preview));

        Assert.Equal(linked ? [url] : [], cut.FindAll("a.movie-hero-badge-trailer").Select(a => a.GetAttribute("href")));
    }
}

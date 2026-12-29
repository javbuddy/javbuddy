using System.Net;
using Javbuddy.Services.R18Dev;
using Javbuddy.Tests.TestSupport;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace Javbuddy.Tests.Startup;

/// <summary>A page whose address names something that doesn't exist: a 404 with the page's own text, not the general Not
/// Found page that an empty 404 is replaced with.</summary>
public sealed class NotFoundPagesTests(ProductionApiAppFactory factory) : IClassFixture<ProductionApiAppFactory>
{
    [Theory]
    [InlineData("/movies/NONE-001", "Movie not found")]
    [InlineData("/actors/Nobody%20Here", "Actor not found")]
    [InlineData("/actors/Nobody%20Here/edit", "Actor not found")]
    [InlineData("/actors/Nobody%20Here/missing", "Actor not found")]
    [InlineData("/activity/sort/999999", "Download not found")]
    public async Task AnswersWith404_AndItsOwnText(string url, string heading)
    {
        using var response = await factory.CreateClient().GetAsync(url);
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Contains($"<h1 class=\"h3\">{heading}</h1>", html);
        Assert.DoesNotContain("the content you are looking for does not exist", html);
    }

    [Fact]
    public async Task AnUnknownAddress_StillGetsTheGeneralPage()
    {
        using var response = await factory.CreateClient().GetAsync("/no-such-page");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Contains("the content you are looking for does not exist", await response.Content.ReadAsStringAsync());
    }

    /// <summary>A movie that isn't in the library is looked up on r18.dev, and only then is it known whether there is a page.</summary>
    [Theory]
    [InlineData(false, "Slow Preview")]
    // Caught by the layout, which shows it in the page's place.
    [InlineData(true, "This page hit an unexpected error")]
    public async Task ASlowPreview_IsNotAnsweredWithA404(bool fails, string shown)
    {
        var browse = Substitute.For<IR18DevReleaseBrowseService>();
        browse.GetRelatedAsync(default!, default, default).ReturnsForAnyArgs(R18DevRelatedReleases.None);
        browse.GetPreviewAsync(default!, default).ReturnsForAnyArgs(async Task<R18DevMovieDetail?> (call) =>
        {
            await Task.Delay(200);
            if (fails) throw new IOException("Unreadable.");
            return new R18DevMovieDetail(call.Arg<string>(), "Slow Preview", null, null, null, 120, null, null, null, null, null, null, [], [], null, []);
        });
        using var app = factory.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddScoped(_ => browse)));

        using var response = await app.CreateClient().GetAsync("/movies/SLOW-001");
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain("Movie not found", html);
        Assert.Contains(shown, html);
    }
}

using Javbuddy.Models;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Movies;
using Javbuddy.Services.R18Dev;
using NSubstitute;

namespace Javbuddy.Tests.Services.Movies;

public class MovieLookupServiceTests
{
    private readonly IR18DevReleaseBrowseService r18Dev = Substitute.For<IR18DevReleaseBrowseService>();
    private readonly IJavinizerClient javinizer = Substitute.For<IJavinizerClient>();
    private readonly ILibraryCodeMatcher matcher = Substitute.For<ILibraryCodeMatcher>();

    public MovieLookupServiceTests()
    {
        r18Dev.GetPreviewAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns((R18DevMovieDetail?)null);
        javinizer.GetBaseUrlAsync(Arg.Any<CancellationToken>()).Returns("http://javinizer");
        matcher.MatchAsync(Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(call => new LibraryCodeMatch(CodeNormalization.Normalize(call.Arg<string?>()), CodeNormalization.GetCanonicalKey(call.Arg<string?>()), null, null));
    }

    private MovieLookupService Service() => new(r18Dev, javinizer, matcher);

    private static R18DevMovieDetail Preview(string code) => new(
        code, "English Title", "日本語", "About it", null, 120, new DateOnly(2024, 5, 1), "https://pics/cover.jpg",
        "Studio", "Label", "Series", "Director", ["Actress One"], ["Drama"], "https://trailer.mp4", []);

    [Fact]
    public async Task LookupAsync_R18DevFirst_JavinizerNotAsked()
    {
        r18Dev.GetPreviewAsync("ABP-123", Arg.Any<CancellationToken>()).Returns(Preview("ABP-123"));

        var outcome = await Service().LookupAsync("ABP-123");

        var result = Assert.IsType<MovieLookupResult>(outcome.Result);
        Assert.Equal(MovieLookupSource.R18Dev, result.Source);
        Assert.Equal("ABP-123", result.Code);
        Assert.Equal("English Title", result.Title);
        Assert.Equal("日本語", result.OriginalTitle);
        Assert.Equal(new DateOnly(2024, 5, 1), result.ReleaseDate);
        Assert.Equal("Studio", result.Studio);
        Assert.Equal(["Actress One"], result.Actresses);
        Assert.Equal("https://pics/cover.jpg", result.CoverUrl);
        Assert.False(result.Tracked);
        await javinizer.DidNotReceive().ScrapeAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task LookupAsync_ARuntimeJavinizerDoesNotKnow_IsNull()
    {
        javinizer.ScrapeAsync("ABP-123", Arg.Any<CancellationToken>()).Returns(new JavinizerScrapeResult(true, new MovieViewDto { Id = "ABP-123", Runtime = 0 }, null));

        Assert.Null((await Service().LookupAsync("ABP-123")).Result!.RuntimeMinutes);
    }

    [Fact]
    public async Task LookupAsync_FallsBackToJavinizer_WhenR18DevDoesNotKnowIt()
    {
        javinizer.ScrapeAsync("ABP-123", Arg.Any<CancellationToken>()).Returns(new JavinizerScrapeResult(true, new MovieViewDto
        {
            Id = "ABP-123",
            Title = "Scraped",
            Maker = "Prestige",
            ReleaseDate = new DateTime(2023, 2, 3),
            Runtime = 150,
            PosterUrl = "https://poster.jpg",
            CoverUrl = "https://cover.jpg",
            Actresses = [new ActressViewDto { LastName = "Yura", FirstName = "Kana" }, new ActressViewDto { LastName = "Kana", FirstName = "Yura" }],
            Genres = [new GenreViewDto { Name = "Drama" }, new GenreViewDto { Name = " " }],
        }, null));

        var outcome = await Service().LookupAsync("ABP-123");

        var result = Assert.IsType<MovieLookupResult>(outcome.Result);
        Assert.Equal(MovieLookupSource.Javinizer, result.Source);
        Assert.Equal("Scraped", result.Title);
        Assert.Equal("Prestige", result.Studio);
        Assert.Equal(new DateOnly(2023, 2, 3), result.ReleaseDate);
        Assert.Equal(150, result.RuntimeMinutes);
        Assert.Equal("https://cover.jpg", result.CoverUrl);
        Assert.Equal(["Yura Kana"], result.Actresses);
        Assert.Equal(["Drama"], result.Genres);
    }

    [Fact]
    public async Task LookupAsync_JavinizerNotConfigured_SkipsIt()
    {
        javinizer.GetBaseUrlAsync(Arg.Any<CancellationToken>()).Returns((string?)null);

        var outcome = await Service().LookupAsync("ABP-123");

        Assert.Null(outcome.Result);
        Assert.Null(outcome.JavinizerError);
        Assert.Equal(JavinizerScrapeFailure.NotConfigured, outcome.Failure);
        await javinizer.DidNotReceive().ScrapeAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(JavinizerScrapeFailure.NotFound)]
    [InlineData(JavinizerScrapeFailure.Failed)]
    public async Task LookupAsync_NoMetadata_ReportsJavinizersAnswer_AndWhy(JavinizerScrapeFailure failure)
    {
        javinizer.ScrapeAsync("ABP-123", Arg.Any<CancellationToken>()).Returns(new JavinizerScrapeResult(false, null, "what it said", failure));

        var outcome = await Service().LookupAsync("ABP-123");

        Assert.Null(outcome.Result);
        Assert.Equal("what it said", outcome.JavinizerError);
        Assert.Equal(failure, outcome.Failure);
    }

    [Fact]
    public async Task LookupAsync_TrackedCode_ReportsTheMatchedMovie()
    {
        matcher.MatchAsync("ABP-001", Arg.Any<CancellationToken>())
            .Returns(new LibraryCodeMatch("ABP001", "ABP-1", new TrackedMovieRef(42, "ABP-1", MovieStatus.Got), null));
        r18Dev.GetPreviewAsync("ABP-001", Arg.Any<CancellationToken>()).Returns(Preview("ABP-001"));

        var result = (await Service().LookupAsync("ABP-001")).Result;

        Assert.NotNull(result);
        Assert.True(result.Tracked);
        Assert.Equal(42, result.MovieId);
        Assert.Equal("ABP-1", result.MatchedCode);
    }
}

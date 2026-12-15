using Javbuddy.Models;
using Javbuddy.Services.Api;
using Javbuddy.Services.MovieDiscovery;
using Javbuddy.Services.Movies;
using Javbuddy.Services.R18Dev;

namespace Javbuddy.Tests.Services.Api;

public class ApiCatalogMappersTests
{
    private static R18DevReleaseRow Row(string statusClass, string link = "/movies/ABP-1") =>
        new(new R18DevFilmographyEntry("ABP-001", "  ", "日本語", new DateOnly(2020, 1, 1), null, "Prestige"), statusClass, statusClass, link, "ABP1");

    [Theory]
    [InlineData("got", CodeLibraryStatus.Got)]
    [InlineData("wanted", CodeLibraryStatus.Wanted)]
    [InlineData("deleted", CodeLibraryStatus.Deleted)]
    [InlineData("missing", CodeLibraryStatus.Untracked)]
    public void ToCatalogRelease_MapsTheRowsStatus(string statusClass, CodeLibraryStatus expected)
    {
        Assert.Equal(expected, ApiMappers.ToCatalogRelease(Row(statusClass), "").Status);
    }

    [Fact]
    public void ToCatalogRelease_PrefixesTheLink_AndFallsBackToTheJapaneseTitle()
    {
        var release = ApiMappers.ToCatalogRelease(Row("got"), "/jb");

        Assert.Equal("/jb/movies/ABP-1", release.WebUrl);
        Assert.Equal("日本語", release.Title);
        Assert.Null(release.PosterUrl);
        Assert.Equal("Prestige", release.Studio);
    }

    private static R18DevMovieDetail Detail() => new(
        "ABP-001", "Title", null, null, "説明", 120, new DateOnly(2020, 1, 1), null, "Prestige", null, null, null, [], [], null, []);

    [Fact]
    public void ToCatalogReleaseDetail_Tracked_LinksTheLibraryMovie()
    {
        var match = new LibraryCodeMatch("ABP001", "ABP1", new Movie { Id = 9, Code = "ABP-1", Status = MovieStatus.Missing }, null);

        var detail = ApiMappers.ToCatalogReleaseDetail(Detail(), match, "/jb");

        Assert.Equal(CodeLibraryStatus.Wanted, detail.Status);
        Assert.Equal((9, "ABP-1"), (detail.MovieId!.Value, detail.MatchedCode));
        Assert.Equal("/jb/movies/ABP-1", detail.WebUrl);
        Assert.Equal("説明", detail.Description);
    }

    [Fact]
    public void ToCatalogReleaseDetail_DeletedOrUntracked_LinksTheReleasesPreview()
    {
        var deleted = ApiMappers.ToCatalogReleaseDetail(Detail(), new LibraryCodeMatch("ABP001", "ABP1", null, new DeletedMovie { Code = "ABP-01" }), "");
        var untracked = ApiMappers.ToCatalogReleaseDetail(Detail(), new LibraryCodeMatch("ABP001", "ABP1", null, null), "");

        Assert.Equal((CodeLibraryStatus.Deleted, "ABP-01", null), (deleted.Status, deleted.MatchedCode, deleted.MovieId));
        Assert.Equal("/movies/ABP-001", deleted.WebUrl);
        Assert.Equal((CodeLibraryStatus.Untracked, null), (untracked.Status, untracked.MatchedCode));
    }

    [Fact]
    public void ToDiscoverSection_PrefixesTheLogo_AndLinksMatchedActresses()
    {
        var candidate = new DiscoveredMovieCandidate
        {
            Id = 4,
            Code = "SSIS-001",
            Title = "New",
            Studio = "S1",
            SourceName = "S1",
            ReleaseDate = new DateTime(2026, 12, 1),
            FirstSeenAt = new DateTime(2026, 12, 2),
        };
        var section = new DiscoveredStudioSection("S1", "S1 NO.1 STYLE", new StudioLogo("/studio-logos/s1.png", 1, 1),
            [new DiscoveredMovieCandidateView(candidate, [new DiscoveredMovieActress("Yua", 3, "Mikami Yua"), new DiscoveredMovieActress("Nobody", null, null)])]);

        var mapped = ApiMappers.ToDiscoverSection(section, "/jb");

        Assert.Equal("/jb/studio-logos/s1.png", mapped.LogoUrl);
        var item = Assert.Single(mapped.Candidates);
        Assert.Equal(new DateOnly(2026, 12, 1), item.ReleaseDate);
        Assert.Equal("/jb/movies/SSIS-001", item.WebUrl);
        Assert.Equal(DateTimeKind.Utc, item.FirstSeenAt.Kind);
        Assert.Equal([new DiscoverActress("Yua", 3, "/jb/actors/Mikami%20Yua"), new DiscoverActress("Nobody", null, null)], item.Actresses);
    }
}

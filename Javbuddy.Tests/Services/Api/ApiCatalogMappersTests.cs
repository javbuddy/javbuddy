using Javbuddy.Models;
using Javbuddy.Services.Api;
using Javbuddy.Services.MovieDiscovery;
using Javbuddy.Services.Movies;
using Javbuddy.Services.R18Dev;

namespace Javbuddy.Tests.Services.Api;

public class ApiCatalogMappersTests
{
    private static R18DevReleaseRow Row(string statusClass, string link = "/movies/ABP-1") =>
        new(new R18DevFilmographyEntry("ABP-001", "  ", "日本語", new DateOnly(2020, 1, 1), null, "Prestige"), statusClass, statusClass, link, "ABP1")
        {
            Tracked = statusClass switch
            {
                "got" => new TrackedMovieRef(9, "ABP-1", MovieStatus.Got),
                "wanted" => new TrackedMovieRef(9, "ABP-1", MovieStatus.Missing),
                _ => null,
            },
        };

    private static readonly HashSet<string> NoDownloads = [];

    [Theory]
    [InlineData("got", CodeLibraryStatus.Got)]
    [InlineData("wanted", CodeLibraryStatus.Wanted)]
    [InlineData("deleted", CodeLibraryStatus.Deleted)]
    [InlineData("missing", CodeLibraryStatus.Untracked)]
    public void ToCatalogRelease_MapsTheRowsStatus(string statusClass, CodeLibraryStatus expected)
    {
        Assert.Equal(expected, ApiMappers.ToCatalogRelease(Row(statusClass), NoDownloads, "").Status);
    }

    [Theory]
    [InlineData("got", CodeLibraryStatus.Got)]
    [InlineData("wanted", CodeLibraryStatus.Downloading)]
    [InlineData("deleted", CodeLibraryStatus.Deleted)]
    [InlineData("missing", CodeLibraryStatus.Untracked)]
    public void ToCatalogRelease_OnlyAWantedMovieIsDownloading(string statusClass, CodeLibraryStatus expected)
    {
        Assert.Equal(expected, ApiMappers.ToCatalogRelease(Row(statusClass), new HashSet<string> { "ABP-1" }, "").Status);
    }

    [Fact]
    public void ToCatalogRelease_PrefixesTheLink_AndFallsBackToTheJapaneseTitle()
    {
        var release = ApiMappers.ToCatalogRelease(Row("got"), NoDownloads, "/jb");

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
        var match = new LibraryCodeMatch("ABP001", "ABP1", new TrackedMovieRef(9, "ABP-1", MovieStatus.Missing), null);

        var detail = ApiMappers.ToCatalogReleaseDetail(Detail(), match, NoDownloads, "/jb");

        Assert.Equal(CodeLibraryStatus.Wanted, detail.Status);
        Assert.Equal((9, "ABP-1"), (detail.MovieId!.Value, detail.MatchedCode));
        Assert.Equal("/jb/movies/ABP-1", detail.WebUrl);
        Assert.Equal("説明", detail.Description);
    }

    [Fact]
    public void ToCatalogReleaseDetail_DeletedOrUntracked_LinksTheReleasesPreview()
    {
        var deleted = ApiMappers.ToCatalogReleaseDetail(Detail(), new LibraryCodeMatch("ABP001", "ABP1", null, new DeletedMovie { Code = "ABP-01" }), NoDownloads, "");
        var untracked = ApiMappers.ToCatalogReleaseDetail(Detail(), new LibraryCodeMatch("ABP001", "ABP1", null, null), NoDownloads, "");

        Assert.Equal((CodeLibraryStatus.Deleted, "ABP-01", null), (deleted.Status, deleted.MatchedCode, deleted.MovieId));
        Assert.Equal("/movies/ABP-001", deleted.WebUrl);
        Assert.Equal((CodeLibraryStatus.Untracked, null), (untracked.Status, untracked.MatchedCode));
    }

    private static DiscoveredMovieCandidateView DiscoveredView() => new(
        new DiscoveredMovieCandidate
        {
            Id = 4,
            Code = "SSIS-001",
            Title = "New",
            Studio = "S1 NO.1 STYLE",
            SourceName = "S1",
            CoverImageUrl = "https://studio.example/cover.jpg",
            GalleryImageUrls = ["https://studio.example/1.jpg", "https://studio.example/2.jpg"],
            ReleaseDate = new DateTime(2026, 12, 1),
            FirstSeenAt = new DateTime(2026, 12, 2),
            Status = DiscoveredMovieStatus.Dismissed,
        },
        [new DiscoveredMovieActress("Yua", 3, "Mikami Yua"), new DiscoveredMovieActress("Nobody", null, null)]);

    [Fact]
    public void ToDiscoverCandidateItem_KeepsWhatADecisionNeeds_WithoutTheGallery()
    {
        var item = ApiMappers.ToDiscoverCandidateItem(DiscoveredView(), "/jb");

        Assert.Equal(new DiscoverCandidateItem(
            4,
            "SSIS-001",
            "New",
            "S1 NO.1 STYLE",
            new DateOnly(2026, 12, 1),
            false,
            item.Actresses,
            "https://studio.example/cover.jpg",
            "/jb/movies/SSIS-001"), item);
        Assert.Equal([new DiscoverActressName("Yua", 3), new DiscoverActressName("Nobody", null)], item.Actresses);
    }

    [Fact]
    public void ToDiscoverCandidate_HasTheGalleryAndStatus_AndLinksMatchedActresses()
    {
        var candidate = ApiMappers.ToDiscoverCandidate(DiscoveredView(), "/jb");

        Assert.Equal(new DateOnly(2026, 12, 1), candidate.ReleaseDate);
        Assert.Equal("/jb/movies/SSIS-001", candidate.WebUrl);
        Assert.Equal(ApiDiscoverStatus.Dismissed, candidate.Status);
        Assert.Equal(["https://studio.example/1.jpg", "https://studio.example/2.jpg"], candidate.GalleryUrls);
        Assert.Equal(DateTimeKind.Utc, candidate.FirstSeenAt.Kind);
        Assert.Equal([new DiscoverActress("Yua", 3, "/jb/actors/Mikami%20Yua"), new DiscoverActress("Nobody", null, null)], candidate.Actresses);
    }
}

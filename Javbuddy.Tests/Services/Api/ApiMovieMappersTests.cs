using System.Text.Json;
using Javbuddy.Models;
using Javbuddy.Services.Api;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Nfo;

namespace Javbuddy.Tests.Services.Api;

public class ApiMovieMappersTests
{
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    [Fact]
    public void ToCodeStatus_TrackedCode_LinksTheMatchedMovie_WithItsPrimaryVersionByName()
    {
        var status = new LibraryCodeStatus(
            "118ABP-001", "ABP-1", LibraryCodeState.Got, 42, "Title", "http://jf/item",
            new MovieFile { FileName = "ABP-1.mp4", Width = 1920, Height = 1080, VideoCodec = "HEVC", OverallBitRateKbps = 5200, FileSizeBytes = 99, VrType = null },
            2);

        var mapped = ApiMappers.ToCodeStatus(status);

        Assert.Equal(CodeLibraryStatus.Got, mapped.Status);
        Assert.Equal("/movies/ABP-1", mapped.WebUrl);
        Assert.Equal(new CodeStatusVersion("ABP-1.mp4", "1920x1080", 1920, 1080, "HEVC", 5200, 99, null), mapped.Primary);
        Assert.Equal(2, mapped.VersionCount);
    }

    [Fact]
    public void ToCodeStatus_UntrackedCode_LinksItsPreviewPage_AndABlankCodeLinksNothing()
    {
        var untracked = ApiMappers.ToCodeStatus(new LibraryCodeStatus(" FC2-PPV-1234567 ", null, LibraryCodeState.Untracked));
        var deleted = ApiMappers.ToCodeStatus(new LibraryCodeStatus("IPX-1", "IPX-001", LibraryCodeState.Deleted));
        var blank = ApiMappers.ToCodeStatus(new LibraryCodeStatus("  ", null, LibraryCodeState.Untracked));

        Assert.Equal("/movies/FC2-PPV-1234567", untracked.WebUrl);
        Assert.Null(untracked.Primary);
        Assert.Equal("/movies/IPX-1", deleted.WebUrl);
        Assert.Equal("IPX-001", deleted.MatchedCode);
        Assert.Null(blank.WebUrl);
    }

    [Fact]
    public void CodeLibraryStatus_SerializesLowercase()
    {
        var json = JsonSerializer.Serialize(new ParseResult("ABP-1", "ABP1", "ABP-1", CodeLibraryStatus.Downloading, 1), WebJson);

        Assert.Contains("\"status\":\"downloading\"", json);
    }

    [Fact]
    public void ToParseResult_NoCode_IsUntrackedWithNulls()
    {
        Assert.Equal(new ParseResult(null, null, null, CodeLibraryStatus.Untracked, null), ApiMappers.ToParseResult(null, null));

        var found = ApiMappers.ToParseResult("abp-123", new LibraryCodeStatus("abp-123", "ABP-123", LibraryCodeState.Wanted, 5));

        Assert.Equal(new ParseResult("abp-123", "ABP123", "ABP-123", CodeLibraryStatus.Wanted, 5), found);
    }

    [Fact]
    public void ToMovieSummary_MapsTheGridColumns()
    {
        var movie = new Movie
        {
            Id = 3,
            Code = "UNC-001",
            MetaTitle = "Meta",
            MetaStudio = "Studio",
            MetaReleaseDate = new DateTime(2024, 5, 1),
            Status = MovieStatus.Got,
            IsFavorite = true,
            VrType = "SBS",
            ContentType = MovieContentType.Uncensored,
            FileCount = 2,
            LocalFileSizeBytes = 4_831_838_208,
            MetaRuntimeMinutes = 118,
            NfoDriftKind = NfoDriftKind.BothChanged,
            MetaSourceName = "nfo",
            PosterVersion = "123",
        };

        var summary = ApiMappers.ToMovieSummary(movie, new HashSet<string> { "UNC-001" });
        var json = JsonSerializer.Serialize(summary, WebJson);

        Assert.Equal(new DateOnly(2024, 5, 1), summary.ReleaseDate);
        Assert.True(summary.IsVr);
        Assert.Equal("/image-cache/UNC-001/poster/thumb?v=123", summary.PosterUrl);
        Assert.Equal("/movies/UNC-001", summary.WebUrl);
        Assert.Contains("\"releaseDate\":\"2024-05-01\"", json);
        Assert.Contains("\"contentType\":\"uncensored\"", json);
        Assert.Contains("\"status\":\"got\"", json);
        Assert.Contains("\"versionCount\":2", json);
        Assert.Contains("\"sizeBytes\":4831838208,\"runtimeMinutes\":118,\"nfoDrift\":\"bothChanged\",\"isDownloading\":false", json);
    }

    [Fact]
    public void ToMovieVersion_GivesTheFileNameOnly()
    {
        var version = ApiMappers.ToMovieVersion(new MovieFile { Id = 9, FileName = "/media/jav/ABP-1/ABP-1.mp4", VersionTag = "Original", IsPrimary = true, DurationSeconds = 3600 });

        Assert.Equal("ABP-1.mp4", version.FileName);
        Assert.Null(version.Resolution);
        Assert.Equal(3600, version.DurationSeconds);
    }

    // API-4 (#279): width and height come as numbers next to the "1920x1080" string, so clients needn't parse it.
    [Fact]
    public void ToMovieVersion_GivesWidthAndHeight_NextToTheResolution()
    {
        var version = ApiMappers.ToMovieVersion(new MovieFile { Id = 9, FileName = "a.mp4", Width = 3840, Height = 2160 });
        var json = JsonSerializer.Serialize(version, WebJson);

        Assert.Equal("3840x2160", version.Resolution);
        Assert.Contains("\"width\":3840", json);
        Assert.Contains("\"height\":2160", json);
    }

    // API-4 (#279): a genre is also given as its parts, with the filter value to send as it is.
    [Theory]
    [InlineData("Drama", "Drama", null)]
    [InlineData("Hair##Short", "Short", "Hair")]
    public void ToGenreItem_SplitsTheFilterValue(string value, string name, string? parent)
    {
        Assert.Equal(new GenreItem(name, parent, value), ApiMappers.ToGenreItem(value));
    }

    [Fact]
    public void ToMovieVersions_PrimaryFirst()
    {
        var versions = ApiMappers.ToMovieVersions([
            new MovieFile { Id = 1, FileName = "a.mkv" },
            new MovieFile { Id = 2, FileName = "b.mp4", IsPrimary = true },
        ]);

        Assert.Equal([2, 1], versions.Select(v => v.FileId));
    }

    [Fact]
    public void ToMovieDetail_LinksPagesAndStream()
    {
        var movie = new Movie { Id = 4, Code = "ABP-1", Status = MovieStatus.Got, LocalFileSizeBytes = 10, CreatedAt = new DateTime(2026, 1, 2) };
        movie.MovieTags.Add(new MovieTag { TagId = 8, Tag = new Tag { Id = 8, Name = "Short", ParentTagId = 7, ParentTag = new Tag { Id = 7, Name = "Hair" } }, IsExplicit = false, FromClips = true });
        movie.MovieTags.Add(new MovieTag { TagId = 9, Tag = new Tag { Id = 9, Name = "Blonde", IsActorTag = true }, IsExplicit = false, FromClips = true });

        var detail = ApiMappers.ToMovieDetail(movie, [new MovieCastEntry("Actress", 5, HasImage: true, Age: 25)], "http://jf", "ABP-1");

        Assert.Equal("/movies/ABP-1", detail.WebUrl);
        Assert.Equal("/stream/movies/4", detail.StreamUrl);
        Assert.Equal("http://jf", detail.JellyfinUrl);
        Assert.Equal(DateTimeKind.Utc, detail.AddedAt.Kind);
        Assert.Equal(new MovieTagItem(8, "Short", "Hair › Short", 7, false, false, true), detail.Tags.Single(t => t.Id == 8));
        Assert.True(detail.Tags.Single(t => t.Id == 9).IsActorTag);
        Assert.Equal(["Hair##Short"], detail.Genres);
        Assert.Equal([new GenreItem("Short", "Hair", "Hair##Short")], detail.GenreItems);
        Assert.Equal(new CastMember("Actress", 5, "/actor-image/5/thumb", 25, false), Assert.Single(detail.Cast));
        Assert.Null(detail.PosterUrl);
    }

    [Fact]
    public void ToMovieDetail_CarriesTheReviewState_InUtc()
    {
        var snoozedUntil = new DateTime(2027, 3, 1, 12, 0, 0, DateTimeKind.Unspecified);
        var reviewedAt = new DateTime(2026, 12, 1, 8, 30, 0, DateTimeKind.Unspecified);
        var movie = new Movie { Id = 4, Code = "ABP-1", CleanupBlacklisted = true, CleanupSnoozedUntil = snoozedUntil, LastReviewedAt = reviewedAt };

        var review = ApiMappers.ToMovieDetail(movie, [], null, null).Review;

        Assert.True(review.Blacklisted);
        Assert.Equal(DateTime.SpecifyKind(snoozedUntil, DateTimeKind.Utc), review.SnoozedUntil);
        Assert.Equal(DateTimeKind.Utc, review.SnoozedUntil!.Value.Kind);
        Assert.Equal(DateTime.SpecifyKind(reviewedAt, DateTimeKind.Utc), review.LastReviewedAt);
    }

    [Fact]
    public void ToMovieDetail_NeverReviewed_HasAnEmptyReviewState()
    {
        var detail = ApiMappers.ToMovieDetail(new Movie { Id = 4, Code = "ABP-1" }, [], null, null);

        Assert.Equal(new MovieReviewState(false, null, null), detail.Review);
    }

    [Fact]
    public void ToMovieDetail_NoLocalVideo_NoStreamUrl()
    {
        var detail = ApiMappers.ToMovieDetail(new Movie { Id = 4, Code = "ABP-1" }, [], null, null);

        Assert.Null(detail.StreamUrl);
        Assert.Null(detail.MatchedCode);
    }

    [Fact]
    public void ToDeletePreview_HasNoAbsolutePaths()
    {
        var preview = new MovieFolderDeletePreview(
            "/media/jav/ABP-1",
            [new MovieFolderFile("ABP-1.mp4", 100), new MovieFolderFile("extrafanart/fanart1.jpg", 5)],
            105);

        var mapped = ApiMappers.ToDeletePreview(preview);

        Assert.Equal("ABP-1", mapped.FolderName);
        Assert.Equal(["ABP-1.mp4", "extrafanart/fanart1.jpg"], mapped.Files.Select(f => f.Path));
        Assert.Equal(105, mapped.TotalBytes);
        Assert.DoesNotContain("/media", JsonSerializer.Serialize(mapped, WebJson));
    }

    [Theory]
    [InlineData(null, "Refusing to delete \"/media/jav/ABP-1\": it isn't a folder directly inside a configured local library root.", "Refusing to delete \"…\": it isn't a folder directly inside a configured local library root.")]
    [InlineData("/media/jav/ABP-1", "Could not list the movie's folder: Access to the path '/media/jav/ABP-1/sub' is denied.", "Could not list the movie's folder: Access to the path 'ABP-1/sub' is denied.")]
    [InlineData(null, "The local library isn't available.", "The local library isn't available.")]
    public void ToDeletePreview_ErrorKeepsItsMeaningWithoutThePath(string? folder, string error, string expected)
    {
        var mapped = ApiMappers.ToDeletePreview(new MovieFolderDeletePreview(folder, [], 0, error));

        Assert.Equal(expected, mapped.Error);
    }

    [Theory]
    [InlineData("Error reading .nfo: Could not find file '/srv/lib/ABP-1/ABP-1.nfo'.", "Error reading .nfo: Could not find file '…'.")]
    [InlineData(@"Denied: D:\Library\ABP-1 and \\nas\share\x", "Denied: … and …")]
    [InlineData("Title: N/A and/or 1/2, 10 MB/s", "Title: N/A and/or 1/2, 10 MB/s")]
    [InlineData("cover: https://pics.example/a/b.jpg", "cover: https://pics.example/a/b.jpg")]
    [InlineData("Could not find file '/mnt/Media Library/ABP-1/ABP-1.nfo'.", "Could not find file '…'.")]
    [InlineData("Access to \"C:\\My Videos\\x.nfo\" denied", "Access to \"…\" denied")]
    [InlineData("title: Wife / Affair (2024)", "title: Wife / Affair (2024)")]
    [InlineData("Movie's file /srv/x", "Movie's file …")]
    [InlineData(null, null)]
    public void RedactPaths_ReplacesAbsolutePathsOnly(string? message, string? expected)
    {
        Assert.Equal(expected, ApiMappers.RedactPaths(message));
    }

    [Fact]
    public void ToNfoStatus_TakesTheDriftFound_AndRedactsTheDetails()
    {
        var drift = new MovieNfoDrift(2, "ABP-1", NfoDriftKind.Unreadable, true, "Error reading .nfo: '/srv/ABP-1.nfo' is locked");

        var status = ApiMappers.ToNfoStatus(drift, null);

        Assert.Equal(ApiNfoDrift.Unreadable, status.NfoDrift);
        Assert.Equal("Error reading .nfo: '…' is locked", status.ConflictDetails);
        Assert.Contains("\"nfoDrift\":\"unreadable\"", JsonSerializer.Serialize(status, WebJson));
    }

    [Fact]
    public void ToMovieOptions_LeavesOutTheLibraryRootPaths()
    {
        var options = new MovieLibraryOptions(3, 300, ["/media/jav"], ["HEVC"], ["S1"], ["Hair", "Hair##Short"], ActorAttributeOptions.None)
        {
            Actors = [new MovieActorOption(1, "Actress")],
            Ranges = MovieRangeOptions.FromExtremes((2020, 2024), null, null, null, 3),
        };

        var mapped = ApiMappers.ToMovieOptions(options);

        Assert.DoesNotContain("/media", JsonSerializer.Serialize(mapped, WebJson));
        Assert.Equal(["Hair", "Hair##Short"], mapped.Genres);
        Assert.Equal(new Bounds(2020, 2024), mapped.Ranges.ReleaseYear);
        Assert.Equal(new Bounds(0, 3), mapped.Ranges.CastSize);
        Assert.Null(mapped.Ranges.RuntimeMinutes);
    }

    [Fact]
    public void ToGridFilter_MapsEveryApiFilterOntoTheGrids()
    {
        var filter = ApiMappers.ToGridFilter(new MovieQueryFilter(
            Status: StatusFilter.Got,
            Q: "abc",
            Studios: ["S1"],
            ExcludedGenres: ["Drama"],
            ActorIds: [1],
            Resolutions: [ResolutionFilter.FourK],
            ScanTypes: [ScanTypeFilter.Interlaced],
            Features: [FeatureFilter.Favorites, FeatureFilter.Vr],
            ContentTypes: [ContentTypeFilter.Decensored],
            NfoDrift: [NfoDriftFilter.ExternalEdit],
            ReleasedFrom: "2024-05-01",
            ReleasedTo: "2024-05-31",
            Counts: new CountsFilter(Scenes: new NumberRange(1, null)),
            Ranges: new RangesFilter(ReleaseYear: new NumberRange(2020, 2021), FileSizeGib: new NumberRange(4, 8)),
            ActorAttributes: new ActorAttributesFilter(
                CupSizes: ["E"], HeightCm: new NumberRange(150, 160), BustCm: new NumberRange(80), WaistCm: new NumberRange(Max: 60), HipsCm: new NumberRange(85, 90), Transgender: TransgenderChoice.Exclude)));

        Assert.Equal(MovieStatus.Got, filter.Status);
        Assert.Equal("abc", filter.Text);
        Assert.Equal(["S1"], filter.Studios!);
        Assert.Equal(["Drama"], filter.ExcludedGenres!);
        Assert.Equal([MovieResolutionFilterOption.FourK], filter.Resolutions!);
        Assert.Equal([MovieScanTypeFilterOption.Interlaced], filter.ScanTypes!);
        Assert.Equal([MovieFeatureFilterOption.Favorites, MovieFeatureFilterOption.Vr], filter.Features!);
        Assert.Equal([MovieContentType.Decensored], filter.ContentTypes!);
        Assert.Equal([NfoDriftKind.ExternalEdit], filter.NfoDriftKinds!);
        Assert.Equal((new DateOnly(2024, 5, 1), new DateOnly(2024, 5, 31)), (filter.ReleasedFrom, filter.ReleasedTo));
        Assert.Equal(new IntRange(1, null), filter.Counts!.Scenes);
        Assert.False(filter.Counts.Highlights.IsSet);
        Assert.Equal(new IntRange(2020, 2021), filter.Ranges!.ReleaseYear);
        Assert.Equal(new IntRange(4, 8), filter.Ranges.FileSizeGb);
        Assert.Equal(["E"], filter.ActorAttributes!.CupSizes);
        Assert.Equal(
            (new IntRange(150, 160), new IntRange(80, null), new IntRange(null, 60), new IntRange(85, 90)),
            (filter.ActorAttributes.Height, filter.ActorAttributes.Bust, filter.ActorAttributes.Waist, filter.ActorAttributes.Hips));
        Assert.Equal(TransgenderFilter.Exclude, filter.ActorAttributes.Transgender);
        Assert.Null(filter.Libraries);
        Assert.Equal(new MovieGridFilter(), ApiMappers.ToGridFilter(null));
    }

    [Fact]
    public void QueryRequest_ReadsEnumNamesFromJson()
    {
        var request = JsonSerializer.Deserialize<MovieQueryRequest>(
            """{"filter":{"status":"got","features":["favorites","hasTrickplay"],"resolutions":["fourK"]},"sort":"release","desc":true,"take":10}""",
            WebJson);

        Assert.NotNull(request?.Filter);
        Assert.Equal(StatusFilter.Got, request.Filter.Status);
        Assert.Equal([FeatureFilter.Favorites, FeatureFilter.HasTrickplay], request.Filter.Features!);
        Assert.Equal("release", request.Sort);
        Assert.Equal(10, request.Take);
    }

    [Theory]
    [InlineData(1920, 1080, "1920x1080")]
    [InlineData(1920, null, null)]
    [InlineData(null, null, null)]
    public void Resolution_NeedsBothDimensions(int? width, int? height, string? expected)
    {
        Assert.Equal(expected, ApiMappers.Resolution(width, height));
    }
}

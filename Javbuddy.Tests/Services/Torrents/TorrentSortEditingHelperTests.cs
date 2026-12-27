using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Torrents;

namespace Javbuddy.Tests.Services.Torrents;

public class TorrentSortEditingHelperTests
{
    [Theory]
    [InlineData("default.jpg", "default.jpg", null, false)]
    [InlineData("custom.jpg", "default.jpg", null, true)]
    [InlineData("cover.jpg", null, "cover.jpg", false)]
    [InlineData("custom.jpg", null, "cover.jpg", true)]
    [InlineData("default.jpg", null, null, false)]
    [InlineData(null, "default.jpg", null, false)]
    public void HasCustomPoster_ComparesWithOriginalImage(string? poster, string? original, string? cover, bool expected)
    {
        var movie = new MovieViewDto { PosterUrl = poster, OriginalPosterUrl = original, OriginalCoverUrl = cover };

        Assert.Equal(expected, TorrentSortEditingHelper.HasCustomPoster(movie));
    }

    [Fact]
    public void Clone_CopiesScalarFieldsAndListsIndependently()
    {
        var original = new MovieViewDto
        {
            Id = "id1",
            Code = "code1",
            DisplayTitle = "Title",
            Actresses = [new ActressViewDto { FirstName = "Noa", LastName = "Araki" }],
            Genres = [new GenreViewDto { Name = "Drama" }],
            ScreenshotUrls = ["http://example.test/1.jpg"]
        };

        var clone = TorrentSortEditingHelper.Clone(original);

        Assert.Equal(original.Id, clone.Id);
        Assert.Equal(original.Code, clone.Code);
        Assert.Equal(original.DisplayTitle, clone.DisplayTitle);
        Assert.NotSame(original.Actresses, clone.Actresses);
        Assert.NotSame(original.Genres, clone.Genres);
        Assert.NotSame(original.ScreenshotUrls, clone.ScreenshotUrls);

        // Mutating the clone's lists must not affect the original.
        clone.Actresses!.Clear();
        Assert.Single(original.Actresses);
    }

    [Fact]
    public void CopyMediaFields_TakesUndeclaredMembersFromTheLiveResult()
    {
        var live = System.Text.Json.JsonSerializer.Deserialize<MovieViewDto>("""{"original_cropped_poster_url":"new.jpg"}""")!;
        var buffer = TorrentSortEditingHelper.Clone(System.Text.Json.JsonSerializer.Deserialize<MovieViewDto>("""{"original_cropped_poster_url":"old.jpg"}""")!);

        TorrentSortEditingHelper.CopyMediaFields(live, buffer);

        Assert.Equal("new.jpg", buffer.Extra!["original_cropped_poster_url"].GetString());
        Assert.NotSame(live.Extra, buffer.Extra);
    }

    [Fact]
    public void Clone_NullLists_BecomeEmptyLists()
    {
        var original = new MovieViewDto { Actresses = null, Genres = null, ScreenshotUrls = null };

        var clone = TorrentSortEditingHelper.Clone(original);

        Assert.Empty(clone.Actresses!);
        Assert.Empty(clone.Genres!);
        Assert.Empty(clone.ScreenshotUrls!);
    }

    [Theory]
    [InlineData("Noa", "Araki", "Noa Araki", "Noa Araki")]
    [InlineData("Noa", "Araki", "新木 希空", "Noa Araki (新木 希空)")]
    [InlineData("", "", "新木 希空", "新木 希空")]
    [InlineData("", "", "", "")]
    public void FormatActressName_PrefersLatinName_FallsBackToJapanese(string first, string last, string japanese, string expected)
    {
        var actress = new ActressViewDto { FirstName = first, LastName = last, JapaneseName = japanese };

        Assert.Equal(expected, TorrentSortEditingHelper.FormatActressName(actress));
    }

    [Theory]
    [InlineData(5, null, "X", 5, null, "Y", true)]
    [InlineData(null, "新木 希空", "", null, "新木希空", "Other", true)]
    [InlineData(null, null, "Yui Hatano", null, null, "yui hatano", true)]
    [InlineData(1, null, "Same", 2, null, "Same", false)]
    public void IsSameActress_ComparesIdThenJapaneseThenName(int? idA, string? jpA, string nameA, int? idB, string? jpB, string nameB, bool expected)
    {
        static ActressViewDto Make(int? id, string? jp, string name) => new() { Id = id, JapaneseName = jp, FirstName = name };
        Assert.Equal(expected, TorrentSortEditingHelper.IsSameActress(Make(idA, jpA, nameA), Make(idB, jpB, nameB)));
    }

    [Theory]
    [InlineData("Noa", "Araki", "新木希空", "Noa Araki", "新木希空")]
    [InlineData(null, null, "榊原萌", "榊原萌", null)]
    [InlineData("Cher", null, null, "Cher", null)]
    public void SortEditorFormat_PrimaryRomajiThenJapanese(string? first, string? last, string? jp, string primary, string? secondary)
    {
        var a = new ActressViewDto { FirstName = first, LastName = last, JapaneseName = jp };
        Assert.Equal(primary, SortEditorFormat.ActressPrimaryName(a));
        Assert.Equal(secondary, SortEditorFormat.ActressSecondaryName(a));
    }

    [Fact]
    public void HasSameMetadata_IgnoresWhatJavinizerChangesOnItsOwnAndMediaFields()
    {
        var before = new MovieViewDto
        {
            Id = "ABC-123",
            Title = "T",
            DisplayTitle = "T",
            PosterUrl = "a.jpg",
            Actresses = [new() { FirstName = "Yui" }, new() { FirstName = "Noa" }],
            Genres = [new() { Name = "Drama" }, new() { Name = "VR" }]
        };
        var after = new MovieViewDto
        {
            Id = "ABC-123",
            Title = "T",
            DisplayTitle = "[ABC-123] T",
            Maker = "",
            Runtime = 0,
            PosterUrl = "b.jpg",
            Actresses = [new() { Id = 2, FirstName = "Noa", LastName = "" }, new() { Id = 1, FirstName = "Yui" }],
            Genres = [new() { Name = "VR" }, new() { Name = "Drama" }]
        };

        Assert.True(TorrentSortEditingHelper.HasSameMetadata(before, after));
    }

    public static TheoryData<string, MovieViewDto> SingleFieldEdits => new()
    {
        { "id", new() { Id = "X" } },
        { "title", new() { Title = "X" } },
        { "original title", new() { OriginalTitle = "X" } },
        { "description", new() { Description = "X" } },
        { "director", new() { Director = "X" } },
        { "maker", new() { Maker = "X" } },
        { "label", new() { Label = "X" } },
        { "series", new() { Series = "X" } },
        { "trailer", new() { TrailerUrl = "X" } },
        { "release date", new() { ReleaseDate = new DateTime(2024, 5, 6, 0, 0, 0, DateTimeKind.Utc) } },
        { "release year", new() { ReleaseYear = 2024 } },
        { "runtime", new() { Runtime = 120 } },
        { "rating", new() { RatingScore = 4.5 } },
        { "votes", new() { RatingVotes = 7 } },
        { "cast", new() { Actresses = [new() { JapaneseName = "X" }] } },
        { "genres", new() { Genres = [new() { Name = "X" }] } }
    };

    [Theory]
    [MemberData(nameof(SingleFieldEdits))]
    public void HasSameMetadata_NoticesAnEditToEachField(string field, MovieViewDto edited) =>
        Assert.False(TorrentSortEditingHelper.HasSameMetadata(new MovieViewDto(), edited), field);

    [Fact]
    public void MovieRevisions_ListsEveryPartOfTheMovie_AlsoExcludedAndFailedOnes()
    {
        var job = new BatchJobResponseDto
        {
            Excluded = new() { ["/dl/2"] = true },
            Results = new()
            {
                ["/dl/1"] = new() { ResultId = "a1", MovieId = "ABC-123", Revision = 0 },
                ["/dl/2"] = new() { ResultId = "a2", MovieId = "abc-123", Revision = 4 },
                ["/dl/3"] = new() { ResultId = "a3", MovieId = "ABC-123", Revision = 5, Status = JavinizerJobStatus.Failed },
                ["/dl/4"] = new() { ResultId = "b1", MovieId = "XYZ-9", Revision = 6 }
            }
        };

        var revisions = TorrentSortEditingHelper.MovieRevisions(job, job.Results["/dl/1"]);

        Assert.Equal([new("a1", 0UL), new("a2", 4UL), new("a3", 5UL)], revisions!.OrderBy(r => r.Key));
    }

    [Fact]
    public void MovieRevisions_PartWithAFixedMatch_IsListedByItsScrapedId()
    {
        var job = new BatchJobResponseDto
        {
            Results = new()
            {
                ["/dl/1"] = new() { ResultId = "a1", MovieId = "ABC-123", Revision = 3 },
                ["/dl/2"] = new() { ResultId = "a2", MovieId = "WRONG-1", Revision = 4, Movie = new() { Id = "abc-123" } }
            }
        };

        Assert.Equal([new("a1", 3UL), new("a2", 4UL)], TorrentSortEditingHelper.MovieRevisions(job, job.Results["/dl/1"])!.OrderBy(r => r.Key));
    }

    [Fact]
    public void MovieRevisions_WithoutAMovieId_ListsOnlyTheResultItself()
    {
        var job = new BatchJobResponseDto { Results = new() { ["/dl/1"] = new() { ResultId = "a1", Revision = 3 }, ["/dl/2"] = new() { ResultId = "a2", Revision = 4 } } };

        Assert.Equal([new("a1", 3UL)], TorrentSortEditingHelper.MovieRevisions(job, job.Results["/dl/1"])!);
    }

    [Fact]
    public void MovieRevisions_ServerSentNone_IsNull()
    {
        var job = new BatchJobResponseDto { Results = new() { ["/dl/1"] = new() { ResultId = "a1", MovieId = "ABC-123" } } };

        Assert.Null(TorrentSortEditingHelper.MovieRevisions(job, job.Results["/dl/1"]));
        Assert.Null(TorrentSortEditingHelper.MovieRevisions(job, null));
    }
}

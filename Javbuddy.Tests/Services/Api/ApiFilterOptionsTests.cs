using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Api;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Tags;
using Javbuddy.Tests.TestSupport;
using NSubstitute;

namespace Javbuddy.Tests.Services.Api;

/// <summary>The studios, genres and codecs list_filter_options lists: every count is the total the real filter finds for that
/// value, and every value some movie has is listed.</summary>
public sealed class ApiFilterOptionsTests : IDisposable
{
    private readonly SelectCommandCounter selects = new();
    private readonly TestDbContextFactory factory;
    private readonly MovieGridQueryService grid;
    private int codes;

    public ApiFilterOptionsTests()
    {
        factory = new TestDbContextFactory(selects);
        grid = TestServices.MovieGridQueryService(factory);
    }

    public void Dispose() => factory.Dispose();

    private Movie NewMovie(string? studio = null, string? codec = null, params Tag[] tags)
    {
        var movie = new Movie { Code = $"OPT-{++codes}", MetaStudio = studio, MediaVideoCodec = codec };
        foreach (var tag in tags) movie.MovieTags.Add(new MovieTag { Tag = tag });
        return movie;
    }

    private async Task<Page<FilterOption>> ListAsync(FilterOptionKind kind, string? query = null, int? skip = null, int? take = ApiPaging.MaxTake)
    {
        var outcome = await ApiMovieOperations.ListFilterOptionsAsync(kind, query, skip, take, grid, CancellationToken.None);
        Assert.True(outcome.IsSuccess);
        return outcome.Value;
    }

    private async Task<string> TextAsync(FilterOptionKind kind, string? query = null) =>
        string.Join(", ", (await ListAsync(kind, query)).Items.Select(o => $"{o.Value} {o.MovieCount}"));

    /// <summary>What the filter itself finds: list_movies for a studio or genre, POST /movies/query for a codec.</summary>
    private async Task<int> FilteredTotalAsync(FilterOptionKind kind, string value)
    {
        var (actors, tags) = (Substitute.For<IActorService>(), Substitute.For<ITagService>());
        var outcome = kind switch
        {
            FilterOptionKind.Studio => await ApiMovieOperations.ListAsync(new MovieListQuery(Studio: value), grid, actors, tags, CancellationToken.None),
            FilterOptionKind.Genre => await ApiMovieOperations.ListAsync(new MovieListQuery(Genre: value), grid, actors, tags, CancellationToken.None),
            _ => await ApiMovieOperations.QueryAsync(new MovieQueryRequest(new MovieQueryFilter(Codecs: [value])), grid, actors, tags, CancellationToken.None),
        };
        return outcome.Value!.Total;
    }

    private async Task AssertCountsAreTheFiltersAsync(FilterOptionKind kind)
    {
        var page = await ListAsync(kind);
        Assert.NotEmpty(page.Items);
        foreach (var option in page.Items)
        {
            Assert.Equal((option.Value, await FilteredTotalAsync(kind, option.Value)), (option.Value, option.MovieCount));
        }
    }

    [Fact]
    public async Task Studios_CountWhatTheFilterFinds_InTheSpellingMostMoviesHave()
    {
        await factory.AddRangeAsync(
            NewMovie("VELVET ORBIT"), NewMovie("Velvet Orbit"), NewMovie("Velvet Orbit"), NewMovie("velvet orbit"), NewMovie("Northlight"), NewMovie("Northlight"),
            NewMovie("青い鳥"), NewMovie(), NewMovie(""), NewMovie(" "), NewMovie(" Spaced "));

        // A studio with a space at either end is left out: list_movies trims what it is given, so it can't find it.
        Assert.Equal("Velvet Orbit 4, Northlight 2, 青い鳥 1", await TextAsync(FilterOptionKind.Studio));
        await AssertCountsAreTheFiltersAsync(FilterOptionKind.Studio);
        // The Filter menu lists the same names, by name.
        Assert.Equal([" ", " Spaced ", "Northlight", "Velvet Orbit", "青い鳥"], (await grid.GetLibraryOptionsAsync()).Studios);
    }

    /// <summary>SQLite ignores the case of ASCII letters only and PostgreSQL that of all, so only the latter takes these two
    /// for one studio. Either way the filter finds what is counted.</summary>
    [Fact]
    public async Task Studios_WithLettersOutsideAscii_CountWhatTheFilterFinds()
    {
        await factory.AddRangeAsync(NewMovie("Émile"), NewMovie("Émile"), NewMovie("émile"), NewMovie("ÉMILE"), NewMovie("Zeta"), NewMovie("ZETA"), NewMovie("zeta"));

        var values = (await ListAsync(FilterOptionKind.Studio)).Items;

        await AssertCountsAreTheFiltersAsync(FilterOptionKind.Studio);
        Assert.Equal(7, values.Sum(v => v.MovieCount));
        Assert.Equal(3, values.Single(v => v.Value == "ZETA").MovieCount);
        Assert.Equal(TestPostgres.Provider == DatabaseProvider.Postgres ? 4 : 3, values.Single(v => v.Value == "Émile").MovieCount);
    }

    [Fact]
    public async Task Codecs_CountAMovieOnce_ByItsPrimaryVersion()
    {
        var twoVersions = NewMovie(codec: "hevc");
        twoVersions.MovieFiles.Add(new MovieFile { FileName = "a.mp4", VideoCodec = "hevc", IsPrimary = true });
        twoVersions.MovieFiles.Add(new MovieFile { FileName = "b.mp4", VideoCodec = "hevc" });
        var otherSecond = NewMovie(codec: "h264");
        otherSecond.MovieFiles.Add(new MovieFile { FileName = "a.mp4", VideoCodec = "h264", IsPrimary = true });
        otherSecond.MovieFiles.Add(new MovieFile { FileName = "b.mp4", VideoCodec = "av1" });
        await factory.AddRangeAsync(twoVersions, otherSecond, NewMovie(codec: "hevc"), NewMovie(codec: "HEVC"), NewMovie(codec: ""), NewMovie());

        Assert.Equal("hevc 2, h264 1, HEVC 1", await TextAsync(FilterOptionKind.Codec));
        await AssertCountsAreTheFiltersAsync(FilterOptionKind.Codec);
        Assert.Equal((await grid.GetLibraryOptionsAsync()).Codecs.Order(StringComparer.Ordinal), (await ListAsync(FilterOptionKind.Codec)).Items.Select(o => o.Value).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Genres_CountWhatTheFilterFinds_AParentWithItsSubtags()
    {
        var hair = new Tag { Name = "Hair" };
        var shortHair = new Tag { Name = "Short", ParentTag = hair };
        var longHair = new Tag { Name = "Long", ParentTag = hair };
        var role = new Tag { Name = "Role" };
        var nurse = new Tag { Name = "Nurse", ParentTag = role };
        var drama = new Tag { Name = "Drama" };
        var review = new Tag { Name = "Awaiting", NeedsReview = true };
        var blonde = new Tag { Name = "Blonde", IsActorTag = true };
        var fromClips = NewMovie();
        fromClips.MovieTags.Add(new MovieTag { Tag = longHair, IsExplicit = false, FromClips = true });
        fromClips.MovieTags.Add(new MovieTag { Tag = blonde, IsExplicit = false, FromClips = true });
        var textOnly = NewMovie();
        textOnly.MetaGenres = "Text only, Drama";
        await factory.AddRangeAsync(
            // The parent and both of its subtags: one movie for the parent.
            NewMovie(null, null, hair, shortHair, longHair), NewMovie(null, null, hair), NewMovie(null, null, shortHair, drama),
            NewMovie(null, null, nurse), NewMovie(null, null, review, drama), fromClips, textOnly, new Tag { Name = "Unused" });

        Assert.Equal("Hair 4, Drama 2, Hair##Long 2, Hair##Short 2, Awaiting 1, Role 1, Role##Nurse 1", await TextAsync(FilterOptionKind.Genre));
        await AssertCountsAreTheFiltersAsync(FilterOptionKind.Genre);
        Assert.Equal((await grid.GetLibraryOptionsAsync()).Genres.Order(StringComparer.Ordinal), (await ListAsync(FilterOptionKind.Genre)).Items.Select(o => o.Value).Order(StringComparer.Ordinal));
    }

    /// <summary>An import puts "Long##Straight" under Long even when that is a subtag itself. The filter goes down one level,
    /// and only from a tag's bare name.</summary>
    [Fact]
    public async Task Genres_ThreeLevelsDeep_CountWhatTheFilterFinds()
    {
        var hair = new Tag { Name = "Hair" };
        var longHair = new Tag { Name = "Long", ParentTag = hair };
        var straight = new Tag { Name = "Straight", ParentTag = longHair };
        await factory.AddRangeAsync(
            NewMovie(null, null, hair), NewMovie(null, null, longHair), NewMovie(null, null, longHair, straight),
            NewMovie(null, null, straight), NewMovie(null, null, straight));

        Assert.Equal("Hair 3, Long##Straight 3, Hair##Long 2", await TextAsync(FilterOptionKind.Genre));
        await AssertCountsAreTheFiltersAsync(FilterOptionKind.Genre);
    }

    /// <summary>"C#" and its subtag Foo make "C###Foo", which the filter reads as "#Foo" of C.</summary>
    [Theory]
    [InlineData(false, "C# 2, D 1")]
    [InlineData(true, "C# 2, C 1, C###Foo 1, D 1")]
    public async Task Genres_OfAParentEndingInTheSeparatorsSign_CountWhatTheFilterFinds(bool withTheOther, string expected)
    {
        var foo = new Tag { Name = "Foo", ParentTag = new Tag { Name = "C#" } };
        await factory.AddRangeAsync(NewMovie(null, null, foo), NewMovie(null, null, foo), NewMovie(null, null, new Tag { Name = "D" }));
        if (withTheOther) await factory.AddAsync(NewMovie(null, null, new Tag { Name = "#Foo", ParentTag = new Tag { Name = "C" } }));

        Assert.Equal(expected, await TextAsync(FilterOptionKind.Genre));
        await AssertCountsAreTheFiltersAsync(FilterOptionKind.Genre);
    }

    /// <summary>Nobody can give a tag a name with "##" in it any more, but older tags keep theirs and metadata can still make
    /// one.</summary>
    [Fact]
    public async Task Genres_OfTagsWithTheSeparatorInTheirName_CountWhatTheFilterFinds()
    {
        var jazz = new Tag { Name = "Jazz" };
        var soft = new Tag { Name = "Soft", ParentTag = jazz };
        var sameAsSubtag = new Tag { Name = "jazz##soft" };
        var pop = new Tag { Name = "Pop" };
        var rockPop = new Tag { Name = "Rock##Pop" };
        var alone = new Tag { Name = "Folk##Old" };
        var oddParent = new Tag { Name = "Odd##Parent" };
        var child = new Tag { Name = "Child", ParentTag = oddParent };
        await factory.AddRangeAsync(
            NewMovie(null, null, soft), NewMovie(null, null, sameAsSubtag), NewMovie(null, null, pop), NewMovie(null, null, pop, rockPop),
            NewMovie(null, null, rockPop), NewMovie(null, null, alone), NewMovie(null, null, child));

        var values = (await ListAsync(FilterOptionKind.Genre)).Items;

        await AssertCountsAreTheFiltersAsync(FilterOptionKind.Genre);
        Assert.Equal(values.Count, values.DistinctBy(v => v.Value, StringComparer.OrdinalIgnoreCase).Count());
        // "Rock##Pop" finds the tag Pop as well. Nothing finds "Odd##Parent##Child", which would be read as "Parent##Child" of Odd.
        Assert.Equal(
            ["Folk##Old 1", "Jazz 1", "Jazz##Soft 2", "Odd##Parent 1", "Pop 2", "Rock##Pop 3"],
            values.Select(v => $"{(v.Value == "jazz##soft" ? "Jazz##Soft" : v.Value)} {v.MovieCount}").Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(FilterOptionKind.Studio, "ORBIT", "Velvet Orbit 1")]
    [InlineData(FilterOptionKind.Studio, " velvet ", "Velvet Orbit 1")]
    [InlineData(FilterOptionKind.Studio, "%", "100% Real 1")]
    [InlineData(FilterOptionKind.Studio, "_", "Snake_Case 1")]
    [InlineData(FilterOptionKind.Studio, "\\", "Back\\slash 1")]
    [InlineData(FilterOptionKind.Studio, "nobody", "")]
    [InlineData(FilterOptionKind.Studio, " ", "100% Real 1, Back\\slash 1, Snake_Case 1, Velvet Orbit 1")]
    [InlineData(FilterOptionKind.Codec, "HE", "hevc 1")]
    // A subtag is found by its parent's name too, and by the whole value. A parent still counts subtags that aren't listed.
    [InlineData(FilterOptionKind.Genre, "HAIR", "Hair 2, Hair##100% Real 1, Hair##Snake_Case 1")]
    [InlineData(FilterOptionKind.Genre, "hair##snake", "Hair##Snake_Case 1")]
    [InlineData(FilterOptionKind.Genre, "%", "Hair##100% Real 1")]
    [InlineData(FilterOptionKind.Genre, "_", "Hair##Snake_Case 1")]
    [InlineData(FilterOptionKind.Genre, "drama", "Drama 1")]
    public async Task Query_IsTextInTheValue_IgnoringCase_WithWildcardsTakenLiterally(FilterOptionKind kind, string query, string expected)
    {
        var hair = new Tag { Name = "Hair" };
        await factory.AddRangeAsync(
            NewMovie("Velvet Orbit", "hevc", new Tag { Name = "Snake_Case", ParentTag = hair }),
            NewMovie("100% Real", "h264", new Tag { Name = "100% Real", ParentTag = hair }),
            NewMovie("Snake_Case", null, new Tag { Name = "Drama" }),
            NewMovie("Back\\slash"));

        Assert.Equal(expected, await TextAsync(kind, query));
    }

    [Fact]
    public async Task Pages_InTheSameOrderOnBothDatabases_HoldEveryValueOnce()
    {
        string[] once = ["beta", "Beta", "alpha", "Émile", "zeta", "_under", "10", "9"];
        await factory.AddRangeAsync([.. once.Select(s => NewMovie(s)), NewMovie("Zulu"), NewMovie("Zulu")]);

        var paged = new List<string>();
        for (var skip = 0; skip < 8; skip += 2)
        {
            var page = await ListAsync(FilterOptionKind.Studio, skip: skip, take: 2);
            Assert.Equal((8, skip, 2), (page.Total, page.Skip, page.Take));
            paged.AddRange(page.Items.Select(o => o.Value));
        }
        var past = await ListAsync(FilterOptionKind.Studio, skip: 50, take: 2);
        var found = await ListAsync(FilterOptionKind.Studio, "et", take: 1);

        // "Beta" and "beta" are one studio, used as often as each other: the capital wins. By name ignoring case after that.
        Assert.Equal(["Beta", "Zulu", "10", "9", "alpha", "zeta", "_under", "Émile"], paged);
        Assert.Equal((0, 8), (past.Items.Count, past.Total));
        Assert.Equal((1, 2), (found.Items.Count, found.Total));
    }

    [Theory]
    [InlineData(FilterOptionKind.Studio)]
    [InlineData(FilterOptionKind.Genre)]
    [InlineData(FilterOptionKind.Codec)]
    public async Task ReadsTheDatabaseAsOften_HoweverManyValuesThereAre(FilterOptionKind kind)
    {
        Movie With(int i) => NewMovie($"Studio {i}", $"codec{i}", new Tag { Name = $"Genre {i}" });
        Assert.Empty((await ListAsync(kind)).Items);
        await factory.AddAsync(With(0));
        selects.Reset();
        await ListAsync(kind);
        var forOne = selects.Count;
        await factory.AddRangeAsync(Enumerable.Range(1, 40).Select(With));
        selects.Reset();

        Assert.Equal(41, (await ListAsync(kind)).Total);
        Assert.Equal(forOne, selects.Count);
    }

    [Theory]
    [InlineData(-1, 10, "skip")]
    [InlineData(0, 0, "take")]
    [InlineData(0, ApiPaging.MaxTake + 1, "take")]
    public async Task ABadPage_IsInvalid(int skip, int take, string field)
    {
        var outcome = await ApiMovieOperations.ListFilterOptionsAsync(FilterOptionKind.Studio, null, skip, take, grid, CancellationToken.None);

        Assert.Equal(ApiErrorKind.Invalid, outcome.Error!.Kind);
        Assert.Equal([field], outcome.Error.FieldErrors!.Keys);
    }
}

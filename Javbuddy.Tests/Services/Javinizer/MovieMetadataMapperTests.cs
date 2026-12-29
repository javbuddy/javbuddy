using Javbuddy.Models;
using Javbuddy.Services.Javinizer;

namespace Javbuddy.Tests.Services.Javinizer;

public class MovieMetadataMapperTests
{
    [Fact]
    public void Apply_MapsScalarFields()
    {
        var movie = new Movie { Code = "ABC-123" };
        var meta = new MovieViewDto
        {
            Title = "The Title",
            OriginalTitle = "Original Title",
            Description = "A description.",
            ReleaseDate = new DateTime(2026, 5, 1),
            Director = "Director Name",
            Maker = "Studio Name",
            Label = "Label Name",
            Series = "Series Name",
            RatingScore = 4.5,
            RatingVotes = 10,
            SourceName = "javinizer-go",
            SourceUrl = "http://example.test/source",
        };

        MovieMetadataMapper.Apply(movie, meta, DateTime.UtcNow);

        Assert.Equal("The Title", movie.MetaTitle);
        Assert.Equal("Original Title", movie.MetaOriginalTitle);
        Assert.Equal("A description.", movie.MetaDescription);
        Assert.Equal(new DateTime(2026, 5, 1), movie.MetaReleaseDate);
        Assert.Equal("Director Name", movie.MetaDirector);
        Assert.Equal("Studio Name", movie.MetaStudio);
        Assert.Equal("Label Name", movie.MetaLabel);
        Assert.Equal("Series Name", movie.MetaSeries);
        Assert.Equal(4.5, movie.MetaRatingScore);
        Assert.Equal(10, movie.MetaRatingVotes);
        Assert.Equal("javinizer-go", movie.MetaSourceName);
        Assert.Equal("http://example.test/source", movie.MetaSourceUrl);
        Assert.NotNull(movie.MetaFetchedAt);
    }

    [Theory]
    [InlineData(null, 120, 120)]
    [InlineData(95, 120, 95)] // may be the shortened length a scene removal stored
    [InlineData(null, 0, null)] // javinizer-go's "unknown"
    [InlineData(null, null, null)]
    [InlineData(95, 0, 95)]
    [InlineData(0, 120, 120)] // a stored "unknown" counts as empty
    [InlineData(0, 0, 0)]
    public void Apply_FillsTheRuntimeOnlyWhenItIsEmpty(int? stored, int? scraped, int? expected)
    {
        var movie = new Movie { Code = "ABC-123", MetaRuntimeMinutes = stored };

        MovieMetadataMapper.Apply(movie, new MovieViewDto { Title = "The Title", Runtime = scraped }, DateTime.UtcNow);

        Assert.Equal(expected, movie.MetaRuntimeMinutes);
    }

    [Fact]
    public void FillMissing_KeepsWhatBelongsTogetherTogether()
    {
        var fetched = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var movie = new Movie { Code = "ABC-123", MetaRatingScore = 3, MetaCoverUrl = "http://example.test/mine.jpg", MetaBackdropUrl = "http://example.test/mine.jpg", MetaSourceName = "one", MetaFetchedAt = fetched };
        var meta = new MovieViewDto { RatingScore = 4.5, RatingVotes = 10, SourceName = "another", SourceUrl = "http://example.test/another" };

        Assert.False(MovieMetadataMapper.FillMissing(movie, meta, DateTime.UtcNow, fillRuntime: true));

        Assert.Equal((3, null), (movie.MetaRatingScore, movie.MetaRatingVotes));
        Assert.Equal(("one", null), (movie.MetaSourceName, movie.MetaSourceUrl));
        Assert.Equal(fetched, movie.MetaFetchedAt);
    }

    [Theory]
    [InlineData(true, 120)]
    [InlineData(false, null)]
    public void FillMissing_FillsTheRuntimeOnlyWhenAsked(bool fillRuntime, int? expected)
    {
        var movie = new Movie { Code = "ABC-123" };

        Assert.Equal(fillRuntime, MovieMetadataMapper.FillMissing(movie, new MovieViewDto { Runtime = 120 }, DateTime.UtcNow, fillRuntime));

        Assert.Equal(expected, movie.MetaRuntimeMinutes);
    }

    [Fact]
    public void Apply_TitleBlank_FallsBackToDisplayTitle()
    {
        var movie = new Movie { Code = "ABC-123" };
        var meta = new MovieViewDto { Title = "", DisplayTitle = "Display Title" };

        MovieMetadataMapper.Apply(movie, meta, DateTime.UtcNow);

        Assert.Equal("Display Title", movie.MetaTitle);
    }

    [Fact]
    public void Apply_CoverUrlBlank_FallsBackToPosterUrl_AndBackdropMirrorsCover()
    {
        var movie = new Movie { Code = "ABC-123" };
        var meta = new MovieViewDto { CoverUrl = "", PosterUrl = "http://example.test/poster.jpg" };

        MovieMetadataMapper.Apply(movie, meta, DateTime.UtcNow);

        Assert.Equal("http://example.test/poster.jpg", movie.MetaCoverUrl);
        Assert.Equal(movie.MetaCoverUrl, movie.MetaBackdropUrl);
    }

    [Fact]
    public void Apply_ActressesJoined_LastNameFirstNameOrder()
    {
        var movie = new Movie { Code = "ABC-123" };
        var meta = new MovieViewDto
        {
            Actresses =
            [
                new ActressViewDto { FirstName = "Yui", LastName = "Hatano" },
                new ActressViewDto { JapaneseName = "新木 希空" },
            ]
        };

        MovieMetadataMapper.Apply(movie, meta, DateTime.UtcNow);

        Assert.Equal("Hatano Yui, 新木 希空", movie.MetaActresses);
    }

    [Fact]
    public void Apply_NoActresses_MetaActressesIsNull()
    {
        var movie = new Movie { Code = "ABC-123" };
        var meta = new MovieViewDto { Actresses = [] };

        MovieMetadataMapper.Apply(movie, meta, DateTime.UtcNow);

        Assert.Null(movie.MetaActresses);
    }

    [Fact]
    public void Apply_GenresJoinedByName()
    {
        var movie = new Movie { Code = "ABC-123" };
        var meta = new MovieViewDto { Genres = [new GenreViewDto { Name = "Drama" }, new GenreViewDto { Name = "Solowork" }] };

        MovieMetadataMapper.Apply(movie, meta, DateTime.UtcNow);

        Assert.Equal("Drama, Solowork", movie.MetaGenres);
    }

    [Theory]
    [InlineData("Special Training with Beautiful Maid", "IPX-535", "IPX-535 Special Training with Beautiful Maid")] // no code yet: prepended
    [InlineData("IPX-535 Special Training with Beautiful Maid", "IPX-535", "IPX-535 Special Training with Beautiful Maid")] // already there: not doubled
    [InlineData("ipx-535 Special Training with Beautiful Maid", "IPX-535", "ipx-535 Special Training with Beautiful Maid")] // in another case: not doubled
    [InlineData("ABC-12345 The Sequel", "ABC-12", "ABC-12 ABC-12345 The Sequel")] // part of a longer code
    public void ResolveTitle_StartsWithTheCodeExactlyOnce(string scrapedTitle, string code, string expected)
    {
        var meta = new MovieViewDto { Title = scrapedTitle };
        var title = MovieMetadataMapper.ResolveTitle(meta, code);

        Assert.Equal(expected, title);
    }

    [Fact]
    public void ResolveTitle_WhenCodeNull_FallsBackToScrapedId()
    {
        var meta = new MovieViewDto { Id = "IPX-535", Title = "Special Training with Beautiful Maid" };
        var title = MovieMetadataMapper.ResolveTitle(meta, null);

        Assert.Equal("IPX-535 Special Training with Beautiful Maid", title);
    }

    [Fact]
    public void ResolveTitle_WhenTitleStartsWithScrapedId_DoesNotDuplicate()
    {
        var meta = new MovieViewDto { Id = "IPX-00535", Title = "IPX-00535 Special Training" };
        var title = MovieMetadataMapper.ResolveTitle(meta, "IPX-535");

        Assert.Equal("IPX-00535 Special Training", title);
    }

    [Fact]
    public void ResolveTitle_WhenTitleBlank_FallsBackToDisplayTitle()
    {
        var meta = new MovieViewDto { Title = "", DisplayTitle = "Special Training" };
        var title = MovieMetadataMapper.ResolveTitle(meta, "IPX-535");

        Assert.Equal("IPX-535 Special Training", title);
    }

    [Fact]
    public void ResolveTitle_WhenTitleAndDisplayTitleBlank_ReturnsNull()
    {
        var meta = new MovieViewDto { Title = null, DisplayTitle = "   " };
        var title = MovieMetadataMapper.ResolveTitle(meta, "IPX-535");

        Assert.Null(title);
    }

    [Fact]
    public void ResolveTitle_WhenNoCodeOrScrapedIdAvailable_ReturnsTrimmedTitle()
    {
        var meta = new MovieViewDto { Title = "  Some Clean Title  " };
        var title = MovieMetadataMapper.ResolveTitle(meta, null);

        Assert.Equal("Some Clean Title", title);
    }

    // Javinizer-go aggregates cast from several scrapers, which can list the same
    // actress in both name orderings, as a single combined field, or twice.
    [Fact]
    public void ActressNames_ListsTheNamesFormatActressesJoins()
    {
        List<ActressViewDto> actresses =
        [
            new() { LastName = "Yura", FirstName = "Kana" },
            new() { LastName = "Kana", FirstName = "Yura" },
            new() { JapaneseName = "三上悠亜" },
        ];

        Assert.Equal(["Yura Kana", "三上悠亜"], MovieMetadataMapper.ActressNames(actresses));
        Assert.Equal("Yura Kana, 三上悠亜", MovieMetadataMapper.FormatActresses(actresses));
        Assert.Empty(MovieMetadataMapper.ActressNames(null));
    }

    [Fact]
    public void FormatActresses_CollapsesOrderPermutationsAndExactDuplicates()
    {
        List<ActressViewDto> actresses =
        [
            new() { LastName = "Yura", FirstName = "Kana" },
            new() { LastName = "Kana", FirstName = "Yura" },
            new() { LastName = "Kana", FirstName = "Yura" },
        ];

        Assert.Equal("Yura Kana", MovieMetadataMapper.FormatActresses(actresses));
    }

    [Fact]
    public void FormatActresses_CollapsesCombinedSingleFieldName()
    {
        List<ActressViewDto> actresses =
        [
            new() { LastName = "Yura", FirstName = "Kana" },
            new() { FirstName = "KANA  YURA" },
        ];

        Assert.Equal("Yura Kana", MovieMetadataMapper.FormatActresses(actresses));
    }

    [Fact]
    public void FormatActresses_CollapsesSameDmmIdOrJapaneseName()
    {
        List<ActressViewDto> actresses =
        [
            new() { DmmId = 1044099, LastName = "Yura", FirstName = "Kana" },
            new() { DmmId = 1044099, JapaneseName = "由良かな" },
            new() { LastName = "Mikami", FirstName = "Yua", JapaneseName = "三上悠亜" },
            new() { JapaneseName = "三上悠亜" },
        ];

        Assert.Equal("Yura Kana, Mikami Yua", MovieMetadataMapper.FormatActresses(actresses));
    }

    [Fact]
    public void FormatActresses_KeepsDistinctActressesInOrder()
    {
        List<ActressViewDto> actresses =
        [
            new() { LastName = "Yura", FirstName = "Kana" },
            new() { LastName = "Yura", FirstName = "Ai" },
            new() { JapaneseName = "三上悠亜" },
        ];

        Assert.Equal("Yura Kana, Yura Ai, 三上悠亜", MovieMetadataMapper.FormatActresses(actresses));
    }

    [Fact]
    public void FormatActresses_SkipsNamelessEntries()
    {
        List<ActressViewDto> actresses = [new() { DmmId = 5 }, new() { LastName = "Yura", FirstName = "Kana" }];

        Assert.Equal("Yura Kana", MovieMetadataMapper.FormatActresses(actresses));
        Assert.Null(MovieMetadataMapper.FormatActresses([new ActressViewDto { DmmId = 5 }]));
    }
}

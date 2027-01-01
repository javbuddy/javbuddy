using Javbuddy.Models;
using Javbuddy.Services.Movies;
using Javbuddy.Tests.TestSupport;
using NSubstitute;

namespace Javbuddy.Tests.Services.Movies;

public class SearchServiceTests
{
    [Fact]
    public async Task SearchAsync_MatchesMovieByCodeTitleOrMetaTitle()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddRangeAsync(
            new Movie { Code = "SIVR-505" },
            new Movie { Code = "ABC-001", MetaTitle = "A Movie With SIVR In The Title" },
            new Movie { Code = "XYZ-002", Title = "Manual title mentions SIVR too" },
            new Movie { Code = "NOMATCH-1" });

        var service = TestServices.SearchService(factory);
        var result = await service.SearchAsync("SIVR");

        Assert.Equal(3, result.Movies.Count);
        Assert.DoesNotContain(result.Movies, m => m.Code == "NOMATCH-1");
    }

    [Theory]
    [InlineData("SSNI081")]
    [InlineData("ssni 081")]
    [InlineData(" SSNI-081 ")]
    [InlineData("ssni08")]
    [InlineData("SSNI-0081")]
    [InlineData("118SSNI-081")]
    public async Task SearchAsync_FindsAMovieHoweverItsCodeIsWritten(string term)
    {
        using var factory = new TestDbContextFactory();
        await factory.AddRangeAsync(new Movie { Code = "SSNI-081" }, new Movie { Code = "ABC-123", Title = "Something else" });

        Assert.Equal("SSNI-081", Assert.Single((await TestServices.SearchService(factory).SearchAsync(term)).Movies).Code);
    }

    [Fact]
    public async Task SearchAsync_TheMovieWhoseCodeWasTyped_ComesFirst()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddRangeAsync(new Movie { Code = "AAA-001", Title = "Like SIVR-505" }, new Movie { Code = "SIVR-505" }, new Movie { Code = "SIVR-5050" });

        var found = (await TestServices.SearchService(factory).SearchAsync("SIVR-505")).Movies;

        Assert.Equal(["SIVR-505", "SIVR-5050", "AAA-001"], found.Select(m => m.Code));
    }

    [Theory]
    [InlineData("SIVR-0505", 1)]
    [InlineData("summer 2024", 0)]
    [InlineData("sivr-5", 0)]
    public async Task SearchAsync_ReadsTheLibrarysCodes_OnlyForAWholeCode(string term, int calls)
    {
        using var factory = new TestDbContextFactory();
        var matcher = Substitute.For<ILibraryCodeMatcher>();
        matcher.MatchAsync(Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(new LibraryCodeMatch("", "", null, null));

        await new SearchService(factory, matcher).SearchAsync(term);

        await matcher.Received(calls).MatchAsync(term, Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("-")]
    [InlineData("%")]
    [InlineData("_")]
    public async Task SearchAsync_PunctuationAlone_DoesNotFindEverything(string term)
    {
        using var factory = new TestDbContextFactory();
        await factory.AddRangeAsync(new Movie { Code = "ABC123" });

        Assert.Empty((await TestServices.SearchService(factory).SearchAsync(term)).Movies);
    }

    [Theory]
    [InlineData("Hatano Yui")]
    [InlineData("yui hatano")]
    [InlineData("波多野")]
    [InlineData("はたの")]
    [InlineData("Old Name")]
    public async Task SearchAsync_FindsAnActorByAnyOfTheirNames(string term)
    {
        using var factory = new TestDbContextFactory();
        await factory.AddRangeAsync(
            new Actor { FirstName = "Yui", LastName = "Hatano", JapaneseNameKanji = "波多野結衣", JapaneseNameKana = "はたのゆい", Aliases = { new ActorAlias { Name = "Old Name" } } },
            new Actor { FirstName = "Match", LastName = "No" });

        Assert.Equal("Yui", Assert.Single((await TestServices.SearchService(factory).SearchAsync(term)).Actors).FirstName);
    }

    [Fact]
    public async Task SearchAsync_TreatsPercentAndUnderscoreAsLiterals()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddRangeAsync(
            new Movie { Code = "AAA-001", Title = "100% Real" },
            new Movie { Code = "AAA-002", Title = "100 Percent" },
            new Movie { Code = "AAA-003", Title = "a_b" },
            new Movie { Code = "AAA-004", Title = "axb" });
        var service = TestServices.SearchService(factory);

        Assert.Equal("AAA-001", Assert.Single((await service.SearchAsync("0% R")).Movies).Code);
        Assert.Equal("AAA-003", Assert.Single((await service.SearchAsync("a_b")).Movies).Code);
    }

    // A crop rewrites the movie's cached poster, so its thumbnail URL must change with it, and match
    // the Movies grid's so both share one cached copy.
    [Fact]
    public async Task SearchAsync_PosterVersionFollowsCachedPosterAndMatchesGrid()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddRangeAsync(
            new Movie { Code = "SIVR-505", MetaCoverUrl = "https://example.com/a.jpg" },
            new CachedImage { Code = "SIVR-505", Role = "poster", Variant = "thumb", UpdatedAt = new DateTime(2026, 1, 1) });
        var service = TestServices.SearchService(factory);

        var before = Assert.Single((await service.SearchAsync("SIVR")).Movies).PosterVersion;
        var grid = await TestServices.MovieGridQueryService(factory).GetRangeAsync(new MovieGridFilter(), new MovieGridSort("code", false, 1), 0, 10);
        Assert.Equal(grid[0].PosterVersion, before);

        await using (var db = await factory.CreateDbContextAsync())
        {
            db.CachedImages.Single().UpdatedAt = new DateTime(2026, 2, 1);
            await db.SaveChangesAsync();
        }

        Assert.NotEqual(before, Assert.Single((await service.SearchAsync("SIVR")).Movies).PosterVersion);
    }

    // The placeholder hash is the poster thumbnail row's, on both the search result and the Movies grid;
    // a movie with no cached poster, or only a full-size row, has none.
    [Fact]
    public async Task SearchAsync_AndGrid_PosterBlurHashIsTheThumbnailRowsOnly()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddRangeAsync(
            new Movie { Code = "COL-001" },
            new Movie { Code = "COL-002" },
            new Movie { Code = "COL-003" },
            new CachedImage { Code = "COL-001", Role = "poster", Variant = "thumb", BlurHash = "LEHV6nWB2yk8pyo0adR*.7kCMdnj" },
            new CachedImage { Code = "COL-001", Role = "poster", Variant = "full", BlurHash = "LFFFFFFFFFFFFFFFFFFFFFFFFFFF" },
            new CachedImage { Code = "COL-002", Role = "poster", Variant = "full", BlurHash = "L000000000000000000000000000" });

        var search = (await TestServices.SearchService(factory).SearchAsync("COL-")).Movies.ToDictionary(m => m.Code, m => m.PosterBlurHash);
        var grid = (await TestServices.MovieGridQueryService(factory).GetRangeAsync(new MovieGridFilter(), new MovieGridSort("code", false, 1), 0, 10))
            .ToDictionary(m => m.Code, m => m.PosterBlurHash);

        foreach (var colors in new[] { search, grid })
        {
            Assert.Equal("LEHV6nWB2yk8pyo0adR*.7kCMdnj", colors["COL-001"]);
            Assert.Null(colors["COL-002"]);
            Assert.Null(colors["COL-003"]);
        }
    }

    [Fact]
    public async Task SearchAsync_RanksPrefixMatchesBeforeSubstringMatches()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddRangeAsync(
            new Movie { Code = "XSIVR-001" }, // SIVR appears mid-string
            new Movie { Code = "SIVR-002" });  // SIVR is a prefix

        var service = TestServices.SearchService(factory);
        var result = await service.SearchAsync("SIVR");

        Assert.Equal("SIVR-002", result.Movies[0].Code);
        Assert.Equal("XSIVR-001", result.Movies[1].Code);
    }

    [Fact]
    public async Task SearchAsync_RespectsLimit()
    {
        using var factory = new TestDbContextFactory();
        await using (var db = await factory.CreateDbContextAsync())
        {
            for (var i = 0; i < 10; i++)
            {
                db.Movies.Add(new Movie { Code = $"AAA-{i:000}" });
            }
            await db.SaveChangesAsync();
        }

        var service = TestServices.SearchService(factory);
        var result = await service.SearchAsync("AAA", limit: 3);

        Assert.Equal(3, result.Movies.Count);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task SearchAndCountAsync_CountsAllMatches_WhateverTheLimit(int limit)
    {
        using var factory = new TestDbContextFactory();
        await factory.AddRangeAsync(
            new Movie { Code = "AAA-001" },
            new Movie { Code = "AAA-002" },
            new Movie { Code = "BBB-001", Title = "About aaa" },
            new Movie { Code = "BBB-002" },
            new Actor { FirstName = "Aaa", LastName = "One" },
            new Actor { FirstName = "Two", LastName = "Aaa" },
            // Matches by both aliases, and is still one actor.
            new Actor { FirstName = "Three", Aliases = { new ActorAlias { Name = "Aaa" }, new ActorAlias { Name = "Aaab" } } },
            new Actor { FirstName = "Four" });
        // An unidentified placeholder isn't found, so it isn't counted either.
        await using (var db = await factory.CreateDbContextAsync())
        {
            db.Actors.Add(new Actor { FirstName = "Aaa placeholder", PlaceholderMovieId = db.Movies.Single(m => m.Code == "BBB-002").Id });
            await db.SaveChangesAsync();
        }

        var result = await TestServices.SearchService(factory).SearchAndCountAsync("aaa", limit);

        Assert.Equal((Math.Min(limit, 3), 3), (result.Found.Movies.Count, result.MovieTotal));
        Assert.Equal((Math.Min(limit, 3), 3), (result.Found.Actors.Count, result.ActorTotal));
    }

    // Written with another zero-padding, only the code match finds the first movie; the title finds the second.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task SearchAndCountAsync_CountsTheMovieWhoseCodeWasTyped(int limit)
    {
        using var factory = new TestDbContextFactory();
        await factory.AddRangeAsync(
            new Movie { Code = "SIVR-505" },
            new Movie { Code = "AAA-001", Title = "Like SIVR-0505" },
            new Movie { Code = "AAA-002" });

        var result = await TestServices.SearchService(factory).SearchAndCountAsync("SIVR-0505", limit);

        Assert.Equal("SIVR-505", result.Found.Movies[0].Code);
        Assert.Equal((Math.Min(limit, 2), 2), (result.Found.Movies.Count, result.MovieTotal));
        Assert.Equal(0, result.ActorTotal);
    }

    [Fact]
    public async Task SearchAsync_MatchesActorsByName()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddRangeAsync(
            new Actor { FirstName = "Hatano", LastName = "Yui" },
            new Actor { FirstName = "Match", LastName = "No" });

        var service = TestServices.SearchService(factory);
        var result = await service.SearchAsync("Hatano");

        var actor = Assert.Single(result.Actors);
        Assert.Equal("Yui Hatano", actor.DisplayName);
    }

    [Fact]
    public async Task SearchAsync_ReportsWhetherMatchedActorsHaveCachedThumbnails()
    {
        using var factory = new TestDbContextFactory();
        await using (var db = await factory.CreateDbContextAsync())
        {
            var actorWithImage = new Actor { FirstName = "Hatano", LastName = "Yui" };
            var actorWithoutImage = new Actor { FirstName = "Hatano", LastName = "NoImage" };
            db.Actors.AddRange(actorWithImage, actorWithoutImage);
            await db.SaveChangesAsync();

            db.ActorImages.Add(new ActorImage
            {
                ActorId = actorWithImage.Id,
                SourceMovieCode = "AAA-001",
                Variant = "thumb",
                StorageId = Guid.NewGuid()
            });
            await db.SaveChangesAsync();
        }

        var service = TestServices.SearchService(factory);
        var result = await service.SearchAsync("Hatano");

        Assert.True(result.Actors.Single(a => a.DisplayName == "Yui Hatano").HasImage);
        Assert.False(result.Actors.Single(a => a.DisplayName == "NoImage Hatano").HasImage);
    }

    [Fact]
    public async Task SearchAsync_NoMatches_ReturnsEmptyLists()
    {
        using var factory = new TestDbContextFactory();
        var service = TestServices.SearchService(factory);

        var result = await service.SearchAsync("nothing-matches-this");

        Assert.Empty(result.Movies);
        Assert.Empty(result.Actors);
    }
}

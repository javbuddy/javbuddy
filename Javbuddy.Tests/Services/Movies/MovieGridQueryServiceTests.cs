using Javbuddy.Components.Shared;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Playback;
using Javbuddy.Services.Trickplay;
using Javbuddy.Tests.TestSupport;

namespace Javbuddy.Tests.Services.Movies;

public sealed class MovieGridQueryServiceTests : IDisposable
{
    private static readonly MovieGridSort CodeAscending = new("code", Descending: false, RandomSeed: 1);

    private readonly TestDbContextFactory factory = new();
    private readonly MovieGridQueryService service;

    public MovieGridQueryServiceTests() => service = TestServices.MovieGridQueryService(factory);

    public void Dispose() => factory.Dispose();

    [Fact]
    public async Task CombinedFilters_NarrowRangeAndCountTogether()
    {
        await factory.AddRangeAsync(
            new Movie { Code = "ABC-001", Status = MovieStatus.Got, MediaWidth = 1920, MetaStudio = "S1", LocalRootPath = "/media/main" },
            new Movie { Code = "ABC-002", Status = MovieStatus.Got, MediaWidth = 3840, MetaStudio = "S1", LocalRootPath = "/media/main" },
            new Movie { Code = "ABC-003", Status = MovieStatus.Missing, MediaWidth = 1920, MetaStudio = "S1", LocalRootPath = "/media/main" },
            new Movie { Code = "ABC-004", Status = MovieStatus.Got, MediaWidth = 1920, MetaStudio = "Moodyz", LocalRootPath = "/media/main" },
            new Movie { Code = "XYZ-005", Status = MovieStatus.Got, MediaWidth = 1280, MetaStudio = "S1", LocalRootPath = "/media/main" },
            new Movie { Code = "ABC-006", Status = MovieStatus.Got, MediaWidth = 1920, MetaStudio = "S1", LocalRootPath = "/media/other" });

        var filter = new MovieGridFilter(
            Status: MovieStatus.Got,
            Libraries: ["/media/main"],
            Resolutions: [MovieResolutionFilterOption.Hd],
            Studios: ["S1"],
            Text: "ABC");

        Assert.Equal(1, await service.CountAsync(filter));
        Assert.Equal(["ABC-001"], Codes(await service.GetRangeAsync(filter, CodeAscending, 0, 10)));
    }

    [Fact]
    public async Task Libraries_MatchAnySelectedOne_AndExcludingOneKeepsTheMoviesInNone()
    {
        await factory.AddRangeAsync(
            new Movie { Code = "ABC-001", LocalRootPath = "/media/a" },
            new Movie { Code = "ABC-002", LocalRootPath = "/media/b" },
            new Movie { Code = "ABC-003", LocalRootPath = "/media/c" },
            new Movie { Code = "ABC-004", Status = MovieStatus.Missing });

        async Task<string> Matching(MovieGridFilter filter) =>
            string.Join(",", Codes(await service.GetRangeAsync(filter, CodeAscending, 0, 10)));

        Assert.Equal("ABC-001,ABC-003", await Matching(new(Libraries: ["/media/a", "/media/c"])));
        Assert.Equal("ABC-002,ABC-004", await Matching(new(ExcludedLibraries: ["/media/a", "/media/c"])));
    }

    [Fact]
    public async Task LabelsSeriesAndDirectors_KeepTheirMovies_AndAreOffered()
    {
        await factory.AddRangeAsync(
            new Movie { Code = "ABC-001", MetaLabel = "North", MetaSeries = "South", MetaDirector = "East" },
            new Movie { Code = "ABC-002", MetaLabel = "South", MetaSeries = "East", MetaDirector = "North" },
            new Movie { Code = "ABC-003", MetaStudio = "North" });

        async Task<string> Matching(MovieGridFilter filter) =>
            string.Join(",", Codes(await service.GetRangeAsync(filter, CodeAscending, 0, 10)));

        Assert.Equal("ABC-001", await Matching(new(Labels: ["North"])));
        Assert.Equal("ABC-001,ABC-002", await Matching(new(Labels: ["North", "South"])));
        Assert.Equal("", await Matching(new(Series: ["North"])));
        Assert.Equal("ABC-002", await Matching(new(Directors: ["North"])));
        Assert.Equal("", await Matching(new(Labels: ["North"], Directors: ["North"])));

        var credits = await service.GetCreditOptionsAsync();
        Assert.Equal(["North", "South"], credits.Labels);
        Assert.Equal(["East", "South"], credits.Series);
        Assert.Equal(["East", "North"], credits.Directors);
    }

    [Theory]
    [InlineData("code")]
    [InlineData("size")]
    [InlineData("bitrate")]
    [InlineData("status")]
    [InlineData("release")]
    [InlineData("runtime")]
    [InlineData("favorites")]
    [InlineData("scenes")]
    [InlineData("highlights")]
    [InlineData("apexes")]
    [InlineData("cast")]
    [InlineData("random")]
    [InlineData("added")]
    public async Task PagedSorts_OverTiedRows_NeitherRepeatNorSkipMovies(string field)
    {
        var tied = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        using (var db = factory.CreateDbContext())
        {
            // Every sort key is the same on every row; the codes run against insertion order so only the id can break ties.
            for (var i = 0; i < 23; i++)
            {
                db.Movies.Add(new Movie
                {
                    Code = $"TIE-{100 - i:000}",
                    Status = MovieStatus.Got,
                    LocalFileSizeBytes = 1000,
                    MetaReleaseDate = new DateTime(2023, 5, 5),
                    MetaRuntimeMinutes = 120,
                    CreatedAt = tied,
                });
            }
            db.SaveChanges();
        }

        var filter = new MovieGridFilter();
        foreach (var descending in new[] { false, true })
        {
            var sort = new MovieGridSort(field, descending, RandomSeed: 7);
            var whole = (await service.GetRangeAsync(filter, sort, 0, 100)).Select(m => m.Id).ToList();
            Assert.Equal(23, whole.Distinct().Count());

            foreach (var take in new[] { 1, 4, 5 })
            {
                var paged = new List<int>();
                for (var skip = 0; skip < 23; skip += take)
                {
                    paged.AddRange((await service.GetRangeAsync(filter, sort, skip, take)).Select(m => m.Id));
                }
                Assert.Equal(whole, paged);
            }

            if (field is "size" or "status" or "release" or "runtime" or "added")
            {
                Assert.Equal(whole.Order().ToList(), whole);
            }
        }
    }

    private static MovieGridFilter Attr(ActorAttributeSelection selection) => new(ActorAttributes: selection);

    [Fact]
    public async Task TextAndCodePrefixFilters_IgnoreLetterCase()
    {
        await factory.AddRangeAsync(
            new Movie { Code = "ABC-001", Title = "Beautiful Wife" },
            new Movie { Code = "ABC-002", MetaTitle = "SUMMER Story" },
            new Movie { Code = "XYZ-003", Title = "other" });

        Assert.Equal(["ABC-001"], Codes(await service.GetRangeAsync(new MovieGridFilter(Text: "beautiful"), CodeAscending, 0, 10)));
        Assert.Equal(["ABC-002"], Codes(await service.GetRangeAsync(new MovieGridFilter(Text: "summer"), CodeAscending, 0, 10)));
        Assert.Equal(["XYZ-003"], Codes(await service.GetRangeAsync(new MovieGridFilter(Text: "xyz"), CodeAscending, 0, 10)));
        Assert.Equal(2, await service.CountAsync(new MovieGridFilter(CodePrefix: "abc")));
    }

    [Fact]
    public async Task TextAndCodePrefixFilters_TreatPercentAndUnderscoreAsLiterals()
    {
        await factory.AddRangeAsync(
            new Movie { Code = "AAA-001", Title = "100% Real" },
            new Movie { Code = "AAA-002", Title = "100 Percent" },
            new Movie { Code = "A_B-003", Title = "axb" },
            new Movie { Code = "AXB-004", Title = "other" });

        Assert.Equal(["AAA-001"], Codes(await service.GetRangeAsync(new MovieGridFilter(Text: "0% R"), CodeAscending, 0, 10)));
        Assert.Equal(["A_B-003"], Codes(await service.GetRangeAsync(new MovieGridFilter(CodePrefix: "A_B"), CodeAscending, 0, 10)));
    }

    [Fact]
    public async Task GetRangeAsync_LoadsStudioReleaseDateAndContentType()
    {
        await factory.AddAsync(new Movie
        {
            Code = "UNC-001",
            MetaStudio = "Studio X",
            MetaReleaseDate = new DateTime(2024, 5, 1),
            ContentType = MovieContentType.Uncensored,
            IsFavorite = true,
        });

        var movie = Assert.Single(await service.GetRangeAsync(new MovieGridFilter(), CodeAscending, 0, 10));

        Assert.Equal("Studio X", movie.MetaStudio);
        Assert.Equal(new DateTime(2024, 5, 1), movie.MetaReleaseDate);
        Assert.Equal(MovieContentType.Uncensored, movie.ContentType);
        Assert.True(movie.IsFavorite);
    }

    [Fact]
    public async Task GetRangeAsync_FlagsMoviesWithAnUnidentifiedPerformer()
    {
        using (var db = factory.CreateDbContext())
        {
            var withPlaceholder = new Movie { Code = "PH-001" };
            var movie = db.Movies.Add(withPlaceholder).Entity;
            db.Movies.Add(new Movie { Code = "PH-002" });
            db.SaveChanges();
            var placeholder = new Actor { FirstName = "Unidentified 1", LastName = "PH-001", PlaceholderMovieId = movie.Id };
            db.MovieActors.Add(new MovieActor { MovieId = movie.Id, Actor = placeholder });
            db.SaveChanges();
        }

        var movies = await service.GetRangeAsync(new MovieGridFilter(), CodeAscending, 0, 10);

        Assert.Equal([("PH-001", true), ("PH-002", false)], movies.Select(m => (m.Code, m.HasPlaceholderActors)));
    }

    [Fact]
    public async Task ActorAttributeFilter_NarrowsMoviesAndCount_ByTheSameActress()
    {
        var split = new Movie { Code = "ACT-001" };
        split.MovieActors.Add(new MovieActor { Actor = new Actor { FirstName = "A1", CupSize = "E", HeightCm = 150, Bust = 85 } });
        split.MovieActors.Add(new MovieActor { Actor = new Actor { FirstName = "A2", CupSize = "B", HeightCm = 170, Bust = 70 } });
        var match = new Movie { Code = "ACT-002" };
        match.MovieActors.Add(new MovieActor { Actor = new Actor { FirstName = "A3", CupSize = "E", HeightCm = 170, Bust = 85 } });
        await factory.AddRangeAsync(split, match, new Movie { Code = "ACT-003" });

        var filter = Attr(new ActorAttributeSelection { CupSizes = ["E"], Height = new IntRange(165, 175), Bust = new IntRange(80, 90) });

        Assert.Equal(1, await service.CountAsync(filter));
        Assert.Equal(["ACT-002"], Codes(await service.GetRangeAsync(filter, CodeAscending, 0, 10)));
    }

    [Fact]
    public async Task ActorCupSizeFilter_UsesTheCupInEffectOnTheReleaseDate()
    {
        // C regularly, E from 2022-01-01.
        using (var db = factory.CreateDbContext())
        {
            var actor = new Actor { FirstName = "Cup", CupSize = "C" };
            actor.CupSizePeriods.Add(new ActorCupSizePeriod { EffectiveFrom = new DateTime(2022, 1, 1), CupSize = "E" });
            foreach (var (code, released) in new[] { ("CUP-001", (DateTime?)new DateTime(2021, 12, 31)), ("CUP-002", new DateTime(2022, 1, 1)), ("CUP-003", null) })
            {
                var movie = new Movie { Code = code, MetaReleaseDate = released };
                movie.MovieActors.Add(new MovieActor { Actor = actor });
                db.Movies.Add(movie);
            }
            db.SaveChanges();
        }

        Assert.Equal(["CUP-001", "CUP-003"], Codes(await service.GetRangeAsync(Attr(new ActorAttributeSelection { CupSizes = ["C"] }), CodeAscending, 0, 10)));
        Assert.Equal(["CUP-002"], Codes(await service.GetRangeAsync(Attr(new ActorAttributeSelection { CupSizes = ["E"] }), CodeAscending, 0, 10)));
        Assert.Equal(1, await service.CountAsync(Attr(new ActorAttributeSelection { CupSizes = ["E"] })));
        Assert.Equal(["C", "E"], (await service.GetLibraryOptionsAsync()).ActorAttributes.CupSizes);
    }

    [Fact]
    public async Task ActorAgeFilter_UsesTheMoviesReleaseDate_AndTodayWithoutOne()
    {
        using (var db = factory.CreateDbContext())
        {
            var born = new DateTime(2000, 6, 15);
            var at21 = new Movie { Code = "AGE-001", MetaReleaseDate = new DateTime(2021, 6, 15) };
            var at20 = new Movie { Code = "AGE-002", MetaReleaseDate = new DateTime(2021, 6, 14) };
            var noRelease = new Movie { Code = "AGE-003" };
            var leap = new Movie { Code = "AGE-004", MetaReleaseDate = new DateTime(2021, 2, 28) };
            foreach (var (movie, name) in new[] { (at21, "g1"), (at20, "g2"), (noRelease, "g3") })
            {
                movie.MovieActors.Add(new MovieActor { Actor = new Actor { FirstName = name, BirthDate = born } });
            }
            leap.MovieActors.Add(new MovieActor { Actor = new Actor { FirstName = "g4", BirthDate = new DateTime(2000, 2, 29) } });
            db.Movies.AddRange(at21, at20, noRelease, leap);
            db.SaveChanges();
        }

        Assert.Equal(["AGE-001"], Codes(await service.GetRangeAsync(Attr(new ActorAttributeSelection { Age = new IntRange(21, 21) }), CodeAscending, 0, 10)));
        Assert.Equal(["AGE-002", "AGE-004"], Codes(await service.GetRangeAsync(Attr(new ActorAttributeSelection { Age = new IntRange(20, 20) }), CodeAscending, 0, 10)));
        // No release date: her age today is what counts.
        var todayAge = Javbuddy.Services.Actors.ActorPhysicalAttributesHelper.CalculateAge(new DateTime(2000, 6, 15), DateOnly.FromDateTime(DateTime.UtcNow))!.Value;
        Assert.Contains("AGE-003", Codes(await service.GetRangeAsync(Attr(new ActorAttributeSelection { Age = new IntRange(todayAge, todayAge) }), CodeAscending, 0, 10)));
        // Open-ended ranges work on either side.
        Assert.Equal(["AGE-001"], Codes(await service.GetRangeAsync(Attr(new ActorAttributeSelection { Age = new IntRange(21, null) }), CodeAscending, 0, 10)).Where(c => c != "AGE-003").ToList());
    }

    [Fact]
    public async Task ActorAgeFilter_MatchesCalculateAge_OnLeapDayReleasesAndBirthDatesWithATime()
    {
        // Released on Feb 29: an actress born 2003-03-01 is still 20 (her 21st birthday is tomorrow).
        var leapRelease = new Movie { Code = "EDGE-001", MetaReleaseDate = new DateTime(2024, 2, 29) };
        leapRelease.MovieActors.Add(new MovieActor { Actor = new Actor { FirstName = "e1", BirthDate = new DateTime(2003, 3, 1) } });
        // Birthday today, birth date stored with a time of day: already 30.
        var withTime = new Movie { Code = "EDGE-002", MetaReleaseDate = new DateTime(2021, 3, 12) };
        withTime.MovieActors.Add(new MovieActor { Actor = new Actor { FirstName = "e2", BirthDate = new DateTime(1991, 3, 12, 9, 30, 0) } });
        // Feb 29 birthday on a non-leap Feb 28: still 20; on Mar 1: 21.
        var leapBirth28 = new Movie { Code = "EDGE-003", MetaReleaseDate = new DateTime(2021, 2, 28) };
        leapBirth28.MovieActors.Add(new MovieActor { Actor = new Actor { FirstName = "e3", BirthDate = new DateTime(2000, 2, 29) } });
        var leapBirth01 = new Movie { Code = "EDGE-004", MetaReleaseDate = new DateTime(2021, 3, 1) };
        leapBirth01.MovieActors.Add(new MovieActor { Actor = new Actor { FirstName = "e4", BirthDate = new DateTime(2000, 2, 29) } });
        await factory.AddRangeAsync(leapRelease, withTime, leapBirth28, leapBirth01);

        async Task<List<string>> Match(int? min, int? max) => Codes(await service.GetRangeAsync(
            Attr(new ActorAttributeSelection { Age = new IntRange(min, max) }), CodeAscending, 0, 10));

        Assert.Equal(["EDGE-001", "EDGE-003"], await Match(20, 20));
        Assert.DoesNotContain("EDGE-001", await Match(21, null));
        Assert.Equal(["EDGE-002"], await Match(30, 30));
        Assert.Equal(["EDGE-004"], await Match(21, 21));
        foreach (var (code, born, released) in new[] { ("EDGE-001", new DateTime(2003, 3, 1), new DateTime(2024, 2, 29)), ("EDGE-002", new DateTime(1991, 3, 12, 9, 30, 0), new DateTime(2021, 3, 12)) })
        {
            var age = Javbuddy.Services.Actors.ActorPhysicalAttributesHelper.CalculateAge(born, DateOnly.FromDateTime(released))!.Value;
            Assert.Contains(code, await Match(age, age));   // the SQL form agrees with the age the app displays
        }
    }

    [Fact]
    public async Task ActorAttributeFilter_AgeAndMeasurements_NeedTheSameActress()
    {
        var movie = new Movie { Code = "MIX-001", MetaReleaseDate = new DateTime(2021, 6, 15) };
        movie.MovieActors.Add(new MovieActor { Actor = new Actor { FirstName = "M1", Bust = 95, BirthDate = new DateTime(1990, 1, 1) } }); // 31, bust 95
        movie.MovieActors.Add(new MovieActor { Actor = new Actor { FirstName = "M2", Bust = 80, BirthDate = new DateTime(2000, 6, 15) } }); // 21, bust 80
        await factory.AddAsync(movie);

        Assert.Equal(0, await service.CountAsync(Attr(new ActorAttributeSelection { Bust = new IntRange(90, null), Age = new IntRange(21, 21) })));
        Assert.Equal(1, await service.CountAsync(Attr(new ActorAttributeSelection { Bust = new IntRange(90, null), Age = new IntRange(31, 31) })));
    }

    [Fact]
    public async Task Summary_ActorAttributeOptions_AreLibraryWideFromLinkedActorsOnly()
    {
        var movie = new Movie { Code = "ACT-010" };
        movie.MovieActors.Add(new MovieActor { Actor = new Actor { FirstName = "B1", CupSize = "e", HeightCm = 150, Bust = 80 } });
        movie.MovieActors.Add(new MovieActor { Actor = new Actor { FirstName = "B2", CupSize = "DD", HeightCm = 172, Bust = 96 } });
        movie.MovieActors.Add(new MovieActor { Actor = new Actor { FirstName = "B3", CupSize = "C" } });
        await factory.AddRangeAsync(
            movie,
            new Actor { FirstName = "Unlinked", CupSize = "K", HeightCm = 199, Bust = 120 }); // no movie, so ignored

        var options = (await service.GetLibraryOptionsAsync()).ActorAttributes;

        Assert.Equal(["C", "E", "DD"], options.CupSizes);
        Assert.Equal(new RangeBounds(150, 172), options.Height);
        Assert.Equal(new RangeBounds(80, 96), options.Bust);
        Assert.Null(options.Waist);
    }

    [Fact]
    public async Task ActorCupSizeFilter_And_SummaryOptions_IgnoreWhitespaceAroundStoredValues()
    {
        var movie = new Movie { Code = "ACT-020" };
        movie.MovieActors.Add(new MovieActor { Actor = new Actor { FirstName = "C1", CupSize = " e " } });
        await factory.AddAsync(movie);

        Assert.Equal(1, await service.CountAsync(Attr(new ActorAttributeSelection { CupSizes = ["E"] })));
        Assert.Equal(["E"], (await service.GetLibraryOptionsAsync()).ActorAttributes.CupSizes);
    }

    [Fact]
    public async Task Summary_NoActorAttributes_OffersNothing()
    {
        var options = (await service.GetLibraryOptionsAsync()).ActorAttributes;

        Assert.Empty(options.CupSizes);
        Assert.Null(options.Height);
        Assert.Null(options.Age);
    }

    [Fact]
    public async Task StatusCounts_IgnoreStatusButHonorOtherFilters_LibraryOptionsStayLibraryWide()
    {
        await factory.AddRangeAsync(
            new Movie { Code = "ABC-001", Status = MovieStatus.Got, MetaStudio = "S1", MediaVideoCodec = "h264", LocalFileSizeBytes = 100, LocalRootPath = "/media/main" },
            new Movie { Code = "ABC-002", Status = MovieStatus.Missing, MetaStudio = "S1" },
            new Movie { Code = "ABC-003", Status = MovieStatus.Got, MetaStudio = "Moodyz", MediaVideoCodec = "hevc", LocalFileSizeBytes = 50, LocalRootPath = "/media/other" });

        var counts = await service.GetStatusCountsAsync(new MovieGridFilter(Status: MovieStatus.Got, Studios: ["S1"]));
        var summary = await service.GetLibraryOptionsAsync();

        Assert.Equal((2, 1, 1), (counts.TotalCount, counts.MissingCount, counts.GotCount));
        Assert.Equal(new MovieStatusCounts(0, 0, 0), await service.GetStatusCountsAsync(new MovieGridFilter(Text: "nothing matches this")));
        Assert.Equal(2, summary.FilesCount);
        Assert.Equal(150, summary.TotalFileSizeBytes);
        Assert.Equal(["/media/main", "/media/other"], summary.LibraryNames);
        Assert.Equal(["h264", "hevc"], summary.Codecs);
        Assert.Equal(["Moodyz", "S1"], summary.Studios);
    }

    [Fact]
    public async Task VrFormats_MatchTheExactFormats_AndFlatOnlyMoviesWithAVideo()
    {
        await factory.AddRangeAsync(
            new Movie { Code = "ABC-001", LocalFileSizeBytes = 1, VrType = VrFormat.ThreeDHsbs },
            new Movie { Code = "ABC-002", LocalFileSizeBytes = 1, VrType = VrFormat.Vr180Sbs },
            new Movie { Code = "ABC-003", LocalFileSizeBytes = 1, VrType = VrFormat.Vr180Sbs },
            new Movie { Code = "ABC-004", LocalFileSizeBytes = 1 },
            new Movie { Code = "ABC-005", Status = MovieStatus.Missing });

        Task<int> Count(params string[] formats) => service.CountAsync(new MovieGridFilter(VrFormats: formats));

        Assert.Equal(5, await Count());
        Assert.Equal(2, await Count(VrFormat.Vr180Sbs));
        Assert.Equal(0, await Count(VrFormat.Vr180));
        Assert.Equal(1, await Count(VrFormat.Flat));
        Assert.Equal(2, await Count(VrFormat.Flat, VrFormat.ThreeDHsbs));
        Assert.Equal([VrFormat.Vr180Sbs, VrFormat.ThreeDHsbs], (await service.GetLibraryOptionsAsync()).VrFormats);

        Assert.Equal(3, await service.CountAsync(new MovieGridFilter(Features: [MovieFeatureFilterOption.Vr])));
        Assert.Equal(4, await service.CountAsync(new MovieGridFilter(Features: [MovieFeatureFilterOption.Vr], VrFormats: [VrFormat.Flat])));

        // The DeoVR group editor's count.
        var playable = new Movie { Code = "ABC-006", Status = MovieStatus.Got, LocalFileSizeBytes = 1, VrType = VrFormat.Vr360Tb };
        playable.MovieFiles.Add(new MovieFile { FileName = "ABC-006.mp4", IsPrimary = true });
        await factory.AddAsync(playable);
        Assert.Equal(1, await service.CountWithFilesAsync(new MovieGridFilter(VrFormats: [VrFormat.Vr360Tb])));
        Assert.Equal(0, await service.CountWithFilesAsync(new MovieGridFilter(VrFormats: [VrFormat.Flat])));
    }

    [Fact]
    public async Task StatusCounts_CountEveryVersionOfTheMatchingMovies_WhateverTheStatusFilter()
    {
        var versions = new Movie { Code = "ABC-001", Status = MovieStatus.Got, MetaStudio = "S1", FileCount = 2, LocalFileSizeBytes = 5_000_000_000 };
        versions.MovieFiles.Add(new MovieFile { FileName = "ABC-001.mp4", IsPrimary = true, FileSizeBytes = 3_000_000_000 });
        versions.MovieFiles.Add(new MovieFile { FileName = "ABC-001-4k.mp4", FileSizeBytes = 2_000_000_000 });
        var single = new Movie { Code = "ABC-004", Status = MovieStatus.Got, MetaStudio = "S2", FileCount = 1, LocalFileSizeBytes = 50 };
        single.MovieFiles.Add(new MovieFile { FileName = "ABC-004.mp4", IsPrimary = true, FileSizeBytes = 50 });
        await factory.AddRangeAsync(
            versions,
            new Movie { Code = "ABC-002", Status = MovieStatus.Got, MetaStudio = "S1" },
            new Movie { Code = "ABC-003", Status = MovieStatus.Missing, MetaStudio = "S1" },
            single);

        Assert.Equal(new MovieStatusCounts(3, 1, 2, 2, 5_000_000_000), await service.GetStatusCountsAsync(new(Studios: ["S1"])));
        Assert.Equal(new MovieStatusCounts(3, 1, 2, 2, 5_000_000_000), await service.GetStatusCountsAsync(new(Status: MovieStatus.Missing, Studios: ["S1"])));

        // Without a filter, the same totals as the library's.
        var all = await service.GetStatusCountsAsync(new());
        var library = await service.GetLibraryOptionsAsync();
        Assert.Equal((3, 5_000_000_050), (all.FilesCount, all.TotalFileSizeBytes));
        Assert.Equal((library.FilesCount, library.TotalFileSizeBytes), (all.FilesCount, all.TotalFileSizeBytes));
    }

    [Fact]
    public async Task StatusCounts_CountAFileThatHasNoVersionRowYet()
    {
        await factory.AddAsync(new Movie { Code = "ABC-001", Status = MovieStatus.Got, LocalFileSizeBytes = 100 });

        Assert.Equal(new MovieStatusCounts(1, 0, 1, 1, 100), await service.GetStatusCountsAsync(new()));
    }

    [Fact]
    public async Task DownloadingCount_CountsMatchingMoviesWithAnActiveDownload_WhateverTheStatusFilter()
    {
        var twice = new Movie { Code = "ABC-001", Status = MovieStatus.Missing, MetaStudio = "S1" };
        var sorted = new Movie { Code = "ABC-002", Status = MovieStatus.Got, MetaStudio = "S1" };
        var other = new Movie { Code = "ABC-003", Status = MovieStatus.Got, MetaStudio = "S2" };
        await factory.AddRangeAsync(
            twice, sorted, other,
            new TorrentDownload { Movie = twice, MovieCode = "abc-001", Status = TorrentDownloadStatus.Downloading },
            new TorrentDownload { Movie = twice, MovieCode = "ABC-001", Status = TorrentDownloadStatus.Queued },
            new TorrentDownload { Movie = sorted, MovieCode = "ABC-002", Status = TorrentDownloadStatus.Seeding, SortedAt = DateTime.UtcNow },
            new TorrentDownload { Movie = other, MovieCode = "ABC-003", Status = TorrentDownloadStatus.Completed },
            // No movie in the library has this code.
            new TorrentDownload { Movie = other, MovieCode = "XYZ-999", Status = TorrentDownloadStatus.Downloading });

        Assert.Equal(2, await service.GetDownloadingCountAsync(new()));
        Assert.Equal(1, await service.GetDownloadingCountAsync(new(Studios: ["S1"])));
        Assert.Equal(1, await service.GetDownloadingCountAsync(new(Status: MovieStatus.Got, Studios: ["S1"])));
        Assert.Equal(0, await service.GetDownloadingCountAsync(new(Text: "nothing matches this")));
    }

    [Fact]
    public async Task Range_WindowsPartitionTheOrderedResultWithoutGapsOrDuplicates()
    {
        using (var db = factory.CreateDbContext())
        {
            for (var i = 1; i <= 25; i++)
            {
                db.Movies.Add(new Movie { Code = $"ABC-{i:000}", LocalFileSizeBytes = i % 4 == 0 ? null : i * 10 });
            }
            db.SaveChanges();
        }

        var sort = new MovieGridSort("size", Descending: true, RandomSeed: 1);
        var all = Codes(await service.GetRangeAsync(new MovieGridFilter(), sort, 0, 100));
        var windowed = new List<string>();
        for (var skip = 0; skip < 25; skip += 7)
        {
            windowed.AddRange(Codes(await service.GetRangeAsync(new MovieGridFilter(), sort, skip, 7)));
        }

        Assert.Equal(all, windowed);
        Assert.Equal("ABC-025", all[0]);
        // Sizeless movies sort last regardless of direction.
        Assert.All(all.TakeLast(6), code => Assert.Equal(0, int.Parse(code![4..]) % 4));
    }

    [Fact]
    public async Task RandomSort_IsAStableFullShuffleForOneSeed()
    {
        using (var db = factory.CreateDbContext())
        {
            for (var i = 1; i <= 30; i++)
            {
                db.Movies.Add(new Movie { Code = $"ABC-{i:000}" });
            }
            db.SaveChanges();
        }

        var sort = new MovieGridSort("random", Descending: false, RandomSeed: 123_456_789);
        var first = Codes(await service.GetRangeAsync(new MovieGridFilter(), sort, 0, 30));
        var paged = Codes(await service.GetRangeAsync(new MovieGridFilter(), sort, 0, 15))
            .Concat(Codes(await service.GetRangeAsync(new MovieGridFilter(), sort, 15, 15)))
            .ToList();

        Assert.Equal(first, paged);
        Assert.Equal(30, first.Distinct().Count());
    }

    [Fact]
    public async Task StatusSort_AscendingPutsMissingFirst()
    {
        await factory.AddRangeAsync(
            new Movie { Code = "ABC-001", Status = MovieStatus.Got },
            new Movie { Code = "ABC-002", Status = MovieStatus.Missing });

        var result = await service.GetRangeAsync(new MovieGridFilter(), new MovieGridSort("status", false, 1), 0, 10);

        Assert.Equal(["ABC-002", "ABC-001"], Codes(result));
    }

    // A crop rewrites the movie's cached poster, so its thumbnail URL must change with it.
    [Fact]
    public async Task GetRangeAsync_PosterVersionChangesWhenCachedPosterIsRewritten()
    {
        await factory.AddRangeAsync(
            new Movie { Code = "ABC-001", Status = MovieStatus.Got },
            new Movie { Code = "ABC-002", Status = MovieStatus.Got },
            new CachedImage { Code = "ABC-001", Role = "poster", Variant = "thumb", UpdatedAt = new DateTime(2026, 1, 1) },
            new CachedImage { Code = "ABC-002", Role = "poster", Variant = "thumb", UpdatedAt = new DateTime(2026, 1, 1) });

        var before = await service.GetRangeAsync(new MovieGridFilter(), CodeAscending, 0, 10);

        using (var db = factory.CreateDbContext())
        {
            db.CachedImages.Single(c => c.Code == "ABC-001").UpdatedAt = new DateTime(2026, 2, 1);
            db.SaveChanges();
        }

        var after = await service.GetRangeAsync(new MovieGridFilter(), CodeAscending, 0, 10);

        Assert.NotNull(before[0].PosterVersion);
        Assert.NotEqual(before[0].PosterVersion, after[0].PosterVersion);
        Assert.Equal(before[1].PosterVersion, after[1].PosterVersion);
    }

    [Fact]
    public async Task GenreFilter_MatchesWholeTagNamesIncludingCommas_AndRollsUpSubtags()
    {
        using (var db = factory.CreateDbContext())
        {
            var category = new Tag { Name = "Play" };
            var subtag = new Tag { Name = "Rough", ParentTag = category };
            var comma = new Tag { Name = "Nasty, hardcore" };
            var vrkm = new Tag { Name = "VRKM" };
            db.Tags.AddRange(category, subtag, comma, vrkm);
            AddMovie(db, "ABC-001", subtag);
            AddMovie(db, "ABC-002", comma);
            AddMovie(db, "ABC-003", vrkm);
            db.SaveChanges();
        }

        async Task<List<string>> Matching(params string[] genres) =>
            Codes(await service.GetRangeAsync(new MovieGridFilter(Genres: genres), CodeAscending, 0, 10));

        Assert.Equal(["ABC-001"], await Matching("Play"));
        Assert.Equal(["ABC-001"], await Matching("Play##Rough"));
        Assert.Equal(["ABC-001"], await Matching("Rough"));
        Assert.Equal(["ABC-002"], await Matching("Nasty, hardcore"));
        Assert.Empty(await Matching("Nasty"));
        Assert.Empty(await Matching("VR"));
        Assert.Equal(["ABC-002", "ABC-003"], await Matching("Nasty, hardcore", "VRKM"));
    }

    [Fact]
    public async Task GenreFilter_MatchAll_NeedsEverySelectedGenre()
    {
        using (var db = factory.CreateDbContext())
        {
            var category = new Tag { Name = "Play" };
            var subtag = new Tag { Name = "Rough", ParentTag = category };
            var drama = new Tag { Name = "Drama" };
            db.Tags.AddRange(category, subtag, drama);
            AddMovie(db, "ABC-001", subtag, drama);
            AddMovie(db, "ABC-002", subtag);
            AddMovie(db, "ABC-003", drama);
            db.SaveChanges();
        }

        var filter = new MovieGridFilter(Genres: ["Play", "Drama"], MatchAllGenres: true);
        Assert.Equal(["ABC-001"], Codes(await service.GetRangeAsync(filter, CodeAscending, 0, 10)));
        Assert.Equal(3, await service.CountAsync(filter with { MatchAllGenres = false }));
    }

    [Fact]
    public async Task GenreOptions_ComeFromLinkedTagsOnly_NotTheMetaGenresCache()
    {
        // MetaGenres is a display cache rebuilt from MovieTag links (TagNormalization); a row
        // carrying only the cache string has never been through normalization, so its values are
        // neither offered nor matched until library discovery links them.
        using (var db = factory.CreateDbContext())
        {
            var category = new Tag { Name = "Play" };
            var subtag = new Tag { Name = "Rough", ParentTag = category };
            var solo = new Tag { Name = "solo" };
            var unused = new Tag { Name = "Unused" };
            db.Tags.AddRange(category, subtag, solo, unused);
            AddMovie(db, "ABC-001", subtag, solo);
            AddMovie(db, "ABC-002", solo);
            db.Movies.Add(new Movie { Code = "ABC-003", MetaGenres = "Legacy" });
            db.SaveChanges();
        }

        var summary = await service.GetLibraryOptionsAsync();

        Assert.Equal(["Play", "Play##Rough", "solo"], summary.Genres);
        Assert.Equal(0, await service.CountAsync(new MovieGridFilter(Genres: ["Legacy"])));
    }

    [Fact]
    public async Task FeatureAndScanTypeFilters_Apply()
    {
        await factory.AddRangeAsync(
            new Movie { Code = "ABC-001", MediaScanType = " Progressive ", MediaHasSubtitleFile = true },
            new Movie { Code = "ABC-002", MediaScanType = "Interlaced", MediaSubtitleCount = 1 },
            new Movie { Code = "ABC-003", MediaScanType = "Progressive", MetaFetchedAt = DateTime.UtcNow },
            new Movie { Code = "ABC-004" });

        async Task<List<string>> Matching(MovieGridFilter filter) =>
            Codes(await service.GetRangeAsync(filter, CodeAscending, 0, 10));

        Assert.Equal(["ABC-001", "ABC-003"], await Matching(new(ScanTypes: [MovieScanTypeFilterOption.Progressive])));
        Assert.Equal(["ABC-002"], await Matching(new(ScanTypes: [MovieScanTypeFilterOption.Interlaced])));
        Assert.Equal(["ABC-001", "ABC-002"], await Matching(new(Features: [MovieFeatureFilterOption.HasSubtitles])));
        Assert.Equal(["ABC-003"], await Matching(new(Features: [MovieFeatureFilterOption.MissingCast])));
        Assert.Equal(["ABC-001"], await Matching(new(CodePrefix: "ABC", Features: [MovieFeatureFilterOption.HasSubtitles], ScanTypes: [MovieScanTypeFilterOption.Progressive])));
    }

    [Fact]
    public async Task NfoDriftFilter_MatchesAnySelectedKind_AndAndsWithOtherFilters()
    {
        await factory.AddRangeAsync(
            new Movie { Code = "ABC-001", NfoDriftKind = NfoDriftKind.JavbuddyChanged, IsFavorite = true },
            new Movie { Code = "ABC-002", NfoDriftKind = NfoDriftKind.ExternalEdit },
            new Movie { Code = "ABC-003", NfoDriftKind = NfoDriftKind.BothChanged, IsFavorite = true },
            new Movie { Code = "ABC-004", NfoDriftKind = NfoDriftKind.Unreadable },
            new Movie { Code = "ABC-005" });

        async Task<List<string>> Matching(MovieGridFilter filter) =>
            Codes(await service.GetRangeAsync(filter, CodeAscending, 0, 10));

        Assert.Equal(["ABC-001"], await Matching(new(NfoDriftKinds: [NfoDriftKind.JavbuddyChanged])));
        Assert.Equal(["ABC-004"], await Matching(new(NfoDriftKinds: [NfoDriftKind.Unreadable])));
        Assert.Equal(["ABC-001", "ABC-002"], await Matching(new(NfoDriftKinds: [NfoDriftKind.JavbuddyChanged, NfoDriftKind.ExternalEdit])));
        Assert.Equal(["ABC-001", "ABC-002", "ABC-003", "ABC-004"], await Matching(new(NfoDriftKinds: MovieFilterOptions.NfoDriftKinds)));
        Assert.Equal(["ABC-001", "ABC-003"], await Matching(new(
            Features: [MovieFeatureFilterOption.Favorites],
            NfoDriftKinds: [NfoDriftKind.JavbuddyChanged, NfoDriftKind.ExternalEdit, NfoDriftKind.BothChanged])));
    }

    [Fact]
    public async Task NfoDriftCountsAndMovieIds_FollowTheFilterAndKinds()
    {
        await factory.AddRangeAsync(
            new Movie { Code = "ABC-001", NfoDriftKind = NfoDriftKind.JavbuddyChanged, IsFavorite = true },
            new Movie { Code = "ABC-002", NfoDriftKind = NfoDriftKind.JavbuddyChanged },
            new Movie { Code = "ABC-003", NfoDriftKind = NfoDriftKind.ExternalEdit, IsFavorite = true },
            new Movie { Code = "ABC-004", NfoDriftKind = NfoDriftKind.BothChanged, IsFavorite = true },
            new Movie { Code = "ABC-005", IsFavorite = true });
        var favoritesWithDrift = new MovieGridFilter(Features: [MovieFeatureFilterOption.Favorites], NfoDriftKinds: MovieFilterOptions.NfoDriftKinds);

        var counts = await service.GetNfoDriftCountsAsync(favoritesWithDrift);
        var ids = await service.GetNfoDriftMovieIdsAsync(favoritesWithDrift, [NfoDriftKind.JavbuddyChanged, NfoDriftKind.BothChanged]);

        Assert.Equal(1, counts[NfoDriftKind.JavbuddyChanged]);
        Assert.Equal(1, counts[NfoDriftKind.ExternalEdit]);
        Assert.Equal(1, counts[NfoDriftKind.BothChanged]);
        Assert.False(counts.ContainsKey(NfoDriftKind.None));
        using var verify = factory.CreateDbContext();
        Assert.Equal(
            verify.Movies.Where(m => m.Code == "ABC-001" || m.Code == "ABC-004").Select(m => m.Id).OrderBy(i => i),
            ids.Order());
    }

    [Fact]
    public async Task DownloadingCodes_IncludeOnlyActiveOrCompletedTorrents()
    {
        var movie = new Movie { Code = "ABC-001" };
        await factory.AddRangeAsync(
            movie,
            new TorrentDownload { Movie = movie, MovieCode = "ABC-001", Status = TorrentDownloadStatus.Downloading },
            new TorrentDownload { Movie = movie, MovieCode = "ABC-002", Status = TorrentDownloadStatus.Completed },
            new TorrentDownload { Movie = movie, MovieCode = "ABC-003", Status = TorrentDownloadStatus.Removed });

        var codes = await service.GetDownloadingCodesAsync();

        Assert.True(codes.SetEquals(["ABC-001", "ABC-002"]));
        Assert.Contains("abc-001", codes);
    }

    [Fact]
    public async Task DownloadingCodes_ExcludeRemovedFromClientAndSortedTorrents()
    {
        var movie = new Movie { Code = "ABC-001" };
        await factory.AddRangeAsync(
            movie,
            new TorrentDownload { Movie = movie, MovieCode = "ABC-001", Status = TorrentDownloadStatus.Downloading },
            new TorrentDownload { Movie = movie, MovieCode = "ABC-002", Status = TorrentDownloadStatus.Downloading, RemovedFromClientAt = DateTime.UtcNow },
            new TorrentDownload { Movie = movie, MovieCode = "ABC-003", Status = TorrentDownloadStatus.Seeding, SortedAt = DateTime.UtcNow });

        var codes = await service.GetDownloadingCodesAsync();

        Assert.True(codes.SetEquals(["ABC-001"]));
    }

    private static void AddMovie(AppDbContext db, string code, params Tag[] tags)
    {
        var movie = new Movie { Code = code, MetaGenres = string.Join(", ", tags.Select(t => t.Name)) };
        db.Movies.Add(movie);
        foreach (var tag in tags)
        {
            db.MovieTags.Add(new MovieTag { Movie = movie, Tag = tag });
        }
    }

    private static List<string> Codes(IEnumerable<Movie> movies) => movies.Select(m => m.Code).ToList();

    [Fact]
    public async Task GetMissingPageAsync_ReturnsOnlyMissingMovies_WithJustTheColumnsThePageAndTheGrabNeed()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddRangeAsync(
            new Movie { Code = "MIS-001", Status = MovieStatus.Missing, MetaTitle = "Title", MetaStudio = "S1", MetaReleaseDate = new DateTime(2026, 1, 2), MetaFetchedAt = new DateTime(2026, 2, 3), MetaDescription = "long description", MetaActresses = "A B" },
            new Movie { Code = "MIS-002", Status = MovieStatus.Missing },
            new Movie { Code = "GOT-001", Status = MovieStatus.Got });

        var page = await TestServices.MovieGridQueryService(factory).GetMissingPageAsync(sortDescending: true, skip: 0, take: 10);
        var missing = page.Movies;

        Assert.Equal(2, page.TotalCount);
        Assert.Equal(["MIS-001", "MIS-002"], missing.Select(m => m.Code).Order());
        var first = missing.Single(m => m.Code == "MIS-001");
        Assert.NotEqual(0, first.Id);
        Assert.Equal("Title", first.DisplayName);
        Assert.Equal("S1", first.MetaStudio);
        Assert.Equal(new DateTime(2026, 1, 2), first.MetaReleaseDate);
        Assert.NotNull(first.MetaFetchedAt);
        Assert.Null(first.MetaDescription);
        Assert.Null(first.MetaActresses);
        Assert.Null(missing.Single(m => m.Code == "MIS-002").MetaFetchedAt);
    }

    [Theory]
    [InlineData(true, new[] { "NEW-001", "MID-001", "MID-002", "OLD-001", "NOD-001" })]
    [InlineData(false, new[] { "NOD-001", "OLD-001", "MID-001", "MID-002", "NEW-001" })]
    public async Task GetMissingPageAsync_SortsByReleaseDate_UndatedOldest_TiesInInsertOrder(bool descending, string[] expected)
    {
        using var factory = new TestDbContextFactory();
        await factory.AddRangeAsync(
            new Movie { Code = "MID-001", Status = MovieStatus.Missing, MetaReleaseDate = new DateTime(2022, 1, 1) },
            new Movie { Code = "NOD-001", Status = MovieStatus.Missing },
            new Movie { Code = "NEW-001", Status = MovieStatus.Missing, MetaReleaseDate = new DateTime(2024, 1, 1) },
            new Movie { Code = "MID-002", Status = MovieStatus.Missing, MetaReleaseDate = new DateTime(2022, 1, 1) },
            new Movie { Code = "OLD-001", Status = MovieStatus.Missing, MetaReleaseDate = new DateTime(2019, 1, 1) });

        var page = await TestServices.MovieGridQueryService(factory).GetMissingPageAsync(descending, skip: 0, take: 10);

        Assert.Equal(expected, page.Movies.Select(m => m.Code));
    }

    [Fact]
    public async Task GetMissingPageAsync_ReturnsJustTheWindow_WithTheFullTotal()
    {
        using var factory = new TestDbContextFactory();
        await using (var db = await factory.CreateDbContextAsync())
        {
            for (var i = 1; i <= 10; i++)
            {
                db.Movies.Add(new Movie { Code = $"MIS-{i:000}", Status = MovieStatus.Missing, MetaReleaseDate = new DateTime(2000 + i, 1, 1) });
            }
            db.Movies.Add(new Movie { Code = "GOT-001", Status = MovieStatus.Got });
            await db.SaveChangesAsync();
        }

        var page = await TestServices.MovieGridQueryService(factory).GetMissingPageAsync(sortDescending: false, skip: 3, take: 4);

        Assert.Equal(10, page.TotalCount);
        Assert.Equal(["MIS-004", "MIS-005", "MIS-006", "MIS-007"], page.Movies.Select(m => m.Code));
    }

    [Fact]
    public async Task ActorIds_MatchMoviesWithAnySelectedActor()
    {
        var actor1 = new Actor { FirstName = "A1" };
        var actor2 = new Actor { FirstName = "A2" };
        var both = new Movie { Code = "ABC-001", Status = MovieStatus.Got };
        var one = new Movie { Code = "ABC-002", Status = MovieStatus.Got };
        both.MovieActors.Add(new MovieActor { Actor = actor1 });
        both.MovieActors.Add(new MovieActor { Actor = actor2 });
        one.MovieActors.Add(new MovieActor { Actor = actor2 });
        await factory.AddRangeAsync(both, one, new Movie { Code = "ABC-003", Status = MovieStatus.Got });
        var (a1, a2) = (actor1.Id, actor2.Id);

        Assert.Equal(["ABC-001"], (await service.GetRangeAsync(new MovieGridFilter(ActorIds: [a1]), CodeAscending, 0, 10)).Select(m => m.Code));
        Assert.Equal(["ABC-001", "ABC-002"], (await service.GetRangeAsync(new MovieGridFilter(ActorIds: [a1, a2]), CodeAscending, 0, 10)).Select(m => m.Code));
        Assert.Equal(3, await service.CountAsync(new MovieGridFilter(ActorIds: [])));
    }

    [Fact]
    public async Task ActorIds_CombineWithOtherFilters_AndCountAMovieOnceHoweverManyOfThemAreInIt()
    {
        int a1, a2, a3, placeholder, unlinked;
        using (var db = factory.CreateDbContext())
        {
            Actor[] actors = [new() { FirstName = "A1" }, new() { FirstName = "A2" }, new() { FirstName = "A3" }, new() { FirstName = "Unknown" }, new() { FirstName = "Unlinked" }];
            Movie Add(string code, MovieStatus status, params Actor[] cast)
            {
                var movie = new Movie { Code = code, Status = status, MetaStudio = "S1" };
                foreach (var actor in cast) movie.MovieActors.Add(new MovieActor { Actor = actor });
                db.Movies.Add(movie);
                return movie;
            }
            Add("ABC-001", MovieStatus.Got, actors[0], actors[1]);
            Add("ABC-002", MovieStatus.Missing, actors[1]);
            Add("ABC-003", MovieStatus.Got, actors[1], actors[2]);
            var withPlaceholder = Add("ABC-004", MovieStatus.Missing, actors[3]);
            Add("ABC-005", MovieStatus.Got);
            db.Actors.Add(actors[4]);
            db.SaveChanges();
            actors[3].PlaceholderMovieId = withPlaceholder.Id;
            db.SaveChanges();
            (a1, a2, a3, placeholder, unlinked) = (actors[0].Id, actors[1].Id, actors[2].Id, actors[3].Id, actors[4].Id);
        }

        async Task<IEnumerable<string?>> Codes(MovieGridFilter filter) => (await service.GetRangeAsync(filter, CodeAscending, 0, 10)).Select(m => m.Code);

        Assert.Equal(["ABC-001", "ABC-002", "ABC-003"], await Codes(new(ActorIds: [a1, a2, a3])));
        Assert.Equal(new MovieStatusCounts(3, 1, 2), await service.GetStatusCountsAsync(new(ActorIds: [a1, a2, a3])));
        Assert.Equal(["ABC-001", "ABC-003"], await Codes(new(Status: MovieStatus.Got, ActorIds: [a2], Studios: ["S1"])));
        Assert.Equal(["ABC-001", "ABC-002"], await Codes(new(ActorIds: [a1, a2], ExcludedActorIds: [a3])));
        Assert.Equal(["ABC-004"], await Codes(new(ActorIds: [placeholder, unlinked])));
        Assert.Empty(await Codes(new(ActorIds: [unlinked])));
        Assert.Equal(new MovieStatusCounts(0, 0, 0), await service.GetStatusCountsAsync(new(ActorIds: [unlinked])));
    }

    [Fact]
    public async Task GetWithFilesAsync_ListsOnlyGotMoviesWithAFile_AndOffersOnlyTheirActors()
    {
        using (var db = factory.CreateDbContext())
        {
            var got = new Movie { Code = "ABC-001", Status = MovieStatus.Got };
            var missingWithFile = new Movie { Code = "ABC-002", Status = MovieStatus.Missing };
            var gotWithoutFile = new Movie { Code = "ABC-003", Status = MovieStatus.Got };
            got.MovieActors.Add(new MovieActor { Actor = new Actor { FirstName = "Zed" } });
            got.MovieActors.Add(new MovieActor { Actor = new Actor { FirstName = "Amy" } });
            missingWithFile.MovieActors.Add(new MovieActor { Actor = new Actor { FirstName = "Missy" } });
            gotWithoutFile.MovieActors.Add(new MovieActor { Actor = new Actor { FirstName = "Nofile" } });
            db.Movies.AddRange(got, missingWithFile, gotWithoutFile);
            db.SaveChanges();
            db.MovieFiles.AddRange(
                new MovieFile { MovieId = got.Id, FileName = "ABC-001.mp4" },
                new MovieFile { MovieId = missingWithFile.Id, FileName = "ABC-002.mp4" });
            db.SaveChanges();
        }

        Assert.Equal(["ABC-001"], (await service.GetWithFilesAsync(new MovieGridFilter(), CodeAscending)).Select(m => m.Code));
        Assert.Empty(await service.GetWithFilesAsync(new MovieGridFilter(Status: MovieStatus.Missing), CodeAscending));
        Assert.Equal(["Amy", "Zed"], (await service.GetActorOptionsWithFilesAsync()).Select(a => a.Name));
        Assert.Equal(1, await service.CountWithFilesAsync(new MovieGridFilter()));
        Assert.Equal(0, await service.CountWithFilesAsync(new MovieGridFilter(Status: MovieStatus.Missing)));
        Assert.Equal(0, await service.CountWithFilesAsync(new MovieGridFilter(Text: "ABC-003")));
    }

    [Fact]
    public async Task GetActorOptionsAsync_MatchesTheSummaryActors()
    {
        var movie = new Movie { Code = "ABC-001", Status = MovieStatus.Missing };
        movie.MovieActors.Add(new MovieActor { Actor = new Actor { FirstName = "Zed" } });
        movie.MovieActors.Add(new MovieActor { Actor = new Actor { FirstName = "Amy" } });
        await factory.AddRangeAsync(movie, new Actor { FirstName = "Unlinked" });

        var options = await service.GetActorOptionsAsync();

        Assert.Equal(["Amy", "Zed"], options.Select(a => a.Name));
        Assert.Equal((await service.GetLibraryOptionsAsync()).Actors, options);
    }

    [Fact]
    public async Task GetStudioAndGenreOptionsAsync_MatchTheSummaryLists()
    {
        using (var db = factory.CreateDbContext())
        {
            db.Movies.AddRange(
                new Movie { Code = "ABC-001", MetaStudio = "S1" },
                new Movie { Code = "ABC-002", MetaStudio = "Moodyz" },
                new Movie { Code = "ABC-003", MetaStudio = "S1" },
                new Movie { Code = "ABC-004", MetaStudio = "" });
            AddMovie(db, "TAG-001", new Tag { Name = "Drama" }, new Tag { Name = "Cosplay" });
            AddMovie(db, "TAG-002", new Tag { Name = "Blonde", IsActorTag = true });
            db.SaveChanges();
        }

        var summary = await service.GetLibraryOptionsAsync();
        var studios = await service.GetStudioOptionsAsync();
        var genres = await service.GetGenreOptionsAsync();

        Assert.Equal(["Moodyz", "S1"], studios);
        Assert.Equal(summary.Studios, studios);
        Assert.Equal(["Cosplay", "Drama"], genres);
        Assert.Equal(summary.Genres, genres);
    }

    [Fact]
    public async Task Summary_OffersEveryActorLinkedToAMovie_ByName()
    {
        var movie = new Movie { Code = "ABC-001", Status = MovieStatus.Missing };
        movie.MovieActors.Add(new MovieActor { Actor = new Actor { FirstName = "Zed" } });
        movie.MovieActors.Add(new MovieActor { Actor = new Actor { FirstName = "Amy" } });
        await factory.AddRangeAsync(movie, new Actor { FirstName = "Unlinked" });

        var summary = await service.GetLibraryOptionsAsync();

        Assert.Equal(["Amy", "Zed"], summary.Actors.Select(a => a.Name));
    }

    [Fact]
    public async Task GenreOptions_LeaveOutActorTags_WhichHaveTheirOwnFilter()
    {
        using (var db = factory.CreateDbContext())
        {
            var cosplay = new Tag { Name = "Cosplay" };
            var blonde = new Tag { Name = "Blonde", IsActorTag = true };
            var movie = new Movie { Code = "GEN-001" };
            db.AddRange(cosplay, blonde, movie);
            db.SaveChanges();
            db.MovieTags.AddRange(new MovieTag { MovieId = movie.Id, TagId = cosplay.Id, IsExplicit = true }, new MovieTag { MovieId = movie.Id, TagId = blonde.Id, FromClips = true });
            db.SaveChanges();
        }

        var summary = await service.GetLibraryOptionsAsync();

        Assert.Equal(["Cosplay"], summary.Genres);
    }

    [Fact]
    public async Task ActorTagFilter_MatchAll_NeedsEverySelectedActorTag()
    {
        int blondeId, slimId;
        using (var db = factory.CreateDbContext())
        {
            var blonde = new Tag { Name = "Blonde", IsActorTag = true };
            var slim = new Tag { Name = "Slim", IsActorTag = true };
            var both = new Movie { Code = "ACT-001" };
            var onlyBlonde = new Movie { Code = "ACT-002" };
            var split = new Movie { Code = "ACT-003" };
            db.AddRange(blonde, slim, both, onlyBlonde, split);
            var a1 = new Actor { FirstName = "A1" };
            var a2 = new Actor { FirstName = "A2" };
            db.AddRange(a1, a2);
            db.SaveChanges();
            foreach (var (movie, actor) in new[] { (both, a1), (onlyBlonde, a1), (split, a1), (split, a2) })
            {
                db.MovieActors.Add(new MovieActor { MovieId = movie.Id, ActorId = actor.Id });
            }
            db.SaveChanges();
            db.MovieActorTags.AddRange(
                new MovieActorTag { MovieId = both.Id, ActorId = a1.Id, TagId = blonde.Id },
                new MovieActorTag { MovieId = both.Id, ActorId = a1.Id, TagId = slim.Id },
                new MovieActorTag { MovieId = onlyBlonde.Id, ActorId = a1.Id, TagId = blonde.Id },
                new MovieActorTag { MovieId = split.Id, ActorId = a1.Id, TagId = blonde.Id },
                new MovieActorTag { MovieId = split.Id, ActorId = a2.Id, TagId = slim.Id });
            db.SaveChanges();
            (blondeId, slimId) = (blonde.Id, slim.Id);
        }

        var any = new MovieGridFilter(ActorTagIds: [blondeId, slimId]);
        Assert.Equal(["ACT-001", "ACT-002", "ACT-003"], Codes(await service.GetRangeAsync(any, CodeAscending, 0, 10)));
        // One actor must have every tag: ACT-003 has each, but on different actors.
        Assert.Equal(["ACT-001"], Codes(await service.GetRangeAsync(any with { MatchAllActorTags = true }, CodeAscending, 0, 10)));
    }
    private static DateTime Utc(int year, int month = 1, int day = 1) => new(year, month, day, 0, 0, 0, DateTimeKind.Utc);

    private async Task<List<string>> FilteredCodes(MovieGridFilter filter) => Codes(await service.GetRangeAsync(filter, CodeAscending, 0, 100));

    [Fact]
    public async Task RangeFilters_MatchWholeUnits_AndLeaveOutMoviesWithoutTheValue()
    {
        const long gb = MovieRangeOptions.BytesPerGb;
        await factory.AddRangeAsync(
            new Movie { Code = "RNG-001", MetaReleaseDate = Utc(2019, 12, 31), MetaRuntimeMinutes = 90, MediaVideoBitRateKbps = 4999, LocalFileSizeBytes = 2 * gb - 1 },
            new Movie { Code = "RNG-002", MetaReleaseDate = Utc(2020, 1, 1), MetaRuntimeMinutes = 120, MediaVideoBitRateKbps = 5000, LocalFileSizeBytes = 2 * gb },
            new Movie { Code = "RNG-003", MetaReleaseDate = Utc(2021, 12, 31), MetaRuntimeMinutes = 240, MediaOverallBitRateKbps = 5999, LocalFileSizeBytes = 3 * gb - 1 },
            new Movie { Code = "RNG-004" });

        static MovieGridFilter R(MovieRangeSelection r) => new(Ranges: r);
        Assert.Equal(["RNG-002", "RNG-003"], await FilteredCodes(R(new() { ReleaseYear = new(2020, 2021) })));
        Assert.Equal(["RNG-001"], await FilteredCodes(R(new() { ReleaseYear = new(null, 2019) })));
        Assert.Equal(["RNG-001", "RNG-002"], await FilteredCodes(R(new() { RuntimeMinutes = new(null, 120) })));
        // 5 Mbps is 5000–5999 kbps; the overall bitrate stands in for a missing video one.
        Assert.Equal(["RNG-002", "RNG-003"], await FilteredCodes(R(new() { BitrateMbps = new(5, 5) })));
        Assert.Equal(["RNG-002", "RNG-003"], await FilteredCodes(R(new() { FileSizeGb = new(2, null) })));
        Assert.Equal(["RNG-001"], await FilteredCodes(R(new() { FileSizeGb = new(null, 1) })));
    }

    [Fact]
    public async Task CastSizeAndCastFeatures_UseTheLinkedActors()
    {
        var fav = new Actor { FirstName = "Fav", IsFavorite = true };
        var retired = new Actor { FirstName = "Ret", IsRetired = true };
        var other = new Actor { FirstName = "Other" };
        var solo = new Movie { Code = "CST-001" };
        solo.MovieActors.Add(new MovieActor { Actor = fav });
        var duo = new Movie { Code = "CST-002" };
        duo.MovieActors.Add(new MovieActor { Actor = retired });
        duo.MovieActors.Add(new MovieActor { Actor = other });
        await factory.AddRangeAsync(solo, duo, new Movie { Code = "CST-003", UnmatchedActorNames = "Somebody", HasUnmatchedActors = true });

        Assert.Equal(["CST-001"], await FilteredCodes(new(Ranges: new() { CastSize = new(1, 1) })));
        Assert.Equal(["CST-003"], await FilteredCodes(new(Ranges: new() { CastSize = new(null, 0) })));
        Assert.Equal(["CST-001"], await FilteredCodes(new(Features: [MovieFeatureFilterOption.HasFavoriteActor])));
        Assert.Equal(["CST-002"], await FilteredCodes(new(Features: [MovieFeatureFilterOption.HasRetiredActor])));
    }

    [Fact]
    public async Task HasUnidentifiedActorFeature_FindsMoviesWithAnUnidentifiedPerformer_InTheDatabase()
    {
        using (var db = factory.CreateDbContext())
        {
            var with = db.Movies.Add(new Movie { Code = "UID-001" }).Entity;
            db.Movies.Add(new Movie { Code = "UID-002" });
            db.SaveChanges();
            db.MovieActors.Add(new MovieActor { MovieId = with.Id, Actor = new Actor { FirstName = "Unidentified 1", LastName = "UID-001", PlaceholderMovieId = with.Id } });
            db.SaveChanges();
        }

        Assert.Equal(["UID-001"], await FilteredCodes(new(Features: [MovieFeatureFilterOption.HasUnidentifiedActor])));
    }

    [Fact]
    public async Task HasTrickplayFeature_FindsMoviesWithAWholeFileSet_InTheDatabase()
    {
        await factory.AddRangeAsync(
            new Movie { Code = "tp-001" },
            new Movie { Code = "TP-002" },
            new Movie { Code = "TP-003" },
            new Movie { Code = "TP/004" },
            new Movie { Code = "TP\\005" },
            new TrickplaySet { CodeFolder = TrickplayStore.CodeFolder("tp-001"), Identity = "a" },
            new TrickplaySet { CodeFolder = TrickplayStore.CodeFolder("TP/004"), Identity = "c" },
            new TrickplaySet { CodeFolder = TrickplayStore.CodeFolder("TP\\005"), Identity = "d" },
            new TrickplaySet { CodeFolder = "TP-003", Identity = "b", SourceIdentity = "a" });

        Assert.Equal(["TP/004", "TP\\005", "tp-001"], (await FilteredCodes(new(Features: [MovieFeatureFilterOption.HasTrickplay]))).Order(StringComparer.Ordinal).ToList());
    }

    [Fact]
    public async Task CleanupFeatures_FindBlacklistedAndStillSnoozedMovies_AloneAndCombined()
    {
        var now = DateTime.UtcNow;
        await factory.AddRangeAsync(
            new Movie { Code = "CLN-001", CleanupBlacklisted = true, IsFavorite = true },
            new Movie { Code = "CLN-002", CleanupSnoozedUntil = now.AddDays(30), IsFavorite = true },
            new Movie { Code = "CLN-003", CleanupSnoozedUntil = now.AddMinutes(-1), IsFavorite = true },
            new Movie { Code = "CLN-004", CleanupBlacklisted = true, CleanupSnoozedUntil = now.AddDays(30) },
            new Movie { Code = "CLN-005" });

        Assert.Equal(["CLN-001", "CLN-004"], (await FilteredCodes(new(Features: [MovieFeatureFilterOption.BlacklistedFromCleanup]))).Order());
        Assert.Equal(["CLN-002", "CLN-004"], (await FilteredCodes(new(Features: [MovieFeatureFilterOption.SnoozedInCleanup]))).Order());
        Assert.Equal(["CLN-004"], await FilteredCodes(new(Features: [MovieFeatureFilterOption.BlacklistedFromCleanup, MovieFeatureFilterOption.SnoozedInCleanup])));
        Assert.Equal(["CLN-002"], await FilteredCodes(new(Features: [MovieFeatureFilterOption.SnoozedInCleanup, MovieFeatureFilterOption.Favorites])));
    }

    [Fact]
    public async Task RangeFilters_AtTheLimitsOfTheirTypes_StillFilterRight()
    {
        await factory.AddRangeAsync(
            new Movie { Code = "LIM-001", MetaReleaseDate = Utc(2020, 6, 1), MediaVideoBitRateKbps = 5500, LocalFileSizeBytes = 100 },
            new Movie { Code = "LIM-002" });

        Task<List<string>> Matching(MovieRangeSelection ranges) => FilteredCodes(new(Ranges: ranges));

        Assert.Equal(["LIM-001"], await Matching(new() { ReleaseYear = new(1, 9999) }));
        Assert.Equal(["LIM-001"], await Matching(new() { ReleaseYear = new(null, 9999) }));
        Assert.Empty(await Matching(new() { ReleaseYear = new(9999, null) }));
        Assert.Empty(await Matching(new() { ReleaseYear = new(null, 1) }));
        Assert.Equal(["LIM-001"], await Matching(new() { BitrateMbps = new(0, int.MaxValue) }));
        Assert.Empty(await Matching(new() { BitrateMbps = new(4294968, null) }));
        Assert.Equal(["LIM-001"], await Matching(new() { FileSizeGb = new(0, int.MaxValue) }));
        Assert.Empty(await Matching(new() { FileSizeGb = new(int.MaxValue, null) }));
    }

    [Fact]
    public async Task Summary_RangeOptions_SpanTheLibrary_AndSkipRangesWithNothingToSlide()
    {
        var movie = new Movie { Code = "OPT-001", MetaReleaseDate = Utc(2018, 6, 1), MetaRuntimeMinutes = 60, MediaVideoBitRateKbps = 1500, LocalFileSizeBytes = MovieRangeOptions.BytesPerGb };
        movie.MovieActors.Add(new MovieActor { Actor = new Actor { FirstName = "A" } });
        movie.MovieActors.Add(new MovieActor { Actor = new Actor { FirstName = "B" } });
        await factory.AddRangeAsync(movie,
            new Movie { Code = "OPT-002", MetaReleaseDate = Utc(2023, 1, 1), MetaRuntimeMinutes = 150, MediaOverallBitRateKbps = 25_400, LocalFileSizeBytes = MovieRangeOptions.BytesPerGb + 5 });

        var ranges = (await service.GetLibraryOptionsAsync()).Ranges;

        Assert.Equal(new RangeBounds(2018, 2023), ranges.ReleaseYear);
        Assert.Equal(new RangeBounds(60, 150), ranges.RuntimeMinutes);
        Assert.Equal(new RangeBounds(1, 25), ranges.BitrateMbps);
        // Both files are 1 GiB and something, so there's nothing to slide.
        Assert.Null(ranges.FileSizeGb);
        Assert.Equal(new RangeBounds(0, 2), ranges.CastSize);
    }

    [Fact]
    public async Task ContentTypes_KeepMoviesOfAnySelectedType_InSql()
    {
        using (var db = factory.CreateDbContext())
        {
            AddMovie(db, "CT-001");
            AddMovie(db, "CT-002");
            AddMovie(db, "CT-003");
            db.SaveChanges();
            var movies = db.Movies.ToDictionary(m => m.Code);
            movies["CT-002"].ContentType = MovieContentType.Uncensored;
            movies["CT-003"].ContentType = MovieContentType.Decensored;
            db.SaveChanges();
        }

        Assert.Equal(["CT-002"], await FilteredCodes(new(ContentTypes: [MovieContentType.Uncensored])));
        Assert.Equal(["CT-002", "CT-003"], await FilteredCodes(new(ContentTypes: [MovieContentType.Uncensored, MovieContentType.Decensored])));
        Assert.Equal(["CT-001"], await FilteredCodes(new(ContentTypes: [MovieContentType.Censored])));
        Assert.Equal(["CT-001", "CT-002", "CT-003"], await FilteredCodes(new()));
        Assert.Equal(["CT-001", "CT-003"], await FilteredCodes(new(ExcludedContentTypes: [MovieContentType.Uncensored])));
    }

    [Fact]
    public async Task ExcludedStudiosGenresAndActors_DropMatchingMovies_AndCombineWithIncludes()
    {
        int a1Id;
        using (var db = factory.CreateDbContext())
        {
            var play = new Tag { Name = "Play" };
            var rough = new Tag { Name = "Rough", ParentTag = play };
            var drama = new Tag { Name = "Drama" };
            var a1 = new Actor { FirstName = "A1" };
            AddMovie(db, "EXC-001", rough, drama);
            AddMovie(db, "EXC-002", drama);
            AddMovie(db, "EXC-003");
            db.SaveChanges();
            var movies = db.Movies.ToDictionary(m => m.Code);
            movies["EXC-001"].MetaStudio = "S1";
            movies["EXC-002"].MetaStudio = "Moodyz";
            movies["EXC-002"].MovieActors.Add(new MovieActor { Actor = a1 });
            db.SaveChanges();
            a1Id = a1.Id;
        }

        // A parent excludes its subtags; a movie without the studio stays.
        Assert.Equal(["EXC-002", "EXC-003"], await FilteredCodes(new(ExcludedGenres: ["Play"])));
        Assert.Equal(["EXC-002", "EXC-003"], await FilteredCodes(new(ExcludedStudios: ["S1"])));
        Assert.Equal(["EXC-001", "EXC-003"], await FilteredCodes(new(ExcludedActorIds: [a1Id])));
        Assert.Equal(["EXC-002"], await FilteredCodes(new(Genres: ["Drama"], ExcludedGenres: ["Play##Rough"])));
    }

    [Fact]
    public async Task ExcludedActorTags_DropMoviesWhereAnActorHasOne()
    {
        int blondeId;
        using (var db = factory.CreateDbContext())
        {
            var blonde = new Tag { Name = "Blonde", IsActorTag = true };
            var tagged = new Movie { Code = "EAT-001" };
            var untagged = new Movie { Code = "EAT-002" };
            var actor = new Actor { FirstName = "A1" };
            db.AddRange(blonde, tagged, untagged, actor);
            db.SaveChanges();
            db.MovieActors.AddRange(new MovieActor { MovieId = tagged.Id, ActorId = actor.Id }, new MovieActor { MovieId = untagged.Id, ActorId = actor.Id });
            db.SaveChanges();
            db.MovieActorTags.Add(new MovieActorTag { MovieId = tagged.Id, ActorId = actor.Id, TagId = blonde.Id });
            db.SaveChanges();
            blondeId = blonde.Id;
        }

        Assert.Equal(["EAT-002"], await FilteredCodes(new(ExcludedActorTagIds: [blondeId])));
    }

    [Theory]
    [InlineData("code", false, new[] { "ABC-2", "ABC-10", "ABC-100", "SSIS-1", "ZZZ" })]
    [InlineData("code", true, new[] { "ZZZ", "SSIS-1", "ABC-100", "ABC-10", "ABC-2" })]
    public async Task CodeSort_IsNatural_ByPrefixThenNumber(string field, bool descending, string[] expected)
    {
        using (var db = factory.CreateDbContext())
        {
            foreach (var code in new[] { "ABC-10", "SSIS-1", "ABC-2", "ZZZ", "ABC-100" }) db.Movies.Add(new Movie { Code = code });
            db.SaveChanges();
        }

        Assert.Equal(expected, Codes(await service.GetRangeAsync(new MovieGridFilter(), new MovieGridSort(field, descending, 1), 0, 10)));
    }

    [Theory]
    [InlineData(false, new[] { "ABC-2", "abc-10", "Abd-1", "ZZZ-1" })]
    [InlineData(true, new[] { "ZZZ-1", "Abd-1", "abc-10", "ABC-2" })]
    public async Task CodeSort_IgnoresCase(bool descending, string[] expected)
    {
        using (var db = factory.CreateDbContext())
        {
            foreach (var code in new[] { "ZZZ-1", "abc-10", "Abd-1", "ABC-2" }) db.Movies.Add(new Movie { Code = code });
            db.SaveChanges();
        }

        Assert.Equal(expected, Codes(await service.GetRangeAsync(new MovieGridFilter(), new MovieGridSort("code", descending, 1), 0, 10)));
    }

    [Fact]
    public async Task NewSorts_OrderByTheirValue_WithMissingValuesLastAndCodeBreakingTies()
    {
        var a = new Movie { Code = "SRT-001", MediaVideoBitRateKbps = 3000, IsFavorite = true, FavoritedAt = Utc(2026, 2, 1) };
        a.Scenes.Add(new Scene { StartSeconds = 0 });
        a.Highlights.Add(new MovieHighlight { StartSeconds = 0, EndSeconds = 1 });
        a.Highlights.Add(new MovieHighlight { StartSeconds = 2, EndSeconds = 3 });
        var b = new Movie { Code = "SRT-002", MediaOverallBitRateKbps = 8000, IsFavorite = true, FavoritedAt = Utc(2026, 5, 1) };
        b.Scenes.Add(new Scene { StartSeconds = 0 });
        b.Scenes.Add(new Scene { StartSeconds = 10 });
        b.Apexes.Add(new MovieApex { Seconds = 5 });
        b.MovieActors.Add(new MovieActor { Actor = new Actor { FirstName = "X" } });
        var c = new Movie { Code = "SRT-003" };
        await factory.AddRangeAsync(c, b, a);

        async Task<List<string>> Sorted(string field, bool descending) =>
            Codes(await service.GetRangeAsync(new MovieGridFilter(), new MovieGridSort(field, descending, 1), 0, 10));

        Assert.Equal(["SRT-002", "SRT-001", "SRT-003"], await Sorted("bitrate", true));
        Assert.Equal(["SRT-001", "SRT-002", "SRT-003"], await Sorted("bitrate", false));
        Assert.Equal(["SRT-002", "SRT-001", "SRT-003"], await Sorted("favorites", true));
        Assert.Equal(["SRT-001", "SRT-002", "SRT-003"], await Sorted("favorites", false));
        Assert.Equal(["SRT-002", "SRT-001", "SRT-003"], await Sorted("scenes", true));
        Assert.Equal(["SRT-001", "SRT-002", "SRT-003"], await Sorted("highlights", true));
        Assert.Equal(["SRT-002", "SRT-001", "SRT-003"], await Sorted("apexes", true));
        Assert.Equal(["SRT-001", "SRT-003", "SRT-002"], await Sorted("cast", false));
    }

    [Fact]
    public async Task Watched_FiltersAndSortsByPlaysTimeAndTheLastPlay()
    {
        var now = DateTime.UtcNow;
        static MoviePlayback Played(DateTime at, double seconds, PlaybackKind kind = PlaybackKind.Movie) => new() { StartedAt = at, SecondsPlayed = seconds, Kind = kind };
        static Movie WithPlaybacks(string code, params MoviePlayback[] playbacks)
        {
            var movie = new Movie { Code = code };
            foreach (var playback in playbacks) movie.Playbacks.Add(playback);
            return movie;
        }
        await factory.AddRangeAsync(
            WithPlaybacks("WAT-001", Played(now.AddDays(-2), 3600), Played(now.AddDays(-400), 3600)),
            WithPlaybacks("WAT-002", Played(now.AddDays(-20), 9000)),
            WithPlaybacks("WAT-003", Played(now.AddDays(-400), 300), Played(now.AddDays(-401), 300), Played(now.AddDays(-402), 300)),
            // Too short for a play, and only a clip: some time, but never watched.
            WithPlaybacks("WAT-004", Played(now, 20), Played(now, 1000, PlaybackKind.Scene)),
            WithPlaybacks("WAT-005"));

        async Task<string> Matching(WatchedSelection watched, string sort = "code", bool descending = false) =>
            string.Join(",", (await service.GetRangeAsync(new(Watched: watched), new(sort, descending, 1), 0, 10)).Select(m => m.Code[^1..]));

        Assert.Equal("1,3", await Matching(new() { Plays = new(2) }));
        Assert.Equal("2,4,5", await Matching(new() { Plays = new(null, 1) }));
        Assert.Equal("1", await Matching(new() { Time = new(1, 2) }));
        Assert.Equal("3,4,5", await Matching(new() { Time = new(null, 1) }));
        Assert.Equal("1", await Matching(new() { Last = LastWatchedFilter.PastWeek }));
        Assert.Equal("1,2", await Matching(new() { Last = LastWatchedFilter.PastMonth }));
        Assert.Equal("1,2", await Matching(new() { Last = LastWatchedFilter.PastYear }));
        Assert.Equal("3", await Matching(new() { Last = LastWatchedFilter.Longer }));
        Assert.Equal("1", await Matching(new() { Plays = new(2), Last = LastWatchedFilter.PastYear }));

        Assert.Equal("3,1,2,4,5", await Matching(new(), "plays", descending: true));
        Assert.Equal("4,5,2,1,3", await Matching(new(), "plays"));
        Assert.Equal("2,1,4,3,5", await Matching(new(), "watchtime", descending: true));
        // Never played last, either way.
        Assert.Equal("1,2,3,4,5", await Matching(new(), "lastwatched", descending: true));
        Assert.Equal("3,2,1,4,5", await Matching(new(), "lastwatched"));

        Assert.Equal(new WatchedOptions(new(0, 3), new(0, 3)), (await service.GetLibraryOptionsAsync()).Watched);
    }

    [Theory]
    [InlineData("SSNI081")]
    [InlineData("ssni 08")]
    [InlineData("SSNI-0081")]
    public async Task TextFilter_FindsAMovieHoweverItsCodeIsWritten(string text)
    {
        await factory.AddRangeAsync(new Movie { Code = "SSNI-081" }, new Movie { Code = "ABC-123" });
        var filter = new MovieGridFilter(Text: text);

        Assert.Equal("SSNI-081", Assert.Single(await service.GetRangeAsync(filter, new MovieGridSort("title", false, 1), 0, 10)).Code);
        Assert.Equal(1, await service.CountAsync(filter));
        Assert.Equal(1, (await service.GetStatusCountsAsync(filter)).TotalCount);
    }

    [Theory]
    [InlineData("-")]
    [InlineData("%")]
    public async Task TextFilter_PunctuationAlone_DoesNotFindEverything(string text)
    {
        await factory.AddRangeAsync(new Movie { Code = "ABC123" });

        Assert.Equal(0, await service.CountAsync(new MovieGridFilter(Text: text)));
    }
}

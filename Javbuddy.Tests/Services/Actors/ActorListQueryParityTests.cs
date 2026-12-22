using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Tests.TestSupport;

namespace Javbuddy.Tests.Services.Actors;

/// <summary>The Actors list now filtered, sorted and paged by the database (<see cref="ActorListQueries"/>). Each filter and
/// sort option must give exactly the list the in-memory code gave (<see cref="LegacyActorList"/>, kept in the test
/// project as the reference) over the same actors, and every page must be a slice of it. The tricky-name cases below
/// use names whose order differs between the old comparers and the database's collation, and searches only a full Unicode
/// case fold matches.</summary>
public sealed class ActorListQueryParityTests : IDisposable
{
    private readonly TestDbContextFactory factory = new();
    private ActorService Service => TestServices.ActorService(factory);

    public void Dispose() => factory.Dispose();

    private static readonly DateTime Today = DateTime.UtcNow.Date;

    private async Task SeedAsync()
    {
        await using var db = await factory.CreateDbContextAsync();
        var created = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        Actor Make(string first, int createdDays, Action<Actor>? configure = null)
        {
            var actor = new Actor { FirstName = first, CreatedAt = created.AddDays(createdDays) };
            configure?.Invoke(actor);
            return actor;
        }

        var actors = new[]
        {
            Make("Anna", 0, a => { a.IsFavorite = true; a.HeightCm = 160; a.CupSize = "B"; a.BirthDate = Today.AddYears(-25).AddDays(-1); a.JellyfinPersonId = "jf-1"; }),
            Make("Bella", 1, a => { a.HeightCm = 170; a.CupSize = "AA"; a.BirthDate = Today.AddYears(-25).AddDays(1); a.IsRetired = true; }),
            Make("cora", 1, a => { a.HeightCm = 155; a.CupSize = "c"; a.BirthDate = Today.AddYears(-30); a.IsTransgender = true; a.LastName = "Zed"; }),
            Make("Dina", 2, a => { a.IsFavorite = true; a.HeightCm = 160; a.BirthDate = Today.AddYears(-25).AddDays(10); a.JapaneseNameKanji = "山田花子"; a.JapaneseNameKana = "やまだはなこ"; }),
            Make("Elsa", 2, a => { a.CupSize = "  "; a.BirthDate = Today.AddYears(1); a.JellyfinPersonId = "   "; }),
            Make("Fiona", 3),
            Make("Gwen", 3, a => { a.CupSize = "B"; a.HeightCm = 165; a.IsRetired = true; a.IsFavorite = true; }),
            Make("Hana", 4, a => { a.CupSize = "D"; a.BirthDate = Today.AddYears(-40).AddMonths(-3); a.JellyfinPersonId = "jf-2"; }),
            Make("Iris", 4, a => { a.HeightCm = 150; a.LastName = "Young"; }),
            Make("Jade", 5, a => { a.CupSize = "AA"; a.IsTransgender = true; a.HeightCm = 175; }),
            Make("Kira", 5),
        };
        // Same id order as insertion, so an equal key falls back to the name and then the id on both sides.
        actors[5].LastName = "";
        db.Actors.AddRange(actors);
        var movies = Enumerable.Range(1, 9).Select(i => new Movie
        {
            Code = $"PAR-{i:000}",
            Status = i % 3 == 0 ? MovieStatus.Missing : MovieStatus.Got,
            ContentType = i % 4 == 0 ? MovieContentType.Uncensored : i % 5 == 0 ? MovieContentType.Decensored : MovieContentType.Censored,
        }).ToList();
        db.Movies.AddRange(movies);
        await db.SaveChangesAsync();

        // Anna and Dina have 4 movies (a tie), Hana 3, Gwen 3, Bella 2, cora and Iris 1, the rest none.
        void Link(Actor actor, params int[] movieIndexes)
        {
            foreach (var i in movieIndexes) db.MovieActors.Add(new MovieActor { MovieId = movies[i].Id, ActorId = actor.Id });
        }
        Link(actors[0], 0, 1, 2, 3);
        Link(actors[1], 3, 4);
        Link(actors[2], 5);
        Link(actors[3], 0, 1, 2, 3);
        Link(actors[7], 6, 7, 8);
        Link(actors[8], 0);
        Link(actors[6], 2, 4, 6);

        actors[0].Aliases.Add(new ActorAlias { Name = "Annie Alias" });
        actors[1].Aliases.Add(new ActorAlias { Name = "100%_real" });
        actors[7].Aliases.Add(new ActorAlias { Name = "Hanako" });

        // Placeholders: hidden unless asked for.
        var placeholder1 = new Actor { FirstName = "Unidentified 1", LastName = "PAR-001", PlaceholderMovieId = movies[0].Id, CreatedAt = created.AddDays(6) };
        var placeholder2 = new Actor { FirstName = "Unidentified 2", LastName = "PAR-002", PlaceholderMovieId = movies[1].Id, CreatedAt = created.AddDays(6), HeightCm = 140 };
        db.Actors.AddRange(placeholder1, placeholder2);
        await db.SaveChangesAsync();
        Link(placeholder1, 0);
        Link(placeholder2, 1, 2);

        // Photos and thumbnails: Anna 2 photos + thumb, Bella thumb only, Gwen 1 photo no thumb, Hana 3 photos + thumb.
        void Photos(Actor actor, int count) { for (var i = 0; i < count; i++) db.ActorPhotos.Add(new ActorPhoto { ActorId = actor.Id, ThumbStorageId = Guid.NewGuid(), FullStorageId = Guid.NewGuid() }); }
        Photos(actors[0], 2);
        Photos(actors[6], 1);
        Photos(actors[7], 3);
        foreach (var withThumb in new[] { actors[0], actors[1], actors[7] })
        {
            db.ActorImages.Add(new ActorImage { ActorId = withThumb.Id, SourceMovieCode = "PAR-001", Variant = "thumb", UpdatedAt = created });
        }
        await db.SaveChangesAsync();
    }

    private static string Key(ActorCardModel card) =>
        $"{card.Id}|{card.DisplayName}|{card.MovieCount}|{card.OwnedCount}|{card.CensoredCount}/{card.UncensoredCount}/{card.DecensoredCount}|{card.ImageCount}|{card.HasImage}|{card.IsFavorite}|{card.HasJellyfin}|{card.CupSize}|{card.HeightCm}|{card.IsPlaceholder}|{string.Join(",", card.Aliases ?? [])}";

    private async Task AssertParityAsync(ActorListQuery query)
    {
        var all = await Service.GetActorCardsAsync();
        var expected = LegacyActorList.Apply(all, query);

        var page = await Service.GetActorListPageAsync(query, 0, 1000);
        Assert.Equal(expected.Select(Key), page.Cards.Select(Key));
        Assert.Equal(expected.Count, page.TotalCount);

        // Every page is a slice of the same order, whatever its size.
        foreach (var size in new[] { 1, 3 })
        {
            var stitched = new List<string>();
            for (var skip = 0; skip < expected.Count + size; skip += size)
            {
                var slice = await Service.GetActorListPageAsync(query, skip, size);
                Assert.Equal(expected.Count, slice.TotalCount);
                stitched.AddRange(slice.Cards.Select(Key));
            }
            Assert.Equal(expected.Select(Key), stitched);
        }
    }

    public static TheoryData<string, ActorListQuery> SortCases()
    {
        var data = new TheoryData<string, ActorListQuery>();
        foreach (var field in ActorListQuery.SortFields.Append("unknown"))
        {
            foreach (var descending in new[] { false, true })
            {
                foreach (var unidentified in new[] { false, true })
                {
                    data.Add($"sort {field} {(descending ? "desc" : "asc")}{(unidentified ? " +unidentified" : "")}",
                        new ActorListQuery { SortField = field, SortDescending = descending, ShowUnidentified = unidentified });
                }
            }
        }
        return data;
    }

    public static TheoryData<string, ActorListQuery> FilterCases()
    {
        var data = new TheoryData<string, ActorListQuery>();
        void Add(string label, ActorListQuery query)
        {
            // Each filter on its own under the default order, and under a count sort whose ties the name breaks.
            data.Add(label, query);
            data.Add(label + " (by movies)", query with { SortField = "movie_count", SortDescending = true });
        }

        Add("text ann", new ActorListQuery { Text = "ann" });
        Add("text padded and upper", new ActorListQuery { Text = "  ANNA " });
        Add("text alias", new ActorListQuery { Text = "hanako" });
        Add("text kanji", new ActorListQuery { Text = "山田" });
        Add("text kana", new ActorListQuery { Text = "はなこ" });
        Add("text wildcard percent is literal", new ActorListQuery { Text = "%" });
        Add("text wildcard underscore is literal", new ActorListQuery { Text = "_real" });
        Add("text placeholder code", new ActorListQuery { Text = "(PAR-001)", ShowUnidentified = true });
        Add("text last name", new ActorListQuery { Text = "zed" });
        Add("text across last and first name", new ActorListQuery { Text = "ZED CO" });
        Add("text nothing", new ActorListQuery { Text = "zzzz" });
        Add("movies has", new ActorListQuery { Movies = ActorMovieFilter.HasMovies });
        Add("movies none", new ActorListQuery { Movies = ActorMovieFilter.NoMovies });
        Add("photo has", new ActorListQuery { Photo = ActorPhotoFilter.HasPhoto });
        Add("photo missing", new ActorListQuery { Photo = ActorPhotoFilter.MissingPhoto });
        Add("images has", new ActorListQuery { Images = ActorImageFilter.HasImages });
        Add("images none", new ActorListQuery { Images = ActorImageFilter.NoImages });
        Add("status active", new ActorListQuery { Status = ActorStatusFilter.ActiveOnly });
        Add("status retired", new ActorListQuery { Status = ActorStatusFilter.RetiredOnly });
        Add("transgender only", new ActorListQuery { Transgender = ActorTransgenderFilter.TransgenderOnly });
        Add("transgender excluded", new ActorListQuery { Transgender = ActorTransgenderFilter.Exclude });
        Add("content censored", new ActorListQuery { ContentTypes = [MovieContentType.Censored] });
        Add("content uncensored or decensored", new ActorListQuery { ContentTypes = [MovieContentType.Uncensored, MovieContentType.Decensored] });
        Add("content excluded uncensored", new ActorListQuery { ExcludedContentTypes = [MovieContentType.Uncensored] });
        Add("content included and excluded", new ActorListQuery { ContentTypes = [MovieContentType.Censored], ExcludedContentTypes = [MovieContentType.Decensored] });
        Add("jellyfin", new ActorListQuery { JellyfinLinkedOnly = true });
        Add("favorites", new ActorListQuery { FavoritesOnly = true });
        Add("no metadata", new ActorListQuery { NoMetadataOnly = true });
        Add("no metadata with unidentified", new ActorListQuery { NoMetadataOnly = true, ShowUnidentified = true });
        Add("missing movies", new ActorListQuery { MissingMoviesOnly = true });
        Add("cups B and aa", new ActorListQuery { CupSizes = ["B", "aa"] });
        Add("cup lower c", new ActorListQuery { CupSizes = ["C"] });
        Add("height range", new ActorListQuery { HeightMin = 155, HeightMax = 165 });
        Add("height range unidentified", new ActorListQuery { HeightMin = 140, HeightMax = 150, ShowUnidentified = true });
        Add("combined", new ActorListQuery
        {
            Text = "a",
            Movies = ActorMovieFilter.HasMovies,
            Status = ActorStatusFilter.ActiveOnly,
            Transgender = ActorTransgenderFilter.Exclude,
            ContentTypes = [MovieContentType.Censored],
            MissingMoviesOnly = true,
            SortField = "age",
            SortDescending = true,
        });
        return data;
    }

    [Theory]
    [MemberData(nameof(SortCases))]
    public async Task EverySort_GivesTheInMemoryOrder(string label, ActorListQuery query)
    {
        Assert.NotNull(label);
        await SeedAsync();

        await AssertParityAsync(query);
    }

    [Theory]
    [MemberData(nameof(FilterCases))]
    public async Task EveryFilter_GivesTheInMemoryList(string label, ActorListQuery query)
    {
        Assert.NotNull(label);
        await SeedAsync();

        await AssertParityAsync(query);
    }

    [Fact]
    public async Task Facets_MatchTheInMemoryCounts_WithAndWithoutUnidentified()
    {
        await SeedAsync();
        var all = await Service.GetActorCardsAsync();

        foreach (var includeUnidentified in new[] { false, true })
        {
            var facets = await Service.GetActorListFacetsAsync(includeUnidentified);
            var expected = LegacyActorList.Facets([.. all], includeUnidentified);

            Assert.Equal(expected.ActorCount, facets.ActorCount);
            Assert.Equal(expected.IdentifiedCount, facets.IdentifiedCount);
            Assert.Equal((expected.NoPhoto, expected.NoMetadata, expected.NoMovies, expected.MissingMovies), (facets.NoPhoto, facets.NoMetadata, facets.NoMovies, facets.MissingMovies));
            Assert.Equal(expected.HeightBounds, facets.HeightBounds);
            Assert.Equal(expected.CupSizes, facets.CupSizes);
        }
    }

    [Fact]
    public async Task Facets_OfAnEmptyLibrary_AreZeroWithNoHeightBounds()
    {
        var facets = await Service.GetActorListFacetsAsync(includeUnidentified: true);

        Assert.Equal(0, facets.ActorCount);
        Assert.Equal((0, 0, 0, 0), (facets.NoPhoto, facets.NoMetadata, facets.NoMovies, facets.MissingMovies));
        Assert.Null(facets.HeightBounds);
        Assert.Equal(ActorPhysicalAttributesHelper.StandardCupSizes.OrderBy(c => c.Length).ThenBy(c => c), facets.CupSizes);
    }

    [Fact]
    public async Task Page_PastTheEnd_IsEmptyButKeepsTheTotal()
    {
        await SeedAsync();

        var page = await Service.GetActorListPageAsync(new ActorListQuery(), 1000, 10);
        var none = await Service.GetActorListPageAsync(new ActorListQuery(), 0, 0);

        Assert.Empty(page.Cards);
        Assert.Equal(11, page.TotalCount);
        Assert.Empty(none.Cards);
        Assert.Equal(11, none.TotalCount);
    }

    [Fact]
    public async Task Page_BuildsOnlyItsOwnCards_WithTheirAliasesAndCounts()
    {
        await SeedAsync();

        var page = await Service.GetActorListPageAsync(new ActorListQuery { SortField = "movie_count", SortDescending = true }, 0, 2);

        Assert.Equal(["Anna", "Dina"], page.Cards.Select(c => c.DisplayName));
        Assert.Equal([4, 4], page.Cards.Select(c => c.MovieCount));
        Assert.Equal(["Annie Alias"], page.Cards[0].Aliases);
    }
    // Names the database orders differently from the page's culture comparer and the API's OrdinalIgnoreCase: punctuation,
    // accents, full-width and Greek letters, a lone case variant; plus values blank only to C#'s whitespace.
    private async Task SeedTrickyAsync()
    {
        await using var db = await factory.CreateDbContextAsync();
        var created = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var names = new[] { "_under", "Ábel", "abel", "Zoë", "zoe", "Émilie", "ＡＢＣ", "ａｂｃ", "Ωmega", "ωmega", "O'Neil", "O-Ren", "[Bracket]", "bracket", "Zed" };
        var actors = names.Select((name, i) => new Actor { FirstName = name, CreatedAt = created.AddDays(i % 3) }).ToList();
        actors[1].CupSize = "ｄ";
        actors[2].CupSize = "\t";
        actors[3].JellyfinPersonId = "\t";
        actors[4].JellyfinPersonId = "jf";
        actors[5].Aliases.Add(new ActorAlias { Name = "ÉMILIE NOIR" });
        actors[9].JapaneseNameKana = "ΩΜΈΓΑ";
        // PostgreSQL's citext folds every letter, so a lone case variant of another single name would break its unique
        // index; a blank last name keeps the shown name the same.
        actors[7].LastName = " ";
        actors[9].LastName = " ";
        // A whitespace-only last name other than spaces: C# leaves it out of the name, the database's trim doesn't.
        actors[14].LastName = "\u3000";
        db.Actors.AddRange(actors);
        await db.SaveChangesAsync();
    }

    public static TheoryData<string, ActorListQuery> TrickyCases()
    {
        var data = new TheoryData<string, ActorListQuery>();
        foreach (var descending in new[] { false, true })
        {
            data.Add($"name {descending}", new ActorListQuery { SortDescending = descending });
            data.Add($"recent {descending}", new ActorListQuery { SortField = "recent", SortDescending = descending });
            data.Add($"cup {descending}", new ActorListQuery { SortField = "cup_size", SortDescending = descending });
        }
        data.Add("search accented lower", new ActorListQuery { Text = "émilie" });
        data.Add("search accented alias", new ActorListQuery { Text = "émilie noir" });
        data.Add("search full-width", new ActorListQuery { Text = "ａｂｃ" });
        data.Add("search greek", new ActorListQuery { Text = "ΩMEGA" });
        data.Add("search greek kana", new ActorListQuery { Text = "ωμέγα" });
        data.Add("search accent is not the plain letter", new ActorListQuery { Text = "abel" });
        data.Add("search across the ideographic space", new ActorListQuery { Text = "\u3000 zed" });
        data.Add("search zed", new ActorListQuery { Text = "zed" });
        data.Add("cup full-width", new ActorListQuery { CupSizes = ["Ｄ"] });
        data.Add("no metadata", new ActorListQuery { NoMetadataOnly = true });
        data.Add("jellyfin", new ActorListQuery { JellyfinLinkedOnly = true });
        return data;
    }

    [Theory]
    [MemberData(nameof(TrickyCases))]
    public async Task TrickyNames_GiveTheInMemoryList(string label, ActorListQuery query)
    {
        Assert.NotNull(label);
        await SeedTrickyAsync();

        await AssertParityAsync(query);
    }

    [Fact]
    public async Task TrickyNames_ApiPage_KeepsItsOrdinalIgnoreCaseOrder()
    {
        await SeedTrickyAsync();
        var all = await Service.GetActorCardsAsync();

        foreach (var search in new string?[] { null, "émilie", "ａｂｃ", "o" })
        {
            // The API's list before it moved into SQL.
            var expected = all
                .Where(a => !a.IsPlaceholder && (string.IsNullOrWhiteSpace(search) || LegacyActorList.MatchesCard(a, search)))
                .OrderBy(a => a.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(a => a.Id)
                .Select(a => a.Id)
                .ToList();

            var stitched = new List<int>();
            for (var skip = 0; skip < expected.Count + 4; skip += 4)
            {
                var page = await Service.GetActorCardPageAsync(search, favorite: null, skip, 4);
                Assert.Equal(expected.Count, page.TotalCount);
                stitched.AddRange(page.Cards.Select(c => c.Id));
            }
            Assert.Equal(expected, stitched);
        }

        // The page and the API really do order these names differently, so the two comparers are both exercised.
        var pageOrder = (await Service.GetActorListPageAsync(new ActorListQuery(), 0, 100)).Cards.Select(c => c.Id);
        var apiOrder = (await Service.GetActorCardPageAsync(null, null, 0, 100)).Cards.Select(c => c.Id);
        Assert.NotEqual(pageOrder, apiOrder);
    }

    [Fact]
    public async Task TrickyNames_Facets_MatchTheInMemoryCounts()
    {
        await SeedTrickyAsync();
        var all = await Service.GetActorCardsAsync();

        var facets = await Service.GetActorListFacetsAsync(includeUnidentified: false);
        var expected = LegacyActorList.Facets([.. all], includeUnidentified: false);

        Assert.Equal(expected.NoMetadata, facets.NoMetadata);
        Assert.Equal(expected.CupSizes, facets.CupSizes);
    }
}

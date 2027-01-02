using Javbuddy.Components.Shared;
using Javbuddy.Models;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Playback;
using Javbuddy.Services.SceneMedia;
using Javbuddy.Services.Scenes;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using NSubstitute;

namespace Javbuddy.Tests.Services.Scenes;

public sealed class SceneWallQueryServiceTests : IDisposable
{
    private readonly TestDbContextFactory factory = new();
    private readonly MovieSceneService scenes;
    private readonly ISceneWallQueryService wall;
    private int playId, roughId, bathId, yuaId, aikaId, rinId;
    private int oldMovieId, newMovieId;

    public SceneWallQueryServiceTests()
    {
        scenes = TestServices.MovieSceneService(factory);
        wall = new RefreshingSceneWall(factory, TestServices.SceneWallQueryService(factory, scenes));
    }

    public void Dispose() => factory.Dispose();

    /// <summary>OLD-001 (2019, S1, added first; cast Aika, Rin): Intro 0–600 [Bath, Aika, fav, 5★], 600– [Play›Rough, Rin].
    /// NEW-001 (2024, Moodyz, added last): 0– [Yua, 3★], inheriting its cast. Rin has no
    /// measurements, so Scene 2 never matches an attribute filter.</summary>
    private async Task SeedAsync()
    {
        await using (var db = await factory.CreateDbContextAsync())
        {
            var play = new Tag { Name = "Play" };
            var rough = new Tag { Name = "Rough", ParentTag = play };
            var bath = new Tag { Name = "Bath" };
            var yua = new Actor { FirstName = "Yua", LastName = "Mikami" };
            var aika = new Actor { FirstName = "Aika" };
            var rin = new Actor { FirstName = "Rin" };
            var old = new Movie { Code = "OLD-001", MetaTitle = "Old one", MetaStudio = "S1", MetaReleaseDate = new DateTime(2019, 1, 1), FileAddedAt = new DateTime(2020, 1, 1), MediaDurationSeconds = 3600 };
            var recent = new Movie { Code = "NEW-001", MetaTitle = "New one", MetaStudio = "Moodyz", MetaReleaseDate = new DateTime(2024, 1, 1), FileAddedAt = new DateTime(2025, 1, 1), MediaDurationSeconds = 3600 };
            db.AddRange(play, rough, bath, yua, aika, rin, old, recent);
            await db.SaveChangesAsync();
            db.MovieActors.AddRange(new MovieActor { MovieId = old.Id, ActorId = aika.Id }, new MovieActor { MovieId = old.Id, ActorId = rin.Id }, new MovieActor { MovieId = recent.Id, ActorId = yua.Id });
            await db.SaveChangesAsync();
            (playId, roughId, bathId, yuaId, aikaId, rinId, oldMovieId, newMovieId) = (play.Id, rough.Id, bath.Id, yua.Id, aika.Id, rin.Id, old.Id, recent.Id);
        }

        var intro = (await scenes.AddSceneAsync(oldMovieId, 0, 600, "Intro")).SceneId!.Value;
        await scenes.AddSceneTagAsync(intro, bathId);
        await scenes.SetSceneActorsAsync(intro, [aikaId]);
        await scenes.ToggleFavoriteAsync(intro);
        var second = (await scenes.AddSceneAsync(oldMovieId, 600, null, null)).SceneId!.Value;
        await scenes.AddSceneTagAsync(second, roughId);
        await scenes.SetSceneActorsAsync(second, [rinId]);
        await scenes.AddSceneAsync(newMovieId, 0, null, null);
    }

    private async Task<List<string>> TitlesAsync(SceneWallFilter filter, SceneWallSort sort = SceneWallSort.ReleaseDate) =>
        (await wall.GetPageAsync(filter, sort, 1, 0, 50)).Cards.Select(c => $"{c.Code}/{c.DisplayTitle}").ToList();

    [Fact]
    public async Task Cards_CarryTheResolvedSceneAndMovieDetails()
    {
        await SeedAsync();

        var page = await wall.GetPageAsync(new SceneWallFilter(), SceneWallSort.ReleaseDate, 1, 0, 50);

        Assert.Equal(3, page.TotalCount);
        var second = page.Cards.Single(c => c.Code == "OLD-001" && c.StartSeconds == 600);
        Assert.Equal("Scene 2", second.DisplayTitle);
        Assert.Equal("Old one", second.MovieTitle);
        Assert.Equal(3600d, second.EffectiveEndSeconds);
        Assert.Equal(new SceneTagItem(roughId, "Rough", "Play"), Assert.Single(second.Tags));
        var intro = page.Cards.Single(c => c.DisplayTitle == "Intro");
        Assert.True(intro.IsFavorite);
        Assert.Equal(["Aika"], intro.Actors);
    }

    [Fact]
    public async Task Cards_CarryTheMoviesPlaybackDetails()
    {
        var movieId = (await factory.AddAsync(new Movie { Code = "JF-001", JellyfinItemId = "jf-1", JellyfinServerId = "srv", MediaDurationSeconds = 1800 })).Id;
        await scenes.AddSceneAsync(movieId, 0, null, "Only");
        await AddHighlightAsync(movieId, 10, 20, "Clip");

        var scene = Assert.Single((await wall.GetPageAsync(new SceneWallFilter(), SceneWallSort.ReleaseDate, 1, 0, 50)).Cards);
        var highlight = Assert.Single((await wall.GetHighlightPageAsync(new SceneWallFilter(), SceneWallSort.ReleaseDate, 1, 0, 50)).Cards);

        Assert.Equal(("jf-1", "srv", 1800d), (scene.JellyfinItemId, scene.JellyfinServerId, scene.DurationSeconds));
        Assert.Equal(("jf-1", "srv", 1800d), (highlight.JellyfinItemId, highlight.JellyfinServerId, highlight.DurationSeconds));
    }

    [Fact]
    public async Task Filters_TagWithSubtagRollup_Actor_Studio_Favorite()
    {
        await SeedAsync();

        Assert.Equal(["OLD-001/Scene 2"], await TitlesAsync(new SceneWallFilter(TagIds: [playId])));
        Assert.Equal(["OLD-001/Intro"], await TitlesAsync(new SceneWallFilter(TagIds: [bathId])));
        Assert.Equal(["NEW-001/Scene 1"], await TitlesAsync(new SceneWallFilter(ActorIds: [yuaId])));
        Assert.Equal(["NEW-001/Scene 1"], await TitlesAsync(new SceneWallFilter(Studios: ["Moodyz"])));
        Assert.Equal(["OLD-001/Intro"], await TitlesAsync(new SceneWallFilter(FavoritesOnly: true)));
        Assert.Empty(await TitlesAsync(new SceneWallFilter(ActorIds: [yuaId], Studios: ["S1"])));
    }

    [Fact]
    public async Task Filters_MultiSelectMatchesAnyValue_AndTextMatchesSceneOrMovie()
    {
        await SeedAsync();

        Assert.Equal(["NEW-001/Scene 1", "OLD-001/Intro"], await TitlesAsync(new SceneWallFilter(ActorIds: [yuaId, aikaId])));
        Assert.Equal(3, (await TitlesAsync(new SceneWallFilter(Studios: ["S1", "Moodyz"]))).Count);
        Assert.Equal(["OLD-001/Intro", "OLD-001/Scene 2"], await TitlesAsync(new SceneWallFilter(TagIds: [bathId, playId])));
        // Groups still combine with AND.
        Assert.Equal(["OLD-001/Intro"], await TitlesAsync(new SceneWallFilter(ActorIds: [yuaId, aikaId], Studios: ["S1"])));

        Assert.Equal(["OLD-001/Intro"], await TitlesAsync(new SceneWallFilter(Text: "intr")));
        Assert.Equal(["NEW-001/Scene 1"], await TitlesAsync(new SceneWallFilter(Text: "new-0")));
        Assert.Equal(["OLD-001/Intro", "OLD-001/Scene 2"], await TitlesAsync(new SceneWallFilter(Text: "OLD ONE")));
        Assert.Empty(await TitlesAsync(new SceneWallFilter(Text: "nothing like this")));
    }

    [Fact]
    public async Task Sorts_ReleaseDate_DateAdded()
    {
        await SeedAsync();

        Assert.Equal(["NEW-001/Scene 1", "OLD-001/Intro", "OLD-001/Scene 2"], await TitlesAsync(new SceneWallFilter(), SceneWallSort.ReleaseDate));
        Assert.Equal(["NEW-001/Scene 1", "OLD-001/Intro", "OLD-001/Scene 2"], await TitlesAsync(new SceneWallFilter(), SceneWallSort.DateAdded));
    }

    [Fact]
    public async Task RandomSort_IsStableForASeed_AndPagesWithoutOverlap()
    {
        await SeedAsync();

        var all = (await wall.GetPageAsync(new SceneWallFilter(), SceneWallSort.Random, 12345, 0, 50)).Cards.Select(c => c.SceneId).ToList();
        var first = (await wall.GetPageAsync(new SceneWallFilter(), SceneWallSort.Random, 12345, 0, 2)).Cards.Select(c => c.SceneId);
        var rest = (await wall.GetPageAsync(new SceneWallFilter(), SceneWallSort.Random, 12345, 2, 2)).Cards.Select(c => c.SceneId);

        Assert.Equal(all, first.Concat(rest));
        Assert.Equal(3, all.Distinct().Count());
    }

    [Fact]
    public async Task Options_OfferOnlyWhatScenesUse()
    {
        await SeedAsync();
        await factory.AddAsync(new Tag { Name = "Unused" });

        var options = await wall.GetOptionsAsync();

        Assert.Equal(["Bath", "Play › Rough"], options.Tags.Select(t => t.Name));
        Assert.Equal(["Aika", "Mikami Yua", "Rin"], options.Actors.Select(a => a.Name));
        Assert.Equal(["Moodyz", "S1"], options.Studios);
    }

    [Fact]
    public async Task Studio_IgnoresCase_AndIsOfferedOnce_AsTheMoviesPageSpellsIt()
    {
        await SeedAsync();
        // Most movies say MOODYZ, though only one with "moodyz" and the seeded "Moodyz" have scenes.
        var other = new Movie { Code = "MID-001", MetaStudio = "moodyz", MediaDurationSeconds = 3600 };
        await factory.AddRangeAsync(other, new Movie { Code = "MID-002", MetaStudio = "MOODYZ" }, new Movie { Code = "MID-003", MetaStudio = "MOODYZ" });
        await scenes.AddSceneAsync(other.Id, 0, null, null);

        Assert.Equal(["MOODYZ", "S1"], (await wall.GetOptionsAsync()).Studios);
        Assert.Equal(["MID-001/Scene 1", "NEW-001/Scene 1"], (await TitlesAsync(new SceneWallFilter(Studios: ["MOODYZ"]))).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("MIH-006 If You Want", "MIH-006", "If You Want")]
    [InlineData("mih-006 - If You Want", "MIH-006", "If You Want")]
    [InlineData("Old one", "OLD-001", "Old one")]
    [InlineData("MIH-006", "MIH-006", "MIH-006")]
    [InlineData(null, "MIH-006", "MIH-006")]
    public void MovieTitleWithoutCode_DropsALeadingCode(string? title, string code, string expected) =>
        Assert.Equal(expected, SceneWallQueryService.MovieTitleWithoutCode(title, code));

    [Fact]
    public async Task HiddenScenes_AreLeftOutOfTheWallAndItsOptions_UnlessIncluded()
    {
        await SeedAsync();
        var intro = (await scenes.GetScenesAsync(oldMovieId)).Single(s => s.Title == "Intro");
        await scenes.SetHiddenFromOverviewAsync(intro.Id, true);

        Assert.Equal(["NEW-001/Scene 1", "OLD-001/Scene 2"], await TitlesAsync(new SceneWallFilter()));
        Assert.Equal(2, (await wall.GetPageAsync(new SceneWallFilter(), SceneWallSort.ReleaseDate, 1, 0, 50)).TotalCount);
        // Intro was the only scene with Bath and Aika.
        var options = await wall.GetOptionsAsync();
        Assert.Equal(["Play › Rough"], options.Tags.Select(t => t.Name));
        Assert.Equal(["Mikami Yua", "Rin"], options.Actors.Select(a => a.Name));
        Assert.Equal(["Moodyz", "S1"], options.Studios);

        Assert.Contains("OLD-001/Intro", await TitlesAsync(new SceneWallFilter(IncludeHidden: true)));
        var withHidden = await wall.GetOptionsAsync(includeHidden: true);
        Assert.Equal(["Bath", "Play › Rough"], withHidden.Tags.Select(t => t.Name));
        Assert.Equal(["Aika", "Mikami Yua", "Rin"], withHidden.Actors.Select(a => a.Name));
    }

    // --- Highlights ---

    /// <summary>Adds a highlight with exactly the given tags and actors (none by default, rather than
    /// the inherited ones).</summary>
    private async Task<int> AddHighlightAsync(int movieId, double start, double end, string? title = null, bool favorite = false, int[]? tags = null, int[]? actors = null)
    {
        var highlights = TestServices.MovieHighlightService(factory);
        var id = (await highlights.AddHighlightAsync(movieId, start, end, title, tags ?? [], actors ?? [])).HighlightId!.Value;
        if (favorite) await highlights.ToggleFavoriteAsync(id);
        return id;
    }

    private async Task<List<int>> HighlightIdsAsync(SceneWallFilter filter, SceneWallSort sort = SceneWallSort.ReleaseDate) =>
        (await wall.GetHighlightPageAsync(filter, sort, 1, 0, 50)).Cards.Select(c => c.HighlightId).ToList();

    [Fact]
    public async Task HighlightCards_ShowTheirOwnTags_AndTheirOwnOrInheritedActors()
    {
        await SeedAsync();
        var tagged = await AddHighlightAsync(oldMovieId, 590, 610, "Crossing", tags: [bathId], actors: [aikaId]);
        var rough = await AddHighlightAsync(oldMovieId, 700, 710, tags: [roughId]);
        var bare = await AddHighlightAsync(oldMovieId, 30, 45, "Bare"); // in Intro, which has Bath and Aika
        // Rough inherits Scene 2's Rin.

        var cards = (await wall.GetHighlightPageAsync(new SceneWallFilter(), SceneWallSort.ReleaseDate, 1, 0, 50)).Cards;
        var taggedCard = cards.Single(c => c.HighlightId == tagged);
        Assert.Equal(["Bath"], taggedCard.Tags.Select(t => t.Name));
        Assert.Equal(["Aika"], taggedCard.Actors);
        Assert.Equal(new SceneTagItem(roughId, "Rough", "Play"), Assert.Single(cards.Single(c => c.HighlightId == rough).Tags));
        var bareCard = cards.Single(c => c.HighlightId == bare);
        Assert.Empty(bareCard.Tags); // the scene's tags don't flow down
        Assert.Equal(["Aika"], bareCard.Actors); // its scene's actors do

        Assert.Equal([tagged], await HighlightIdsAsync(new SceneWallFilter(TagIds: [bathId])));
        Assert.Equal([rough], await HighlightIdsAsync(new SceneWallFilter(TagIds: [playId]))); // subtag rollup
        Assert.Equal(new[] { tagged, bare }.Order(), (await HighlightIdsAsync(new SceneWallFilter(ActorIds: [aikaId]))).Order());
        Assert.Equal([rough], await HighlightIdsAsync(new SceneWallFilter(ActorIds: [rinId])));
    }

    [Fact]
    public async Task UntitledHighlightCards_AreNamedAfterTheirActorsAndTags()
    {
        await SeedAsync();
        await AddHighlightAsync(oldMovieId, 30, 45, tags: [bathId, roughId], actors: [aikaId]);
        await AddHighlightAsync(oldMovieId, 50, 60, tags: [bathId]);
        await AddHighlightAsync(oldMovieId, 70, 80);

        var cards = (await wall.GetHighlightPageAsync(new SceneWallFilter(), SceneWallSort.ReleaseDate, 1, 0, 50)).Cards;

        // The last two inherit Intro's Aika.
        Assert.Equal(["Aika — Bath, Rough", "Aika — Bath", "Aika"], cards.Select(c => c.DisplayTitle));
    }

    [Fact]
    public async Task ContainingScene_OfTwoSharingAStart_IsTheHigherId_InMovieDetailsCount()
    {
        await SeedAsync();
        int tieMovieId;
        await using (var db = await factory.CreateDbContextAsync())
        {
            var tie = new Movie { Code = "TIE-001", MetaStudio = "S1", MediaDurationSeconds = 3600 };
            db.Movies.Add(tie);
            await db.SaveChangesAsync();
            tieMovieId = tie.Id;
            // Only data that bypassed validation (e.g. an import) has two scenes sharing a start. The
            // higher id is inserted first, so neither insertion nor row order decides the tie.
            db.Scenes.Add(new Scene { Id = 901, MovieId = tie.Id, StartSeconds = 100 });
            await db.SaveChangesAsync();
            db.Scenes.Add(new Scene { Id = 900, MovieId = tie.Id, StartSeconds = 100 });
            await db.SaveChangesAsync();
        }
        await scenes.AddSceneTagAsync(900, bathId);
        await scenes.AddSceneTagAsync(901, roughId);
        await AddHighlightAsync(tieMovieId, 150, 160);

        var counts = HighlightRanges.CountStartsByScene(await scenes.GetScenesAsync(tieMovieId), await TestServices.MovieHighlightService(factory).GetHighlightsAsync(tieMovieId));
        Assert.Equal(new Dictionary<int, int> { [901] = 1 }, counts);
    }

    [Fact]
    public async Task HighlightCards_CarryTheirOwnDetails_InPlaybackOrder()
    {
        await SeedAsync();
        var second = await AddHighlightAsync(oldMovieId, 700, 710);
        var first = await AddHighlightAsync(oldMovieId, 30, 45, "Climax", favorite: true);

        var page = await wall.GetHighlightPageAsync(new SceneWallFilter(), SceneWallSort.ReleaseDate, 1, 0, 50);

        Assert.Equal(2, page.TotalCount);
        Assert.Equal([first, second], page.Cards.Select(c => c.HighlightId));
        var climax = page.Cards[0];
        Assert.Equal(("Climax", "OLD-001", "Old one", oldMovieId), (climax.DisplayTitle, climax.Code, climax.MovieTitle, climax.MovieId));
        Assert.Equal((30d, 45d, true), (climax.StartSeconds, climax.EndSeconds, climax.IsFavorite));
        Assert.Equal("Rin", page.Cards[1].DisplayTitle); // untitled: named after the actors it inherits from Scene 2
        Assert.Null(climax.ThumbVersion);
    }

    [Fact]
    public async Task HighlightFilters_UseTheHighlightsOwnFavoriteAndTitle_AndIgnoreHiddenScenes()
    {
        await SeedAsync();
        var intro = (await scenes.GetScenesAsync(oldMovieId)).Single(s => s.Title == "Intro").Id;
        await scenes.SetHiddenFromOverviewAsync(intro, true);
        var climax = await AddHighlightAsync(oldMovieId, 30, 45, "Climax", favorite: true);
        var plain = await AddHighlightAsync(newMovieId, 10, 20);

        Assert.Equal([plain, climax], await HighlightIdsAsync(new SceneWallFilter(IncludeHidden: false)));
        Assert.Equal([climax], await HighlightIdsAsync(new SceneWallFilter(FavoritesOnly: true)));
        Assert.Equal([climax], await HighlightIdsAsync(new SceneWallFilter(Text: "clim")));
        Assert.Equal([plain], await HighlightIdsAsync(new SceneWallFilter(Text: "NEW-0")));
        Assert.Equal([plain], await HighlightIdsAsync(new SceneWallFilter(Studios: ["Moodyz"])));
    }

    [Fact]
    public async Task HighlightSorts_DateAddedAndRandom()
    {
        await SeedAsync();
        var oldOne = await AddHighlightAsync(oldMovieId, 30, 45);
        var newOne = await AddHighlightAsync(newMovieId, 10, 20);

        Assert.Equal([newOne, oldOne], await HighlightIdsAsync(new SceneWallFilter(), SceneWallSort.DateAdded));
        Assert.Equal(2, (await HighlightIdsAsync(new SceneWallFilter(), SceneWallSort.Random)).Distinct().Count());
    }

    [Fact]
    public async Task HighlightOptions_ListTheHighlightsOwnValues()
    {
        await SeedAsync();
        await AddHighlightAsync(oldMovieId, 30, 45, tags: [bathId], actors: [aikaId]);
        await AddHighlightAsync(newMovieId, 10, 20); // no actors of its own: inherits Yua's scene's

        var options = await wall.GetHighlightOptionsAsync();

        Assert.Equal(["Bath"], options.Tags.Select(t => t.Name));
        Assert.Equal(["Aika", "Mikami Yua"], options.Actors.Select(a => a.Name));
        Assert.Equal(["Moodyz", "S1"], options.Studios);
    }

    /// <summary>Aika (E, 150cm) is on OLD-001/Intro; Yua (B, 170cm) on NEW-001/Scene 1; OLD-001/Scene 2 has
    /// nobody tagged. Bea (E, 170cm) joins OLD-001's cast but is tagged on no scene yet.</summary>
    private async Task<int> SeedActorAttributesAsync()
    {
        await using var db = await factory.CreateDbContextAsync();
        var aika = await db.Actors.FindAsync(aikaId);
        var yua = await db.Actors.FindAsync(yuaId);
        (aika!.CupSize, aika.HeightCm, aika.Bust, aika.Waist, aika.Hips, aika.BirthDate) = ("E", 150, 85, 58, 86, new DateTime(1998, 3, 1));
        (yua!.CupSize, yua.HeightCm, yua.Bust, yua.Waist, yua.Hips, yua.BirthDate) = ("B", 170, 92, 62, 90, new DateTime(1990, 1, 1));
        var bea = new Actor { FirstName = "Bea", CupSize = "E", HeightCm = 170, Bust = 85, Waist = 58, Hips = 86, BirthDate = new DateTime(2001, 1, 1) };
        db.Actors.Add(bea);
        await db.SaveChangesAsync();
        db.MovieActors.Add(new MovieActor { MovieId = oldMovieId, ActorId = bea.Id });
        await db.SaveChangesAsync();
        return bea.Id;
    }

    [Fact]
    public async Task ActorAttributeFilter_MatchesOnlyTaggedSceneActors_AndNeedsOneActressForEveryCriterion()
    {
        await SeedAsync();
        var beaId = await SeedActorAttributesAsync();

        // OLD-001/Scene 2 has only Rin of its own, so the rest of the movie's cast (Bea) doesn't count.
        Assert.Equal(["OLD-001/Intro"], await TitlesAsync(new SceneWallFilter(ActorAttributes: new ActorAttributeSelection { CupSizes = ["e"] })));
        Assert.Equal(["NEW-001/Scene 1"], await TitlesAsync(new SceneWallFilter(ActorAttributes: new ActorAttributeSelection { Height = new IntRange(165, 175) })));
        Assert.Empty(await TitlesAsync(new SceneWallFilter(ActorAttributes: new ActorAttributeSelection { CupSizes = ["E"], Height = new IntRange(165, null) })));

        // Tagging Bea (E, 170) on Intro gives it one actress who meets both criteria.
        var intro = (await wall.GetPageAsync(new SceneWallFilter(), SceneWallSort.ReleaseDate, 1, 0, 50)).Cards.Single(c => c.DisplayTitle == "Intro").SceneId;
        await scenes.SetSceneActorsAsync(intro, [aikaId, beaId]);
        Assert.Equal(["OLD-001/Intro"], await TitlesAsync(new SceneWallFilter(ActorAttributes: new ActorAttributeSelection { CupSizes = ["E"], Height = new IntRange(165, null) })));
    }

    [Fact]
    public async Task ActorCupSizeFilter_UsesTheCupInEffectOnTheScenesReleaseDate()
    {
        await SeedAsync();
        await SeedActorAttributesAsync();
        // Aika is G from 2018 on, so OLD-001 (2019) shows her as G, not her regular E.
        await factory.AddAsync(new ActorCupSizePeriod { ActorId = aikaId, EffectiveFrom = new DateTime(2018, 1, 1), CupSize = "G" });
        var inIntro = await AddHighlightAsync(oldMovieId, 30, 45, actors: [aikaId]);

        Assert.Empty(await TitlesAsync(new SceneWallFilter(ActorAttributes: new ActorAttributeSelection { CupSizes = ["E"] })));
        Assert.Equal(["OLD-001/Intro"], await TitlesAsync(new SceneWallFilter(ActorAttributes: new ActorAttributeSelection { CupSizes = ["G"] })));
        Assert.Equal(["OLD-001/Intro"], await TitlesAsync(new SceneWallFilter(ActorAttributes: new ActorAttributeSelection { CupSizes = ["G"], Height = new IntRange(null, 155) })));
        Assert.Equal([inIntro], await HighlightIdsAsync(new SceneWallFilter(ActorAttributes: new ActorAttributeSelection { CupSizes = ["G"] })));
        Assert.Equal(["B", "G"], (await wall.GetOptionsAsync()).ActorAttributes.CupSizes);
    }

    [Fact]
    public async Task ActorAttributeFilter_SplitAcrossTwoSceneActresses_DoesNotMatch()
    {
        await SeedAsync();
        await SeedActorAttributesAsync();
        // Intro: Aika (E, 150) + Yua (B, 170) -> "E and 165+" is met only by two different actresses.
        await factory.AddAsync(new MovieActor { MovieId = oldMovieId, ActorId = yuaId });
        var intro = (await wall.GetPageAsync(new SceneWallFilter(), SceneWallSort.ReleaseDate, 1, 0, 50)).Cards.Single(c => c.DisplayTitle == "Intro").SceneId;
        await scenes.SetSceneActorsAsync(intro, [aikaId, yuaId]);

        Assert.Empty(await TitlesAsync(new SceneWallFilter(ActorAttributes: new ActorAttributeSelection { CupSizes = ["E"], Height = new IntRange(165, null) })));
        Assert.Equal(["OLD-001/Intro"], await TitlesAsync(new SceneWallFilter(ActorAttributes: new ActorAttributeSelection { CupSizes = ["E"] })));
        Assert.Equal(["NEW-001/Scene 1", "OLD-001/Intro"], await TitlesAsync(new SceneWallFilter(ActorAttributes: new ActorAttributeSelection { Height = new IntRange(165, null) })));
    }

    [Fact]
    public async Task ActorAttributeFilter_CombinesWithTheActorFilterAsIndependentConditions()
    {
        await SeedAsync();
        await SeedActorAttributesAsync();

        Assert.Equal(["OLD-001/Intro"], await TitlesAsync(new SceneWallFilter(ActorIds: [aikaId], ActorAttributes: new ActorAttributeSelection { CupSizes = ["E"] })));
        Assert.Empty(await TitlesAsync(new SceneWallFilter(ActorIds: [aikaId], ActorAttributes: new ActorAttributeSelection { CupSizes = ["B"] })));
    }

    [Fact]
    public async Task ActorAttributeFilter_OnHighlights_UsesTheirOwnOrInheritedActors()
    {
        await SeedAsync();
        await SeedActorAttributesAsync();
        var inIntro = await AddHighlightAsync(oldMovieId, 30, 45, actors: [aikaId]); // Aika (E, 150)
        var inUntagged = await AddHighlightAsync(oldMovieId, 15, 25);                // in Aika's Intro, nobody of its own: inherits Aika
        var inYua = await AddHighlightAsync(newMovieId, 10, 20, actors: [yuaId]);    // Yua (B, 170)

        Assert.Equal(new[] { inIntro, inUntagged }.Order(), (await HighlightIdsAsync(new SceneWallFilter(ActorAttributes: new ActorAttributeSelection { CupSizes = ["E"] }))).Order());
        Assert.Equal([inYua], await HighlightIdsAsync(new SceneWallFilter(ActorAttributes: new ActorAttributeSelection { Height = new IntRange(165, null) })));
        Assert.Equal(new[] { inIntro, inUntagged, inYua }.Order(), (await HighlightIdsAsync(new SceneWallFilter(ActorAttributes: new ActorAttributeSelection { Height = new IntRange(100, null) }))).Order());
    }

    [Fact]
    public async Task Options_OfferTheCupSizesAndRangeBoundsOfTheOfferedSceneActors()
    {
        await SeedAsync();
        await SeedActorAttributesAsync(); // Bea is tagged on no scene, so her E/170/2001 must not widen anything
        await AddHighlightAsync(oldMovieId, 30, 45, actors: [aikaId]);

        var scenesOptions = (await wall.GetOptionsAsync()).ActorAttributes;
        Assert.Equal(["B", "E"], scenesOptions.CupSizes);
        Assert.Equal(new RangeBounds(150, 170), scenesOptions.Height);
        Assert.Equal(new RangeBounds(85, 92), scenesOptions.Bust);
        Assert.Equal(new RangeBounds(58, 62), scenesOptions.Waist);
        Assert.Equal(new RangeBounds(86, 90), scenesOptions.Hips);
        // Aika is 20 on OLD-001 (her March birthday is after the January release); Yua is 34 on NEW-001.
        Assert.Equal(new RangeBounds(20, 34), scenesOptions.Age);

        var highlightOptions = (await wall.GetHighlightOptionsAsync()).ActorAttributes;
        Assert.Equal(["E"], highlightOptions.CupSizes);
        Assert.Equal(new RangeBounds(150, 150), highlightOptions.Height);
        Assert.Equal(new RangeBounds(20, 20), highlightOptions.Age);
    }

    [Fact]
    public async Task Options_WithoutActorMetadata_OfferNothing()
    {
        await SeedAsync();

        var options = (await wall.GetOptionsAsync()).ActorAttributes;

        Assert.Empty(options.CupSizes);
        Assert.Null(options.Height);
        Assert.Null(options.Age);
    }

    [Fact]
    public async Task ActorAttributeFilter_AgeUsesTheParentMoviesReleaseDate_OnScenesAndHighlights()
    {
        await SeedAsync(); // OLD-001 released 2019-01-01 (Aika on Intro), NEW-001 2024-01-01 (Yua)
        await SeedActorAttributesAsync();
        var inIntro = await AddHighlightAsync(oldMovieId, 30, 45, actors: [aikaId]);
        var inYua = await AddHighlightAsync(newMovieId, 10, 20, actors: [yuaId]);
        // Aika (1998-03-01) was 20 when OLD-001 came out; Yua (1990-01-01) was 34 when NEW-001 did.
        var twenty = new SceneWallFilter(ActorAttributes: new ActorAttributeSelection { Age = new IntRange(20, 20) });
        var thirtyFour = new SceneWallFilter(ActorAttributes: new ActorAttributeSelection { Age = new IntRange(34, 34) });

        Assert.Equal(["OLD-001/Intro"], await TitlesAsync(twenty));
        Assert.Equal(["NEW-001/Scene 1"], await TitlesAsync(thirtyFour));
        Assert.Equal([inIntro], await HighlightIdsAsync(twenty));
        Assert.Equal([inYua], await HighlightIdsAsync(thirtyFour));
        Assert.Equal(["NEW-001/Scene 1"], await TitlesAsync(new SceneWallFilter(ActorAttributes: new ActorAttributeSelection { Age = new IntRange(21, null) })));
    }

    [Fact]
    public async Task ActorAttributeFilter_AgeAndMeasurements_NeedTheSameSceneActress()
    {
        await SeedAsync();
        await SeedActorAttributesAsync();
        // Intro gets Yua too (bust 92, age 29 on OLD-001's 2019 release); Aika is 20 with bust 85.
        await factory.AddAsync(new MovieActor { MovieId = oldMovieId, ActorId = yuaId });
        var intro = (await wall.GetPageAsync(new SceneWallFilter(), SceneWallSort.ReleaseDate, 1, 0, 50)).Cards.Single(c => c.DisplayTitle == "Intro").SceneId;
        await scenes.SetSceneActorsAsync(intro, [aikaId, yuaId]);

        var split = new ActorAttributeSelection { Bust = new IntRange(90, null), Age = new IntRange(20, 20) }; // bust 92 is Yua (29), age 20 is Aika
        var same = new ActorAttributeSelection { Bust = new IntRange(90, null), Age = new IntRange(29, 29) };

        Assert.Empty(await TitlesAsync(new SceneWallFilter(ActorAttributes: split)));
        Assert.Equal(["OLD-001/Intro"], await TitlesAsync(new SceneWallFilter(ActorAttributes: same)));
    }

    // --- Apexes ---

    private async Task<int> AddApexAsync(int movieId, double seconds, int[]? tagIds = null, int[]? actorIds = null, bool favorite = false)
    {
        var apexes = TestServices.MovieApexService(factory);
        var result = await apexes.AddApexAsync(movieId, seconds, tagIds ?? [], actorIds ?? []);
        Assert.True(result.Success, result.ErrorMessage);
        if (favorite) await apexes.ToggleFavoriteAsync(result.ApexId!.Value);
        return result.ApexId!.Value;
    }

    private async Task<List<int>> ApexIdsAsync(SceneWallFilter filter, SceneWallSort sort = SceneWallSort.ReleaseDate) =>
        (await wall.GetApexPageAsync(filter, sort, 1, 0, 50)).Cards.Select(c => c.ApexId).ToList();

    [Fact]
    public async Task ApexCounts_CountTheApexesInsideEachSceneAndHighlight()
    {
        await SeedAsync();
        await AddApexAsync(oldMovieId, 100);
        await AddApexAsync(oldMovieId, 599);
        await AddApexAsync(oldMovieId, 600); // Scene 2's start, not Intro's end
        var inClip = await AddHighlightAsync(oldMovieId, 90, 120);
        var touching = await AddHighlightAsync(oldMovieId, 120, 600);

        var sceneCards = (await wall.GetPageAsync(new SceneWallFilter(), SceneWallSort.ReleaseDate, 1, 0, 50)).Cards;
        Assert.Equal(2, sceneCards.Single(c => c.DisplayTitle == "Intro").ApexCount);
        Assert.Equal(1, sceneCards.Single(c => c.Code == "OLD-001" && c.DisplayTitle == "Scene 2").ApexCount);
        Assert.Equal(0, sceneCards.Single(c => c.Code == "NEW-001").ApexCount);
        var highlightCards = (await wall.GetHighlightPageAsync(new SceneWallFilter(), SceneWallSort.ReleaseDate, 1, 0, 50)).Cards;
        Assert.Equal(1, highlightCards.Single(c => c.HighlightId == inClip).ApexCount);
        Assert.Equal(1, highlightCards.Single(c => c.HighlightId == touching).ApexCount);
    }

    [Fact]
    public async Task ApexOnly_KeepsTheScenesAndHighlightsContainingAnApex()
    {
        await SeedAsync();
        await AddApexAsync(oldMovieId, 900);
        var withApex = await AddHighlightAsync(oldMovieId, 850, 950);
        await AddHighlightAsync(oldMovieId, 100, 200);
        await AddHighlightAsync(oldMovieId, 900.5, 950); // starts just after it
        await AddHighlightAsync(newMovieId, 850, 950); // same times, another movie

        var apexOnly = new SceneWallFilter(ApexOnly: true);

        Assert.Equal(["OLD-001/Scene 2"], await TitlesAsync(apexOnly));
        Assert.Equal([withApex], await HighlightIdsAsync(apexOnly));
    }

    [Fact]
    public async Task ApexOnly_AnOpenEndedSceneEndsWhereTheNextStarts()
    {
        var movieId = (await factory.AddAsync(new Movie { Code = "GAP-001", MediaDurationSeconds = 3000 })).Id;
        await scenes.AddSceneAsync(movieId, 0, null, "First");
        await scenes.AddSceneAsync(movieId, 1000, null, "Second");
        await AddApexAsync(movieId, 1200);

        Assert.Equal(["GAP-001/Second"], await TitlesAsync(new SceneWallFilter(ApexOnly: true)));
        var cards = (await wall.GetPageAsync(new SceneWallFilter(), SceneWallSort.ReleaseDate, 1, 0, 50)).Cards;
        Assert.Equal(0, cards.Single(c => c.DisplayTitle == "First").ApexCount);
        Assert.Equal(1, cards.Single(c => c.DisplayTitle == "Second").ApexCount);
    }

    [Fact]
    public async Task MatchAllTags_NeedEveryTag_AndMatchAllApexTagsNeedOneApexWithAll()
    {
        await SeedAsync();
        await AddApexAsync(oldMovieId, 100, [bathId, roughId]);
        await AddApexAsync(oldMovieId, 900, [roughId]);

        Assert.Equal(["OLD-001/Intro", "OLD-001/Scene 2"], await TitlesAsync(new SceneWallFilter(ApexTagIds: [bathId, roughId])));
        Assert.Equal(["OLD-001/Intro"], await TitlesAsync(new SceneWallFilter(ApexTagIds: [bathId, roughId], MatchAllApexTags: true)));

        Assert.Equal(["OLD-001/Intro", "OLD-001/Scene 2"], await TitlesAsync(new SceneWallFilter(TagIds: [bathId, playId])));
        Assert.Equal(["OLD-001/Intro"], await TitlesAsync(new SceneWallFilter(TagIds: [bathId, playId], MatchAllTags: true)));
        // A subtag counts for its selected parent and for itself.
        Assert.Equal(["OLD-001/Intro", "OLD-001/Scene 2"], await TitlesAsync(new SceneWallFilter(TagIds: [playId, roughId], MatchAllTags: true)));
        Assert.Equal(["OLD-001/Intro", "OLD-001/Scene 2"], await TitlesAsync(new SceneWallFilter(ApexTagIds: [playId, roughId], MatchAllApexTags: true)));
    }

    [Fact]
    public async Task ApexTags_KeepClipsWithAnApexOfThatTagOrASubtag()
    {
        await SeedAsync();
        await AddApexAsync(oldMovieId, 100, [bathId]);
        await AddApexAsync(oldMovieId, 900, [roughId]);
        var inIntro = await AddHighlightAsync(oldMovieId, 50, 150);
        await AddHighlightAsync(oldMovieId, 850, 950);

        Assert.Equal(["OLD-001/Intro"], await TitlesAsync(new SceneWallFilter(ApexTagIds: [bathId])));
        Assert.Equal(["OLD-001/Scene 2"], await TitlesAsync(new SceneWallFilter(ApexTagIds: [playId])));
        Assert.Equal([inIntro], await HighlightIdsAsync(new SceneWallFilter(ApexTagIds: [bathId])));
        // Scene tags don't count as apex tags: Intro is tagged Bath, Scene 2 Rough.
        Assert.Empty(await TitlesAsync(new SceneWallFilter(TagIds: [bathId], ApexTagIds: [roughId])));
    }

    [Fact]
    public async Task ApexPage_NamesTheActorEvenInASoloMovie()
    {
        await SeedAsync();
        await AddApexAsync(newMovieId, 100, [roughId]);

        // Unlike Movie Detail, the wall mixes movies, so her name still tells them apart.
        var card = (await wall.GetApexPageAsync(new SceneWallFilter(), SceneWallSort.ReleaseDate, 1, 0, 50)).Cards.Single();
        Assert.Equal("Mikami Yua — Rough", card.DisplayTitle);
    }

    [Fact]
    public async Task ApexPage_CarriesTheApexAndMovieDetails()
    {
        await SeedAsync();
        var second = await AddApexAsync(oldMovieId, 900, [roughId], [aikaId], favorite: true);
        var first = await AddApexAsync(oldMovieId, 100, [bathId]);

        var page = await wall.GetApexPageAsync(new SceneWallFilter(), SceneWallSort.ReleaseDate, 1, 0, 50);

        Assert.Equal(2, page.TotalCount);
        Assert.Equal([first, second], page.Cards.Select(c => c.ApexId));
        var card = page.Cards[1];
        Assert.Equal("Aika — Rough", card.DisplayTitle);
        Assert.Equal("OLD-001", card.Code);
        Assert.Equal("Old one", card.MovieTitle);
        Assert.Equal(900, card.Seconds);
        Assert.Equal(["Aika"], card.Actors);
        Assert.Equal(new SceneTagItem(roughId, "Rough", "Play"), Assert.Single(card.Tags));
        Assert.True(card.IsFavorite);
        Assert.Equal(3600d, card.DurationSeconds);
        // Without a media service nothing advertises a screenshot or preview.
        Assert.Null(card.ThumbVersion);
        Assert.Null(card.PreviewVersion);
        Assert.Equal(ApexWindow.Default, card.Window);
    }

    [Fact]
    public async Task ApexPage_CarriesEachApexsScreenshotAndPreviewVersions()
    {
        await SeedAsync();
        var withMedia = await AddApexAsync(oldMovieId, 100);
        var without = await AddApexAsync(oldMovieId, 900);
        var media = Substitute.For<IApexMediaService>();
        media.ServesVariant(Arg.Any<string>()).Returns(true);
        media.IsCurrent(Arg.Any<CachedImage>(), Arg.Any<SceneMediaWindow>()).Returns(true);
        var stamped = new DateTime(2026, 10, 1, 12, 0, 0, DateTimeKind.Utc);
        await using (var db = await factory.CreateDbContextAsync())
        {
            foreach (var variant in new[] { SceneMediaService.VariantThumb, SceneMediaService.VariantPreview })
            {
                db.CachedImages.Add(new CachedImage
                {
                    Code = "OLD-001",
                    Role = ApexMediaService.Role,
                    Index = withMedia,
                    Variant = variant,
                    StorageId = Guid.NewGuid(),
                    SceneStartMs = 100_000,
                    SceneEndMs = 100_000,
                    UpdatedAt = stamped,
                });
            }
            await db.SaveChangesAsync();
        }
        var withMediaWall = new RefreshingSceneWall(factory, TestServices.SceneWallQueryService(factory, scenes, apexService: TestServices.MovieApexService(factory, media)));

        var cards = (await withMediaWall.GetApexPageAsync(new SceneWallFilter(), SceneWallSort.ReleaseDate, 1, 0, 50)).Cards;

        Assert.Equal([withMedia, without], cards.Select(c => c.ApexId));
        Assert.Equal([stamped.Ticks, null], cards.Select(c => c.ThumbVersion));
        Assert.Equal([stamped.Ticks, null], cards.Select(c => c.PreviewVersion));
    }

    [Fact]
    public async Task ApexPage_CarriesEachApexsOwnWindow()
    {
        await SeedAsync();
        var apexId = (await TestServices.MovieApexService(factory).AddApexAsync(oldMovieId, 900, [], window: new ApexWindowOverride(2, 20))).ApexId;

        var card = Assert.Single((await wall.GetApexPageAsync(new SceneWallFilter(), SceneWallSort.ReleaseDate, 1, 0, 50)).Cards);

        Assert.Equal((apexId, new ApexWindow(2, 20)), ((int?)card.ApexId, card.Window));
    }

    [Fact]
    public async Task ContentTypes_FilterScenesHighlightsAndApexesByTheirMoviesType()
    {
        await SeedAsync();
        await using (var db = await factory.CreateDbContextAsync())
        {
            db.Movies.Single(m => m.Id == newMovieId).ContentType = MovieContentType.Uncensored;
            await db.SaveChangesAsync();
        }

        var oldHighlight = await AddHighlightAsync(oldMovieId, 100, 110);
        var newHighlight = await AddHighlightAsync(newMovieId, 100, 110);
        var oldApex = await AddApexAsync(oldMovieId, 100);
        var newApex = await AddApexAsync(newMovieId, 50);
        var uncensored = new SceneWallFilter(ContentTypes: [MovieContentType.Uncensored]);
        var censored = new SceneWallFilter(ContentTypes: [MovieContentType.Censored]);

        Assert.Equal(["NEW-001/Scene 1"], await TitlesAsync(uncensored));
        Assert.Equal(["OLD-001/Intro", "OLD-001/Scene 2"], await TitlesAsync(censored));
        Assert.Equal([newHighlight], await HighlightIdsAsync(uncensored));
        Assert.Equal([oldHighlight], await HighlightIdsAsync(censored));
        Assert.Equal([newApex], await ApexIdsAsync(uncensored));
        Assert.Equal([oldApex], await ApexIdsAsync(censored));
        Assert.Empty(await TitlesAsync(new SceneWallFilter(ContentTypes: [MovieContentType.Decensored])));
        Assert.Equal(3, (await TitlesAsync(new SceneWallFilter(ContentTypes: [MovieContentType.Censored, MovieContentType.Uncensored]))).Count);
        Assert.Empty(await TitlesAsync(new SceneWallFilter(Studios: ["S1"], ContentTypes: [MovieContentType.Uncensored])));
    }

    [Fact]
    public async Task ApexPage_FiltersAndOrdersByTheApexsOwnValues()
    {
        await SeedAsync();
        var oldApex = await AddApexAsync(oldMovieId, 100, [roughId], [aikaId], favorite: true);
        var newApex = await AddApexAsync(newMovieId, 50, [bathId], [yuaId]);

        Assert.Equal([newApex, oldApex], await ApexIdsAsync(new SceneWallFilter()));
        Assert.Equal([oldApex], await ApexIdsAsync(new SceneWallFilter(ApexTagIds: [playId])));
        Assert.Equal([newApex], await ApexIdsAsync(new SceneWallFilter(ActorIds: [yuaId])));
        Assert.Equal([oldApex], await ApexIdsAsync(new SceneWallFilter(FavoritesOnly: true)));
        Assert.Equal([oldApex], await ApexIdsAsync(new SceneWallFilter(Studios: ["S1"])));
        Assert.Equal([newApex], await ApexIdsAsync(new SceneWallFilter(Text: "new")));
        // The scene tag filter and ApexOnly don't apply to apexes.
        Assert.Equal([newApex, oldApex], await ApexIdsAsync(new SceneWallFilter(TagIds: [bathId], ApexOnly: true)));
    }

    [Fact]
    public async Task ApexOptions_OfferTheApexesActorsStudiosAndTags()
    {
        await SeedAsync();
        await AddApexAsync(oldMovieId, 100, [roughId], [aikaId]);

        var options = await wall.GetApexOptionsAsync();

        Assert.Empty(options.Tags);
        Assert.Equal([new SceneWallOption(aikaId, "Aika")], options.Actors);
        Assert.Equal(["S1"], options.Studios);
        Assert.Equal([new SceneWallOption(roughId, "Play › Rough")], options.ApexTags);
        Assert.Equal(options.ApexTags, (await wall.GetOptionsAsync()).ApexTags);
        Assert.Equal(options.ApexTags, (await wall.GetHighlightOptionsAsync()).ApexTags);
    }

    // --- Play all playlists ---

    [Fact]
    public async Task Playlists_NameAndTimeEveryClipTheWayTheCardsDo()
    {
        await SeedAsync();
        await using (var db = await factory.CreateDbContextAsync())
        {
            foreach (var movie in db.Movies) movie.LocalFileSizeBytes = 1;
            await db.SaveChangesAsync();
        }
        await AddHighlightAsync(oldMovieId, 590, 610, "Crossing", tags: [bathId], actors: [aikaId]);
        await AddHighlightAsync(oldMovieId, 700, 710, tags: [roughId]);
        await AddHighlightAsync(oldMovieId, 30, 45); // untitled, in Intro: Aika and Bath
        await AddHighlightAsync(newMovieId, 5, 9);
        await AddApexAsync(oldMovieId, 100, tagIds: [bathId], actorIds: [aikaId]);
        await AddApexAsync(oldMovieId, 700);
        await AddApexAsync(newMovieId, 2, tagIds: [roughId]);
        var filter = new SceneWallFilter();
        const SceneWallSort sort = SceneWallSort.ReleaseDate;

        var scenePlaylist = await wall.GetPlaylistAsync(ClipKind.Scene, filter, sort, 1);
        var highlightPlaylist = await wall.GetPlaylistAsync(ClipKind.Highlight, filter, sort, 1);
        var apexPlaylist = await wall.GetPlaylistAsync(ClipKind.Apex, filter, sort, 1);

        Assert.Equal((await wall.GetPageAsync(filter, sort, 1, 0, 50)).Cards.Select(PlayerClip.FromScene),
            scenePlaylist.Select(c => PlayerClip.FromPlaylist(PlayerClipKind.Scene, c)));
        Assert.Equal((await wall.GetHighlightPageAsync(filter, sort, 1, 0, 50)).Cards.Select(PlayerClip.FromHighlight),
            highlightPlaylist.Select(c => PlayerClip.FromPlaylist(PlayerClipKind.Highlight, c)));
        Assert.Equal((await wall.GetApexPageAsync(filter, sort, 1, 0, 50)).Cards.Select(PlayerClip.FromApex),
            apexPlaylist.Select(c => PlayerClip.FromPlaylist(PlayerClipKind.Apex, c)));
        Assert.Equal(3, scenePlaylist.Count);
        Assert.Equal(4, highlightPlaylist.Count);
        Assert.Equal(3, apexPlaylist.Count);
    }

    [Fact]
    public async Task Playlists_ForAnActor_MatchTheClipsTheirPagesShow()
    {
        await SeedAsync();
        await using (var db = await factory.CreateDbContextAsync())
        {
            foreach (var movie in db.Movies) movie.LocalFileSizeBytes = 1;
            await db.SaveChangesAsync();
        }
        await AddHighlightAsync(oldMovieId, 590, 610, "Crossing", actors: [aikaId]);
        await AddHighlightAsync(newMovieId, 5, 9, "Other");
        await AddApexAsync(oldMovieId, 100, actorIds: [aikaId]);
        await AddApexAsync(newMovieId, 2);
        var filter = new SceneWallFilter(ActorIds: [aikaId]);
        const SceneWallSort sort = SceneWallSort.ReleaseDate;

        var scenes = await wall.GetPlaylistAsync(ClipKind.Scene, filter, sort, 0);
        var highlights = await wall.GetPlaylistAsync(ClipKind.Highlight, filter, sort, 0);
        var apexes = await wall.GetPlaylistAsync(ClipKind.Apex, filter, sort, 0);

        Assert.Equal((await wall.GetPageAsync(filter, sort, 0, 0, 50)).Cards.Select(c => c.SceneId), scenes.Select(c => c.Id));
        Assert.Equal((await wall.GetHighlightPageAsync(filter, sort, 0, 0, 50)).Cards.Select(c => c.HighlightId), highlights.Select(c => c.Id));
        Assert.Equal((await wall.GetApexPageAsync(filter, sort, 0, 0, 50)).Cards.Select(c => c.ApexId), apexes.Select(c => c.Id));
        Assert.Equal("Crossing", Assert.Single(highlights).DisplayTitle);
        Assert.Single(apexes);
    }

    [Fact]
    public async Task Playlists_LeaveOutMoviesWithoutALocalVideo_AndFollowTheFilter()
    {
        await SeedAsync();
        await using (var db = await factory.CreateDbContextAsync())
        {
            db.Movies.Single(m => m.Id == newMovieId).LocalFileSizeBytes = 1;
            await db.SaveChangesAsync();
        }
        await AddHighlightAsync(oldMovieId, 30, 45, "Skipped");
        await AddHighlightAsync(newMovieId, 5, 9, "Kept");
        await AddApexAsync(oldMovieId, 100);

        var scenes = await wall.GetPlaylistAsync(ClipKind.Scene, new SceneWallFilter(), SceneWallSort.ReleaseDate, 1);
        Assert.Equal("NEW-001", Assert.Single(scenes).Code);
        Assert.Equal("Kept", Assert.Single(await wall.GetPlaylistAsync(ClipKind.Highlight, new SceneWallFilter(), SceneWallSort.ReleaseDate, 1)).DisplayTitle);
        Assert.Empty(await wall.GetPlaylistAsync(ClipKind.Apex, new SceneWallFilter(), SceneWallSort.ReleaseDate, 1));
        Assert.Empty(await wall.GetPlaylistAsync(ClipKind.Scene, new SceneWallFilter(TagIds: [bathId]), SceneWallSort.ReleaseDate, 1));
    }

    [Theory]
    [InlineData(ClipKind.Scene, SceneWallSort.ReleaseDate)]
    [InlineData(ClipKind.Scene, SceneWallSort.DateAdded)]
    [InlineData(ClipKind.Highlight, SceneWallSort.ReleaseDate)]
    [InlineData(ClipKind.Highlight, SceneWallSort.DateAdded)]
    [InlineData(ClipKind.Apex, SceneWallSort.ReleaseDate)]
    [InlineData(ClipKind.Apex, SceneWallSort.DateAdded)]
    public async Task MoviesOfTheSameDate_ComeLowestIdFirst_OnEveryWallAndInPlayAll(ClipKind kind, SceneWallSort sort)
    {
        var date = new DateTime(2024, 1, 1);
        var movies = await SeedSameDateMoviesAsync(datesOf: [date, date, date]);
        foreach (var movie in movies.AsEnumerable().Reverse())
        {
            await AddHighlightAsync(movie, 10, 20);
            await AddApexAsync(movie, 10);
        }

        var shown = kind switch
        {
            ClipKind.Highlight => (await wall.GetHighlightPageAsync(new SceneWallFilter(), sort, 1, 0, 50)).Cards.Select(c => c.MovieId),
            ClipKind.Apex => (await wall.GetApexPageAsync(new SceneWallFilter(), sort, 1, 0, 50)).Cards.Select(c => c.MovieId),
            _ => (await wall.GetPageAsync(new SceneWallFilter(), sort, 1, 0, 50)).Cards.Select(c => c.MovieId),
        };
        Assert.Equal(movies, shown.Distinct());
        Assert.Equal(movies, (await wall.GetPlaylistAsync(kind, new SceneWallFilter(), sort, 1)).Select(c => c.MovieId).Distinct());
    }

    [Fact]
    public async Task MoviesOfTheSameDate_ComeLowestIdFirst_AndPageWithoutOverlap()
    {
        var movies = await SeedSameDateMoviesAsync(datesOf: [new DateTime(2024, 1, 1), new DateTime(2024, 1, 1), new DateTime(2024, 1, 1), null, null]);
        List<string> expected = [.. movies.SelectMany(id => new[] { $"{id}/0", $"{id}/100" })];

        List<string> paged = [];
        for (var skip = 0; skip < 12; skip += 3)
        {
            var page = await wall.GetPageAsync(new SceneWallFilter(), SceneWallSort.ReleaseDate, 1, skip, 3);
            Assert.Equal(10, page.TotalCount);
            paged.AddRange(page.Cards.Select(c => $"{c.MovieId}/{c.StartSeconds}"));
        }

        Assert.Equal(expected, paged);
    }

    /// <summary>A movie for each date, in that order, with two scenes each, the later one added first.</summary>
    private async Task<List<int>> SeedSameDateMoviesAsync(DateTime?[] datesOf)
    {
        await using var db = await factory.CreateDbContextAsync();
        List<int> ids = [];
        foreach (var date in datesOf)
        {
            var movie = new Movie { Code = $"SAME-{ids.Count + 1:000}", MetaReleaseDate = date, FileAddedAt = new DateTime(2025, 1, 1), LocalFileSizeBytes = 1, MediaDurationSeconds = 3600 };
            db.Movies.Add(movie);
            await db.SaveChangesAsync();
            foreach (var start in new[] { 100, 0 })
            {
                db.Scenes.Add(new Scene { MovieId = movie.Id, StartSeconds = start });
                await db.SaveChangesAsync();
            }
            ids.Add(movie.Id);
        }
        return ids;
    }

    [Fact]
    public async Task ExistingFilterIds_AreTheTagsAndActorsThatAreStillThere()
    {
        await SeedAsync();
        const int gone = 999_999;

        var existing = await wall.GetExistingFilterIdsAsync([bathId, gone, playId], [gone, rinId]);
        Assert.Equal([playId, bathId], existing.TagIds.Order());
        Assert.Equal([rinId], existing.ActorIds);

        var none = await wall.GetExistingFilterIdsAsync([], []);
        Assert.Empty(none.TagIds);
        Assert.Empty(none.ActorIds);
    }

    [Theory]
    [InlineData(ClipKind.Scene)]
    [InlineData(ClipKind.Highlight)]
    [InlineData(ClipKind.Apex)]
    public async Task PlaylistClips_KeepTheOrderAskedFor_AndLeaveOutDeletedClips(ClipKind kind)
    {
        await SeedAsync();
        foreach (var start in new[] { 10, 200, 400 })
        {
            await AddHighlightAsync(oldMovieId, start, start + 5);
            await AddApexAsync(oldMovieId, start);
        }
        await using (var db = await factory.CreateDbContextAsync())
        {
            foreach (var movie in db.Movies) movie.LocalFileSizeBytes = 1;
            await db.SaveChangesAsync();
        }
        var ids = await wall.GetPlaylistIdsAsync(kind, new SceneWallFilter(), SceneWallSort.ReleaseDate, 1);
        Assert.Equal(3, ids.Length);

        await using (var db = await factory.CreateDbContextAsync())
        {
            await (kind switch
            {
                ClipKind.Highlight => db.MovieHighlights.Where(h => h.Id == ids[1]).ExecuteDeleteAsync(),
                ClipKind.Apex => db.MovieApexes.Where(a => a.Id == ids[1]).ExecuteDeleteAsync(),
                _ => db.Scenes.Where(s => s.Id == ids[1]).ExecuteDeleteAsync(),
            });
        }

        Assert.Equal([ids[2], ids[0]], (await wall.GetPlaylistClipsAsync(kind, [ids[2], ids[1], ids[0]])).Select(c => c.Id));
    }

    [Fact]
    public async Task MovieIds_KeepOnlyThoseMoviesClips_OfEveryKind()
    {
        await SeedAsync();
        var highlights = TestServices.MovieHighlightService(factory);
        var apexes = TestServices.MovieApexService(factory);
        foreach (var movieId in new[] { oldMovieId, newMovieId })
        {
            await highlights.AddHighlightAsync(movieId, 10, 20, null);
            await apexes.AddApexAsync(movieId, 15, []);
        }
        var filter = new SceneWallFilter(MovieIds: [newMovieId]);

        Assert.Equal(["NEW-001/Scene 1"], await TitlesAsync(filter));
        Assert.All((await wall.GetHighlightPageAsync(filter, SceneWallSort.ReleaseDate, 1, 0, 50)).Cards, c => Assert.Equal(newMovieId, c.MovieId));
        Assert.Single((await wall.GetHighlightPageAsync(filter, SceneWallSort.ReleaseDate, 1, 0, 50)).Cards);
        Assert.Equal(newMovieId, Assert.Single((await wall.GetApexPageAsync(filter, SceneWallSort.ReleaseDate, 1, 0, 50)).Cards).MovieId);
    }

    [Fact]
    public async Task Cards_CarryTheirActorsIds_AndWhereTheyComeFrom()
    {
        await SeedAsync();
        await TestServices.MovieHighlightService(factory).AddHighlightAsync(oldMovieId, 10, 20, null);
        await TestServices.MovieApexService(factory).AddApexAsync(oldMovieId, 15, []);

        var sceneCards = (await wall.GetPageAsync(new SceneWallFilter(), SceneWallSort.ReleaseDate, 1, 0, 50)).Cards;
        var intro = sceneCards.Single(c => c.DisplayTitle == "Intro");
        Assert.Equal([new SceneActorItem(aikaId, "Aika")], intro.ActorItems);
        Assert.Equal(ActorSource.Explicit, intro.ActorsFrom);
        var inheriting = sceneCards.Single(c => c.Code == "NEW-001");
        Assert.Equal([yuaId], inheriting.ActorItems.Select(a => a.ActorId));
        Assert.Equal(ActorSource.Cast, inheriting.ActorsFrom);

        var highlight = Assert.Single((await wall.GetHighlightPageAsync(new SceneWallFilter(), SceneWallSort.ReleaseDate, 1, 0, 50)).Cards);
        Assert.Equal([aikaId], highlight.ActorItems.Select(a => a.ActorId));
        Assert.Equal(ActorSource.Scene, highlight.ActorsFrom);

        var apex = Assert.Single((await wall.GetApexPageAsync(new SceneWallFilter(), SceneWallSort.ReleaseDate, 1, 0, 50)).Cards);
        Assert.Equal([aikaId], apex.ActorItems.Select(a => a.ActorId));
        Assert.Equal(ActorSource.Highlight, apex.ActorsFrom);
    }

    [Fact]
    public async Task Watched_GoesByEachClipsOwnPlaysAndTime()
    {
        await SeedAsync();
        var highlights = TestServices.MovieHighlightService(factory);
        var best = (await highlights.AddHighlightAsync(oldMovieId, 10, 40, null)).HighlightId!.Value;
        await highlights.AddHighlightAsync(oldMovieId, 50, 80, null);
        var now = DateTime.UtcNow;
        await using (var db = await factory.CreateDbContextAsync())
        {
            var ids = await db.Scenes.OrderBy(s => s.MovieId).ThenBy(s => s.StartSeconds).Select(s => s.Id).ToListAsync();
            MoviePlayback Played(int daysAgo, double seconds, PlaybackKind kind = PlaybackKind.Scene) =>
                new() { MovieId = oldMovieId, MovieCode = "OLD-001", Kind = kind, ClipSeconds = 100, StartedAt = now.AddDays(-daysAgo), SecondsPlayed = seconds };
            MoviePlayback Of(int scene, MoviePlayback playback)
            {
                playback.SceneId = ids[scene];
                return playback;
            }
            var highlight = Played(1, 100, PlaybackKind.Highlight);
            highlight.HighlightId = best;
            var apexes = new[] { new MovieApex { MovieId = oldMovieId, Seconds = 100 }, new MovieApex { MovieId = oldMovieId, Seconds = 900 } };
            db.MovieApexes.AddRange(apexes);
            var apex = Played(1, 100, PlaybackKind.Apex);
            apex.Apexes.Add(new MoviePlaybackApex { Apex = apexes[1] });
            // The intro twice for 2 minutes, scene 2 once for 5; the movie's own play is no clip's.
            db.MoviePlaybacks.AddRange(Of(0, Played(400, 60)), Of(0, Played(400, 60)), Of(1, Played(2, 290)), Of(1, Played(1, 10)), highlight, apex, Played(1, 9000, PlaybackKind.Movie));
            await db.SaveChangesAsync();
        }

        Assert.Equal(["NEW-001/Scene 1"], await TitlesAsync(new(NeverWatched: true)));
        Assert.Equal(["OLD-001/Intro"], await TitlesAsync(new(Watched: new() { Plays = new(2) })));
        Assert.Equal(["OLD-001/Scene 2"], await TitlesAsync(new(Watched: new() { Time = new(3, 5) })));
        Assert.Equal(["OLD-001/Scene 2"], await TitlesAsync(new(Watched: new() { Last = LastWatchedFilter.PastWeek })));
        Assert.Equal(["OLD-001/Intro"], await TitlesAsync(new(Watched: new() { Last = LastWatchedFilter.Longer })));

        Assert.Equal(["OLD-001/Intro", "OLD-001/Scene 2", "NEW-001/Scene 1"], await TitlesAsync(new(), SceneWallSort.Plays));
        Assert.Equal(["OLD-001/Scene 2", "OLD-001/Intro", "NEW-001/Scene 1"], await TitlesAsync(new(), SceneWallSort.TimeWatched));
        Assert.Equal(["OLD-001/Scene 2", "OLD-001/Intro", "NEW-001/Scene 1"], await TitlesAsync(new(), SceneWallSort.LastWatched));

        Assert.Equal([2, 1, 0], (await wall.GetPageAsync(new(), SceneWallSort.Plays, 1, 0, 50)).Cards.Select(c => c.Plays));
        Assert.Equal([1, 0], (await wall.GetHighlightPageAsync(new(), SceneWallSort.Plays, 1, 0, 50)).Cards.Select(c => c.Plays));
        Assert.Equal([(900, 1), (100, 0)], (await wall.GetApexPageAsync(new(), SceneWallSort.LastWatched, 1, 0, 50)).Cards.Select(c => (c.Seconds, c.Plays)));
        Assert.Single((await wall.GetApexPageAsync(new(NeverWatched: true), SceneWallSort.TimeWatched, 1, 0, 50)).Cards);
        Assert.Equal(new WatchedOptions(new(0, 2), new(0, 5)), (await wall.GetOptionsAsync()).Watched);
        Assert.Equal(new WatchedOptions(new(0, 1), new(0, 2)), (await wall.GetHighlightOptionsAsync()).Watched);
        Assert.Equal(new WatchedOptions(new(0, 1), new(0, 2)), (await wall.GetApexOptionsAsync()).Watched);
    }
}

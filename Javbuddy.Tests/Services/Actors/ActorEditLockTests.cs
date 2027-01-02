using System.Text.Json;
using Bunit;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Api;
using Javbuddy.Services.Images;
using Javbuddy.Services.MinnanoAv;
using Javbuddy.Services.R18Dev;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using ActorEdit = Javbuddy.Components.Pages.ActorEdit;

namespace Javbuddy.Tests.Services.Actors;

/// <summary>An actor edited, or merged again, while a merge is about to save: nothing reported as saved goes with the actor
/// the merge deletes. And a name taken while an actor is added with it.</summary>
public sealed class ActorEditLockTests : IDisposable
{
    private readonly BeforeNextSave nextSave = new();
    private readonly TestDbContextFactory factory;
    private readonly ActorEditLock actorLock = new();

    public ActorEditLockTests() => factory = TestDbContextFactory.WithConnectionPerContext(nextSave);

    public void Dispose() => factory.Dispose();

    private ActorMergeService Merges => TestServices.ActorMergeService(factory, actorLock: actorLock);

    [Fact]
    public async Task MergingTheKeptActorOnWhileTheMergeSaves_HandsEverythingToTheLastOne()
    {
        var (first, second, movie) = await SeedAsync();
        var last = await factory.AddAsync(new Actor { FirstName = "Cccc" });
        Task<ActorOperationResult>? next = null;
        nextSave.Do(() => StartAsync(next = Task.Run(() => Merges.MergeAsync(second.Id, last.Id))), IsMerging);

        var merged = await Merges.MergeAsync(first.Id, second.Id);

        Assert.True(merged.Success, merged.ErrorMessage);
        var mergedOn = await next!;
        Assert.True(mergedOn.Success, mergedOn.ErrorMessage);
        await AssertOnlyActorHasAllAsync(last.Id, movie.Id, "Aaaa", "Bbbb");
    }

    [Fact]
    public async Task MergingOneActorIntoTwoOthersAtOnce_OnlyDoesTheFirst()
    {
        var (source, first, movie) = await SeedAsync();
        var second = await factory.AddAsync(new Actor { FirstName = "Cccc" });
        Task<ActorOperationResult>? other = null;
        nextSave.Do(() => StartAsync(other = Task.Run(() => Merges.MergeAsync(source.Id, second.Id))), IsMerging);

        var merged = await Merges.MergeAsync(source.Id, first.Id);

        Assert.True(merged.Success, merged.ErrorMessage);
        var refused = await other!;
        Assert.Equal((false, "Source actor not found."), (refused.Success, refused.ErrorMessage));
        await using (var db = await factory.CreateDbContextAsync())
        {
            Assert.False(await db.ActorAliases.AnyAsync(alias => alias.ActorId == second.Id));
            await db.Actors.Where(actor => actor.Id == second.Id).ExecuteDeleteAsync();
        }
        await AssertOnlyActorHasAllAsync(first.Id, movie.Id, "Aaaa");
    }

    [Theory]
    [InlineData("rename")]
    [InlineData("r18.dev name")]
    [InlineData("add alias")]
    [InlineData("remove alias")]
    [InlineData("favorite")]
    [InlineData("import")]
    public async Task AnEditOfTheMergedActorWhileTheMergeSaves_IsNotReportedAsSaved(string edit)
    {
        var (source, target, movie) = await SeedAsync();
        var alias = await factory.AddAsync(new ActorAlias { ActorId = source.Id, Name = "Old Alias" });
        var actors = TestServices.ActorService(factory, actorLock: actorLock);
        var imports = TestServices.ActorImportService(factory, actorLock: actorLock);
        Task<bool>? edited = null;
        nextSave.Do(() => StartAsync(edited = Task.Run(async () => edit switch
        {
            "rename" => (await actors.UpdateAsync(new ActorUpdateModel { Id = source.Id, FirstName = "Dddd" })).Success,
            "r18.dev name" => (await actors.SetR18DevNameAsync(source.Id, "Dddd")).Success,
            "add alias" => (await actors.AddAliasAsync(source.Id, "Dddd")).Success,
            "remove alias" => (await actors.RemoveAliasAsync(source.Id, alias.Id)).Success,
            "favorite" => (await actors.SetFavoriteAsync(source.Id, true)).Success,
            _ => (await imports.ImportOrEnrichFromMinnanoAvAsync(new MinnanoAvPerformerDetail { Name = "Aaaa", HeightCm = 160 }, source.Id)).Success,
        })), IsMerging);

        var merged = await Merges.MergeAsync(source.Id, target.Id);

        Assert.True(merged.Success, merged.ErrorMessage);
        Assert.False(await edited!);
        await AssertOnlyActorHasAllAsync(target.Id, movie.Id, "Aaaa", "Old Alias");
    }

    /// <summary>Only the first of these is refused by the unique index.</summary>
    [Theory]
    [InlineData("same name")]
    [InlineData("other order")]
    [InlineData("alias")]
    public async Task ANameTakenWhileAnActorIsAddedWithIt_IsRefused_WithThatActorsId(string taken)
    {
        var other = await factory.AddAsync(new Actor { FirstName = "Cccc" });
        var actors = TestServices.ActorService(factory, actorLock: actorLock);
        Task<ActorOperationResult>? second = null;
        nextSave.Do(() => StartAsync(second = Task.Run(() => taken switch
        {
            "same name" => actors.CreateAsync("Aaaa", "Bbbb"),
            "other order" => actors.CreateAsync("Bbbb", "Aaaa"),
            _ => actors.AddAliasAsync(other.Id, "Aaaa Bbbb"),
        })));

        var added = await actors.CreateAsync("Aaaa", "Bbbb");

        Assert.True(added.Success, added.ErrorMessage);
        var refused = await second!;
        Assert.Equal((false, added.Actor!.Id), (refused.Success, refused.DuplicateOfId));
        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal(2, await db.Actors.CountAsync());
        Assert.False(await db.ActorAliases.AnyAsync());
    }

    /// <summary>Both start from the kept actor as they were before the merge, and wait for it.</summary>
    [Theory]
    [InlineData("form")]
    [InlineData("PATCH")]
    public async Task AnEditOfTheKeptActorWhileTheMergeSaves_KeepsWhatTheMergeFilledIn(string by)
    {
        var favoritedAt = new DateTime(2024, 5, 1, 0, 0, 0, DateTimeKind.Utc);
        var source = await factory.AddAsync(new Actor
        {
            FirstName = "Aaaa",
            JapaneseNameKanji = "漢字",
            JapaneseNameKana = "かな",
            R18DevName = "Aaaa Dev",
            R18DevId = 77,
            JellyfinPersonId = "person-1",
            BirthDate = new DateTime(1993, 8, 16),
            HeightCm = 159,
            CupSize = "E",
            Hips = 85,
            IsRetired = true,
            IsTransgender = true,
            IsFavorite = true,
            FavoritedAt = favoritedAt,
            CupSizePeriods = { new ActorCupSizePeriod { EffectiveFrom = new DateTime(2020, 1, 1), CupSize = "D" } },
        });
        var target = await factory.AddAsync(new Actor { FirstName = "Bbbb", Waist = 60 });
        var actors = TestServices.ActorService(factory, actorLock: actorLock);
        await using var page = new EditPage(actors);
        var current = (await actors.GetByIdAsync(target.Id))!;
        var form = page.Open("Bbbb");
        await form.Find("#actor-bust").ChangeAsync("80");
        await form.Find("#actor-waist").ChangeAsync("");
        await form.FindAll("button").Single(button => button.TextContent == "+ Add dated cup size").ClickAsync();
        await form.Find(".actor-cup-period input").ChangeAsync("2022-01-01");
        await form.Find(".actor-cup-period select").ChangeAsync("F");
        Task? edited = null;
        nextSave.Do(() => StartAsync(edited = Task.Run(() => by == "form"
            ? form.Find("form").SubmitAsync()
            : ApiActorOperations.PatchAsync(current, JsonSerializer.SerializeToElement(new { bustCm = 80, waistCm = (int?)null }), actors, default))), IsMerging);

        var merged = await Merges.MergeAsync(source.Id, target.Id);

        Assert.True(merged.Success, merged.ErrorMessage);
        await edited!;
        await using var db = await factory.CreateDbContextAsync();
        var saved = await db.Actors.Include(actor => actor.CupSizePeriods).SingleAsync();
        Assert.Equal(("Bbbb", 80, null), (saved.FirstName, saved.Bust, saved.Waist));
        Assert.Equal(("漢字", "かな", "Aaaa Dev", 77, "person-1"), (saved.JapaneseNameKanji, saved.JapaneseNameKana, saved.R18DevName, saved.R18DevId, saved.JellyfinPersonId));
        Assert.Equal((new DateTime(1993, 8, 16), 159, "E", 85), (saved.BirthDate, saved.HeightCm, saved.CupSize, saved.Hips));
        Assert.Equal((true, true, true, favoritedAt), (saved.IsRetired, saved.IsTransgender, saved.IsFavorite, saved.FavoritedAt));
        Assert.Equal(by == "form" ? ["2020 D", "2022 F"] : ["2020 D"],
            saved.CupSizePeriods.OrderBy(period => period.EffectiveFrom).Select(period => $"{period.EffectiveFrom.Year} {period.CupSize}"));
    }

    [Fact]
    public async Task APatchThatClearsAFieldTheMergeFillsIn_ClearsIt()
    {
        var (source, target, _) = await SeedAsync();
        await using (var db = await factory.CreateDbContextAsync()) await db.Actors.Where(actor => actor.Id == source.Id).ExecuteUpdateAsync(set => set.SetProperty(actor => actor.HeightCm, 159));
        var actors = TestServices.ActorService(factory, actorLock: actorLock);
        var current = (await actors.GetByIdAsync(target.Id))!;
        Task<ApiOutcome<ActorDetail>>? patched = null;
        nextSave.Do(() => StartAsync(patched = Task.Run(() => ApiActorOperations.PatchAsync(current, JsonSerializer.SerializeToElement(new { heightCm = (int?)null }), actors, default))), IsMerging);

        Assert.True((await Merges.MergeAsync(source.Id, target.Id)).Success);

        Assert.Null((await patched!).Error);
        await using var after = await factory.CreateDbContextAsync();
        Assert.Null((await after.Actors.SingleAsync()).HeightCm);
    }

    [Theory]
    [InlineData("favorite")]
    [InlineData("add alias")]
    [InlineData("remove alias")]
    [InlineData("patch")]
    [InlineData("merge from")]
    [InlineData("merge into")]
    public async Task AnApiRequestForTheMergedActorWhileTheMergeSaves_IsNotFound(string request)
    {
        var (source, target, _) = await SeedAsync();
        var other = await factory.AddAsync(new Actor { FirstName = "Cccc" });
        var alias = await factory.AddAsync(new ActorAlias { ActorId = source.Id, Name = "Old Alias" });
        var actors = TestServices.ActorService(factory, actorLock: actorLock);
        var current = (await actors.GetByIdAsync(source.Id))!;
        Task<ApiOutcome<ActorDetail>>? answer = null;
        nextSave.Do(() => StartAsync(answer = Task.Run(() => request switch
        {
            "favorite" => ApiActorOperations.SetFavoriteAsync(source.Id, true, actors, default),
            "add alias" => ApiActorOperations.AddAliasAsync(source.Id, "Dddd", actors, default),
            "remove alias" => ApiActorOperations.RemoveAliasAsync(source.Id, alias.Id, actors, default),
            "patch" => ApiActorOperations.PatchAsync(current, JsonSerializer.SerializeToElement(new { bustCm = 80 }), actors, default),
            "merge from" => ApiActorOperations.MergeAsync(source.Id, other.Id, false, actors, Merges, default),
            _ => ApiActorOperations.MergeAsync(other.Id, source.Id, false, actors, Merges, default),
        })), IsMerging);

        Assert.True((await Merges.MergeAsync(source.Id, target.Id)).Success);

        var error = (await answer!).Error!;
        Assert.Equal((ApiErrorKind.NotFound, ApiError.ActorNotFound(source.Id).Message), (error.Kind, error.Message));
    }

    /// <summary>The Edit Actor page on its own circuit.</summary>
    private sealed class EditPage : InteractiveBunitContext
    {
        public EditPage(IActorService actors)
        {
            var r18Dev = Substitute.For<IR18DevSettingsService>();
            r18Dev.GetEffectiveAsync(Arg.Any<CancellationToken>()).Returns(new R18DevSettings());
            Services.AddSingleton(r18Dev);
            Services.AddSingleton(actors);
            Services.AddSingleton(ImageUploadSettings.Default);
            Services.AddSingleton(TimeProvider.System);
            Services.AddSingleton(Substitute.For<IActorImageCacheService>());
        }

        public IRenderedComponent<ActorEdit> Open(string routeName)
        {
            var page = Render<ActorEdit>(parameters => parameters.Add(p => p.RouteName, routeName));
            page.WaitForElement("#actor-bust:not([disabled])");
            return page;
        }
    }

    /// <summary>Lets the other change finish if it can; one that has to wait for this one is left waiting.</summary>
    private static Task StartAsync(Task other) => Task.WhenAny(other, Task.Delay(700));

    private static bool IsMerging(AppDbContext db) => db.ChangeTracker.Entries<Actor>().Any(entry => entry.State == EntityState.Deleted);

    private async Task<(Actor Source, Actor Target, Movie Movie)> SeedAsync()
    {
        var source = await factory.AddAsync(new Actor { FirstName = "Aaaa" });
        var target = await factory.AddAsync(new Actor { FirstName = "Bbbb" });
        var tag = await factory.AddAsync(new Tag { Name = "Test Tag" });
        var movie = await factory.AddAsync(new Movie { Code = "ABC-001", MetaActresses = "Aaaa", MovieActors = { new MovieActor { ActorId = source.Id } } });
        await factory.AddAsync(new MovieActorTag { MovieId = movie.Id, ActorId = source.Id, TagId = tag.Id });
        return (source, target, movie);
    }

    private async Task AssertOnlyActorHasAllAsync(int actorId, int movieId, params string[] aliases)
    {
        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal([actorId], await db.Actors.Select(actor => actor.Id).ToListAsync());
        Assert.Equal([(movieId, actorId)], (await db.MovieActors.ToListAsync()).Select(link => (link.MovieId, link.ActorId)));
        Assert.Equal([(movieId, actorId)], (await db.Set<MovieActorTag>().ToListAsync()).Select(tag => (tag.MovieId, tag.ActorId)));
        Assert.Equal(aliases.Order(), (await db.ActorAliases.Where(alias => alias.ActorId == actorId).Select(alias => alias.Name).ToListAsync()).Order());
    }
}

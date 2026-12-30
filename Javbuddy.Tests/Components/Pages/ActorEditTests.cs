using Bunit;
using Javbuddy.Components.Pages;
using Javbuddy.Components.Shared;
using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Images;
using Javbuddy.Services.R18Dev;
using Javbuddy.Tests.TestSupport;
using Microsoft.AspNetCore.Components;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Javbuddy.Tests.Components.Pages;

public class ActorEditTests : InteractiveBunitContext
{
    public ActorEditTests()
    {
        Services.AddSingleton(ImageUploadSettings.Default);
        Services.AddSingleton(TimeProvider.System);
        Services.AddSingleton(R18Dev(enabled: true));
    }

    private static IR18DevSettingsService R18Dev(bool enabled)
    {
        var settings = Substitute.For<IR18DevSettingsService>();
        settings.GetEffectiveAsync(Arg.Any<CancellationToken>()).Returns(new R18DevSettings { Enabled = enabled });
        return settings;
    }

    [Fact]
    public void ActorEdit_ShowsNotFound_WhenActorDoesNotExist()
    {
        var actorService = Substitute.For<IActorService>();
        actorService.GetByRouteNameAsync("Unknown", Arg.Any<CancellationToken>())
            .Returns((Actor?)null);
        Services.AddSingleton(actorService);
        Services.AddSingleton(Substitute.For<Javbuddy.Services.Images.IActorImageCacheService>());

        var cut = Render<ActorEdit>(parameters => parameters.Add(p => p.RouteName, "Unknown"));

        Assert.Contains("Actor not found", cut.Markup);
    }

    [Fact]
    public void UntilTheActorLoads_ShowsThePagesFrame_NotNotFound()
    {
        var pending = new TaskCompletionSource<Actor?>();
        var actorService = Substitute.For<IActorService>();
        actorService.GetByRouteNameAsync("Yua Mikami", Arg.Any<CancellationToken>()).Returns(pending.Task);
        Services.AddSingleton(actorService);
        Services.AddSingleton(Substitute.For<Javbuddy.Services.Images.IActorImageCacheService>());

        var cut = Render<ActorEdit>(parameters => parameters.Add(p => p.RouteName, "Yua Mikami"));

        Assert.Equal("/actors/Yua%20Mikami", cut.Find(".page-toolbar a").GetAttribute("href"));
        Assert.NotNull(cut.Find(".actor-edit-header[aria-busy] .skeleton"));
        Assert.DoesNotContain("Actor not found", cut.Markup);
        Assert.DoesNotContain("Loading…", cut.Markup);

        pending.SetResult(new Actor { Id = 42, FirstName = "Yua", LastName = "Mikami" });

        cut.WaitForAssertion(() => Assert.Equal("Yua", cut.Find("#actor-first-name").GetAttribute("value")));
        Assert.Empty(cut.FindAll("[aria-busy]"));
    }

    [Fact]
    public void ActorEdit_ForAnUnidentifiedPerformer_EditsOnlyTheLabel_AndShowsTheMovieCodeReadOnly()
    {
        var actor = new Actor { Id = 42, FirstName = "Redhead", LastName = "ABC-123", PlaceholderMovieId = 7 };
        var actorService = Substitute.For<IActorService>();
        actorService.GetByRouteNameAsync("Redhead (ABC-123)", Arg.Any<CancellationToken>()).Returns(actor);
        actorService.IsJellyfinEnabledAsync(Arg.Any<CancellationToken>()).Returns(true);
        Services.AddSingleton(actorService);
        Services.AddSingleton(Substitute.For<Javbuddy.Services.Images.IActorImageCacheService>());

        var cut = Render<ActorEdit>(parameters => parameters.Add(p => p.RouteName, "Redhead (ABC-123)"));

        Assert.Equal("Redhead", cut.Find("#actor-first-name").GetAttribute("value"));
        var code = cut.Find("#actor-movie-code");
        Assert.Equal("ABC-123", code.GetAttribute("value"));
        Assert.NotNull(code.GetAttribute("disabled"));
        Assert.Empty(cut.FindAll("#actor-last-name"));
        Assert.Empty(cut.FindAll("#actor-japanese-kanji"));
        Assert.Empty(cut.FindAll("#actor-r18dev-name"));
        Assert.Empty(cut.FindAll("#actor-jellyfin-id"));
        Assert.DoesNotContain("Manage Aliases", cut.Markup);
    }

    [Fact]
    public void ActorEdit_PopulatesFieldsFromExistingActor()
    {
        var actor = new Actor
        {
            Id = 42,
            FirstName = "Yua",
            LastName = "Mikami",
            JapaneseNameKanji = "三上悠亜",
            JapaneseNameKana = "みかみ ゆあ",
            R18DevName = "Yua Mikami",
            JellyfinPersonId = "jelly-guid-5678",
            R18DevId = 9876
        };

        var actorService = Substitute.For<IActorService>();
        actorService.GetByRouteNameAsync("Mikami Yua", Arg.Any<CancellationToken>())
            .Returns(actor);
        Services.AddSingleton(actorService);
        Services.AddSingleton(Substitute.For<Javbuddy.Services.Images.IActorImageCacheService>());

        var cut = Render<ActorEdit>(parameters => parameters.Add(p => p.RouteName, "Mikami Yua"));

        Assert.Contains("Edit Actor", cut.Markup);
        var firstNameInput = cut.Find("#actor-first-name");
        Assert.Equal("Yua", firstNameInput.GetAttribute("value"));

        var lastNameInput = cut.Find("#actor-last-name");
        Assert.Equal("Mikami", lastNameInput.GetAttribute("value"));

        var kanjiInput = cut.Find("#actor-japanese-kanji");
        Assert.Equal("三上悠亜", kanjiInput.GetAttribute("value"));

        var kanaInput = cut.Find("#actor-japanese-kana");
        Assert.Equal("みかみ ゆあ", kanaInput.GetAttribute("value"));

        var r18NameInput = cut.Find("#actor-r18dev-name");
        Assert.Equal("Yua Mikami", r18NameInput.GetAttribute("value"));

        // Upload button present
        var uploadBtn = cut.FindAll("button").FirstOrDefault(b => b.TextContent.Contains("Upload / Change Photo"));
        Assert.NotNull(uploadBtn);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void ExternalIdentifiers_ShowOnlyTheFieldsOfIntegrationsThatAreOn(bool r18Dev, bool jellyfin)
    {
        var actorService = Substitute.For<IActorService>();
        actorService.GetByRouteNameAsync("Yua Mikami", Arg.Any<CancellationToken>()).Returns(new Actor { Id = 42, FirstName = "Yua", LastName = "Mikami" });
        actorService.IsJellyfinEnabledAsync(Arg.Any<CancellationToken>()).Returns(jellyfin);
        Services.AddSingleton(actorService);
        Services.AddSingleton(Substitute.For<IActorImageCacheService>());
        Services.AddSingleton(R18Dev(r18Dev));

        var cut = Render<ActorEdit>(parameters => parameters.Add(p => p.RouteName, "Yua Mikami"));

        Assert.Equal(r18Dev, cut.FindAll("#actor-r18dev-name").Count == 1);
        Assert.Equal(r18Dev, cut.FindAll("#actor-r18dev-id").Count == 1);
        Assert.Equal(jellyfin, cut.FindAll("#actor-jellyfin-id").Count == 1);
        Assert.Equal(r18Dev || jellyfin, cut.FindAll(".card-header h5").Any(h => h.TextContent == "External Identifiers & Overrides"));
        Assert.Equal(r18Dev || jellyfin, cut.Find(".actor-edit-header p").TextContent.Contains("external identifiers"));
    }

    [Fact]
    public async Task SavingWithTheExternalIdentifiersHidden_KeepsTheirSavedValues()
    {
        using var factory = TestDbContextFactory.ForComponents();
        await factory.AddAsync(new Actor { FirstName = "Aika", R18DevName = "Aika Override", R18DevId = 9876, JellyfinPersonId = "jelly-guid-5678" });
        Services.AddSingleton<IActorService>(TestServices.ActorService(factory));
        Services.AddSingleton(Substitute.For<IActorImageCacheService>());
        Services.AddSingleton(R18Dev(enabled: false));

        var cut = Render<ActorEdit>(parameters => parameters.Add(p => p.RouteName, "Aika"));
        Assert.Empty(cut.FindAll("#actor-r18dev-name, #actor-r18dev-id, #actor-jellyfin-id"));
        cut.Find("#actor-height").Change("160");
        await cut.Find("form").SubmitAsync();

        await using var db = await factory.CreateDbContextAsync();
        var saved = await db.Actors.SingleAsync();
        Assert.Equal((160, "Aika Override", 9876, "jelly-guid-5678"), (saved.HeightCm, saved.R18DevName, saved.R18DevId, saved.JellyfinPersonId));
    }

    [Fact]
    public void ActorEdit_ShowsCustomPhotoBadge_WhenCustomPhotoExists()
    {
        var actor = new Actor { Id = 15, FirstName = "Sora", LastName = "Aoi" };
        var actorService = Substitute.For<IActorService>();
        actorService.GetByRouteNameAsync("Aoi Sora", Arg.Any<CancellationToken>())
            .Returns(actor);
        Services.AddSingleton(actorService);

        var cacheService = Substitute.For<Javbuddy.Services.Images.IActorImageCacheService>();
        cacheService.HasCustomImageAsync(15, Arg.Any<CancellationToken>()).Returns(true);
        Services.AddSingleton(cacheService);

        var cut = Render<ActorEdit>(parameters => parameters.Add(p => p.RouteName, "Aoi Sora"));

        Assert.Contains("Active Custom Photo", cut.Markup);
    }

    [Fact]
    public async Task ActorEdit_DisplaysErrorMessage_WhenSaveFails()
    {
        var actor = new Actor { Id = 10, FirstName = "Yua", LastName = "Mikami" };
        var actorService = Substitute.For<IActorService>();
        actorService.GetByRouteNameAsync("Mikami Yua", Arg.Any<CancellationToken>())
            .Returns(actor);
        actorService.UpdateAsync(Arg.Any<int>(), Arg.Any<Func<Actor, ActorUpdateModel>>(), Arg.Any<CancellationToken>())
            .Returns(ActorOperationResult.Fail("An actor named \"Mikami Yua\" already exists."));
        Services.AddSingleton(actorService);
        Services.AddSingleton(Substitute.For<Javbuddy.Services.Images.IActorImageCacheService>());

        var cut = Render<ActorEdit>(parameters => parameters.Add(p => p.RouteName, "Mikami Yua"));

        var form = cut.Find("form");
        await cut.InvokeAsync(() => form.Submit());

        var alert = cut.Find("div.alert-warning");
        Assert.Contains("An actor named \"Mikami Yua\" already exists.", alert.TextContent);
    }

    [Fact]
    public async Task ActorEdit_NavigatesToUpdatedRoute_WhenSaveSucceeds()
    {
        var actor = new Actor { Id = 10, FirstName = "Yua", LastName = "Mikami" };
        var updatedActor = new Actor { Id = 10, FirstName = "Yua", LastName = "Updated" };

        var actorService = Substitute.For<IActorService>();
        actorService.GetByRouteNameAsync("Mikami Yua", Arg.Any<CancellationToken>())
            .Returns(actor);
        actorService.UpdateAsync(Arg.Any<int>(), Arg.Any<Func<Actor, ActorUpdateModel>>(), Arg.Any<CancellationToken>())
            .Returns(ActorOperationResult.Ok(updatedActor));
        Services.AddSingleton(actorService);
        Services.AddSingleton(Substitute.For<Javbuddy.Services.Images.IActorImageCacheService>());

        var cut = Render<ActorEdit>(parameters => parameters.Add(p => p.RouteName, "Mikami Yua"));

        var form = cut.Find("form");
        await cut.InvokeAsync(() => form.Submit());

        var nav = Services.GetRequiredService<NavigationManager>();
        Assert.EndsWith("/actors/Updated%20Yua", nav.Uri);
    }

    [Fact]
    public void ActorEdit_PreviewsLocalActorImageEndpoint_AndDoesNotRenderExternalThumbnailUrlDirectly()
    {
        var actor = new Actor
        {
            Id = 42,
            FirstName = "Yua",
            LastName = "Mikami"
        };

        var actorService = Substitute.For<IActorService>();
        actorService.GetByRouteNameAsync("Mikami Yua", Arg.Any<CancellationToken>()).Returns(actor);
        actorService.HasImageAsync(42, Arg.Any<CancellationToken>()).Returns(true);
        Services.AddSingleton(actorService);

        var cacheService = Substitute.For<Javbuddy.Services.Images.IActorImageCacheService>();
        cacheService.HasCustomImageAsync(42, Arg.Any<CancellationToken>()).Returns(false);
        Services.AddSingleton(cacheService);

        var cut = Render<ActorEdit>(parameters => parameters.Add(p => p.RouteName, "Mikami Yua"));

        var previewImg = cut.Find("img.actor-preview-img");
        Assert.StartsWith("/actor-image/42/thumb", previewImg.GetAttribute("src"));

        // Guarantee no external images are rendered directly
        var allImgs = cut.FindAll("img");
        Assert.DoesNotContain(allImgs, img => (img.GetAttribute("src") ?? "").Contains("external.com"));
    }

    [Fact]
    public void ActorEdit_DoesNotRenderMetadataSourceAndAuditSection()
    {
        var actor = new Actor
        {
            Id = 42,
            FirstName = "Yua",
            LastName = "Mikami"
        };

        var actorService = Substitute.For<IActorService>();
        actorService.GetByRouteNameAsync("Mikami Yua", Arg.Any<CancellationToken>()).Returns(actor);
        Services.AddSingleton(actorService);
        Services.AddSingleton(Substitute.For<Javbuddy.Services.Images.IActorImageCacheService>());

        var cut = Render<ActorEdit>(parameters => parameters.Add(p => p.RouteName, "Mikami Yua"));

        Assert.DoesNotContain("Metadata Source & Audit", cut.Markup);
    }

    [Fact]
    public void ActorEdit_PopulatesPhysicalAttributesFromExistingActor()
    {
        var actor = new Actor
        {
            Id = 42,
            FirstName = "Yua",
            LastName = "Mikami",
            HeightCm = 157,
            CupSize = "C",
            Bust = 89,
            Waist = 65,
            Hips = 94,
            BirthDate = new DateTime(1993, 8, 16),
            IsRetired = true
        };

        var actorService = Substitute.For<IActorService>();
        actorService.GetByRouteNameAsync("Mikami Yua", Arg.Any<CancellationToken>()).Returns(actor);
        Services.AddSingleton(actorService);
        Services.AddSingleton(Substitute.For<Javbuddy.Services.Images.IActorImageCacheService>());

        var cut = Render<ActorEdit>(parameters => parameters.Add(p => p.RouteName, "Mikami Yua"));

        Assert.Contains("Physical Attributes & Measurements", cut.Markup);

        var birthdateInput = cut.Find("#actor-birthdate");
        Assert.Equal("1993-08-16", birthdateInput.GetAttribute("value"));

        var retiredCheckbox = cut.Find("#actor-retired");
        Assert.True(retiredCheckbox.HasAttribute("checked"));

        var heightInput = cut.Find("#actor-height");
        Assert.Equal("157", heightInput.GetAttribute("value"));

        var cupInput = cut.Find("#actor-cup-size");
        Assert.Equal("C", cupInput.GetAttribute("value"));

        var bustInput = cut.Find("#actor-bust");
        Assert.Equal("89", bustInput.GetAttribute("value"));

        var waistInput = cut.Find("#actor-waist");
        Assert.Equal("65", waistInput.GetAttribute("value"));

        var hipsInput = cut.Find("#actor-hips");
        Assert.Equal("94", hipsInput.GetAttribute("value"));

        // Helper explanation text
        Assert.Contains(ActorPhysicalAttributesHelper.JapaneseCupSizeExplanation, cut.Markup);
    }

    [Fact]
    public void ActorEdit_SavesPhysicalAttributes_WhenSubmitted()
    {
        var actor = new Actor
        {
            Id = 42,
            FirstName = "Yua",
            LastName = "Mikami"
        };

        var actorService = Substitute.For<IActorService>();
        actorService.GetByRouteNameAsync("Mikami Yua", Arg.Any<CancellationToken>()).Returns(actor);
        actorService.UpdateAsync(Arg.Any<int>(), Arg.Any<Func<Actor, ActorUpdateModel>>(), Arg.Any<CancellationToken>())
            .Returns(ActorOperationResult.Ok(actor));
        Services.AddSingleton(actorService);
        Services.AddSingleton(Substitute.For<Javbuddy.Services.Images.IActorImageCacheService>());

        var cut = Render<ActorEdit>(parameters => parameters.Add(p => p.RouteName, "Mikami Yua"));

        cut.Find("#actor-birthdate").Change("1993-08-16");
        cut.Find("#actor-retired").Change(true);
        cut.Find("#actor-height").Change("158");
        cut.Find("#actor-cup-size").Change("D");
        cut.Find("#actor-bust").Change("88");
        cut.Find("#actor-waist").Change("60");
        cut.Find("#actor-hips").Change("90");

        cut.Find("form").Submit();

        actorService.Received(1).UpdateAsync(
            actor.Id,
            Arg.Is<Func<Actor, ActorUpdateModel>>(edit => Matches(edit(actor), m =>
                m.Id == 42
                && m.BirthDate == new DateTime(1993, 8, 16)
                && m.IsRetired == true
                && m.HeightCm == 158
                && m.CupSize == "D"
                && m.Bust == 88
                && m.Waist == 60
                && m.Hips == 90)),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public void ActorEdit_CupSize_IsDropdownOfStandardSizes()
    {
        var actor = new Actor { Id = 42, FirstName = "Yua", LastName = "Mikami", CupSize = "C" };

        var actorService = Substitute.For<IActorService>();
        actorService.GetByRouteNameAsync("Mikami Yua", Arg.Any<CancellationToken>()).Returns(actor);
        Services.AddSingleton(actorService);
        Services.AddSingleton(Substitute.For<Javbuddy.Services.Images.IActorImageCacheService>());

        var cut = Render<ActorEdit>(parameters => parameters.Add(p => p.RouteName, "Mikami Yua"));

        var select = cut.Find("select#actor-cup-size");
        var values = select.QuerySelectorAll("option").Select(o => o.GetAttribute("value")).ToList();
        Assert.Equal(["", .. ActorPhysicalAttributesHelper.StandardCupSizes], values);
        Assert.Equal("— None —", select.QuerySelector("option")!.TextContent);
    }

    [Fact]
    public void ActorEdit_CupSize_KeepsStoredNonStandardValueAsOption()
    {
        var actor = new Actor { Id = 42, FirstName = "Yua", LastName = "Mikami", CupSize = "DD" };

        var actorService = Substitute.For<IActorService>();
        actorService.GetByRouteNameAsync("Mikami Yua", Arg.Any<CancellationToken>()).Returns(actor);
        actorService.UpdateAsync(Arg.Any<int>(), Arg.Any<Func<Actor, ActorUpdateModel>>(), Arg.Any<CancellationToken>())
            .Returns(ActorOperationResult.Ok(actor));
        Services.AddSingleton(actorService);
        Services.AddSingleton(Substitute.For<Javbuddy.Services.Images.IActorImageCacheService>());

        var cut = Render<ActorEdit>(parameters => parameters.Add(p => p.RouteName, "Mikami Yua"));

        var select = cut.Find("select#actor-cup-size");
        Assert.Equal("DD", select.GetAttribute("value"));
        Assert.Equal("DD", select.QuerySelectorAll("option").Last().GetAttribute("value"));

        cut.Find("#actor-cup-size").Change("");
        cut.Find("form").Submit();

        actorService.Received(1).UpdateAsync(
            actor.Id,
            Arg.Is<Func<Actor, ActorUpdateModel>>(edit => Matches(edit(actor), m => string.IsNullOrEmpty(m.CupSize))),
            Arg.Any<CancellationToken>());
    }

    private static bool Matches(ActorUpdateModel saved, Func<ActorUpdateModel, bool> expected) => expected(saved);

    [Fact]
    public async Task AResumedCircuit_SavesOnlyTheInputItBringsBack_OverWhatIsSavedByThen()
    {
        using var factory = TestDbContextFactory.ForComponents();
        var actor = await factory.AddAsync(new Actor { FirstName = "Aika", Bust = 83, Waist = 57 });
        var actors = TestServices.ActorService(factory);
        Services.AddSingleton<IActorService>(actors);
        Services.AddSingleton(Substitute.For<IActorImageCacheService>());
        // Kept by a build that didn't compare with the actor as they are when saving; the format is the same.
        CircuitSnapshot.Of(("actor-edit", new { heightCm = 160, waist = (int?)null })).Start(this);

        var cut = Render<ActorEdit>(parameters => parameters.Add(p => p.RouteName, "Aika"));
        Assert.Equal("160", cut.Find("#actor-height").GetAttribute("value"));
        await actors.UpdateAsync(actor.Id, now =>
        {
            var changed = ActorUpdateModel.From(now);
            (changed.Bust, changed.Hips, changed.Waist) = (90, 88, 61);
            return changed;
        });
        await cut.Find("form").SubmitAsync();

        await using var db = await factory.CreateDbContextAsync();
        var saved = await db.Actors.SingleAsync();
        Assert.Equal((160, 90, null, 88), (saved.HeightCm, saved.Bust, saved.Waist, saved.Hips));
    }

    [Theory]
    [InlineData("saved", true)]
    [InlineData("saved", false)]
    [InlineData("refused", true)]
    [InlineData("failed", true)]
    public async Task AnotherActorsAddressWhileASaveWaits_SavesTheFirstOnesEdits_AndLeavesTheSecondOnesFormAlone(string outcome, bool secondLoaded)
    {
        var first = new Actor { Id = 1, FirstName = "Aika" };
        var second = new Actor { Id = 2, FirstName = "Rin", Bust = 90 };
        var actorService = Substitute.For<IActorService>();
        var loading = new TaskCompletionSource<Actor?>();
        if (secondLoaded) loading.SetResult(second);
        actorService.GetByRouteNameAsync("Aika", Arg.Any<CancellationToken>()).Returns(first);
        actorService.GetByRouteNameAsync("Rin", Arg.Any<CancellationToken>()).Returns(loading.Task);
        Func<Actor, ActorUpdateModel>? edit = null;
        var saving = new TaskCompletionSource<ActorOperationResult>();
        actorService.UpdateAsync(1, Arg.Do<Func<Actor, ActorUpdateModel>>(value => edit = value), Arg.Any<CancellationToken>()).Returns(saving.Task);
        Services.AddSingleton(actorService);
        Services.AddSingleton(Substitute.For<IActorImageCacheService>());
        var nav = Services.GetRequiredService<NavigationManager>();
        var cut = Render<ActorEdit>(parameters => parameters.Add(p => p.RouteName, "Aika"));
        cut.Find("#actor-bust").Change("80");
        var submitted = cut.Find("form").SubmitAsync();
        nav.NavigateTo("/actors/Rin/edit");

        cut.Render(parameters => parameters.Add(p => p.RouteName, "Rin"));

        Assert.Equal((1, 80), (edit!(first).Id, edit(first).Bust));
        if (outcome == "failed") saving.SetException(new InvalidOperationException("Broken."));
        else saving.SetResult(outcome == "saved" ? ActorOperationResult.Ok(first) : ActorOperationResult.Fail("Refused."));
        await submitted;
        if (!secondLoaded) await cut.InvokeAsync(() => loading.SetResult(second));
        cut.WaitForAssertion(() => Assert.Equal("90", cut.Find("#actor-bust:not([disabled])").GetAttribute("value")));
        Assert.EndsWith("/actors/Rin/edit", nav.Uri);
        Assert.Empty(cut.FindAll("div.alert-warning"));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task AResumedCircuit_KeepsDatedCupSizesChangedMeanwhile_NextToTheEditedOnes(int pauses)
    {
        using var factory = TestDbContextFactory.ForComponents();
        var actor = new Actor { FirstName = "Aika" };
        foreach (var (year, cup) in new[] { (2018, "A"), (2019, "B"), (2020, "C") }) actor.CupSizePeriods.Add(Period(year, cup));
        await factory.AddAsync(actor);
        var actors = TestServices.ActorService(factory);
        var snapshot = new CircuitSnapshot();
        await using (var circuit = new Circuit(actors, snapshot, resumed: false))
        {
            var form = circuit.Open("Aika");
            form.FindAll(".actor-cup-period select")[2].Change("E");
            form.FindAll("button").Single(button => button.TextContent == "+ Add dated cup size").Click();
            form.FindAll(".actor-cup-period input")[3].Change("2022-01-01");
            form.FindAll(".actor-cup-period select")[3].Change("F");
            form.FindAll("button[aria-label='Remove dated cup size']")[1].Click();
            snapshot = await circuit.PauseAsync();
        }
        await ChangeAsync(factory, saved =>
        {
            saved.CupSizePeriods.Single(period => period.EffectiveFrom.Year == 2018).CupSize = "B";
            saved.CupSizePeriods.Add(Period(2023, "G"));
        });
        if (pauses == 2)
        {
            await using (var circuit = new Circuit(actors, snapshot))
            {
                circuit.Open("Aika");
                snapshot = await circuit.PauseAsync();
            }
            await ChangeAsync(factory, saved => saved.CupSizePeriods.Add(Period(2024, "H")));
        }

        await using (var circuit = new Circuit(actors, snapshot)) await circuit.Open("Aika").Find("form").SubmitAsync();

        Assert.Equal(["2018 B", "2020 E", "2022 F", "2023 G", .. pauses == 2 ? new[] { "2024 H" } : []], await CupSizesAsync(factory));
    }

    [Fact]
    public async Task AResumedCircuit_WithDatedCupSizesOfAnOlderBuild_SavesThoseItBringsBack()
    {
        using var factory = TestDbContextFactory.ForComponents();
        var actor = new Actor { FirstName = "Aika" };
        actor.CupSizePeriods.Add(Period(2018, "A"));
        await factory.AddAsync(actor);
        var snapshot = CircuitSnapshot.Of(("actor-edit", new { cupSizePeriods = new[] { new { effectiveFrom = new DateTime(2020, 1, 1), cupSize = "D" } } }));

        await using (var circuit = new Circuit(TestServices.ActorService(factory), snapshot)) await circuit.Open("Aika").Find("form").SubmitAsync();

        Assert.Equal(["2020 D"], await CupSizesAsync(factory));
    }

    [Fact]
    public async Task AResumedCircuit_DoesntClearAFieldThatWasTypedInAndEmptiedAgain_ButOneThatHadAValue()
    {
        using var factory = TestDbContextFactory.ForComponents();
        await factory.AddAsync(new Actor { FirstName = "Aika", JapaneseNameKana = "かな" });
        var actors = TestServices.ActorService(factory);
        CircuitSnapshot snapshot;
        await using (var circuit = new Circuit(actors, new CircuitSnapshot(), resumed: false))
        {
            var form = circuit.Open("Aika");
            form.Find("#actor-japanese-kanji").Change("字");
            form.Find("#actor-japanese-kanji").Change("");
            form.Find("#actor-japanese-kana").Change("");
            snapshot = await circuit.PauseAsync();
        }
        await ChangeAsync(factory, saved => saved.JapaneseNameKanji = "漢字");

        await using (var circuit = new Circuit(actors, snapshot)) await circuit.Open("Aika").Find("form").SubmitAsync();

        await using var db = await factory.CreateDbContextAsync();
        var after = await db.Actors.SingleAsync();
        Assert.Equal(("漢字", null), (after.JapaneseNameKanji, after.JapaneseNameKana));
    }

    private static ActorCupSizePeriod Period(int year, string cup) => new() { EffectiveFrom = new DateTime(year, 1, 1), CupSize = cup };

    private static async Task ChangeAsync(TestDbContextFactory factory, Action<Actor> change)
    {
        await using var db = await factory.CreateDbContextAsync();
        change(await db.Actors.Include(actor => actor.CupSizePeriods).SingleAsync());
        await db.SaveChangesAsync();
    }

    private static async Task<List<string>> CupSizesAsync(TestDbContextFactory factory)
    {
        await using var db = await factory.CreateDbContextAsync();
        var actor = await db.Actors.Include(a => a.CupSizePeriods).SingleAsync();
        return [.. actor.CupSizePeriods.OrderBy(period => period.EffectiveFrom).Select(period => $"{period.EffectiveFrom.Year} {period.CupSize}")];
    }

    /// <summary>One circuit with the page on it.</summary>
    private sealed class Circuit : InteractiveBunitContext
    {
        public Func<Task<CircuitSnapshot>> PauseAsync { get; }

        public Circuit(IActorService actors, CircuitSnapshot from, bool resumed = true)
        {
            Services.AddSingleton(ImageUploadSettings.Default);
            Services.AddSingleton(TimeProvider.System);
            Services.AddSingleton(actors);
            Services.AddSingleton(R18Dev(enabled: false));
            Services.AddSingleton(Substitute.For<IActorImageCacheService>());
            PauseAsync = from.Start(this, resumed);
        }

        public IRenderedComponent<ActorEdit> Open(string routeName)
        {
            var page = Render<ActorEdit>(parameters => parameters.Add(p => p.RouteName, routeName));
            page.WaitForElement("#actor-bust:not([disabled])");
            return page;
        }
    }

    [Fact]
    public void TheHandedOverHeader_RoundTripsThroughJson_WithTheActorsAliasesAndCupSizes()
    {
        var header = new ActorEdit.ActorEditHeader("Mikami Yua", HandoverJson.LinkedActor(), true, true, true, true);

        var back = HandoverJson.RoundTrip(header);

        HandoverJson.AssertActorSurvived(back.Actor);
        Assert.Equal(header with { Actor = back.Actor }, back);
    }

    // A short database error ended the page, or left it out (#725).
    [Fact]
    public void AFailedCheckForThePhoto_IsShown_AndTheFormStillOpens()
    {
        var actorService = Substitute.For<IActorService>();
        actorService.GetByRouteNameAsync("Yua Mikami", Arg.Any<CancellationToken>()).Returns(new Actor { Id = 42, FirstName = "Yua", LastName = "Mikami" });
        Services.AddSingleton(actorService);
        var images = Substitute.For<IActorImageCacheService>();
        images.HasCustomImageAsync(42, Arg.Any<CancellationToken>()).ThrowsAsync(new IOException("Busy."));
        Services.AddSingleton(images);

        var cut = Render<ActorEdit>(parameters => parameters.Add(p => p.RouteName, "Yua Mikami"));

        Assert.Equal("Yua", cut.Find("#actor-first-name").GetAttribute("value"));
        Assert.Equal("Could not check the actor's photo: Busy.", cut.Find(".alert-warning").TextContent);
    }

    [Fact]
    public async Task AFailedCheckAfterAPhotoChange_IsShown_AndKeepsTheEdits()
    {
        var actorService = Substitute.For<IActorService>();
        actorService.GetByRouteNameAsync("Yua Mikami", Arg.Any<CancellationToken>()).Returns(new Actor { Id = 42, FirstName = "Yua", LastName = "Mikami" });
        Services.AddSingleton(actorService);
        var images = Substitute.For<IActorImageCacheService>();
        Services.AddSingleton(images);
        var cut = Render<ActorEdit>(parameters => parameters.Add(p => p.RouteName, "Yua Mikami"));
        cut.Find("#actor-first-name").Change("Edited");
        images.HasCustomImageAsync(42, Arg.Any<CancellationToken>()).ThrowsAsync(new IOException("Busy."));

        await cut.InvokeAsync(() => cut.FindComponent<ActorImageUploadModal>().Instance.OnPhotoChanged.InvokeAsync());

        Assert.Equal("Could not check the actor's photo: Busy.", cut.Find(".alert-warning").TextContent);
        Assert.Equal("Edited", cut.Find("#actor-first-name").GetAttribute("value"));
    }
}

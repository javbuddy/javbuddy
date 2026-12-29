using Bunit;
using Javbuddy.Components.Pages;
using Javbuddy.Components.Shared;
using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Images;
using Javbuddy.Tests.TestSupport;
using Microsoft.AspNetCore.Components;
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

        Assert.Contains("Actor not found.", cut.Markup);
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
        Assert.DoesNotContain("Actor not found.", cut.Markup);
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
        actorService.UpdateAsync(Arg.Any<ActorUpdateModel>(), Arg.Any<CancellationToken>())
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
        actorService.UpdateAsync(Arg.Any<ActorUpdateModel>(), Arg.Any<CancellationToken>())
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
        actorService.UpdateAsync(Arg.Any<ActorUpdateModel>(), Arg.Any<CancellationToken>())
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
            Arg.Is<ActorUpdateModel>(m =>
                m.Id == 42
                && m.BirthDate == new DateTime(1993, 8, 16)
                && m.IsRetired == true
                && m.HeightCm == 158
                && m.CupSize == "D"
                && m.Bust == 88
                && m.Waist == 60
                && m.Hips == 90),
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
        actorService.UpdateAsync(Arg.Any<ActorUpdateModel>(), Arg.Any<CancellationToken>())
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
            Arg.Is<ActorUpdateModel>(m => string.IsNullOrEmpty(m.CupSize)),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public void TheHandedOverHeader_RoundTripsThroughJson_WithTheActorsAliasesAndCupSizes()
    {
        var header = new ActorEdit.ActorEditHeader("Mikami Yua", HandoverJson.LinkedActor(), true, true);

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

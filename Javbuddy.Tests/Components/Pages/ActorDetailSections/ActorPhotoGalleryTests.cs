using Bunit;
using Javbuddy.Components.Pages.ActorDetailSections;
using Javbuddy.Components.Shared;
using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Common;
using Javbuddy.Services.Images;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Tests.TestSupport;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Javbuddy.Tests.Components.Pages.ActorDetailSections;

public class ActorPhotoGalleryTests : InteractiveBunitContext
{
    public ActorPhotoGalleryTests()
    {
        Services.AddSingleton(ImageUploadSettings.Default);
        // The gallery's lazy-loading and hover modules only log a JSException; an unplanned call in Strict mode would throw.
        JSInterop.Mode = JSRuntimeMode.Loose;
        JSInterop.SetupModule("./Components/Shared/ImageZoomControls.razor.js").Mode = JSRuntimeMode.Loose;
        JSInterop.AllowModalShell();
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    public void UncategorizedFilter_IsShownOnlyWhenPhotosAreUncategorized(int uncategorizedPhotoCount, bool shouldShowFilter)
    {
        var service = Substitute.For<IActorPhotoService>();
        var photos = Enumerable.Range(1, uncategorizedPhotoCount)
            .Select(id => new ActorPhotoSummary(id, null, DateTime.UtcNow))
            .ToList();
        service.GetGalleryAsync(7, Arg.Any<CancellationToken>()).Returns(new ActorPhotoGalleryData([], photos));
        Services.AddSingleton(service);

        var cut = Render<ActorPhotoGallery>(parameters => parameters
            .Add(component => component.ActorId, 7)
            .Add(component => component.ActorName, "Mikami Yua"));

        Assert.Equal(shouldShowFilter, cut.FindAll(".actor-photo-album-pill")
            .Any(button => button.TextContent.Contains("Uncategorized")));
    }

    [Fact]
    public void ThePrerender_HandsOverTheGallery_WithEverythingItNeeds()
    {
        Interactive = false;
        var random = new Random(1);
        var service = Substitute.For<IActorPhotoService>();
        var id = 50_000;
        var gallery = new ActorPhotoGalleryData(
            [new ActorPhotoAlbumSummary(3, "Album", 1), new ActorPhotoAlbumSummary(9, "夏", 1)],
            [.. Enumerable.Range(1, 2000).Select(_ => new ActorPhotoSummary(
                id -= random.Next(1, 4), random.Next(3) switch { 0 => 3, 1 => 9, _ => null }, default,
                random.Next(5000, 20_000) / 10_000d, random.Next(2) == 1, (ActorPhotoMediaKind)random.Next(3)))]);
        service.GetGalleryAsync(7, Arg.Any<CancellationToken>()).Returns(gallery);
        Services.AddSingleton(service);

        var handedOver = Render<ActorPhotoGallery>(parameters => parameters.Add(component => component.ActorId, 7)).Instance.PrerenderedGallery;

        Assert.NotNull(handedOver);
        var back = CompressedJson.FromBytes<PersistedPhotoGallery>(handedOver)!;
        Assert.Equal(7, back.ActorId);
        Assert.Equal(gallery.Photos, back.ToGallery().Photos);
        Assert.Equal(gallery.Albums, back.ToGallery().Albums);
    }

    // Three thousand photos in the usual shapes: the interactive render shows them without loading them first (#791).
    [Fact]
    public void AHandedOverGallery_IsShownWithoutLoadingItAgain()
    {
        var service = Substitute.For<IActorPhotoService>();
        Services.AddSingleton(service);
        double[] shapes = [0.6667, 1.5, 1, 0.75, 1.7778];
        var photos = Enumerable.Range(0, 3000).Select(i => new ActorPhotoSummary(3000 - i, null, default, shapes[i * 7 % 5])).ToList();
        var handedOver = PersistedPhotoGallery.From(7, new([], photos)).ToBytes();
        Assert.NotNull(handedOver);
        ComponentFactories.Add(() => new ActorPhotoGallery { PrerenderedGallery = handedOver });

        var cut = Render<ActorPhotoGallery>(p => p.Add(x => x.ActorId, 7));

        Assert.Equal("(3000)", cut.Find(".actor-photo-count").TextContent);
        Assert.Equal("/actor-photo/3000/thumb", cut.Find(".actor-photo-tile-img").GetAttribute("data-src"));
        service.DidNotReceiveWithAnyArgs().GetGalleryAsync(default, default);
    }

    [Fact]
    public void AnotherActorsGallery_IsNotReplacedByThePreviousActorsLateOne()
    {
        var service = Substitute.For<IActorPhotoService>();
        var late = new TaskCompletionSource<ActorPhotoGalleryData>();
        service.GetGalleryAsync(7, Arg.Any<CancellationToken>()).Returns(late.Task);
        service.GetGalleryAsync(8, Arg.Any<CancellationToken>()).Returns(new ActorPhotoGalleryData([], [new ActorPhotoSummary(1, null, DateTime.UtcNow)]));
        Services.AddSingleton(service);
        var cut = Render<ActorPhotoGallery>(parameters => parameters.Add(component => component.ActorId, 7));

        cut.Render(parameters => parameters.Add(component => component.ActorId, 8));
        late.SetResult(new ActorPhotoGalleryData([], [new ActorPhotoSummary(2, null, DateTime.UtcNow), new ActorPhotoSummary(3, null, DateTime.UtcNow)]));
        cut.Render();

        cut.WaitForAssertion(() => Assert.Equal("(1)", cut.Find(".actor-photo-count").TextContent));
    }

    [Fact]
    public void UntilTheGalleryLoads_ShowsTheFrame_NotACountOfZeroOrTheEmptyMessage()
    {
        var service = Substitute.For<IActorPhotoService>();
        var pending = new TaskCompletionSource<ActorPhotoGalleryData>();
        service.GetGalleryAsync(7, Arg.Any<CancellationToken>()).Returns(pending.Task);
        Services.AddSingleton(service);

        var cut = Render<ActorPhotoGallery>(parameters => parameters
            .Add(component => component.ActorId, 7)
            .Add(component => component.ActorName, "Mikami Yua"));

        Assert.NotNull(cut.Find(".actor-photo-count .skeleton"));
        Assert.DoesNotContain("No photos in this selection yet.", cut.Markup);

        pending.SetResult(new ActorPhotoGalleryData([], [new ActorPhotoSummary(1, null, DateTime.UtcNow)]));

        cut.WaitForAssertion(() => Assert.Equal("(1)", cut.Find(".actor-photo-count").TextContent));
    }

    [Fact]
    public void SelectingAnAlbum_FiltersTheVisibleGalleryPhotos()
    {
        var service = Substitute.For<IActorPhotoService>();
        service.GetGalleryAsync(7, Arg.Any<CancellationToken>()).Returns(new ActorPhotoGalleryData(
            [new ActorPhotoAlbumSummary(3, "Events", 1)],
            [new ActorPhotoSummary(11, 3, DateTime.UtcNow), new ActorPhotoSummary(12, null, DateTime.UtcNow.AddMinutes(-1))]));
        Services.AddSingleton(service);

        var cut = Render<ActorPhotoGallery>(parameters => parameters
            .Add(component => component.ActorId, 7)
            .Add(component => component.ActorName, "Mikami Yua"));
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".actor-photo-tile").Count));

        cut.FindAll(".actor-photo-album-pill").Single(button => button.TextContent.Contains("Events")).Click();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".actor-photo-tile")));
        Assert.Contains("Events", Assert.Single(cut.FindAll(".actor-photo-album-pill[aria-pressed=true]")).TextContent);
        Assert.Contains("/actor-photo/11/thumb", cut.Find(".actor-photo-tile-img").GetAttribute("data-src"));
    }

    [Theory]
    [InlineData(3, 1, true)]
    [InlineData(99, 2, false)] // deleted since: all photos
    public void InitialAlbum_OpensExpanded_AndLeavesLaterChoicesAlone(int albumId, int shownPhotos, bool expanded)
    {
        var service = Substitute.For<IActorPhotoService>();
        service.GetGalleryAsync(7, Arg.Any<CancellationToken>()).Returns(new ActorPhotoGalleryData(
            [new ActorPhotoAlbumSummary(3, "Events", 1)],
            [new ActorPhotoSummary(11, 3, DateTime.UtcNow), new ActorPhotoSummary(12, null, DateTime.UtcNow.AddMinutes(-1))]));
        Services.AddSingleton(service);

        var cut = Render<ActorPhotoGallery>(parameters => parameters
            .Add(component => component.ActorId, 7)
            .Add(component => component.InitialAlbumId, albumId));

        cut.WaitForAssertion(() => Assert.Equal(shownPhotos, cut.FindAll(".actor-photo-tile").Count));
        Assert.Equal(expanded, cut.FindAll(".actor-photo-gallery-expanded").Count == 1);

        cut.FindAll(".actor-photo-album-pill").Single(button => button.TextContent.StartsWith("All", StringComparison.Ordinal)).Click();
        cut.Render(parameters => parameters.Add(component => component.InitialAlbumId, albumId));

        Assert.Equal(2, cut.FindAll(".actor-photo-tile").Count);
    }

    [Fact]
    public void SelectingAnAlbum_ShowsItsPhotosInUploadOrder()
    {
        var service = Substitute.For<IActorPhotoService>();
        var uploadedAt = DateTime.UtcNow;
        // The service returns newest first; a batch can share a timestamp, so Id breaks the tie.
        service.GetGalleryAsync(7, Arg.Any<CancellationToken>()).Returns(new ActorPhotoGalleryData(
            [new ActorPhotoAlbumSummary(3, "Photobook", 4)],
            [
                new ActorPhotoSummary(14, 3, uploadedAt.AddSeconds(2)),
                new ActorPhotoSummary(13, 3, uploadedAt),
                new ActorPhotoSummary(12, 3, uploadedAt),
                new ActorPhotoSummary(11, 3, uploadedAt.AddSeconds(-2)),
            ]));
        Services.AddSingleton(service);

        var cut = Render<ActorPhotoGallery>(parameters => parameters
            .Add(component => component.ActorId, 7)
            .Add(component => component.ActorName, "Mikami Yua"));
        cut.WaitForAssertion(() => Assert.Equal(4, cut.FindAll(".actor-photo-tile").Count));
        Assert.Equal(
            ["/actor-photo/14/thumb", "/actor-photo/13/thumb", "/actor-photo/12/thumb", "/actor-photo/11/thumb"],
            cut.FindAll(".actor-photo-tile-img").Select(img => img.GetAttribute("data-src")));

        cut.FindAll(".actor-photo-album-pill").Single(button => button.TextContent.Contains("Photobook")).Click();

        cut.WaitForAssertion(() => Assert.Equal(
            ["/actor-photo/11/thumb", "/actor-photo/12/thumb", "/actor-photo/13/thumb", "/actor-photo/14/thumb"],
            cut.FindAll(".actor-photo-tile-img").Select(img => img.GetAttribute("data-src"))));
    }

    [Fact]
    public void ClickingTheActiveAlbumAgain_DeselectsItAndShowsAllPhotos()
    {
        var service = Substitute.For<IActorPhotoService>();
        service.GetGalleryAsync(7, Arg.Any<CancellationToken>()).Returns(new ActorPhotoGalleryData(
            [new ActorPhotoAlbumSummary(3, "Events", 1)],
            [new ActorPhotoSummary(11, 3, DateTime.UtcNow), new ActorPhotoSummary(12, null, DateTime.UtcNow.AddMinutes(-1))]));
        Services.AddSingleton(service);

        var cut = Render<ActorPhotoGallery>(parameters => parameters
            .Add(component => component.ActorId, 7)
            .Add(component => component.ActorName, "Mikami Yua"));
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".actor-photo-tile").Count));

        var eventsPill = cut.FindAll(".actor-photo-album-pill").Single(button => button.TextContent.Contains("Events"));
        eventsPill.Click();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".actor-photo-tile")));

        cut.FindAll(".actor-photo-album-pill").Single(button => button.TextContent.Contains("Events")).Click();

        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".actor-photo-tile").Count));
        Assert.Contains("active", cut.FindAll(".actor-photo-album-pill").Single(button => button.TextContent.StartsWith("All")).ClassList);
    }

    [Fact]
    public void LargeGallery_StartsCollapsedAndCanBeExpanded()
    {
        var service = Substitute.For<IActorPhotoService>();
        var photos = Enumerable.Range(1, 100)
            .Select(id => new ActorPhotoSummary(id, null, DateTime.UtcNow))
            .ToList();
        service.GetGalleryAsync(7, Arg.Any<CancellationToken>()).Returns(new ActorPhotoGalleryData([], photos));
        Services.AddSingleton(service);

        var cut = Render<ActorPhotoGallery>(parameters => parameters
            .Add(component => component.ActorId, 7)
            .Add(component => component.ActorName, "Mikami Yua"));
        cut.WaitForAssertion(() => Assert.Equal("Show all 100 photos", cut.Find(".actor-photo-gallery-expand").TextContent.Trim()));
        Assert.DoesNotContain("actor-photo-gallery-expanded", cut.Find(".actor-photo-gallery").ClassList);

        cut.Find(".actor-photo-gallery-expand").Click();

        cut.WaitForAssertion(() => Assert.Equal("Show fewer photos", cut.Find(".actor-photo-gallery-expand").TextContent.Trim()));
        Assert.Contains("actor-photo-gallery-expanded", cut.Find(".actor-photo-gallery").ClassList);
    }

    [Fact]
    public void SwitchingAlbums_KeepsAnExpandedGalleryExpanded()
    {
        var service = Substitute.For<IActorPhotoService>();
        var photos = Enumerable.Range(1, 6)
            .Select(id => new ActorPhotoSummary(id, 3, DateTime.UtcNow))
            .Concat(Enumerable.Range(7, 6)
                .Select(id => new ActorPhotoSummary(id, 4, DateTime.UtcNow)))
            .ToList();
        service.GetGalleryAsync(7, Arg.Any<CancellationToken>()).Returns(new ActorPhotoGalleryData(
            [new ActorPhotoAlbumSummary(3, "Events", 6), new ActorPhotoAlbumSummary(4, "Portraits", 6)],
            photos));
        Services.AddSingleton(service);

        var cut = Render<ActorPhotoGallery>(parameters => parameters
            .Add(component => component.ActorId, 7)
            .Add(component => component.ActorName, "Mikami Yua"));
        cut.WaitForAssertion(() => Assert.Equal("Show all 12 photos", cut.Find(".actor-photo-gallery-expand").TextContent.Trim()));

        cut.Find(".actor-photo-gallery-expand").Click();
        cut.FindAll(".actor-photo-album-pill").Single(button => button.TextContent.Contains("Events")).Click();

        cut.WaitForAssertion(() => Assert.Equal("Show fewer photos", cut.Find(".actor-photo-gallery-expand").TextContent.Trim()));
        Assert.Contains("actor-photo-gallery-expanded", cut.Find(".actor-photo-gallery").ClassList);
    }

    [Fact]
    public void JustifiedGrid_PreservesNaturalAspectRatioOnTiles()
    {
        var service = Substitute.For<IActorPhotoService>();
        var photos = new List<ActorPhotoSummary>
        {
            new(101, null, DateTime.UtcNow, AspectRatio: 0.6667),
            new(102, null, DateTime.UtcNow, AspectRatio: 1.5)
        };
        service.GetGalleryAsync(7, Arg.Any<CancellationToken>()).Returns(new ActorPhotoGalleryData([], photos));
        Services.AddSingleton(service);

        var cut = Render<ActorPhotoGallery>(parameters => parameters
            .Add(component => component.ActorId, 7)
            .Add(component => component.ActorName, "Mikami Yua"));

        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".actor-photo-tile").Count));
        var tiles = cut.FindAll(".actor-photo-tile");
        Assert.Contains("--ar: 0.6667;", tiles[0].GetAttribute("style"));
        Assert.Contains("--ar: 1.5;", tiles[1].GetAttribute("style"));
    }

    [Fact]
    public void ClickingPhotoTile_OpensLightbox_AndCanNavigateAndClose()
    {
        var service = Substitute.For<IActorPhotoService>();
        var photos = new List<ActorPhotoSummary>
        {
            new(101, null, DateTime.UtcNow, AspectRatio: 0.6667),
            new(102, null, DateTime.UtcNow, AspectRatio: 1.5)
        };
        service.GetGalleryAsync(7, Arg.Any<CancellationToken>()).Returns(new ActorPhotoGalleryData([], photos));
        Services.AddSingleton(service);

        var cut = Render<ActorPhotoGallery>(parameters => parameters
            .Add(component => component.ActorId, 7)
            .Add(component => component.ActorName, "Mikami Yua"));

        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".actor-photo-tile").Count));
        Assert.Empty(cut.FindAll(".gallery-lightbox"));

        // Click first photo tile to open lightbox
        cut.FindAll("button[type=button].actor-photo-tile")[0].Click();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".gallery-lightbox")));
        Assert.Contains("/actor-photo/101/full", cut.Find(".gallery-image").GetAttribute("src"));
        Assert.Equal("1 / 2", cut.Find(".gallery-index").TextContent.Trim());

        // Navigate to next photo
        cut.Find(".gallery-nav-next").Click();
        cut.WaitForAssertion(() => Assert.Contains("/actor-photo/102/full", cut.Find(".gallery-image").GetAttribute("src")));
        Assert.Equal("2 / 2", cut.Find(".gallery-index").TextContent.Trim());

        // Navigate to previous photo
        cut.Find(".gallery-nav-prev").Click();
        cut.WaitForAssertion(() => Assert.Contains("/actor-photo/101/full", cut.Find(".gallery-image").GetAttribute("src")));

        // Close lightbox via close button
        cut.Find(".gallery-close-btn").Click();
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".gallery-lightbox")));
    }

    [Fact]
    public void Lightbox_OriginalToggle_IsHidden_WhenPhotoHasNoOriginal()
    {
        var service = Substitute.For<IActorPhotoService>();
        service.GetGalleryAsync(7, Arg.Any<CancellationToken>()).Returns(new ActorPhotoGalleryData(
            [], [new ActorPhotoSummary(101, null, DateTime.UtcNow, HasOriginal: false)]));
        Services.AddSingleton(service);

        var cut = Render<ActorPhotoGallery>(parameters => parameters
            .Add(component => component.ActorId, 7)
            .Add(component => component.ActorName, "Mikami Yua"));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".actor-photo-tile")));

        cut.Find(".actor-photo-tile").Click();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".gallery-lightbox")));
        Assert.Empty(cut.FindAll(".gallery-original-toggle"));
    }

    [Fact]
    public void Lightbox_OriginalToggle_PersistsAcrossNavigation_UntilToggledOff()
    {
        var service = Substitute.For<IActorPhotoService>();
        service.GetGalleryAsync(7, Arg.Any<CancellationToken>()).Returns(new ActorPhotoGalleryData(
            [],
            [
                new ActorPhotoSummary(101, null, DateTime.UtcNow, HasOriginal: true),
                new ActorPhotoSummary(102, null, DateTime.UtcNow.AddMinutes(-1), HasOriginal: true),
            ]));
        Services.AddSingleton(service);

        var cut = Render<ActorPhotoGallery>(parameters => parameters
            .Add(component => component.ActorId, 7)
            .Add(component => component.ActorName, "Mikami Yua"));
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".actor-photo-tile").Count));

        cut.FindAll(".actor-photo-tile")[0].Click();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".gallery-lightbox")));
        Assert.Contains("/actor-photo/101/full", cut.Find(".gallery-image").GetAttribute("src"));

        cut.Find(".gallery-original-toggle").Click();
        Assert.Contains("/actor-photo/101/original", cut.Find(".gallery-image").GetAttribute("src"));
        Assert.Equal("true", cut.Find(".gallery-original-toggle").GetAttribute("aria-pressed"));

        cut.Find(".gallery-nav-next").Click();

        Assert.Contains("/actor-photo/102/original", cut.Find(".gallery-image").GetAttribute("src"));
        Assert.Equal("true", cut.Find(".gallery-original-toggle").GetAttribute("aria-pressed"));

        cut.Find(".gallery-original-toggle").Click();
        Assert.Contains("/actor-photo/102/full", cut.Find(".gallery-image").GetAttribute("src"));
    }

    [Fact]
    public void Lightbox_OriginalToggle_ResetsToTheWebPPreview_WhenClosedAndReopened()
    {
        var service = Substitute.For<IActorPhotoService>();
        service.GetGalleryAsync(7, Arg.Any<CancellationToken>()).Returns(new ActorPhotoGalleryData(
            [],
            [new ActorPhotoSummary(101, null, DateTime.UtcNow, HasOriginal: true)]));
        Services.AddSingleton(service);

        var cut = Render<ActorPhotoGallery>(parameters => parameters
            .Add(component => component.ActorId, 7)
            .Add(component => component.ActorName, "Mikami Yua"));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".actor-photo-tile")));

        cut.Find(".actor-photo-tile").Click();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".gallery-lightbox")));
        cut.Find(".gallery-original-toggle").Click();
        Assert.Equal("true", cut.Find(".gallery-original-toggle").GetAttribute("aria-pressed"));

        cut.Find(".gallery-close-btn").Click();
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".gallery-lightbox")));
        cut.Find(".actor-photo-tile").Click();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".gallery-lightbox")));
        Assert.Contains("/actor-photo/101/full", cut.Find(".gallery-image").GetAttribute("src"));
        Assert.Equal("false", cut.Find(".gallery-original-toggle").GetAttribute("aria-pressed"));
    }

    [Fact]
    public async Task Lightbox_DeletePhoto_DeletesViaServiceAndClosesWhenEmpty()
    {
        var service = Substitute.For<IActorPhotoService>();
        var photos = new List<ActorPhotoSummary>
        {
            new(101, null, DateTime.UtcNow)
        };
        service.GetGalleryAsync(7, Arg.Any<CancellationToken>()).Returns(
            _ => new ActorPhotoGalleryData([], photos.ToList()));
        service.DeletePhotoAsync(7, 101, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(OperationResult.Ok()))
            .AndDoes(_ => photos.Clear());

        Services.AddSingleton(service);

        var cut = Render<ActorPhotoGallery>(parameters => parameters
            .Add(component => component.ActorId, 7)
            .Add(component => component.ActorName, "Mikami Yua"));

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".actor-photo-tile")));
        cut.Find(".actor-photo-tile").Click();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".gallery-lightbox")));

        // Click Delete button in lightbox
        var deleteBtn = cut.FindAll(".gallery-topbar-actions button")
            .Single(b => b.TextContent.Trim() == "Delete");
        await cut.InvokeAsync(() => deleteBtn.Click());
        await service.DidNotReceive().DeletePhotoAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>());
        await cut.Find(".delete-confirm-confirm-btn").ClickAsync();

        await service.Received(1).DeletePhotoAsync(7, 101, Arg.Any<CancellationToken>());
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".gallery-lightbox")));
        Assert.Empty(cut.FindAll(".actor-photo-tile"));
    }

    private IRenderedComponent<ActorPhotoGallery> RenderWithAlbum(IActorPhotoService service)
    {
        service.GetGalleryAsync(7, Arg.Any<CancellationToken>()).Returns(new ActorPhotoGalleryData(
            [new ActorPhotoAlbumSummary(3, "Photobook", 2)],
            [new ActorPhotoSummary(101, 3, DateTime.UtcNow), new ActorPhotoSummary(102, 3, DateTime.UtcNow.AddMinutes(1))]));
        service.DeletePhotoAsync(7, Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(OperationResult.Ok());
        service.DeleteAlbumAsync(7, 3, Arg.Any<CancellationToken>()).Returns(OperationResult.Ok());
        Services.AddSingleton(service);
        var cut = Render<ActorPhotoGallery>(parameters => parameters
            .Add(component => component.ActorId, 7)
            .Add(component => component.ActorName, "Mikami Yua"));
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".actor-photo-tile").Count));
        return cut;
    }

    private static void ClickDeleteAlbum(IRenderedComponent<ActorPhotoGallery> cut)
    {
        cut.FindAll("button").Single(b => b.TextContent.Trim() == "Albums").Click();
        cut.FindAll(".actor-photo-album-pill").Single(b => b.TextContent.Contains("Photobook")).Click();
        cut.FindAll("button").Single(b => b.TextContent.Trim() == "Delete album and photos").Click();
    }

    private static void ClickDeletePhoto(IRenderedComponent<ActorPhotoGallery> cut) =>
        cut.FindAll(".gallery-topbar-actions button").Single(b => b.TextContent.Trim() == "Delete").Click();

    [Fact]
    public void DeleteAlbum_AsksFirst_NamingTheAlbumAndPhotoCount()
    {
        var service = Substitute.For<IActorPhotoService>();
        var cut = RenderWithAlbum(service);

        ClickDeleteAlbum(cut);

        Assert.Equal("Delete \"Photobook\"?", cut.Find(".modal-shell-title").TextContent.Trim());
        Assert.Contains("its 2 photos", cut.Find(".delete-confirm-message").TextContent);
        service.DidNotReceive().DeleteAlbumAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>());

        cut.Find(".delete-confirm-cancel-btn").Click();

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".delete-confirm-backdrop")));
        service.DidNotReceive().DeleteAlbumAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task DeleteAlbum_ConfirmedTwiceWhileRunning_DeletesOnce()
    {
        var service = Substitute.For<IActorPhotoService>();
        var cut = RenderWithAlbum(service);
        var running = new TaskCompletionSource<OperationResult>();
        service.DeleteAlbumAsync(7, 3, Arg.Any<CancellationToken>()).Returns(running.Task);
        ClickDeleteAlbum(cut);
        var confirm = cut.FindComponent<DeleteConfirmDialog>().Instance.OnConfirm;

        var first = cut.InvokeAsync(() => confirm.InvokeAsync());
        var second = cut.InvokeAsync(() => confirm.InvokeAsync());
        cut.WaitForAssertion(() => Assert.True(cut.Find(".delete-confirm-confirm-btn").HasAttribute("disabled")));
        running.SetResult(OperationResult.Ok());
        await first;
        await second;

        await service.Received(1).DeleteAlbumAsync(7, 3, Arg.Any<CancellationToken>());
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".delete-confirm-backdrop")));
    }

    [Fact]
    public async Task DeletePhoto_DeletesThePhotoTheDialogWasOpenedFor_EvenIfTheViewerMoved()
    {
        var service = Substitute.For<IActorPhotoService>();
        var cut = RenderWithAlbum(service);
        cut.Find(".actor-photo-tile").Click();
        ClickDeletePhoto(cut);
        Assert.Contains("Photo 1 of 2", cut.Find(".delete-confirm-message").TextContent);
        Assert.Contains("Mikami Yua", cut.Find(".delete-confirm-message").TextContent);

        // The viewer ignores keys while the dialog covers it.
        await cut.InvokeAsync(() => cut.FindComponent<GalleryLightbox>().Instance.HandleBoundKey("ArrowRight"));
        await cut.InvokeAsync(() => cut.FindComponent<GalleryLightbox>().Instance.HandleBoundKey("Escape"));
        Assert.Equal("1 / 2", cut.Find(".gallery-index").TextContent);
        // Even a move made some other way doesn't change what is deleted.
        cut.Find(".gallery-nav-next").Click();
        await cut.Find(".delete-confirm-confirm-btn").ClickAsync();

        await service.Received(1).DeletePhotoAsync(7, 101, Arg.Any<CancellationToken>());
        await service.Received(1).DeletePhotoAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>());
    }

    private static ActorPhotoGalleryData AlbumOf(params int[] photoIds) => new(
        [new ActorPhotoAlbumSummary(3, "Photobook", photoIds.Length)],
        [.. photoIds.Select(id => new ActorPhotoSummary(id, 3, DateTime.UtcNow))]);

    [Fact]
    public void DeleteAlbum_CountsPhotosAddedSinceThePageLoaded()
    {
        var service = Substitute.For<IActorPhotoService>();
        var cut = RenderWithAlbum(service);
        service.GetGalleryAsync(7, Arg.Any<CancellationToken>()).Returns(AlbumOf(101, 102, 103));

        ClickDeleteAlbum(cut);

        cut.WaitForAssertion(() => Assert.Contains("its 3 photos", cut.Find(".delete-confirm-message").TextContent));
    }

    [Fact]
    public async Task DeletePhoto_WhenTheGalleryReloadsUnderTheDialog_TheViewerStaysOnThatPhoto()
    {
        var service = Substitute.For<IActorPhotoService>();
        var cut = RenderWithAlbum(service);
        cut.Find(".actor-photo-tile").Click();
        ClickDeletePhoto(cut);

        service.GetGalleryAsync(7, Arg.Any<CancellationToken>()).Returns(AlbumOf(103, 101, 102));
        await cut.InvokeAsync(() => cut.Instance.RefreshAsync());

        Assert.StartsWith("/actor-photo/101/", cut.Find(".gallery-image").GetAttribute("src"));
        service.GetGalleryAsync(7, Arg.Any<CancellationToken>()).Returns(AlbumOf(103, 102));
        await cut.Find(".delete-confirm-confirm-btn").ClickAsync();

        await service.Received(1).DeletePhotoAsync(7, 101, Arg.Any<CancellationToken>());
        cut.WaitForAssertion(() => Assert.StartsWith("/actor-photo/102/", cut.Find(".gallery-image").GetAttribute("src")));
    }

    [Fact]
    public async Task DeletePhoto_TheLastOne_ShowsTheOneBeforeIt()
    {
        var service = Substitute.For<IActorPhotoService>();
        var cut = RenderWithAlbum(service);
        cut.FindAll(".actor-photo-tile")[^1].Click();
        ClickDeletePhoto(cut);
        service.GetGalleryAsync(7, Arg.Any<CancellationToken>()).Returns(AlbumOf(101));

        await cut.Find(".delete-confirm-confirm-btn").ClickAsync();

        await service.Received(1).DeletePhotoAsync(7, 102, Arg.Any<CancellationToken>());
        cut.WaitForAssertion(() => Assert.Equal("1 / 1", cut.Find(".gallery-index").TextContent));
        Assert.StartsWith("/actor-photo/101/", cut.Find(".gallery-image").GetAttribute("src"));
    }

    [Fact]
    public async Task DeletePhoto_EscapeInTheDialog_ClosesOnlyTheDialog()
    {
        var service = Substitute.For<IActorPhotoService>();
        var cut = RenderWithAlbum(service);
        cut.Find(".actor-photo-tile").Click();
        ClickDeletePhoto(cut);

        await cut.PressEscapeInModalAsync();

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".delete-confirm-backdrop")));
        Assert.Single(cut.FindAll(".gallery-lightbox"));
        await service.DidNotReceive().DeletePhotoAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public void EmptyGallery_OpeningUploadModal_ShowsModalWithoutError()
    {
        var service = Substitute.For<IActorPhotoService>();
        service.GetGalleryAsync(7, Arg.Any<CancellationToken>()).Returns(new ActorPhotoGalleryData([], []));
        Services.AddSingleton(service);

        var cut = Render<ActorPhotoGallery>(parameters => parameters
            .Add(component => component.ActorId, 7)
            .Add(component => component.ActorName, "Mikami Yua"));

        cut.WaitForAssertion(() => Assert.Contains("No photos in this selection yet.", cut.Markup));

        var addPhotosBtn = cut.FindAll(".actor-photo-gallery-header-actions button")
            .Single(b => b.TextContent.Trim() == "Add photos");
        addPhotosBtn.Click();

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".modal-shell-panel")));
    }

    [Fact]
    public async Task UploadPhotosOnPreviouslyEmptyGallery_ImportsJsModuleAndObservesNewPhotos()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        var service = Substitute.For<IActorPhotoService>();
        var photos = new List<ActorPhotoSummary>();
        service.GetGalleryAsync(7, Arg.Any<CancellationToken>()).Returns(_ => new ActorPhotoGalleryData([], photos.ToList()));
        Services.AddSingleton(service);

        var cut = Render<ActorPhotoGallery>(parameters => parameters
            .Add(component => component.ActorId, 7)
            .Add(component => component.ActorName, "Mikami Yua"));

        cut.WaitForAssertion(() => Assert.Contains("No photos in this selection yet.", cut.Markup));
        Assert.DoesNotContain(JSInterop.Invocations, inv => inv.Identifier == "import" && inv.Arguments.Any(a => a?.ToString() == "./Components/Shared/ActorPhotoGrid.razor.js"));

        // Simulate uploading 10 photos
        photos.AddRange(Enumerable.Range(1, 10).Select(id => new ActorPhotoSummary(id, null, DateTime.UtcNow)));
        var uploadModal = cut.FindComponent<ActorPhotoUploadModal>();
        await cut.InvokeAsync(() => uploadModal.Instance.OnUploaded.InvokeAsync());

        cut.WaitForAssertion(() =>
        {
            Assert.Equal(10, cut.FindAll(".actor-photo-tile").Count);
            Assert.Contains(JSInterop.Invocations, inv => inv.Identifier == "import" && inv.Arguments.Any(a => a?.ToString() == "./Components/Shared/ActorPhotoGrid.razor.js"));
        });

        // Click "Show all 10 photos"
        var expandBtn = cut.Find(".actor-photo-gallery-expand");
        Assert.Equal("Show all 10 photos", expandBtn.TextContent.Trim());
        expandBtn.Click();

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("actor-photo-gallery-expanded", cut.Find(".actor-photo-gallery").ClassList);
            Assert.Equal("Show fewer photos", cut.Find(".actor-photo-gallery-expand").TextContent.Trim());
        });
    }

    private IRenderedComponent<ActorPhotoGallery> RenderLargeGallery(int photoCount, int albumPhotoCount = 0)
    {
        var service = Substitute.For<IActorPhotoService>();
        var photos = Enumerable.Range(1, photoCount)
            .Select(id => new ActorPhotoSummary(id, id <= albumPhotoCount ? 3 : null, DateTime.UtcNow))
            .ToList();
        var albums = albumPhotoCount > 0 ? [new ActorPhotoAlbumSummary(3, "Events", albumPhotoCount)] : new List<ActorPhotoAlbumSummary>();
        service.GetGalleryAsync(7, Arg.Any<CancellationToken>()).Returns(new ActorPhotoGalleryData(albums, photos));
        Services.AddSingleton(service);
        var cut = Render<ActorPhotoGallery>(parameters => parameters
            .Add(component => component.ActorId, 7)
            .Add(component => component.ActorName, "Mikami Yua"));
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".actor-photo-tile")));
        return cut;
    }

    // 900px: four square tiles of 220px fit a row.
    private static Task MeasureAsync(IRenderedComponent<ActorPhotoGallery> cut) => cut.InvokeAsync(() =>
        cut.FindComponent<ActorPhotoGrid>().Instance.OnLayoutMetricsChanged(900, 0, 0, 220, 0, 900, null));

    private static string? TotalHeight(IRenderedComponent<ActorPhotoGallery> cut) =>
        cut.Find(".actor-photos-timeline").GetAttribute("data-total-height");

    [Fact]
    public void LargeGallery_StartsWithItsFirstPhotos_WithTheFullCounts_AndTheInlineThumbnailScript()
    {
        var cut = RenderLargeGallery(800);

        Assert.Equal(300, cut.FindAll(".actor-photo-tile").Count);
        Assert.Equal("(800)", cut.Find(".actor-photo-count").TextContent.Trim());
        Assert.Equal("Show all 800 photos", cut.Find(".actor-photo-gallery-expand").TextContent.Trim());
        Assert.Single(cut.FindAll("script"));
    }

    [Fact]
    public async Task OnceMeasured_ShowsFiveRows_AndExpandedItsFullHeightWithOnlyTheRowsNearby()
    {
        var cut = RenderLargeGallery(1000);
        await MeasureAsync(cut);

        // Only what's visible, so Tab goes from the last visible photo to "Show all".
        Assert.Equal(20, cut.FindAll(".actor-photo-tile").Count);
        Assert.Equal("1116", TotalHeight(cut));

        cut.Find(".actor-photo-gallery-expand").Click();
        Assert.Equal("56000", TotalHeight(cut));
        Assert.InRange(cut.FindAll(".actor-photo-tile").Count, 40, 80);

        cut.Find(".actor-photo-gallery-expand").Click();
        Assert.Equal(20, cut.FindAll(".actor-photo-tile").Count);
    }

    [Fact]
    public async Task AnAlbumOpenedByALink_IsRenderedWholeUntilMeasured()
    {
        var service = Substitute.For<IActorPhotoService>();
        service.GetGalleryAsync(7, Arg.Any<CancellationToken>())
            .Returns(new ActorPhotoGalleryData([new ActorPhotoAlbumSummary(3, "Events", 500)], Photos(800, 500)));
        Services.AddSingleton(service);
        var cut = Render<ActorPhotoGallery>(p => p.Add(x => x.ActorId, 7).Add(x => x.InitialAlbumId, 3));
        cut.WaitForAssertion(() => Assert.Equal(500, cut.FindAll(".actor-photo-tile").Count));

        await MeasureAsync(cut);

        Assert.Equal("28000", TotalHeight(cut));
        Assert.InRange(cut.FindAll(".actor-photo-tile").Count, 40, 80);
    }

    [Fact]
    public void Lightbox_NavigatesPastTheRenderedTiles_ToAnyPhotoOfTheFilteredList()
    {
        var cut = RenderLargeGallery(800);

        cut.FindAll(".actor-photo-tile")[299].Click();
        Assert.Equal("300 / 800", cut.Find(".gallery-index").TextContent.Trim());

        cut.Find(".gallery-nav-next").Click();

        Assert.Equal("301 / 800", cut.Find(".gallery-index").TextContent.Trim());
        Assert.Contains("/actor-photo/301/full", cut.Find(".gallery-image").GetAttribute("src"));
        Assert.Equal(300, cut.FindAll(".actor-photo-tile").Count);
    }

    private static List<ActorPhotoSummary> Photos(int count, int albumPhotoCount = 0) =>
        Enumerable.Range(1, count).Select(id => new ActorPhotoSummary(id, id <= albumPhotoCount ? 3 : null, new DateTime(2026, 1, 1))).ToList();

    [Fact]
    public void Tiles_NeverCarryAnEagerSrc_SoTheLazyLoaderAloneDecidesWhatLoads()
    {
        var cut = RenderLargeGallery(800);

        // The viewport-gated loader sets src; a tile that renders its own would load regardless of the
        // viewport and lose it again when a re-render moves the tile to a different index.
        Assert.All(cut.FindAll(".actor-photo-tile-img"), img => Assert.Null(img.GetAttribute("src")));
        Assert.Equal("/actor-photo/61/thumb", cut.FindAll(".actor-photo-tile-img")[60].GetAttribute("data-src"));
    }

    [Fact]
    public void WhenThePhotosArriveAfterTheFirstRender_RendersTheFirstBatch()
    {
        var full = new TaskCompletionSource<ActorPhotoGalleryData>();
        var service = Substitute.For<IActorPhotoService>();
        service.GetGalleryAsync(7, Arg.Any<CancellationToken>()).Returns(full.Task);
        Services.AddSingleton(service);

        var cut = Render<ActorPhotoGallery>(parameters => parameters.Add(component => component.ActorId, 7));
        Assert.Empty(cut.FindAll(".actor-photo-tile"));

        cut.InvokeAsync(() => full.SetResult(new ActorPhotoGalleryData([], Photos(800))));

        cut.WaitForAssertion(() => Assert.Equal(300, cut.FindAll(".actor-photo-tile").Count));
        Assert.Equal("(800)", cut.Find(".actor-photo-count").TextContent.Trim());
        Assert.Equal("Show all 800 photos", cut.Find(".actor-photo-gallery-expand").TextContent.Trim());
    }

    [Fact]
    public void AfterFiltering_TilesStillCarryNoSrcToLose()
    {
        var cut = RenderLargeGallery(800, albumPhotoCount: 500);

        cut.FindAll(".actor-photo-album-pill").Single(button => button.TextContent.Contains("Events")).Click();

        Assert.Equal(300, cut.FindAll(".actor-photo-tile").Count);
        Assert.All(cut.FindAll(".actor-photo-tile-img"), img => Assert.Null(img.GetAttribute("src")));
    }

    [Fact]
    public async Task SetPortraitThatThrows_ShowsTheError()
    {
        var service = Substitute.For<IActorPhotoService>();
        service.GetGalleryAsync(7, Arg.Any<CancellationToken>()).Returns(new ActorPhotoGalleryData([], [new ActorPhotoSummary(1, null, DateTime.UtcNow)]));
        service.GetPhotoBytesAsync(7, 1, Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("database is locked"));
        Services.AddSingleton(service);
        var requested = false;
        var cut = Render<ActorPhotoGallery>(p => p.Add(x => x.ActorId, 7).Add(x => x.OnPortraitEditorRequested, (byte[] _) => requested = true));
        await cut.Find(".actor-photo-tile").ClickAsync();

        await cut.FindAll("button").First(b => b.TextContent == "Set portrait").ClickAsync();

        Assert.Contains("Could not open the photo: database is locked", cut.FindAll(".alert-danger").Select(a => a.TextContent));
        Assert.False(requested);
    }

    private static ActorPhotoGalleryData LargeGallery() => new(
        [.. Enumerable.Range(1, 12).Select(id => new ActorPhotoAlbumSummary(id, $"Album {id}", 1))],
        [.. Enumerable.Range(1, 2000).Select(id => new ActorPhotoSummary(id, id <= 12 ? id : null, DateTime.UtcNow))]);

    // The reload of a gallery left expanded (#791): the server has to render it at its height for the page to be
    // scrolled back to where it was.
    [Theory]
    [InlineData("7", null, true)]
    [InlineData("8", null, false)] // another actor's
    [InlineData("7", 3, false)] // an album opened by a link has its own start
    [InlineData("7.99", null, false)] // an album deleted since
    [InlineData("7.uncategorized", null, true)]
    public void ThePrerender_ExpandsTheGalleryTheUserLeftExpanded_AndHandsItOver(string savedActor, int? album, bool restored)
    {
        Interactive = false;
        var service = Substitute.For<IActorPhotoService>();
        service.GetGalleryAsync(7, Arg.Any<CancellationToken>()).Returns(LargeGallery());
        Services.AddSingleton(service);
        var http = new DefaultHttpContext();
        http.Request.Headers.Cookie = $"javbuddy-actor-photos-view={savedActor}:900:0:0:220:44800:900";
        Services.AddSingleton<IHttpContextAccessor>(new HttpContextAccessor { HttpContext = http });

        var cut = Render<ActorPhotoGallery>(p => p.Add(x => x.ActorId, 7).Add(x => x.InitialAlbumId, album));

        var saved = HandoverJson.RoundTrip(cut.Instance.PrerenderedView!).Saved;
        Assert.Equal(restored, saved is not null);
        Assert.Equal(restored || album is not null, cut.FindAll(".is-limited").Count == 0);
        if (saved is null) return;
        Assert.Equal(44800, saved.View.Top);
        Assert.Equal(new(null, savedActor == "7.uncategorized"), cut.FindComponent<ActorAlbumPicker>().Instance.Selection);
        Assert.Equal(cut.Find(".actor-photos-timeline").GetAttribute("data-total-height"),
            saved.GridHeight.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void TheInteractiveRender_KeepsTheHandedOverHeight_WhileTheGalleryLoads_AndCanBeCollapsed()
    {
        var service = Substitute.For<IActorPhotoService>();
        var pending = new TaskCompletionSource<ActorPhotoGalleryData>();
        service.GetGalleryAsync(7, Arg.Any<CancellationToken>()).Returns(pending.Task);
        Services.AddSingleton(service);
        // bUnit doesn't supply [PersistentState] values, so the component starts with them.
        ComponentFactories.Add(() => new ActorPhotoGallery
        {
            PrerenderedView = new(7, new(new ActorPhotoGridView(new(900, 0, 0, 220), 44800, 900), null, false, 112000)),
        });

        var cut = Render<ActorPhotoGallery>(p => p.Add(x => x.ActorId, 7));
        Assert.Contains("112000px", cut.Find(".skeleton-block").GetAttribute("style"));

        pending.SetResult(LargeGallery());
        cut.WaitForAssertion(() => Assert.Equal("112000", cut.Find(".actor-photos-timeline").GetAttribute("data-total-height")));

        // More than eight albums show the album picker, a sibling of the grid with a key of its own.
        cut.Find(".actor-photo-gallery-expand").Click();
        Assert.Single(cut.FindAll(".is-limited"));
        Assert.Contains("Show all 2000 photos", cut.Find(".actor-photo-gallery-expand").TextContent);
    }

    // Going back from another actor's page keeps the circuit, and the view arrives after the actor.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ALateHandedOverView_ExpandsTheGallery_UnlessTheUserWasFaster(bool userCollapsedIt)
    {
        var service = Substitute.For<IActorPhotoService>();
        service.GetGalleryAsync(7, Arg.Any<CancellationToken>()).Returns(LargeGallery());
        Services.AddSingleton(service);
        var cut = Render<ActorPhotoGallery>(p => p.Add(x => x.ActorId, 7));
        Assert.Single(cut.FindAll(".is-limited"));
        if (userCollapsedIt)
        {
            cut.Find(".actor-photo-gallery-expand").Click();
            cut.Find(".actor-photo-gallery-expand").Click();
        }

        cut.Instance.PrerenderedView = new(7, new(new ActorPhotoGridView(new(900, 0, 0, 220), 44800, 900), null, false, 112000));
        cut.Render(p => p.Add(x => x.ActorName, "Mikami Yua"));

        Assert.Equal(userCollapsedIt, cut.FindAll(".is-limited").Count == 1);
        if (userCollapsedIt) return;
        Assert.Equal("112000", cut.Find(".actor-photos-timeline").GetAttribute("data-total-height"));
        var tiles = cut.FindAll(".actor-photos-timeline-section .actor-photo-tile-img");
        Assert.True(int.Parse(tiles[0].GetAttribute("data-src")!.Split('/')[2], System.Globalization.CultureInfo.InvariantCulture) > 500);

        // Once only: later updates supply the same view again.
        cut.Find(".actor-photo-gallery-expand").Click();
        cut.Render(p => p.Add(x => x.ActorName, "Yua Mikami"));
        Assert.Single(cut.FindAll(".is-limited"));
    }
}

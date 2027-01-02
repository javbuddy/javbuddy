using AngleSharp.Dom;
using Bunit;
using Javbuddy.Components.Pages.ActorDetailSections;
using Javbuddy.Components.Shared;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Common;
using Javbuddy.Services.Images;
using Javbuddy.Tests.TestSupport;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace Javbuddy.Tests.Components.Pages.ActorDetailSections;

/// <summary>An actor's albums in the gallery: the covers, the searchable list, and moving photos between albums.</summary>
public class ActorAlbumsTests : InteractiveBunitContext
{
    private readonly IActorPhotoService service = Substitute.For<IActorPhotoService>();
    private readonly FakeTimeProvider clock = new();
    private readonly List<ActorPhotoAlbumSummary> albums = [];
    // Newest first, as the service returns them.
    private readonly List<ActorPhotoSummary> photos = [];

    public ActorAlbumsTests()
    {
        Services.AddSingleton(service);
        Services.AddSingleton(ImageUploadSettings.Default);
        Services.AddSingleton<TimeProvider>(clock);
        // As in ActorPhotoGalleryTests: the gallery's own modules, and here also the focus going back to the button.
        JSInterop.Mode = JSRuntimeMode.Loose;
        JSInterop.AllowModalShell();

        service.GetGalleryAsync(7, Arg.Any<CancellationToken>()).Returns(_ => new ActorPhotoGalleryData(
            [.. albums.Select(album => album with { PhotoCount = photos.Count(photo => photo.AlbumId == album.Id) })], [.. photos]));
        service.MovePhotosAsync(7, Arg.Any<IReadOnlyCollection<int>>(), Arg.Any<int?>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            var ids = call.Arg<IReadOnlyCollection<int>>();
            for (var i = 0; i < photos.Count; i++)
            {
                if (ids.Contains(photos[i].Id)) photos[i] = photos[i] with { AlbumId = call.Arg<int?>() };
            }
            return OperationResult.Ok();
        });
        service.CreateAlbumAsync(7, Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            var album = new ActorPhotoAlbumSummary(500, call.Arg<string>(), 0);
            albums.Add(album);
            return (OperationResult.Ok(), album);
        });
    }

    [Fact]
    public void Covers_ShowTheFirstPhotosOfEachAlbum_InItsOrder()
    {
        albums.AddRange([new(1, "Beach", 4), new(2, "Nothing yet", 0)]);
        photos.AddRange([Photo(15, null), Photo(14, 1), Photo(13, 1), Photo(12, 1), Photo(11, 1)]);

        var cut = RenderGallery();

        Assert.Equal(["All photos", "Uncategorized", "Beach", "Nothing yet", "New album"], CoverNames(cut));
        Assert.Equal(["/actor-photo/15/thumb", "/actor-photo/14/thumb", "/actor-photo/13/thumb"], CoverImages(cut, "All photos"));
        // An album starts with its oldest photo.
        Assert.Equal(["/actor-photo/11/thumb", "/actor-photo/12/thumb", "/actor-photo/13/thumb"], CoverImages(cut, "Beach"));
        Assert.Empty(CoverImages(cut, "Nothing yet"));
    }

    [Theory]
    [InlineData(8, false)]
    [InlineData(9, true)]
    public void FindAlbum_IsThereOnlyWithManyAlbums(int albumCount, bool shown)
    {
        SetAlbums(albumCount);

        var cut = RenderGallery();

        Assert.Equal(shown, cut.FindAll("button").Any(button => button.TextContent.Contains("Find album")));
    }

    [Fact]
    public void FindAlbum_Searches_ShowsThePickedAlbum_AndScrollsToItsCover()
    {
        SetAlbums(12);
        var covers = JSInterop.SetupModule("./Components/Pages/ActorDetailSections/ActorAlbumCovers.razor.js");
        covers.Mode = JSRuntimeMode.Loose;
        var cut = RenderGallery();
        Open(cut, "Find album");
        Assert.Equal(14, Rows(cut).Count);

        cut.Find(".actor-album-search").Input("SET 1");
        Assert.Equal(["Set 10 (1)", "Set 11 (1)", "Set 12 (1)"], Rows(cut));
        cut.Find(".actor-album-search").Input("nothing");
        Assert.Equal("No matches.", cut.Find(".actor-album-empty").TextContent);
        cut.Find(".dropdown-backdrop").Click();

        Open(cut, "Find album");
        Assert.Equal(14, Rows(cut).Count);
        PickRow(cut, "Set 05 (1)");

        Assert.Empty(cut.FindAll(".sort-dropdown-menu, .dropdown-backdrop"));
        Assert.Equal("Set 05 1 photo", Title(cut));
        Assert.Equal([5], TileIds(cut));
        Assert.Single(covers.Invocations["revealActive"]);

        // Unlike its cover, picking the shown album again keeps it.
        Open(cut, "Find album");
        PickRow(cut, "Set 05 (1)");
        Assert.Equal("Set 05 1 photo", Title(cut));
    }

    [Fact]
    public async Task InTheViewer_MovingAPhoto_ShowsTheNextOneOfTheAlbum_AndUndoGoesBack()
    {
        albums.AddRange([new(1, "Beach", 3), new(2, "Studio", 0)]);
        photos.AddRange([Photo(13, 1), Photo(12, 1), Photo(11, 1)]);
        var cut = RenderGallery();
        Cover(cut, "Beach").Click();
        cut.FindAll(".actor-photo-tile")[1].Click();
        Assert.Equal("Album: Beach", MenuLabel(cut));

        Open(cut, "Album: Beach");
        Assert.Equal(["Uncategorized (0)", "Beach (3)", "Studio (0)"], Rows(cut));
        PickRow(cut, "Studio (0)");

        await service.Received(1).MovePhotosAsync(7, IdsAre(12), 2, Arg.Any<CancellationToken>());
        Assert.Equal("Beach 2 photos", Title(cut));
        Assert.StartsWith("/actor-photo/13/", ViewerImage(cut), StringComparison.Ordinal);
        Assert.Equal("Photo moved to Studio.", cut.Find(".gallery-lightbox .actor-photo-notice span").TextContent);

        cut.FindAll(".actor-photo-notice button").Single(button => button.TextContent == "Undo").Click();

        await service.Received(1).MovePhotosAsync(7, IdsAre(12), 1, Arg.Any<CancellationToken>());
        Assert.StartsWith("/actor-photo/12/", ViewerImage(cut), StringComparison.Ordinal);
        Assert.Equal("Beach 3 photos", Title(cut));
        Assert.Empty(cut.FindAll(".actor-photo-notice"));
    }

    [Fact]
    public async Task InTheViewer_TheShortcutOpensTheList_WhichTakesTheKeys_AndANewNameMakesAnAlbum()
    {
        albums.Add(new(1, "Beach", 0));
        photos.AddRange([Photo(12, null), Photo(11, null)]);
        var cut = RenderGallery();
        cut.FindAll(".actor-photo-tile")[0].Click();
        var viewer = cut.FindComponent<GalleryLightbox>().Instance;

        await cut.InvokeAsync(() => viewer.HandleBoundKey("m"));
        Assert.Single(cut.FindAll(".actor-album-list"));
        // The list is over the viewer: its Escape isn't the viewer's.
        await cut.InvokeAsync(() => viewer.HandleBoundKey("Escape"));
        Assert.Single(cut.FindAll(".gallery-lightbox"));

        cut.Find(".actor-album-search").Input("BEACH");
        Assert.Equal(["Beach (0)"], Rows(cut));
        cut.Find(".actor-album-search").Input(" Garden ");
        Assert.Equal(["Create “Garden” and move"], Rows(cut));
        cut.Find(".actor-album-search-row").Submit();

        await service.Received(1).CreateAlbumAsync(7, "Garden", Arg.Any<CancellationToken>());
        await service.Received(1).MovePhotosAsync(7, IdsAre(12), 500, Arg.Any<CancellationToken>());
        // All photos are shown, so the viewer stays on this one.
        Assert.StartsWith("/actor-photo/12/", ViewerImage(cut), StringComparison.Ordinal);
        Assert.Equal("Album: Garden", MenuLabel(cut));
        await cut.InvokeAsync(() => viewer.HandleBoundKey("Escape"));
        Assert.Empty(cut.FindAll(".gallery-lightbox"));
    }

    [Fact]
    public void MovingTheLastUncategorizedPhoto_ShowsAll_WithUndoOnThePage()
    {
        albums.Add(new(1, "Beach", 0));
        photos.AddRange([Photo(12, null), Photo(11, 1)]);
        var cut = RenderGallery();
        Cover(cut, "Uncategorized").Click();
        cut.Find(".actor-photo-tile").Click();

        Open(cut, "Album: Uncategorized");
        PickRow(cut, "Beach (1)");

        Assert.Empty(cut.FindAll(".gallery-lightbox"));
        Assert.Equal("All photos 2 photos", Title(cut));
        Assert.Equal("Photo moved to Beach.", cut.Find(".actor-photo-notice span").TextContent);
    }

    [Fact]
    public async Task SelectedPhotos_MoveTogether_AndUndoPutsEachBack()
    {
        albums.AddRange([new(1, "Beach", 1), new(2, "Studio", 0)]);
        photos.AddRange([Photo(15, null), Photo(14, 1), Photo(13, null), Photo(12, null), Photo(11, null)]);
        var cut = RenderGallery();
        Button(cut, "Select").Click();
        Assert.True(Button(cut, "Move to album").HasAttribute("disabled"));

        cut.FindAll(".actor-photo-tile")[0].Click();
        cut.FindAll(".actor-photo-tile")[2].Click(new MouseEventArgs { ShiftKey = true });

        Assert.Empty(cut.FindAll(".gallery-lightbox"));
        Assert.Equal("3 selected", cut.Find(".actor-photo-selection-bar strong").TextContent);
        Assert.Equal(["true", "true", "true", "false", "false"], cut.FindAll(".actor-photo-tile").Select(tile => tile.GetAttribute("aria-pressed")));
        Open(cut, "Move to album");
        PickRow(cut, "Studio (0)");

        await service.Received(1).MovePhotosAsync(7, IdsAre(15, 14, 13), 2, Arg.Any<CancellationToken>());
        Assert.Empty(cut.FindAll(".actor-photo-selection-bar"));
        Assert.Equal("3 photos moved to Studio.", cut.Find(".actor-photo-notice span").TextContent);

        Button(cut, "Undo").Click();

        Assert.Equal([null, 1, null, null, null], photos.Select(photo => photo.AlbumId));
    }

    [Fact]
    public void ATick_StartsSelecting_AndChangingTheAlbumEndsIt()
    {
        albums.Add(new(1, "Beach", 1));
        photos.AddRange([Photo(12, null), Photo(11, 1)]);
        var cut = RenderGallery();

        cut.FindAll(".actor-photo-tile-check")[1].Click();
        Assert.Equal("1 selected", cut.Find(".actor-photo-selection-bar strong").TextContent);
        Button(cut, "Select all").Click();
        Assert.Equal("2 selected", cut.Find(".actor-photo-selection-bar strong").TextContent);
        Button(cut, "Clear").Click();
        Assert.Equal("0 selected", cut.Find(".actor-photo-selection-bar strong").TextContent);

        Cover(cut, "Beach").Click();
        Assert.Empty(cut.FindAll(".actor-photo-selection-bar"));
        cut.Find(".actor-photo-tile").Click();
        Assert.Single(cut.FindAll(".gallery-lightbox"));
    }

    [Fact]
    public async Task DeletingSelectedPhotos_AsksFirst()
    {
        photos.AddRange([Photo(13, null), Photo(12, null), Photo(11, null)]);
        service.DeletePhotosAsync(7, Arg.Any<IReadOnlyCollection<int>>(), Arg.Any<CancellationToken>()).Returns(OperationResult.Ok())
            .AndDoes(call => photos.RemoveAll(photo => call.Arg<IReadOnlyCollection<int>>().Contains(photo.Id)));
        var cut = RenderGallery();
        cut.FindAll(".actor-photo-tile-check")[0].Click();
        cut.FindAll(".actor-photo-tile")[1].Click();

        Button(cut, "Delete").Click();
        Assert.Equal("Delete 2 photos?", cut.Find(".modal-shell-title").TextContent.Trim());
        await service.DidNotReceiveWithAnyArgs().DeletePhotosAsync(default, default!, default);
        await cut.Find(".delete-confirm-confirm-btn").ClickAsync();

        await service.Received(1).DeletePhotosAsync(7, IdsAre(13, 12), Arg.Any<CancellationToken>());
        Assert.Equal([11], TileIds(cut));
        Assert.Empty(cut.FindAll(".actor-photo-selection-bar"));
    }

    [Fact]
    public async Task AFailedMove_InTheViewer_SaysSoThere()
    {
        albums.Add(new(1, "Beach", 0));
        photos.Add(Photo(11, null));
        var cut = RenderGallery();
        cut.Find(".actor-photo-tile").Click();
        service.MovePhotosAsync(7, Arg.Any<IReadOnlyCollection<int>>(), 1, Arg.Any<CancellationToken>()).Returns(OperationResult.Fail("Album not found."));

        Open(cut, "Album: Uncategorized");
        PickRow(cut, "Beach (0)");

        Assert.Equal("Album not found.", cut.Find(".gallery-lightbox .actor-photo-notice span").TextContent);
        Assert.DoesNotContain(cut.FindAll("button"), button => button.TextContent == "Undo");
        await service.DidNotReceive().MovePhotosAsync(7, Arg.Any<IReadOnlyCollection<int>>(), null, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task TheListOpenedAgain_WhileTheLastPhotoMoves_DoesNotCoverTheNextViewer()
    {
        albums.AddRange([new(1, "Beach", 1), new(2, "Studio", 0)]);
        photos.AddRange([Photo(12, null), Photo(11, 1)]);
        var cut = RenderGallery();
        Cover(cut, "Beach").Click();
        cut.Find(".actor-photo-tile").Click();
        var move = new TaskCompletionSource<OperationResult>();
        service.MovePhotosAsync(7, Arg.Any<IReadOnlyCollection<int>>(), 2, Arg.Any<CancellationToken>()).Returns(move.Task);
        Open(cut, "Album: Beach");
        PickRow(cut, "Studio (0)");
        Open(cut, "Album: Beach");

        photos[1] = Photo(11, 2);
        await cut.InvokeAsync(() => move.SetResult(OperationResult.Ok()));
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".gallery-lightbox")));

        Cover(cut, "All photos").Click();
        cut.FindAll(".actor-photo-tile")[0].Click();
        await cut.InvokeAsync(() => cut.FindComponent<GalleryLightbox>().Instance.HandleBoundKey("Escape"));
        Assert.Empty(cut.FindAll(".gallery-lightbox"));
    }

    [Fact]
    public async Task CreateAndMove_FinishesForItsActor_WhenAnotherIsOpenedMeanwhile()
    {
        photos.Add(Photo(11, null));
        service.GetGalleryAsync(8, Arg.Any<CancellationToken>()).Returns(new ActorPhotoGalleryData([], [Photo(21, null)]));
        var creation = new TaskCompletionSource<(OperationResult, ActorPhotoAlbumSummary?)>();
        service.CreateAlbumAsync(7, "Garden", Arg.Any<CancellationToken>()).Returns(creation.Task);
        var cut = RenderGallery();
        cut.Find(".actor-photo-tile").Click();
        Open(cut, "Album: Uncategorized");
        cut.Find(".actor-album-search").Input("Garden");
        cut.Find(".actor-album-search-row").Submit();

        cut.Render(parameters => parameters.Add(component => component.ActorId, 8));
        await cut.InvokeAsync(() => creation.SetResult((OperationResult.Ok(), new ActorPhotoAlbumSummary(500, "Garden", 0))));

        cut.WaitForAssertion(() => Assert.Equal(500, photos[0].AlbumId));
        await service.DidNotReceive().MovePhotosAsync(8, Arg.Any<IReadOnlyCollection<int>>(), Arg.Any<int?>(), Arg.Any<CancellationToken>());
        Assert.Equal([21], TileIds(cut));
        Assert.Empty(cut.FindAll(".actor-photo-notice, .alert-danger"));
    }

    [Fact]
    public async Task APhotoMovedElsewhereMeanwhile_IsStillMoved_AndUndoPutsItBackThere()
    {
        albums.AddRange([new(1, "Beach", 1), new(2, "Studio", 0)]);
        photos.Add(Photo(11, 1));
        var cut = RenderGallery();
        photos[0] = Photo(11, 2);
        cut.Find(".actor-photo-tile-check").Click();

        Open(cut, "Move to album");
        PickRow(cut, "Beach (1)");

        await service.Received(1).MovePhotosAsync(7, IdsAre(11), 1, Arg.Any<CancellationToken>());
        Assert.Equal("Photo moved to Beach.", cut.Find(".actor-photo-notice span").TextContent);
        Button(cut, "Undo").Click();
        Assert.Equal(2, photos[0].AlbumId);
    }

    [Fact]
    public async Task DeletingAPhotoThatIsGone_InTheViewer_SaysSoThere_AndReloads()
    {
        photos.AddRange([Photo(12, null), Photo(11, null)]);
        service.DeletePhotosAsync(7, Arg.Any<IReadOnlyCollection<int>>(), Arg.Any<CancellationToken>()).Returns(OperationResult.Fail("Photo not found."));
        var cut = RenderGallery();
        cut.FindAll(".actor-photo-tile")[0].Click();
        photos.RemoveAt(0);

        Button(cut, "Delete").Click();
        await cut.Find(".delete-confirm-confirm-btn").ClickAsync();

        Assert.Equal("Photo not found.", cut.Find(".gallery-lightbox .actor-photo-notice span").TextContent);
        Assert.StartsWith("/actor-photo/11/", ViewerImage(cut), StringComparison.Ordinal);
        Assert.Equal([11], TileIds(cut));
    }

    [Fact]
    public async Task SubmittingANewAlbumTwice_MakesItOnce()
    {
        var creation = new TaskCompletionSource<(OperationResult, ActorPhotoAlbumSummary?)>();
        service.CreateAlbumAsync(7, "Garden", Arg.Any<CancellationToken>()).Returns(creation.Task);
        var cut = RenderGallery();
        Button(cut, "New album").Click();
        cut.Find("[aria-label='New album name']").Change("Garden");

        cut.Find(".actor-photo-album-form").Submit();
        cut.Find(".actor-photo-album-form").Submit();

        await service.Received(1).CreateAlbumAsync(7, "Garden", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task DeletingAllPhotos_MovesTheFocusToAddPhotos()
    {
        photos.Add(Photo(11, null));
        service.DeletePhotosAsync(7, Arg.Any<IReadOnlyCollection<int>>(), Arg.Any<CancellationToken>()).Returns(OperationResult.Ok())
            .AndDoes(_ => photos.Clear());
        var cut = RenderGallery();
        // bUnit only writes an element's reference into the first markup.
        var addPhotos = Button(cut, "Add photos");
        cut.Find(".actor-photo-tile-check").Click();

        Button(cut, "Delete").Click();
        await cut.Find(".delete-confirm-confirm-btn").ClickAsync();

        JSInterop.VerifyFocusAsyncInvoke().Arguments[0].ShouldBeElementReferenceTo(addPhotos);
    }

    [Fact]
    public void TheNotice_GoesAwayByItself()
    {
        albums.Add(new(1, "Beach", 0));
        photos.Add(Photo(11, null));
        var cut = RenderGallery();
        cut.Find(".actor-photo-tile").Click();
        Open(cut, "Album: Uncategorized");
        PickRow(cut, "Beach (0)");

        clock.Advance(TimeSpan.FromSeconds(9));
        Assert.Single(cut.FindAll(".actor-photo-notice"));
        clock.Advance(TimeSpan.FromSeconds(2));

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".actor-photo-notice")));
    }

    [Fact]
    public async Task ANewAlbum_IsShown_Empty_WithWaysToFillIt()
    {
        photos.Add(Photo(11, null));
        var cut = RenderGallery();
        Cover(cut, "New album").Click();
        cut.Find("[aria-label='New album name']").Change("Garden");
        await cut.Find(".actor-photo-album-form").SubmitAsync();

        Assert.Equal("Garden 0 photos", Title(cut));
        Assert.Empty(cut.FindAll(".actor-photo-album-form"));
        Assert.Contains("This album is empty.", cut.Find(".actor-photo-album-empty").TextContent);

        // The upload goes into the album on screen.
        Button(cut, "Upload photos").Click();
        Assert.Equal("500", cut.Find("#actor-photo-album").GetAttribute("value"));
        Button(cut, "Cancel").Click();

        Button(cut, "Choose from existing photos").Click();
        Assert.Equal([11], TileIds(cut));
        Assert.Equal("0 selected", cut.Find(".actor-photo-selection-bar strong").TextContent);
    }

    [Fact]
    public async Task WithoutPhotosAndAlbums_OnlyTheHeadingIsThere_UntilAnAlbumIsMade()
    {
        var cut = RenderGallery();

        Assert.Equal("No photos yet.", cut.Find(".actor-photo-none").TextContent);
        Assert.Equal(["New album", "Add photos"], cut.FindAll(".actor-photo-gallery button").Select(button => button.TextContent));
        Assert.Empty(cut.FindAll(".actor-album-cover, .actor-photo-album-title"));

        Button(cut, "New album").Click();
        cut.Find("[aria-label='New album name']").Change("Garden");
        await cut.Find(".actor-photo-album-form").SubmitAsync();

        // An empty album is something to show.
        Assert.Empty(cut.FindAll(".actor-photo-none, .actor-photo-album-form"));
        Assert.Equal(["All photos", "Garden", "New album"], CoverNames(cut));
        Assert.Equal("Garden 0 photos", Title(cut));
        Assert.True(Button(cut, "Select").HasAttribute("disabled"));
    }

    [Fact]
    public async Task RenamingTheShownAlbum_RenamesItsCover()
    {
        SetAlbums(3);
        service.RenameAlbumAsync(7, 2, "Beach", Arg.Any<CancellationToken>()).Returns(OperationResult.Ok())
            .AndDoes(_ => albums[1] = albums[1] with { Name = "Beach" });
        var cut = RenderGallery();
        // All photos isn't an album.
        Assert.Empty(cut.FindAll(".actor-photo-album-edit"));
        Cover(cut, "Set 02").Click();

        Assert.DoesNotContain(cut.FindAll("button"), button => button.TextContent == "Rename");
        Open(cut, "Edit");
        Button(cut, "Rename").Click();
        Assert.Empty(cut.FindAll(".sort-dropdown-menu, .dropdown-backdrop"));
        Assert.Equal("Set 02", cut.Find("[aria-label='Album name']").GetAttribute("value"));
        cut.Find("[aria-label='Album name']").Change("Beach");
        await cut.Find(".actor-photo-album-form").SubmitAsync();

        Assert.Equal("Beach 1 photo", Title(cut));
        Assert.Contains("active", Cover(cut, "Beach").ClassList);
    }

    [Fact]
    public async Task ANameThatIsRefused_IsSaid_AndTheFormStaysOpen()
    {
        SetAlbums(3);
        const string refusal = "An album's name can't contain a control character (U+0007).";
        service.RenameAlbumAsync(7, 2, Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(OperationResult.Fail(refusal));
        var cut = RenderGallery();
        Cover(cut, "Set 02").Click();
        Open(cut, "Edit");
        Button(cut, "Rename").Click();
        cut.Find("[aria-label='Album name']").Change("Beach\u0007");

        await cut.Find(".actor-photo-album-form").SubmitAsync();

        Assert.Equal(refusal, cut.Find(".alert-danger").TextContent);
        Assert.Equal("Beach\u0007", cut.Find("[aria-label='Album name']").GetAttribute("value"));
    }

    [Fact]
    public async Task AnAlbumDeletedElsewhere_ShowsAll_OnTheNextReload()
    {
        SetAlbums(3);
        var cut = RenderGallery();
        Cover(cut, "Set 03").Click();
        albums.RemoveAt(2);
        photos.RemoveAll(photo => photo.AlbumId == 3);

        await cut.InvokeAsync(() => cut.Instance.RefreshAsync());

        Assert.Equal("All photos 3 photos", Title(cut));
    }

    private static ActorPhotoSummary Photo(int id, int? albumId) => new(id, albumId, default);

    // One photo in each album, with the album's id, and one (100) in none.
    private void SetAlbums(int count)
    {
        albums.AddRange(Enumerable.Range(1, count).Select(id => new ActorPhotoAlbumSummary(id, $"Set {id:00}", 1)));
        photos.Add(Photo(100, null));
        photos.AddRange(Enumerable.Range(1, count).Reverse().Select(id => Photo(id, id)));
    }

    private static IReadOnlyCollection<int> IdsAre(params int[] ids) => Arg.Is<IReadOnlyCollection<int>>(given => given.SequenceEqual(ids));

    private IRenderedComponent<ActorPhotoGallery> RenderGallery() =>
        Render<ActorPhotoGallery>(parameters => parameters.Add(component => component.ActorId, 7));

    private static List<string> CoverNames(IRenderedComponent<ActorPhotoGallery> cut) =>
        [.. cut.FindAll(".actor-album-cover-name").Select(name => name.TextContent)];

    private static IElement Cover(IRenderedComponent<ActorPhotoGallery> cut, string name) =>
        cut.FindAll(".actor-album-cover").Single(cover => cover.QuerySelector(".actor-album-cover-name")!.TextContent == name);

    private static IEnumerable<string?> CoverImages(IRenderedComponent<ActorPhotoGallery> cut, string name) =>
        Cover(cut, name).QuerySelectorAll("img").Select(img => img.GetAttribute("src"));

    private static IElement Button(IRenderedComponent<ActorPhotoGallery> cut, string text) =>
        cut.FindAll("button").Single(button => button.TextContent.Replace("▼", "", StringComparison.Ordinal).Trim() == text);

    private static void Open(IRenderedComponent<ActorPhotoGallery> cut, string menu) => Button(cut, menu).Click();

    private static string MenuLabel(IRenderedComponent<ActorPhotoGallery> cut) =>
        cut.Find(".actor-photo-viewer-album > button").TextContent.Replace("▼", "", StringComparison.Ordinal).Trim();

    private static List<string> Rows(IRenderedComponent<ActorPhotoGallery> cut) =>
        [.. cut.FindAll(".actor-album-list .dropdown-item-label").Select(label => label.TextContent)];

    private static void PickRow(IRenderedComponent<ActorPhotoGallery> cut, string label) =>
        cut.FindAll(".actor-album-list button").Single(row => row.QuerySelector(".dropdown-item-label")!.TextContent == label).Click();

    private static string Title(IRenderedComponent<ActorPhotoGallery> cut) => cut.Find(".actor-photo-album-title").TextContent;

    private static string ViewerImage(IRenderedComponent<ActorPhotoGallery> cut) => cut.Find(".gallery-image").GetAttribute("src")!;

    private static IEnumerable<int> TileIds(IRenderedComponent<ActorPhotoGallery> cut) =>
        cut.FindAll(".actor-photo-tile-img").Select(img => int.Parse(img.GetAttribute("data-src")!.Split('/')[2], System.Globalization.CultureInfo.InvariantCulture));
}

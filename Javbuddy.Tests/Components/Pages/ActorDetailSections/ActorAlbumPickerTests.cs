using Bunit;
using Javbuddy.Components.Pages.ActorDetailSections;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Common;
using Javbuddy.Services.Images;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace Javbuddy.Tests.Components.Pages.ActorDetailSections;

/// <summary>The album picker inside the gallery that owns its selection.</summary>
public class ActorAlbumPickerTests : InteractiveBunitContext
{
    private readonly IActorPhotoService service = Substitute.For<IActorPhotoService>();

    public ActorAlbumPickerTests()
    {
        Services.AddSingleton(service);
        Services.AddSingleton(ImageUploadSettings.Default);
        // As in ActorPhotoGalleryTests: the gallery's own modules, and here also the focus going back to the button.
        JSInterop.Mode = JSRuntimeMode.Loose;
        JSInterop.AllowModalShell();
    }

    [Theory]
    [InlineData(8, false)]
    [InlineData(9, true)]
    public void ReplacesThePills_OnlyWithManyAlbums(int albumCount, bool picker)
    {
        var cut = RenderGallery(albumCount);

        Assert.Equal(picker ? 1 : 0, cut.FindAll(".actor-album-picker").Count);
        Assert.Equal(picker ? 0 : albumCount + 2, cut.FindAll(".actor-photo-album-pill").Count);
    }

    [Fact]
    public void PickingAnAlbum_ShowsItsPhotos_AndClosesTheList()
    {
        var cut = RenderGallery(12);
        Assert.StartsWith("All (13)", ToggleText(cut), StringComparison.Ordinal);
        Assert.Equal("12 albums", cut.Find(".actor-album-position").TextContent);

        Pick(cut, "Set 05 (1)");

        Assert.Empty(cut.FindAll(".sort-dropdown-menu, .dropdown-backdrop"));
        Assert.StartsWith("Set 05 (1)", ToggleText(cut), StringComparison.Ordinal);
        Assert.Equal("Album 5 of 12", cut.Find(".actor-album-position").TextContent);
        Assert.Contains("/actor-photo/5/thumb", Assert.Single(cut.FindAll(".actor-photo-tile-img")).GetAttribute("data-src"));

        // Unlike a pill, picking it again keeps it.
        Pick(cut, "Set 05 (1)");
        Assert.StartsWith("Set 05 (1)", ToggleText(cut), StringComparison.Ordinal);

        Pick(cut, "Uncategorized (1)");
        Assert.Contains("/actor-photo/100/thumb", Assert.Single(cut.FindAll(".actor-photo-tile-img")).GetAttribute("data-src"));
        Assert.Equal("12 albums", cut.Find(".actor-album-position").TextContent);
    }

    [Fact]
    public void Search_NarrowsTheList_AndStartsEmptyNextTime()
    {
        var cut = RenderGallery(12);
        Toggle(cut);
        Assert.Equal(14, Rows(cut).Count);

        cut.Find(".actor-album-search").Input("SET 1");
        Assert.Equal(["Set 10 (1)", "Set 11 (1)", "Set 12 (1)"], Rows(cut));

        cut.Find(".actor-album-search").Input("nothing");
        Assert.Empty(Rows(cut));
        Assert.Equal("No matches.", cut.Find(".actor-album-empty").TextContent);

        cut.Find(".dropdown-backdrop").Click();
        Toggle(cut);
        Assert.Equal(14, Rows(cut).Count);
    }

    [Fact]
    public void Arrows_StepThroughTheList_AndAroundItsEnds()
    {
        var cut = RenderGallery(12);

        cut.Find("[aria-label='Previous album']").Click();
        Assert.StartsWith("Set 12", ToggleText(cut), StringComparison.Ordinal);

        string[] expected = ["All", "Uncategorized", "Set 01", "Set 02"];
        foreach (var name in expected)
        {
            cut.Find("[aria-label='Next album']").Click();
            Assert.StartsWith(name, ToggleText(cut), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Stepping_IsAnnounced_PickingIsNot()
    {
        var cut = RenderGallery(12);
        Assert.Equal("", cut.Find("[role=status]").TextContent);

        cut.Find("[aria-label='Previous album']").Click();
        Assert.Equal("Set 12 (1)", cut.Find("[role=status]").TextContent);

        // The focus goes to the button, which names it.
        Pick(cut, "Set 05 (1)");
        Assert.Equal("", cut.Find("[role=status]").TextContent);
    }

    [Theory]
    [InlineData(12)]
    [InlineData(3)] // pills
    public async Task MovingTheLastUncategorizedPhoto_ShowsAll(int albumCount)
    {
        var cut = RenderGallery(albumCount);
        if (albumCount > 8) Pick(cut, "Uncategorized (1)");
        else cut.FindAll(".actor-photo-album-pill").Single(pill => pill.TextContent == "Uncategorized (1)").Click();
        await cut.Find(".actor-photo-tile").ClickAsync();
        service.MovePhotoAsync(7, 100, 1, Arg.Any<CancellationToken>()).Returns(OperationResult.Ok());
        SetGallery(albumCount, uncategorized: false);

        await cut.Find(".actor-photo-lightbox-move").ChangeAsync("1");

        Assert.Empty(cut.FindAll(".gallery-lightbox"));
        Assert.Equal(albumCount, cut.FindAll(".actor-photo-tile").Count);
        if (albumCount > 8) Assert.StartsWith($"All ({albumCount})", ToggleText(cut), StringComparison.Ordinal);
        else Assert.Equal($"All ({albumCount})", cut.Find(".actor-photo-album-pill.active").TextContent);
    }

    [Fact]
    public async Task AnAlbumDeletedElsewhere_ShowsAll_OnTheNextReload()
    {
        var cut = RenderGallery(12);
        Pick(cut, "Set 12 (1)");
        SetGallery(11);

        await cut.InvokeAsync(() => cut.Instance.RefreshAsync());

        Assert.StartsWith("All (12)", ToggleText(cut), StringComparison.Ordinal);
        Assert.Equal("11 albums", cut.Find(".actor-album-position").TextContent);
        Assert.Equal(12, cut.FindAll(".actor-photo-tile").Count);
    }

    [Fact]
    public async Task CrossingTheLimit_KeepsTheShownAlbum()
    {
        var cut = RenderGallery(8);
        cut.FindAll(".actor-photo-album-pill").Single(pill => pill.TextContent == "Set 05 (1)").Click();

        SetGallery(9);
        await cut.InvokeAsync(() => cut.Instance.RefreshAsync());
        Assert.StartsWith("Set 05 (1)", ToggleText(cut), StringComparison.Ordinal);

        SetGallery(8);
        await cut.InvokeAsync(() => cut.Instance.RefreshAsync());
        Assert.Equal("Set 05 (1)", cut.Find(".actor-photo-album-pill.active").TextContent);
    }

    [Fact]
    public void AnAlbumLink_OpensItsAlbum()
    {
        var cut = RenderGallery(12, initialAlbumId: 5);

        Assert.StartsWith("Set 05 (1)", ToggleText(cut), StringComparison.Ordinal);
        Assert.Equal("Album 5 of 12", cut.Find(".actor-album-position").TextContent);
        Assert.Single(cut.FindAll(".actor-photo-tile"));
    }

    [Fact]
    public async Task RenamingTheShownAlbum_RenamesTheButton()
    {
        var cut = RenderGallery(12);
        Pick(cut, "Set 05 (1)");
        service.RenameAlbumAsync(7, 5, "Beach", Arg.Any<CancellationToken>()).Returns(OperationResult.Ok());
        SetGallery(12, renamed: (5, "Beach"));

        await cut.FindAll("button").Single(button => button.TextContent == "Albums").ClickAsync();
        await cut.Find("[aria-label='Album name']").ChangeAsync("Beach");
        await cut.FindAll("button").Single(button => button.TextContent == "Rename").ClickAsync();

        Assert.StartsWith("Beach (1)", ToggleText(cut), StringComparison.Ordinal);
    }

    private IRenderedComponent<ActorPhotoGallery> RenderGallery(int albumCount, int? initialAlbumId = null)
    {
        SetGallery(albumCount);
        return Render<ActorPhotoGallery>(parameters => parameters
            .Add(component => component.ActorId, 7)
            .Add(component => component.InitialAlbumId, initialAlbumId));
    }

    // What the next load returns: one photo in each album, with the album's id, and one (100) in none.
    private void SetGallery(int albumCount, bool uncategorized = true, (int Id, string Name)? renamed = null)
    {
        var ids = Enumerable.Range(1, albumCount).ToList();
        List<ActorPhotoSummary> photos = [.. ids.Select(id => new ActorPhotoSummary(id, id, DateTime.UtcNow))];
        if (uncategorized) photos.Add(new ActorPhotoSummary(100, null, DateTime.UtcNow));
        service.GetGalleryAsync(7, Arg.Any<CancellationToken>()).Returns(new ActorPhotoGalleryData(
            [.. ids.Select(id => new ActorPhotoAlbumSummary(id, renamed is { } album && album.Id == id ? album.Name : $"Set {id:00}", 1))],
            photos));
    }

    private static string ToggleText(IRenderedComponent<ActorPhotoGallery> cut) => cut.Find(".actor-album-menu button").TextContent.Trim();

    private static void Toggle(IRenderedComponent<ActorPhotoGallery> cut) => cut.Find(".actor-album-menu button").Click();

    private static List<string> Rows(IRenderedComponent<ActorPhotoGallery> cut) =>
        [.. cut.FindAll(".actor-album-list .dropdown-item-label").Select(label => label.TextContent)];

    private static void Pick(IRenderedComponent<ActorPhotoGallery> cut, string label)
    {
        Toggle(cut);
        cut.FindAll(".actor-album-list button").Single(row => row.QuerySelector(".dropdown-item-label")!.TextContent == label).Click();
    }
}

using Bunit;
using Javbuddy.Components.Pages;
using Javbuddy.Components.Shared;
using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Common;
using Javbuddy.Services.Images;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Microsoft.JSInterop;
using NSubstitute;

namespace Javbuddy.Tests.Components.Pages;

public class ActorPhotosTests : InteractiveBunitContext
{
    private readonly IActorPhotoService photoService = Substitute.For<IActorPhotoService>();

    public ActorPhotosTests()
    {
        Services.AddSingleton(ImageUploadSettings.Default);
        // The page's lazy-loading and hover modules only log a JSException; an unplanned call in Strict mode would throw.
        JSInterop.Mode = JSRuntimeMode.Loose;
        JSInterop.SetupModule("./Components/Shared/ImageZoomControls.razor.js").Mode = JSRuntimeMode.Loose;
        Services.AddSingleton(photoService);
        // A test that drives the debounce registers a FakeTimeProvider after this, which wins.
        Services.AddSingleton(TimeProvider.System);
    }

    // Stands in for the service's SQL filtering and sorting, so the page's own wiring (which filter it asks for) is
    // what the tests exercise.
    private void ServePhotos(IEnumerable<GlobalActorPhotoItem> photos)
    {
        var all = photos.ToList();
        photoService.GetGlobalPhotosAsync(Arg.Any<GlobalPhotoFilter>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var f = call.Arg<GlobalPhotoFilter>();
                var query = all.AsEnumerable();
                if (f.ActorId is { } actorId) query = query.Where(p => p.ActorId == actorId);
                if (f.UncategorizedOnly) query = query.Where(p => p.AlbumId is null);
                if (f.InAlbumOnly) query = query.Where(p => p.AlbumId is not null);
                if (f.FavoritesOnly) query = query.Where(p => p.IsFavorite);
                if (f.Search is { } search)
                {
                    query = query.Where(p => p.ActorDisplayName.Contains(search, StringComparison.OrdinalIgnoreCase)
                        || (p.AlbumName?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false));
                }
                IReadOnlyList<GlobalActorPhotoItem> result = f.Sort switch
                {
                    "oldest" => [.. query.OrderBy(p => p.UploadedAt).ThenBy(p => p.Id)],
                    "actor" => [.. query.OrderBy(p => p.ActorDisplayName).ThenByDescending(p => p.UploadedAt).ThenByDescending(p => p.Id)],
                    _ => [.. query.OrderByDescending(p => p.UploadedAt).ThenByDescending(p => p.Id)],
                };
                return Task.FromResult(result);
            });
    }

    [Fact]
    public void UntilThePhotosLoad_ShowsTheToolbarAndSlots_NotTheEmptyMessage()
    {
        var pending = new TaskCompletionSource<IReadOnlyList<ActorWithPhotoCountSummary>>();
        photoService.GetActorsWithPhotosAsync(Arg.Any<CancellationToken>()).Returns(pending.Task);
        ServePhotos(new List<GlobalActorPhotoItem>());

        var cut = Render<ActorPhotos>();

        Assert.NotNull(cut.Find("h1 .skeleton"));
        Assert.True(cut.Find("input[type=search]").HasAttribute("disabled"));
        Assert.NotNull(cut.Find(".actor-photos-timeline[aria-busy] .actor-photos-timeline-heading .skeleton"));
        Assert.DoesNotContain("No actor photos uploaded yet", cut.Markup);
        Assert.DoesNotContain("Loading…", cut.Markup);

        pending.SetResult(new List<ActorWithPhotoCountSummary>());

        cut.WaitForAssertion(() => Assert.Contains("No actor photos uploaded yet", cut.Markup));
        Assert.Equal("Photos (0)", cut.Find("h1").TextContent.Trim());
    }

    [Fact]
    public void EmptyLibrary_ShowsNoPhotosMessage()
    {
        ServePhotos(new List<GlobalActorPhotoItem>());
        photoService.GetActorsWithPhotosAsync(Arg.Any<CancellationToken>())
            .Returns(new List<ActorWithPhotoCountSummary>());

        var cut = Render<ActorPhotos>();

        Assert.Contains("No actor photos uploaded yet", cut.Markup);
        Assert.Empty(cut.FindAll(".actor-photo-tile"));
    }

    [Fact]
    public void PhotosPresent_RendersTimelineSectionsAndJustifiedTiles()
    {
        var photos = new List<GlobalActorPhotoItem>
        {
            new(1, 101, "Mikami Yua", 10, "Summer Gravure", 1.5, new DateTime(2026, 9, 12, 10, 0, 0, DateTimeKind.Utc)),
            new(2, 101, "Mikami Yua", null, null, 0.75, new DateTime(2026, 9, 10, 8, 0, 0, DateTimeKind.Utc)),
            new(3, 102, "Fukada Eimi", null, null, 1.33, new DateTime(2026, 8, 15, 12, 0, 0, DateTimeKind.Utc)),
        };

        var actors = new List<ActorWithPhotoCountSummary>
        {
            new(102, "Fukada Eimi", 1),
            new(101, "Mikami Yua", 2)
        };

        ServePhotos(photos);
        photoService.GetActorsWithPhotosAsync(Arg.Any<CancellationToken>())
            .Returns(actors);

        var cut = Render<ActorPhotos>();

        // Check timeline headings
        var headings = cut.FindAll(".actor-photos-timeline-heading");
        Assert.Equal(2, headings.Count);
        Assert.Contains("September 2026", headings[0].TextContent);
        Assert.Contains("August 2026", headings[1].TextContent);

        // Check justified photo tiles
        var tiles = cut.FindAll(".actor-photo-tile");
        Assert.Equal(3, tiles.Count);

        // Check aspect ratio style and image data-src for proximity loading
        var firstTile = tiles[0];
        Assert.Contains("--ar: 1.5", firstTile.GetAttribute("style"));
        var firstImg = firstTile.QuerySelector("img");
        Assert.NotNull(firstImg);
        Assert.Equal("/actor-photo/1/thumb", firstImg.GetAttribute("data-src"));
        Assert.Null(firstImg.GetAttribute("src"));

        Assert.Contains("--ar: 0.75", tiles[1].GetAttribute("style"));

        // Reachable by keyboard
        Assert.All(tiles, tile => Assert.Equal("BUTTON", tile.TagName));

        // The names are only in the lightbox
        Assert.All(tiles, tile => Assert.Equal("", tile.TextContent.Trim()));
    }

    [Fact]
    public void FilterBySearchText_UpdatesVisiblePhotos()
    {
        var photos = new List<GlobalActorPhotoItem>
        {
            new(1, 101, "Mikami Yua", 10, "Summer Gravure", 1.5, DateTime.UtcNow),
            new(2, 102, "Fukada Eimi", null, null, 1.33, DateTime.UtcNow),
        };

        ServePhotos(photos);
        photoService.GetActorsWithPhotosAsync(Arg.Any<CancellationToken>())
            .Returns(new List<ActorWithPhotoCountSummary>());

        var cut = Render<ActorPhotos>();
        Assert.Equal(2, cut.FindAll(".actor-photo-tile").Count);

        cut.TypeInto("input[type='search']", "Fukada");

        // The filter waits for typing to pause, so the tiles change only after the debounce.
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".actor-photo-tile")));
        Assert.Equal("Fukada Eimi", cut.Find(".actor-photo-tile-img").GetAttribute("alt"));

        // Search for non-matching term
        cut.TypeInto("input[type='search']", "NonExistentActor");
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".actor-photo-tile")));
        Assert.Contains("No photos match your current filters", cut.Markup);

        // Click Reset filters
        cut.Find("button.btn-link").Click();
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".actor-photo-tile").Count));
    }

    [Fact]
    public async Task ResetFilters_DuringAPendingTextFilter_ClearsTheBoxAndDropsTheFilter()
    {
        var photos = new List<GlobalActorPhotoItem>
        {
            new(1, 101, "Mikami Yua", 10, "Summer Gravure", 1.5, DateTime.UtcNow),
            new(2, 102, "Fukada Eimi", null, null, 1.33, DateTime.UtcNow),
        };
        ServePhotos(photos);
        photoService.GetActorsWithPhotosAsync(Arg.Any<CancellationToken>())
            .Returns(new List<ActorWithPhotoCountSummary>());

        var time = new FakeTimeProvider();
        Services.AddSingleton<TimeProvider>(time);

        var cut = Render<ActorPhotos>();
        cut.Find("input[type='search']").Input("Fukada");
        time.Advance(Debouncer.DefaultDelay);
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".actor-photo-tile")));
        cut.Find("input[type='search']").Input("zzz");

        // Reset while the "zzz" filter is still pending: it must not apply afterwards.
        cut.Find("button.btn-outline-secondary.dropdown-clear, [aria-label='Reset all filters']").Click();

        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".actor-photo-tile").Count));
        Assert.Equal("", cut.Find("input[type='search']").GetAttribute("value") ?? "");
        photoService.ClearReceivedCalls();
        time.Advance(TimeSpan.FromSeconds(1));
        await cut.InvokeAsync(() => { });
        Assert.Empty(photoService.ReceivedCalls());
        Assert.Equal(2, cut.FindAll(".actor-photo-tile").Count);
    }

    [Fact]
    public void ActorNameSort_OrdersByDisplayName_SoAOneNameActorSortsUnderHerName()
    {
        // The service's SQL order would put "Yua" (no last name) first.
        var photos = new List<GlobalActorPhotoItem>
        {
            new(1, 101, "Yua", null, null, 1.0, DateTime.UtcNow),
            new(2, 102, "Aoi Tsukasa", null, null, 1.0, DateTime.UtcNow),
        };
        ServePhotos(photos);
        photoService.GetActorsWithPhotosAsync(Arg.Any<CancellationToken>()).Returns(new List<ActorWithPhotoCountSummary>());
        var cut = Render<ActorPhotos>();

        cut.FindAll("button").First(b => b.TextContent.Contains("Sort: Newest")).Click();
        cut.FindAll(".sort-dropdown-item").First(b => b.TextContent.Contains("Actor Name")).Click();

        cut.WaitForAssertion(() => Assert.Equal(["Aoi Tsukasa", "Yua"], cut.FindAll(".actor-photos-timeline-heading").Select(h => h.TextContent.Trim().Split('\n')[0].Trim()).ToArray()));
    }

    [Fact]
    public void ClickingPhoto_OpensLightbox_AndHandlesNextPrevClose()
    {
        var photos = new List<GlobalActorPhotoItem>
        {
            new(1, 101, "Mikami Yua", 10, "Summer Gravure", 1.5, DateTime.UtcNow.AddMinutes(-5)),
            new(2, 102, "Fukada Eimi", null, null, 1.33, DateTime.UtcNow),
        };

        ServePhotos(photos);
        photoService.GetActorsWithPhotosAsync(Arg.Any<CancellationToken>())
            .Returns(new List<ActorWithPhotoCountSummary>());

        var cut = Render<ActorPhotos>();
        Assert.Empty(cut.FindAll(".gallery-lightbox"));

        // Click first rendered tile (newest first, which is ID 2)
        cut.FindAll(".actor-photo-tile")[0].Click();

        var lightbox = cut.Find(".gallery-lightbox");
        Assert.NotNull(lightbox);
        var lightboxImg = cut.Find(".gallery-image");
        Assert.Equal("/actor-photo/2/full", lightboxImg.GetAttribute("src"));

        // Check progress bar is rendered
        var segments = cut.FindAll(".gallery-progress-segment");
        Assert.Equal(2, segments.Count);
        Assert.Contains("is-current", segments[0].GetAttribute("class"));

        // Click Next button -> wraps to ID 1
        cut.Find(".gallery-nav-next").Click();
        Assert.Equal("/actor-photo/1/full", cut.Find(".gallery-image").GetAttribute("src"));
        Assert.Contains("is-current", cut.FindAll(".gallery-progress-segment")[1].GetAttribute("class"));

        // Click first segment -> jumps back to ID 2
        cut.FindAll(".gallery-progress-segment")[0].Click();
        Assert.Equal("/actor-photo/2/full", cut.Find(".gallery-image").GetAttribute("src"));

        // Click Prev button -> wraps back to ID 1
        cut.Find(".gallery-nav-prev").Click();
        Assert.Equal("/actor-photo/1/full", cut.Find(".gallery-image").GetAttribute("src"));

        // Click Close button
        cut.Find(".gallery-close-btn").Click();
        Assert.Empty(cut.FindAll(".gallery-lightbox"));
    }

    [Fact]
    public void Lightbox_LinksActorFromTitleOnly()
    {
        var photos = new List<GlobalActorPhotoItem>
        {
            new(1, 101, "Mikami Yua", null, null, 1.5, DateTime.UtcNow)
        };

        ServePhotos(photos);
        photoService.GetActorsWithPhotosAsync(Arg.Any<CancellationToken>())
            .Returns(new List<ActorWithPhotoCountSummary>());

        var cut = Render<ActorPhotos>();
        cut.Find(".actor-photo-tile").Click();

        Assert.Equal("/actors/Mikami%20Yua", cut.Find(".gallery-actor-link").GetAttribute("href"));
        Assert.Empty(cut.FindAll(".gallery-topbar-actions a"));
        Assert.Single(cut.FindAll(".gallery-topbar-actions button.btn-outline-danger"));
        Assert.Empty(cut.FindAll(".gallery-album-badge"));
    }

    [Fact]
    public void Lightbox_LinksThePhotosAlbum()
    {
        ServePhotos([new(1, 101, "Mikami Yua", 10, "Summer Gravure", 1.5, DateTime.UtcNow)]);
        photoService.GetActorsWithPhotosAsync(Arg.Any<CancellationToken>())
            .Returns(new List<ActorWithPhotoCountSummary>());

        var cut = Render<ActorPhotos>();
        cut.Find(".actor-photo-tile").Click();

        var link = cut.Find("a.gallery-album-badge");
        Assert.Equal("Summer Gravure", link.TextContent);
        Assert.Equal("/actors/Mikami%20Yua?album=10#photos", link.GetAttribute("href"));
    }

    [Fact]
    public async Task DeleteInLightbox_CallsService_AndRemovesPhoto()
    {
        var photos = new List<GlobalActorPhotoItem>
        {
            new(1, 101, "Mikami Yua", null, null, 1.5, DateTime.UtcNow)
        };

        ServePhotos(photos);
        photoService.GetActorsWithPhotosAsync(Arg.Any<CancellationToken>())
            .Returns(new List<ActorWithPhotoCountSummary>());
        photoService.DeletePhotoAsync(101, 1, Arg.Any<CancellationToken>())
            .Returns(OperationResult.Ok());

        var cut = Render<ActorPhotos>();
        cut.Find(".actor-photo-tile").Click();

        // Click Delete inside lightbox
        var deleteBtn = cut.Find(".gallery-topbar-actions button.btn-outline-danger");
        await cut.InvokeAsync(() => deleteBtn.Click());
        await photoService.DidNotReceive().DeletePhotoAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>());
        Assert.Contains("Mikami Yua", cut.Find(".delete-confirm-message").TextContent);
        await cut.Find(".delete-confirm-confirm-btn").ClickAsync();

        await photoService.Received(1).DeletePhotoAsync(101, 1, Arg.Any<CancellationToken>());
        Assert.Empty(cut.FindAll(".gallery-lightbox"));
        Assert.Empty(cut.FindAll(".actor-photo-tile"));
    }

    [Fact]
    public void AFilterApplyingUnderTheDeleteDialog_ClosesItWithTheViewer()
    {
        ServePhotos(
        [
            new(1, 101, "Mikami Yua", null, null, 1.5, DateTime.UtcNow),
            new(2, 102, "Fukada Eimi", null, null, 1.33, DateTime.UtcNow),
        ]);
        photoService.GetActorsWithPhotosAsync(Arg.Any<CancellationToken>())
            .Returns(new List<ActorWithPhotoCountSummary>());
        var time = new FakeTimeProvider();
        Services.AddSingleton<TimeProvider>(time);
        var cut = Render<ActorPhotos>();

        cut.Find("input[type='search']").Input("Fukada");
        cut.Find(".actor-photo-tile").Click();
        cut.Find(".gallery-topbar-actions button.btn-outline-danger").Click();
        Assert.Single(cut.FindAll(".delete-confirm-backdrop"));
        time.Advance(Debouncer.DefaultDelay);

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".actor-photo-tile")));
        Assert.Empty(cut.FindAll(".gallery-lightbox"));
        Assert.Empty(cut.FindAll(".delete-confirm-backdrop"));
    }

    [Fact]
    public void OriginalToggle_IsHidden_WhenPhotoHasNoOriginal()
    {
        var photos = new List<GlobalActorPhotoItem>
        {
            new(1, 101, "Mikami Yua", null, null, 1.5, DateTime.UtcNow, HasOriginal: false)
        };
        ServePhotos(photos);
        photoService.GetActorsWithPhotosAsync(Arg.Any<CancellationToken>())
            .Returns(new List<ActorWithPhotoCountSummary>());

        var cut = Render<ActorPhotos>();
        cut.Find(".actor-photo-tile").Click();

        Assert.Single(cut.FindAll(".gallery-lightbox"));
        Assert.Empty(cut.FindAll(".gallery-original-toggle"));
    }

    [Fact]
    public void OriginalToggle_PersistsAcrossNavigation_UntilToggledOffOrClosed()
    {
        var photos = new List<GlobalActorPhotoItem>
        {
            new(1, 101, "Mikami Yua", null, null, 1.5, DateTime.UtcNow.AddMinutes(-5), HasOriginal: true),
            new(2, 102, "Fukada Eimi", null, null, 1.33, DateTime.UtcNow, HasOriginal: true),
        };
        ServePhotos(photos);
        photoService.GetActorsWithPhotosAsync(Arg.Any<CancellationToken>())
            .Returns(new List<ActorWithPhotoCountSummary>());

        var cut = Render<ActorPhotos>();
        // Newest first, so tile 0 is photo ID 2.
        cut.FindAll(".actor-photo-tile")[0].Click();
        Assert.Equal("/actor-photo/2/full", cut.Find(".gallery-image").GetAttribute("src"));

        cut.Find(".gallery-original-toggle").Click();
        Assert.Equal("/actor-photo/2/original", cut.Find(".gallery-image").GetAttribute("src"));
        Assert.Equal("true", cut.Find(".gallery-original-toggle").GetAttribute("aria-pressed"));

        // Original mode persists across navigation.
        cut.Find(".gallery-nav-next").Click();
        Assert.Equal("/actor-photo/1/original", cut.Find(".gallery-image").GetAttribute("src"));
        Assert.Equal("true", cut.Find(".gallery-original-toggle").GetAttribute("aria-pressed"));

        // Closing and reopening the lightbox resets it.
        cut.Find(".gallery-close-btn").Click();
        cut.FindAll(".actor-photo-tile")[0].Click();
        Assert.Equal("/actor-photo/2/full", cut.Find(".gallery-image").GetAttribute("src"));
        Assert.Equal("false", cut.Find(".gallery-original-toggle").GetAttribute("aria-pressed"));
    }

    [Fact]
    public void SortDropdown_ChangesSorting_AndReordersPhotos()
    {
        var now = DateTime.UtcNow;
        var photos = new List<GlobalActorPhotoItem>
        {
            new(1, 101, "Mikami Yua", null, null, 1.5, now.AddHours(-2)),
            new(2, 102, "Fukada Eimi", null, null, 1.33, now.AddHours(-1)),
            new(3, 103, "Hashimoto Arina", null, null, 1.0, now),
        };

        ServePhotos(photos);
        photoService.GetActorsWithPhotosAsync(Arg.Any<CancellationToken>())
            .Returns(new List<ActorWithPhotoCountSummary>());

        var cut = Render<ActorPhotos>();

        // Default: Newest first -> ID 3, ID 2, ID 1
        var initialTiles = cut.FindAll(".actor-photo-tile > img");
        Assert.Equal("/actor-photo/3/thumb", initialTiles[0].GetAttribute("data-src"));
        Assert.Equal("/actor-photo/2/thumb", initialTiles[1].GetAttribute("data-src"));
        Assert.Equal("/actor-photo/1/thumb", initialTiles[2].GetAttribute("data-src"));

        // Open Sort dropdown
        var sortBtn = cut.FindAll("button").First(b => b.TextContent.Contains("Sort: Newest"));
        sortBtn.Click();

        // Click "Oldest" button in menu
        var oldestBtn = cut.FindAll(".sort-dropdown-item").First(b => b.TextContent.Contains("Oldest"));
        oldestBtn.Click();

        // Check button label updated
        Assert.Contains("Sort: Oldest", cut.FindAll("button").First(b => b.TextContent.Contains("Sort:")).TextContent);

        // Tiles re-ordered to oldest first -> ID 1, ID 2, ID 3
        var oldestTiles = cut.FindAll(".actor-photo-tile > img");
        Assert.Equal("/actor-photo/1/thumb", oldestTiles[0].GetAttribute("data-src"));
        Assert.Equal("/actor-photo/2/thumb", oldestTiles[1].GetAttribute("data-src"));
        Assert.Equal("/actor-photo/3/thumb", oldestTiles[2].GetAttribute("data-src"));

        // Open Sort dropdown again
        cut.FindAll("button").First(b => b.TextContent.Contains("Sort: Oldest")).Click();

        // Click "Actor Name"
        var actorBtn = cut.FindAll(".sort-dropdown-item").First(b => b.TextContent.Contains("Actor Name"));
        actorBtn.Click();

        Assert.Contains("Sort: Actor Name", cut.FindAll("button").First(b => b.TextContent.Contains("Sort:")).TextContent);
        var actorHeadings = cut.FindAll(".actor-photos-timeline-heading");
        Assert.Equal(3, actorHeadings.Count);
        Assert.Contains("Fukada Eimi", actorHeadings[0].TextContent);
        Assert.Contains("Hashimoto Arina", actorHeadings[1].TextContent);
        Assert.Contains("Mikami Yua", actorHeadings[2].TextContent);

        // Open Sort dropdown again and click "Random"
        cut.FindAll("button").First(b => b.TextContent.Contains("Sort: Actor Name")).Click();
        var randomBtn = cut.FindAll(".sort-dropdown-item").First(b => b.TextContent.Contains("Random"));
        randomBtn.Click();

        Assert.Contains("Sort: Random", cut.FindAll("button").First(b => b.TextContent.Contains("Sort:")).TextContent);
        var randomHeading = Assert.Single(cut.FindAll(".actor-photos-timeline-heading"));
        Assert.Contains("All Photos", randomHeading.TextContent);
        Assert.Equal(3, cut.FindAll(".actor-photo-tile").Count);
    }

    [Fact]
    public void PhotoTiles_UseProximityLoading_DoesNotEagerlySetSrc()
    {
        var photos = new List<GlobalActorPhotoItem>
        {
            new(1, 101, "Mikami Yua", 10, "Summer Gravure", 1.5, DateTime.UtcNow),
            new(2, 102, "Fukada Eimi", null, null, 1.33, DateTime.UtcNow)
        };

        ServePhotos(photos);
        photoService.GetActorsWithPhotosAsync(Arg.Any<CancellationToken>())
            .Returns(new List<ActorWithPhotoCountSummary>());

        var cut = Render<ActorPhotos>();
        var tiles = cut.FindAll(".actor-photo-tile");
        Assert.Equal(2, tiles.Count);

        foreach (var tile in tiles)
        {
            var photoImg = tile.QuerySelector(".actor-photo-tile-img");
            Assert.NotNull(photoImg);
            Assert.Null(photoImg.GetAttribute("src"));
            Assert.NotNull(photoImg.GetAttribute("data-src"));
        }
    }

    [Fact]
    public void LargeCollection_GroupsLightboxPictureBarIntoSegments()
    {
        var photos = Enumerable.Range(1, 250)
            .Select(i => new GlobalActorPhotoItem(i, 101, "Mikami Yua", null, null, 1.0, DateTime.UtcNow.AddMinutes(-i)))
            .ToList();

        ServePhotos(photos);
        photoService.GetActorsWithPhotosAsync(Arg.Any<CancellationToken>())
            .Returns(new List<ActorWithPhotoCountSummary>());

        var cut = Render<ActorPhotos>();
        cut.FindAll(".actor-photo-tile")[50].Click();

        var segments = cut.FindAll(".gallery-progress-segment");
        Assert.Equal(100, segments.Count);

        // Click a segment to jump
        segments[10].Click();
        var currentImg = cut.Find(".gallery-image");
        Assert.NotNull(currentImg.GetAttribute("src"));
    }

    [Fact]
    public void LargeCollection_StartsWithItsFirstPhotos_UntilTheBrowserReportsItsLayout()
    {
        SetUpLargeCollection();
        var cut = Render<ActorPhotos>();

        Assert.Contains("250", cut.Find("h1").TextContent);
        var sections = cut.FindAll(".actor-photos-timeline-section");
        Assert.Equal([80, 40], sections.Select(s => s.QuerySelectorAll(".actor-photo-tile").Length));
        Assert.Equal("(170)", sections[1].QuerySelector(".actor-photos-timeline-count")!.TextContent);
        Assert.False(cut.Find(".actor-photos-timeline").HasAttribute("data-window-top"));
    }

    [Fact]
    public async Task ScrollingToTheEnd_RendersOnlyTheLastRows_UnderTheirHeadingWithItsFullCount()
    {
        SetUpLargeCollection(5000);
        var cut = Render<ActorPhotos>();
        await ReportLayoutAsync(cut);
        var total = TotalHeight(cut);

        await cut.InvokeAsync(() => Grid(cut).SetViewport(GetGridGeneration(cut), total - 900, 900));

        var ids = RenderedIds(cut);
        Assert.Equal(5000, ids[^1]);
        Assert.InRange(ids.Count, 20, 80);
        Assert.Equal(Enumerable.Range(ids[0], ids.Count), ids);
        Assert.Equal("(4920)", Assert.Single(cut.FindAll(".actor-photos-timeline-count")).TextContent);
        Assert.Equal(total, TotalHeight(cut));
    }

    [Fact]
    public async Task Resize_KeepsThePhotosOnScreen_AlsoWhenTheWidthGoesBackAndForth()
    {
        SetUpLargeCollection(5000);
        var cut = Render<ActorPhotos>();
        await ReportLayoutAsync(cut);
        const double start = 100000;
        await cut.InvokeAsync(() => Grid(cut).SetViewport(GetGridGeneration(cut), start, 900));

        var top = start;
        for (var i = 0; i < 3; i++)
        {
            top = await ReportLayoutAsync(cut, width: 1100, top: top);
            Assert.True(top < start);
            top = await ReportLayoutAsync(cut, width: 900, top: top);
        }

        Assert.Equal(start, top, 3);
    }

    // The page never got the answer to its first report of the new width, so it sends its old position again (#489).
    [Theory]
    [InlineData(1100)]
    [InlineData(900)] // resized back meanwhile
    public async Task Resize_ReportedAgainAfterALostAnswer_KeepsThePhotosOnScreen(double width)
    {
        SetUpLargeCollection(5000);
        const double start = 100000;
        var expected = Render<ActorPhotos>();
        await ReportLayoutAsync(expected);
        var expectedTop = await ReportLayoutAsync(expected, width, start, confirmedWidth: 900);

        var cut = Render<ActorPhotos>();
        await ReportLayoutAsync(cut);
        await ReportLayoutAsync(cut, 1100, start, confirmedWidth: 900);
        var top = await ReportLayoutAsync(cut, width, start, confirmedWidth: 900);

        Assert.Equal(expectedTop, top, 3);
        Assert.Equal(RenderedIds(expected), RenderedIds(cut));
    }

    [Fact]
    public async Task Tiles_GetTheirWidth_OnceTheLayoutIsKnown()
    {
        SetUpLargeCollection();
        var cut = Render<ActorPhotos>();
        Assert.DoesNotContain("flex-basis", cut.Find(".actor-photo-tile").GetAttribute("style"));

        await ReportLayoutAsync(cut);

        Assert.Contains("flex-basis: calc(25% - 3.05px);", cut.Find(".actor-photo-tile").GetAttribute("style"));
    }

    [Theory]
    [InlineData(0, 220)]
    [InlineData(double.NaN, 220)]
    [InlineData(900, 0)]
    [InlineData(900, double.NaN)]
    public async Task UnusableLayout_IsIgnored(double width, double tileHeight)
    {
        SetUpLargeCollection();
        var cut = Render<ActorPhotos>();

        await cut.InvokeAsync(() => Grid(cut).OnLayoutMetricsChanged(width, 40, 32, tileHeight, 0, 900, null));

        Assert.Equal(120, cut.FindAll(".actor-photo-tile").Count);
    }

    [Fact]
    public void Lightbox_NavigatesBeyondRenderedBatch_AndWrapsAcrossFullCollection()
    {
        SetUpLargeCollection();
        var cut = Render<ActorPhotos>();
        cut.FindAll(".actor-photo-tile")[119].Click();

        cut.Find(".gallery-nav-next").Click();
        Assert.Equal("/actor-photo/121/full", cut.Find(".gallery-image").GetAttribute("src"));
        Assert.Equal("121 / 250", cut.Find(".gallery-index").TextContent);
        Assert.Equal(120, cut.FindAll(".actor-photo-tile").Count);

        cut.FindAll(".gallery-progress-segment")[0].Click();
        cut.Find(".gallery-nav-prev").Click();
        Assert.Equal("/actor-photo/250/full", cut.Find(".gallery-image").GetAttribute("src"));
        cut.Find(".gallery-nav-next").Click();
        Assert.Equal("/actor-photo/1/full", cut.Find(".gallery-image").GetAttribute("src"));
    }

    [Fact]
    public async Task Search_FindsUnrenderedPhotos_AndResetStartsAtTheTop()
    {
        SetUpLargeCollection();
        var cut = Render<ActorPhotos>();
        await ReportLayoutAsync(cut);
        await cut.InvokeAsync(() => Grid(cut).SetViewport(GetGridGeneration(cut), TotalHeight(cut), 900));
        Assert.DoesNotContain(1, RenderedIds(cut));

        cut.Find("input[type='search']").Input("Hidden Album");
        cut.WaitForAssertion(() => Assert.Equal([250], RenderedIds(cut)));

        cut.Find("input[type='search']").Input("No matching album");
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".actor-photo-tile")));
        cut.Find("button.btn-link").Click();
        cut.WaitForAssertion(() => Assert.Equal(1, RenderedIds(cut)[0]));
    }

    [Fact]
    public async Task Sort_StartsAtTheTop_AndIgnoresAViewportOfThePreviousList()
    {
        SetUpLargeCollection();
        var cut = Render<ActorPhotos>();
        await ReportLayoutAsync(cut);
        var previous = GetGridGeneration(cut);

        cut.FindAll("button").First(button => button.TextContent.Contains("Sort: Newest")).Click();
        cut.FindAll(".sort-dropdown-item").First(button => button.TextContent.Contains("Oldest")).Click();
        Assert.Equal(250, RenderedIds(cut)[0]);

        await cut.InvokeAsync(() => Grid(cut).SetViewport(previous, TotalHeight(cut), 900));
        Assert.Equal(250, RenderedIds(cut)[0]);
        await cut.InvokeAsync(() => Grid(cut).SetViewport(GetGridGeneration(cut), TotalHeight(cut), 900));
        Assert.Equal(1, RenderedIds(cut)[^1]);
    }

    [Fact]
    public async Task DeleteWhileScrolledDown_RefreshesGroupsAndLightbox_AndKeepsThePosition()
    {
        SetUpLargeCollection();
        photoService.DeletePhotoAsync(101, 250, Arg.Any<CancellationToken>())
            .Returns(OperationResult.Ok());
        var cut = Render<ActorPhotos>();
        await ReportLayoutAsync(cut);
        await cut.InvokeAsync(() => Grid(cut).SetViewport(GetGridGeneration(cut), TotalHeight(cut) - 900, 900));
        cut.FindAll(".actor-photo-tile")[^1].Click();

        await cut.InvokeAsync(() => cut.Find(".gallery-topbar-actions button.btn-outline-danger").Click());
        await cut.Find(".delete-confirm-confirm-btn").ClickAsync();

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("249", cut.Find("h1").TextContent);
            Assert.Equal(249, RenderedIds(cut)[^1]);
            Assert.DoesNotContain(1, RenderedIds(cut));
            Assert.Equal("(169)", cut.FindAll(".actor-photos-timeline-count")[^1].TextContent);
            Assert.Equal("/actor-photo/249/full", cut.Find(".gallery-image").GetAttribute("src"));
            Assert.Equal("249 / 249", cut.Find(".gallery-index").TextContent);
        });
    }

    [Fact]
    public void SizeOption_ChangesTimelineDensityClass()
    {
        SetUpLargeCollection();
        var cut = Render<ActorPhotos>();
        Assert.Contains("density-medium", cut.Find(".actor-photos-timeline").ClassList);

        cut.FindAll("button").First(b => b.TextContent.Contains("Size: Medium")).Click();
        cut.FindAll(".sort-dropdown-item").First(b => b.TextContent.Trim().StartsWith("Large")).Click();

        Assert.Contains("density-large", cut.Find(".actor-photos-timeline").ClassList);
    }

    private void SetUpLargeCollection(int count = 250)
    {
        var september = new DateTime(2026, 9, 15, 12, 0, 0, DateTimeKind.Utc);
        var photos = Enumerable.Range(1, count)
            .Select(i => new GlobalActorPhotoItem(i, 101, "Mikami Yua", i == 250 ? 10 : null,
                i == 250 ? "Hidden Album" : null, 1.0,
                (i <= 80 ? september : september.AddMonths(-1)).AddMinutes(-i)))
            .ToList();
        ServePhotos(photos);
        photoService.GetActorsWithPhotosAsync(Arg.Any<CancellationToken>())
            .Returns(new List<ActorWithPhotoCountSummary>());
    }

    private static ActorPhotoGrid Grid(IRenderedComponent<ActorPhotos> cut) => cut.FindComponent<ActorPhotoGrid>().Instance;

    private static Task<double> ReportLayoutAsync(IRenderedComponent<ActorPhotos> cut, double width = 900, double top = 0, double? confirmedWidth = null) =>
        cut.InvokeAsync(() => Grid(cut).OnLayoutMetricsChanged(width, 40, 32, JustifiedGridLayout.DefaultTileHeight, top, 900,
            confirmedWidth is { } confirmed ? [confirmed, 40, 32, JustifiedGridLayout.DefaultTileHeight] : null));

    private static double TotalHeight(IRenderedComponent<ActorPhotos> cut) =>
        double.Parse(cut.Find(".actor-photos-timeline").GetAttribute("data-total-height")!, System.Globalization.CultureInfo.InvariantCulture);

    private static List<int> RenderedIds(IRenderedComponent<ActorPhotos> cut) =>
        [.. cut.FindAll(".actor-photo-tile-img").Select(i => int.Parse(i.GetAttribute("data-src")!.Split('/')[2], System.Globalization.CultureInfo.InvariantCulture))];

    private static int GetGridGeneration(IRenderedComponent<ActorPhotos> cut) =>
        int.Parse(cut.Find(".actor-photos-timeline").GetAttribute("data-generation")!, System.Globalization.CultureInfo.InvariantCulture);

    [Fact]
    public async Task LeavingWhileTheHoverScriptLoads_DoesNotCallTheReleasedGridModule()
    {
        var js = new HeldJsRuntime("AnimatedPhotoOverlay.razor.js");
        Services.AddSingleton<IJSRuntime>(js);
        var still = new GlobalActorPhotoItem(1, 101, "Mikami Yua", null, null, 1.0, DateTime.UtcNow);
        photoService.GetActorsWithPhotosAsync(Arg.Any<CancellationToken>()).Returns([new ActorWithPhotoCountSummary(101, "Mikami Yua", 1)]);
        ServePhotos([still]);
        var cut = Render<ActorPhotos>();
        cut.WaitForAssertion(() => Assert.Contains("init", js.Calls));
        ServePhotos([still with { Id = 2, IsFavorite = true, MediaKind = ActorPhotoMediaKind.Video }]);
        cut.FindAll("button").Single(b => b.TextContent.Trim().StartsWith("Filter", StringComparison.Ordinal)).Click();
        cut.FindComponents<DropdownToggleItem>().Single(i => i.Instance.Label == "Favorites only").Find("button").Click();
        cut.WaitForAssertion(() => Assert.Contains(js.Calls, c => c.EndsWith("AnimatedPhotoOverlay.razor.js", StringComparison.Ordinal)));

        await cut.InvokeAsync(() => Grid(cut).DisposeAsync().AsTask());
        await cut.InvokeAsync(js.Answer);

        Assert.False(Renderer.UnhandledException.IsCompleted);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ADeleteThatFails_SaysWhy_InTheViewerToo_AndKeepsThePhoto(bool throws)
    {
        ServePhotos([new(1, 101, "Mikami Yua", null, null, 1.5, DateTime.UtcNow)]);
        photoService.GetActorsWithPhotosAsync(Arg.Any<CancellationToken>()).Returns(new List<ActorWithPhotoCountSummary>());
        photoService.DeletePhotoAsync(101, 1, Arg.Any<CancellationToken>())
            .Returns(_ => throws ? throw new InvalidOperationException("database is locked") : OperationResult.Fail("Photo not found."));
        var cut = Render<ActorPhotos>();
        cut.Find(".actor-photo-tile").Click();
        cut.Find(".gallery-topbar-actions button.btn-outline-danger").Click();

        await cut.Find(".delete-confirm-confirm-btn").ClickAsync();

        var expected = throws ? "Could not delete the photo: database is locked" : "Photo not found.";
        Assert.Equal(expected, cut.Find(".gallery-topbar-actions [role=alert]").TextContent);
        Assert.Equal(expected, cut.Find(".action-error-notice span").TextContent);
        Assert.Empty(cut.FindAll(".delete-confirm-backdrop"));
        Assert.False(cut.Find(".gallery-topbar-actions button.btn-outline-danger").HasAttribute("disabled"));
        Assert.Single(cut.FindAll(".actor-photo-tile"));
    }

    [Fact]
    public async Task ADeleteWhoseReloadFails_SaysThatThePhotoIsGone()
    {
        ServePhotos([new(1, 101, "Mikami Yua", null, null, 1.5, DateTime.UtcNow)]);
        photoService.GetActorsWithPhotosAsync(Arg.Any<CancellationToken>())
            .Returns(_ => new List<ActorWithPhotoCountSummary>(), _ => throw new InvalidOperationException("database is locked"));
        photoService.DeletePhotoAsync(101, 1, Arg.Any<CancellationToken>()).Returns(OperationResult.Ok());
        var cut = Render<ActorPhotos>();
        cut.Find(".actor-photo-tile").Click();
        cut.Find(".gallery-topbar-actions button.btn-outline-danger").Click();

        await cut.Find(".delete-confirm-confirm-btn").ClickAsync();

        Assert.Equal("The photo was deleted, but the list of actors could not be reloaded: database is locked", cut.Find(".action-error-notice span").TextContent);
        Assert.Empty(cut.FindAll(".actor-photo-tile"));
    }

    [Fact]
    public async Task AFilterThatFails_SaysWhy()
    {
        ServePhotos([new(1, 101, "Mikami Yua", null, null, 1.5, DateTime.UtcNow)]);
        photoService.GetActorsWithPhotosAsync(Arg.Any<CancellationToken>()).Returns(new List<ActorWithPhotoCountSummary>());
        var cut = Render<ActorPhotos>();
        photoService.GetGlobalPhotosAsync(Arg.Any<GlobalPhotoFilter>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<IReadOnlyList<GlobalActorPhotoItem>>(new InvalidOperationException("database is locked")));

        cut.FindAll("button").First(b => b.TextContent.Contains("Filter", StringComparison.Ordinal)).Click();
        await cut.FindAll("button").First(b => b.TextContent.Trim() == "Favorites only").ClickAsync();

        Assert.Equal("Could not load the photos: database is locked", cut.Find(".action-error-notice span").TextContent);
    }

    [Fact]
    public async Task AnOvertakenFilterThatFailsLate_ShowsNothing()
    {
        ServePhotos([new(1, 101, "Mikami Yua", null, null, 1.5, DateTime.UtcNow)]);
        photoService.GetActorsWithPhotosAsync(Arg.Any<CancellationToken>()).Returns(new List<ActorWithPhotoCountSummary>());
        var cut = Render<ActorPhotos>();
        var first = new TaskCompletionSource<IReadOnlyList<GlobalActorPhotoItem>>();
        IReadOnlyList<GlobalActorPhotoItem> found = [new(1, 101, "Mikami Yua", null, null, 1.5, DateTime.UtcNow)];
        photoService.GetGlobalPhotosAsync(Arg.Any<GlobalPhotoFilter>(), Arg.Any<CancellationToken>()).Returns(first.Task, Task.FromResult(found));
        void ToggleFavorites()
        {
            cut.FindAll("button").First(b => b.TextContent.Contains("Filter", StringComparison.Ordinal)).Click();
            cut.FindAll("button").First(b => b.TextContent.Contains("Favorites only", StringComparison.Ordinal)).Click();
        }
        ToggleFavorites();
        ToggleFavorites();

        await cut.InvokeAsync(() => first.SetException(new InvalidOperationException("database is locked")));

        Assert.Empty(cut.FindAll(".action-error-notice"));
        Assert.Single(cut.FindAll(".actor-photo-tile"));
        Assert.False(Renderer.UnhandledException.IsCompleted);
    }

    [Fact]
    public void TheHandedOverPhotos_AreShownWhileTheListLoads_WithTheirFullCounts()
    {
        var photos = Enumerable.Range(1, 300)
            .Select(id => new GlobalActorPhotoItem(id, 1, "Actor", null, null, 1, new DateTime(2026, 12, 1).AddMinutes(-id))).ToList();
        Interactive = false;
        photoService.GetActorsWithPhotosAsync(Arg.Any<CancellationToken>()).Returns(new List<ActorWithPhotoCountSummary>());
        ServePhotos(photos);
        var handedOver = Render<ActorPhotos>().Instance.PrerenderedFirstScreen;
        Assert.NotNull(handedOver);

        SetRendererInfo(new Microsoft.AspNetCore.Components.RendererInfo("Server", true)); // Interactive is only read by the first render.
        var pending = new TaskCompletionSource<IReadOnlyList<ActorWithPhotoCountSummary>>();
        photoService.GetActorsWithPhotosAsync(Arg.Any<CancellationToken>()).Returns(pending.Task);
        ComponentFactories.Add(() => new ActorPhotos { PrerenderedFirstScreen = handedOver });
        var cut = Render<ActorPhotos>();

        Assert.Equal("Photos (300)", cut.Find("h1").TextContent.Trim());
        Assert.Equal("(300)", cut.Find(".actor-photos-timeline-count").TextContent);
        Assert.Equal(120, cut.FindAll(".actor-photo-tile").Count);
        cut.Find(".actor-photo-tile").Click();
        Assert.EndsWith("/ 120", cut.Find(".gallery-index").TextContent.Trim());

        pending.SetResult(new List<ActorWithPhotoCountSummary>());

        cut.WaitForAssertion(() => Assert.EndsWith("/ 300", cut.Find(".gallery-index").TextContent.Trim()));
    }

    // The delete drops the query for the rest of the list, so it has to be asked for again.
    [Fact]
    public async Task ADeleteWhileTheListLoads_StillLoadsTheWholeList()
    {
        var photos = Enumerable.Range(1, 300)
            .Select(id => new GlobalActorPhotoItem(id, 1, "Actor", null, null, 1, new DateTime(2026, 12, 1).AddMinutes(-id))).ToList();
        var loading = new TaskCompletionSource<IReadOnlyList<GlobalActorPhotoItem>>();
        photoService.GetActorsWithPhotosAsync(Arg.Any<CancellationToken>()).Returns(new List<ActorWithPhotoCountSummary>());
        photoService.GetGlobalPhotosAsync(Arg.Any<GlobalPhotoFilter>(), Arg.Any<CancellationToken>())
            .Returns(loading.Task, Task.FromResult<IReadOnlyList<GlobalActorPhotoItem>>([.. photos.Where(p => p.Id != 4)]));
        photoService.DeletePhotoAsync(1, 4, Arg.Any<CancellationToken>()).Returns(OperationResult.Ok());
        var first = CompressedJson.ToHandoverBytes(new ActorPhotos.ActorPhotosFirstScreen([.. photos.Take(120)], [300], 300));
        ComponentFactories.Add(() => new ActorPhotos { PrerenderedFirstScreen = first });
        var cut = Render<ActorPhotos>();

        cut.FindAll(".actor-photo-tile")[3].Click();
        cut.Find(".gallery-topbar-actions button.btn-outline-danger").Click();
        await cut.Find(".delete-confirm-confirm-btn").ClickAsync();
        loading.SetResult(photos);

        cut.WaitForAssertion(() => Assert.Equal("4 / 299", cut.Find(".gallery-index").TextContent.Trim()));
        Assert.Equal("Photos (299)", cut.Find("h1").TextContent.Trim());
        Assert.Equal("(299)", cut.Find(".actor-photos-timeline-count").TextContent);
    }
}

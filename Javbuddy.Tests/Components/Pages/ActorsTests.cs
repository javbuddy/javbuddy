using Bunit;
using Javbuddy.Components.Pages;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Common;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Tests.TestSupport;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace Javbuddy.Tests.Components.Pages;

public class ActorsTests : InteractiveBunitContext
{
    private readonly IActorService actorService = Substitute.For<IActorService>();

    public ActorsTests()
    {
        Services.AddSingleton(TimeProvider.System);
        Services.AddSingleton(actorService);
        // VirtualizedGrid imports its JS module on first render; nothing here exercises it.
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    private void ServeCards(IReadOnlyList<ActorCardModel> cards) => LegacyActorList.Serve(actorService, cards);

    [Fact]
    public void ListIsPagedByTheService_OnlyTheFirstWindowIsRequestedAndRendered()
    {
        var cards = Enumerable.Range(1, 200).Select(i => new ActorCardModel(i, $"Actor {i:000}", 1, false)).ToList();
        ServeCards(cards);

        var cut = Render<Actors>();

        Assert.Equal(60, cut.FindAll(".actor-card").Count);
        Assert.Equal("200", cut.Find(".virtualized-grid-spacer").GetAttribute("data-total-count"));
        actorService.Received().GetActorListPageAsync(Arg.Any<ActorListQuery>(), Arg.Is(0), Arg.Is(60), Arg.Any<CancellationToken>());
        actorService.DidNotReceive().GetActorCardsAsync(Arg.Any<CancellationToken>());
        actorService.DidNotReceive().GetActorListPageAsync(Arg.Any<ActorListQuery>(), Arg.Any<int>(), Arg.Is<int>(take => take > 60), Arg.Any<CancellationToken>());
    }

    [Fact]
    public void TheNameFilter_HasAnAccessibleName()
    {
        ServeCards([new(1, "Aoi", 1, true)]);

        var cut = Render<Actors>();

        Assert.Equal("Filter by name", cut.Find("input[type='search']").GetAttribute("aria-label"));
    }

    [Fact]
    public void FilterChange_AsksTheServiceForTheFilteredPage()
    {
        ServeCards(
        [
            new(1, "Aoi", 1, true, IsFavorite: true),
            new(2, "Mana", 5, true),
            new(3, "Yui", 2, true),
        ]);
        var cut = Render<Actors>();

        cut.Find("input[type='search']").Input("an");
        cut.WaitForAssertion(() => Assert.Equal(["Mana"], cut.FindAll(".actor-card .actor-name").Select(n => n.TextContent.Trim())));

        actorService.Received().GetActorListPageAsync(Arg.Is<ActorListQuery>(q => q.Text == "an"), Arg.Is(0), Arg.Any<int>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public void ALinkedFilter_IsTheOnlyOne_AndLeavesTheAddress()
    {
        ServeCards(
        [
            new(1, "Aoi", 1, true, HeightCm: 152, CupSize: "H"),
            new(2, "Mana", 5, true, HeightCm: 160, CupSize: "H"),
            new(3, "Yui", 2, true, HeightCm: 152, CupSize: "A"),
        ]);
        var navigation = Services.GetRequiredService<NavigationManager>();
        navigation.NavigateTo(Actors.FilteredAddress(["H", "I"], 150, 154));

        var cut = Render<Actors>();

        cut.WaitForAssertion(() => Assert.Equal(["Aoi"], cut.FindAll(".actor-card .actor-name").Select(n => n.TextContent.Trim())));
        cut.WaitForAssertion(() => Assert.Equal(["cup=H", "heightMin=150", "heightMax=154"],
            JSInterop.Invocations["lsAddress.removeQueryParameter"].Select(i => $"{i.Arguments[0]}={i.Arguments[1]}")));
        Assert.Equal(["Aoi"], cut.FindAll(".actor-card .actor-name").Select(n => n.TextContent.Trim()));
    }

    [Fact]
    public void ALinkedFilter_LeavesNoRememberedTextInTheSearchBox()
    {
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers.Cookie = "javbuddy-actors-view=" + Uri.EscapeDataString("""{"TextFilter":"Mana"}""");
        var httpContextAccessor = Substitute.For<IHttpContextAccessor>();
        httpContextAccessor.HttpContext.Returns(httpContext);
        Services.AddSingleton(httpContextAccessor);
        ServeCards([new(1, "Aoi", 1, true, HeightCm: 152, CupSize: "H")]);
        static string? SearchBoxText(IRenderedComponent<Actors> page) => page.Find("input[type='search']").GetAttribute("value");

        Assert.Equal("Mana", SearchBoxText(Render<Actors>()));

        Services.GetRequiredService<NavigationManager>().NavigateTo(Actors.FilteredAddress(["H"], null, null));

        Assert.True(string.IsNullOrEmpty(SearchBoxText(Render<Actors>())));
    }

    [Fact]
    public void EmptyLibrary_ShowsNoActorsMessage()
    {
        ServeCards(new List<ActorCardModel>());

        var cut = Render<Actors>();

        Assert.Contains("No actors yet", cut.Markup);
        Assert.Empty(cut.FindAll(".actor-card"));
    }

    [Fact]
    public void OnlyUnidentifiedPerformers_AreHidden_WithAHintToShowThem_AndTheFilterMenuStillThere()
    {
        ServeCards(new List<ActorCardModel> { new(5, "Redhead (ABC-123)", 1, false, IsPlaceholder: true) });

        var cut = Render<Actors>();

        Assert.Empty(cut.FindAll(".actor-card"));
        Assert.Contains("unidentified performers on your movies are hidden", cut.Markup);
        Assert.NotEmpty(cut.FindAll(".sort-dropdown-wrapper"));
    }

    [Fact]
    public void ActorsPresent_RendersActorCards_WithPhotosAndInitials()
    {
        var items = new List<ActorCardModel>
        {
            new(1, "Mikami Yua", 5, true, ImageVersion: 123456789, ImageCount: 2),
            new(2, "Remu", 0, false),
        };

        ServeCards(items);

        var cut = Render<Actors>();

        var cards = cut.FindAll(".actor-card");
        Assert.Equal(2, cards.Count);

        // First card has photo avatar
        var img = cards[0].QuerySelector(".actor-avatar-photo img");
        Assert.NotNull(img);
        Assert.Equal("/actor-image/1/thumb?v=123456789", img.GetAttribute("src"));
        Assert.Equal("lazy", img.GetAttribute("loading"));
        Assert.Equal("async", img.GetAttribute("decoding"));
        Assert.Contains("actor-avatar-img", img.GetAttribute("class"));
        Assert.Contains("Mikami Yua", cards[0].TextContent);
        Assert.Contains("0 owned · 5 wanted", cards[0].TextContent);
        Assert.Contains("2 images", cards[0].TextContent);

        // Second card has initials avatar
        Assert.Null(cards[1].QuerySelector(".actor-avatar-photo img"));
        Assert.Equal("R", cards[1].QuerySelector(".actor-avatar")?.TextContent.Trim());
        Assert.Contains("Remu", cards[1].TextContent);
        Assert.Contains("No movies", cards[1].TextContent);
        Assert.DoesNotContain("image", cards[1].TextContent);
    }

    [Fact]
    public void ActorsPresent_RendersFavoriteButtons_WithCorrectActiveStates()
    {
        var items = new List<ActorCardModel>
        {
            new(1, "Mikami Yua", 5, true, IsFavorite: true),
            new(2, "Remu", 0, false, IsFavorite: false),
        };

        ServeCards(items);

        var cut = Render<Actors>();

        var favButtons = cut.FindAll(".actor-card-favorite");
        Assert.Equal(2, favButtons.Count);
        Assert.Contains("active", favButtons[0].ClassList);
        Assert.DoesNotContain("active", favButtons[1].ClassList);
    }

    private static void EnsureFilterDropdownOpen(IRenderedComponent<Actors> cut)
    {
        if (cut.FindAll(".sort-dropdown-menu").Count == 0)
        {
            var filterBtn = cut.FindAll(".sort-dropdown-wrapper button")
                .First(b => b.TextContent.Trim().StartsWith("Filter"));
            filterBtn.Click();
        }
    }

    private static void ToggleFilter(IRenderedComponent<Actors> cut, string optionLabel)
    {
        EnsureFilterDropdownOpen(cut);
        cut.FindAll(".sort-dropdown-item").First(b => b.TextContent.Contains(optionLabel)).Click();
    }

    [Fact]
    public void FavoritesOnlyFilter_TogglesFiltering_AndShowsEmptyMessageWhenNone()
    {
        var items = new List<ActorCardModel>
        {
            new(1, "Mikami Yua", 5, true, IsFavorite: true),
            new(2, "Remu", 0, false, IsFavorite: false),
        };

        ServeCards(items);

        var cut = Render<Actors>();

        Assert.Equal(2, cut.FindAll(".actor-card").Count);

        // Toggle "Favorites only" inside filter dropdown
        ToggleFilter(cut, "Favorites only");

        // Only favorite actor is shown
        var cards = cut.FindAll(".actor-card");
        Assert.Single(cards);
        Assert.Contains("Mikami Yua", cards[0].TextContent);

        // Toggle back off
        ToggleFilter(cut, "Favorites only");
        Assert.Equal(2, cut.FindAll(".actor-card").Count);
    }

    [Fact]
    public void FavoritesOnlyFilter_WhenNoFavorites_DisplaysEmptyFavoritesMessage()
    {
        var items = new List<ActorCardModel>
        {
            new(1, "Remu", 0, false, IsFavorite: false),
        };

        ServeCards(items);

        var cut = Render<Actors>();
        ToggleFilter(cut, "Favorites only");

        Assert.Empty(cut.FindAll(".actor-card"));
        Assert.Contains("No favorite actors yet", cut.Markup);
    }

    [Fact]
    public void JellyfinFilter_WhenJellyfinEnabled_FiltersByJellyfinLinked()
    {
        actorService.IsJellyfinEnabledAsync(Arg.Any<CancellationToken>())
            .Returns(true);

        var items = new List<ActorCardModel>
        {
            new(1, "Mikami Yua", 5, true, HasJellyfin: true),
            new(2, "Remu", 0, false, HasJellyfin: false),
        };

        ServeCards(items);

        var cut = Render<Actors>();

        Assert.Equal(2, cut.FindAll(".actor-card").Count);

        // Toggle "Linked to Jellyfin" inside filter dropdown
        ToggleFilter(cut, "Linked to Jellyfin");

        // Only linked actor is shown
        var cards = cut.FindAll(".actor-card");
        Assert.Single(cards);
        Assert.Contains("Mikami Yua", cards[0].TextContent);

        // Toggle back off
        ToggleFilter(cut, "Linked to Jellyfin");
        Assert.Equal(2, cut.FindAll(".actor-card").Count);
    }

    [Fact]
    public void JellyfinFilter_WhenJellyfinDisabled_OptionNotPresent()
    {
        actorService.IsJellyfinEnabledAsync(Arg.Any<CancellationToken>())
            .Returns(false);

        ServeCards(new List<ActorCardModel> { new(1, "Mikami Yua", 5, true) });

        var cut = Render<Actors>();

        EnsureFilterDropdownOpen(cut);
        Assert.DoesNotContain(cut.FindAll(".sort-dropdown-item"), b => b.TextContent.Contains("Linked to Jellyfin"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void JellyfinPillAndSavedJellyfinFilter_OnlyApplyWhileJellyfinIsEnabled(bool enabled)
    {
        actorService.IsJellyfinEnabledAsync(Arg.Any<CancellationToken>()).Returns(enabled);
        var httpContextAccessor = Substitute.For<IHttpContextAccessor>();
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers.Cookie = "javbuddy-actors-view=" + Uri.EscapeDataString("""{"JellyfinLinkedOnly":true}""");
        httpContextAccessor.HttpContext.Returns(httpContext);
        Services.AddSingleton(httpContextAccessor);
        ServeCards([new(1, "Mikami Yua", 5, true, HasJellyfin: true), new(2, "Remu", 1, true)]);

        var cut = Render<Actors>();

        Assert.Equal(enabled ? 1 : 2, cut.FindAll(".actor-card").Count);
        Assert.Equal(enabled ? 1 : 0, cut.FindAll(".actor-pill-jellyfin").Count);
    }

    [Fact]
    public void FavoritesFirstSort_OrdersFavoritesBeforeNonFavorites()
    {
        var items = new List<ActorCardModel>
        {
            new(1, "Aoi Sora", 2, false, IsFavorite: false),
            new(2, "Mikami Yua", 5, true, IsFavorite: true),
            new(3, "Remu", 0, false, IsFavorite: false),
        };

        ServeCards(items);

        var cut = Render<Actors>();

        // Default order: Name A-Z (Aoi Sora, Mikami Yua, Remu)
        var cardsDefault = cut.FindAll(".actor-card .actor-name");
        Assert.Equal("Aoi Sora", cardsDefault[0].TextContent.Trim());
        Assert.Equal("Mikami Yua", cardsDefault[1].TextContent.Trim());
        Assert.Equal("Remu", cardsDefault[2].TextContent.Trim());

        // Open sort dropdown and click "Favorites"
        var sortDropdownBtn = cut.FindAll(".sort-dropdown-wrapper button")
            .First(b => b.TextContent.Trim().StartsWith("Sort:"));
        sortDropdownBtn.Click();

        var sortItems = cut.FindAll(".sort-dropdown-item");
        var favSortBtn = sortItems.Single(b => b.TextContent.Contains("Favorites"));
        favSortBtn.Click();

        // Mikami Yua (favorite) should come first, followed by Aoi Sora, then Remu
        var cardsSorted = cut.FindAll(".actor-card .actor-name");
        Assert.Equal("Mikami Yua", cardsSorted[0].TextContent.Trim());
        Assert.Equal("Aoi Sora", cardsSorted[1].TextContent.Trim());
        Assert.Equal("Remu", cardsSorted[2].TextContent.Trim());

        // Click "Favorites" again -> toggles to non-favorites first
        sortDropdownBtn.Click();
        sortItems = cut.FindAll(".sort-dropdown-item");
        sortItems.Single(b => b.TextContent.Contains("Favorites")).Click();

        var cardsReversed = cut.FindAll(".actor-card .actor-name");
        Assert.Equal("Aoi Sora", cardsReversed[0].TextContent.Trim());
        Assert.Equal("Remu", cardsReversed[1].TextContent.Trim());
        Assert.Equal("Mikami Yua", cardsReversed[2].TextContent.Trim());
    }

    [Fact]
    public void QuickToggleFavorite_CallsService_AndUpdatesCardState_WithoutNavigating()
    {
        var items = new List<ActorCardModel>
        {
            new(1, "Mikami Yua", 5, true, IsFavorite: false),
        };

        ServeCards(items);
        actorService.SetFavoriteAsync(1, true, Arg.Any<CancellationToken>())
            .Returns(OperationResult.Ok());

        var cut = Render<Actors>();
        var nav = Services.GetRequiredService<Microsoft.AspNetCore.Components.NavigationManager>();
        var initialUri = nav.Uri;

        var favBtn = cut.Find(".actor-card-favorite");
        Assert.DoesNotContain("active", favBtn.ClassList);

        favBtn.Click();

        actorService.Received(1).SetFavoriteAsync(1, true, Arg.Any<CancellationToken>());
        Assert.Contains("active", cut.Find(".actor-card-favorite").ClassList);
        Assert.Equal(initialUri, nav.Uri);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFavoriteBeingSaved_IgnoresFurtherClicks_AndOneThatFails_SaysWhy(bool table)
    {
        ServeCards([new(1, "Mikami Yua", 5, true, IsFavorite: true), new(2, "Hatano Yui", 5, true)]);
        var saving = new TaskCompletionSource<OperationResult>();
        actorService.SetFavoriteAsync(1, false, Arg.Any<CancellationToken>()).Returns(saving.Task);
        var cut = Render<Actors>();
        if (table) cut.FindAll("button").First(b => b.TextContent.Trim() == "Table").Click();
        var heart = table ? ".actor-row-favorite" : ".actor-card-favorite";
        AngleSharp.Dom.IElement Heart(string name) => cut.FindAll(heart).Single(button => button.GetAttribute("aria-label")!.Contains(name));

        var first = Heart("Mikami Yua").ClickAsync();
        cut.WaitForAssertion(() => Assert.True(Heart("Mikami Yua").HasAttribute("disabled")));
        Assert.False(Heart("Hatano Yui").HasAttribute("disabled"));
        await Heart("Mikami Yua").ClickAsync();
        saving.SetResult(OperationResult.Fail("Actor not found."));
        await first;

        await actorService.ReceivedWithAnyArgs(1).SetFavoriteAsync(default, default);
        Assert.Contains("Actor not found.", cut.Markup);
        Assert.Contains("active", Heart("Mikami Yua").ClassList);
        Assert.False(Heart("Mikami Yua").HasAttribute("disabled"));
    }

    [Fact]
    public void SearchInput_FiltersCardsByNameAndAliases_AndShowsEmptyMessageWhenNoMatch()
    {
        var items = new List<ActorCardModel>
        {
            new(1, "Mikami Yua", 5, true, JapaneseNameKanji: "三上悠亜", Aliases: new[] { "Momona Kito" }),
            new(2, "Remu", 2, false),
            new(3, "Aoi Sora", 3, true),
        };

        ServeCards(items);

        var cut = Render<Actors>();

        // The text filter is debounced, so the grid only updates once the debounce
        // delay elapses after each keystroke.

        // Filter by partial display name
        cut.TypeInto("input[type='search']", "rem");
        cut.WaitForAssertion(() =>
        {
            var cards = cut.FindAll(".actor-card .actor-name");
            Assert.Single(cards);
            Assert.Equal("Remu", cards[0].TextContent.Trim());
        });

        // Filter by Japanese kanji
        cut.TypeInto("input[type='search']", "三上");
        cut.WaitForAssertion(() =>
        {
            var cards = cut.FindAll(".actor-card .actor-name");
            Assert.Single(cards);
            Assert.Equal("Mikami Yua", cards[0].TextContent.Trim());
        });

        // Filter by alias
        cut.TypeInto("input[type='search']", "Momona");
        cut.WaitForAssertion(() =>
        {
            var cards = cut.FindAll(".actor-card .actor-name");
            Assert.Single(cards);
            Assert.Equal("Mikami Yua", cards[0].TextContent.Trim());
        });

        // No match
        cut.TypeInto("input[type='search']", "Nonexistent");
        cut.WaitForAssertion(() =>
        {
            Assert.Empty(cut.FindAll(".actor-card"));
            Assert.Contains("No actors match the selected filters.", cut.Markup);
        });

        cut.FindAll("button").Single(b => b.TextContent == "Reset filters").Click();
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".actor-card")));
    }

    [Theory]
    [InlineData("Has Movies", "No Movies")]
    [InlineData("Has Photo", "Missing Photo")]
    public void PresenceFilter_CyclesBetweenActorsWithAndWithout(string withLabel, string withoutLabel)
    {
        var items = new List<ActorCardModel>
        {
            new(1, "Mikami Yua", 5, true),
            new(2, "Remu", 0, false),
        };

        ServeCards(items);

        var cut = Render<Actors>();

        // Click 1: all -> with (Mikami Yua only)
        ToggleFilter(cut, withLabel);

        var cards = cut.FindAll(".actor-card .actor-name");
        Assert.Single(cards);
        Assert.Equal("Mikami Yua", cards[0].TextContent.Trim());

        // Click 2: with -> without (Remu only)
        ToggleFilter(cut, withLabel);

        cards = cut.FindAll(".actor-card .actor-name");
        Assert.Single(cards);
        Assert.Equal("Remu", cards[0].TextContent.Trim());

        // Click 3: without -> all
        ToggleFilter(cut, withoutLabel);

        Assert.Equal(2, cut.FindAll(".actor-card").Count);
    }

    [Fact]
    public void ImageFilter_CyclesBetweenActorsWithAndWithoutGalleryImages()
    {
        var items = new List<ActorCardModel>
        {
            new(1, "Mikami Yua", 5, true, ImageCount: 3),
            new(2, "Remu", 0, false),
        };

        ServeCards(items);

        var cut = Render<Actors>();

        ToggleFilter(cut, "Has Images");

        var cards = cut.FindAll(".actor-card .actor-name");
        Assert.Single(cards);
        Assert.Equal("Mikami Yua", cards[0].TextContent.Trim());

        ToggleFilter(cut, "Has Images");

        cards = cut.FindAll(".actor-card .actor-name");
        Assert.Single(cards);
        Assert.Equal("Remu", cards[0].TextContent.Trim());

        ToggleFilter(cut, "No Images");

        Assert.Equal(2, cut.FindAll(".actor-card").Count);
    }

    [Fact]
    public void CombinedFilters_AndResetChip_ResetsFilters()
    {
        var items = new List<ActorCardModel>
        {
            new(1, "Mikami Yua", 5, true),
            new(2, "Remu", 2, false),
            new(3, "Aoi Sora", 0, false),
        };

        ServeCards(items);

        var cut = Render<Actors>();
        Assert.Equal(3, cut.FindAll(".actor-card").Count);

        // Combine: Has Movies + Missing Photo -> Remu only
        ToggleFilter(cut, "Has Movies");
        ToggleFilter(cut, "Has Photo");
        ToggleFilter(cut, "Has Photo");

        var cards = cut.FindAll(".actor-card .actor-name");
        Assert.Single(cards);
        Assert.Equal("Remu", cards[0].TextContent.Trim());

        // Verify active filter clear button
        var clearBtn = cut.Find(".dropdown-clear-btn");
        Assert.Equal("×", clearBtn.TextContent.Trim());
        Assert.Equal("Filter (2)", cut.Find(".dropdown-main-btn").TextContent.Trim());

        // Click active filter clear button
        clearBtn.Click();

        Assert.Equal(3, cut.FindAll(".actor-card").Count);
        Assert.Empty(cut.FindAll(".dropdown-clear-btn"));
        Assert.StartsWith("Filter", cut.FindAll("button").Single(b => b.TextContent.StartsWith("Filter")).TextContent);
        Assert.DoesNotContain("Filter (", cut.FindAll("button").Single(b => b.TextContent.StartsWith("Filter")).TextContent);
    }

    [Fact]
    public void ResetFilter_WithSearchInput_ResetsTextFilter()
    {
        var items = new List<ActorCardModel>
        {
            new(1, "Mikami Yua", 5, true),
            new(2, "Remu", 2, false),
        };

        ServeCards(items);

        var cut = Render<Actors>();
        cut.TypeInto("input[type='search']", "rem");

        // Already before the filter applies: the render in between must not empty the box (#725).
        Assert.Equal("rem", cut.Find("input[type='search']").GetAttribute("value"));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".actor-card")));
        var clearBtn = cut.Find(".dropdown-clear-btn");
        Assert.Equal("×", clearBtn.TextContent.Trim());

        clearBtn.Click();

        cut.WaitForAssertion(() =>
        {
            Assert.Equal(2, cut.FindAll(".actor-card").Count);
            Assert.Empty(cut.FindAll(".dropdown-clear-btn"));
        });
        Assert.Equal("", cut.Find("input[type='search']").GetAttribute("value"));
    }

    [Fact]
    public void SortingOptions_SortByName_MovieCount_ImageCount_AndRecentlyAdded_WithDirectionToggles()
    {
        var items = new List<ActorCardModel>
        {
            new(1, "Aoi Sora", 1, true, CreatedAt: new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc), ImageCount: 2),
            new(2, "Mikami Yua", 10, true, CreatedAt: new DateTime(2025, 6, 1, 0, 0, 0, DateTimeKind.Utc), ImageCount: 5),
            new(3, "Remu", 5, false, CreatedAt: new DateTime(2025, 3, 1, 0, 0, 0, DateTimeKind.Utc), ImageCount: 0),
        };

        ServeCards(items);

        var cut = Render<Actors>();
        var sortDropdownBtn = cut.FindAll(".sort-dropdown-wrapper button")
            .First(b => b.TextContent.Trim().StartsWith("Sort:"));

        // Default: Name ascending (A-Z) -> Aoi Sora, Mikami Yua, Remu
        var cardsDefault = cut.FindAll(".actor-card .actor-name");
        Assert.Equal("Aoi Sora", cardsDefault[0].TextContent.Trim());
        Assert.Equal("Mikami Yua", cardsDefault[1].TextContent.Trim());
        Assert.Equal("Remu", cardsDefault[2].TextContent.Trim());

        // Click "Name" a second time -> toggles to descending (Z-A)
        sortDropdownBtn.Click();
        var sortItems = cut.FindAll(".sort-dropdown-item");
        sortItems.Single(b => b.TextContent.Contains("Name")).Click();

        var cards = cut.FindAll(".actor-card .actor-name");
        Assert.Equal("Remu", cards[0].TextContent.Trim());
        Assert.Equal("Mikami Yua", cards[1].TextContent.Trim());
        Assert.Equal("Aoi Sora", cards[2].TextContent.Trim());

        // Sort Movie Count (Highest first by default)
        sortDropdownBtn.Click();
        sortItems = cut.FindAll(".sort-dropdown-item");
        sortItems.Single(b => b.TextContent.Contains("Movie Count")).Click();

        cards = cut.FindAll(".actor-card .actor-name");
        Assert.Equal("Mikami Yua", cards[0].TextContent.Trim());
        Assert.Equal("Remu", cards[1].TextContent.Trim());
        Assert.Equal("Aoi Sora", cards[2].TextContent.Trim());

        // Click Movie Count a second time -> toggles to lowest first
        sortDropdownBtn.Click();
        sortItems = cut.FindAll(".sort-dropdown-item");
        sortItems.Single(b => b.TextContent.Contains("Movie Count")).Click();

        cards = cut.FindAll(".actor-card .actor-name");
        Assert.Equal("Aoi Sora", cards[0].TextContent.Trim());
        Assert.Equal("Remu", cards[1].TextContent.Trim());
        Assert.Equal("Mikami Yua", cards[2].TextContent.Trim());

        // Sort Image Count (Highest first by default)
        sortDropdownBtn.Click();
        sortItems = cut.FindAll(".sort-dropdown-item");
        sortItems.Single(b => b.TextContent.Contains("Image Count")).Click();

        cards = cut.FindAll(".actor-card .actor-name");
        Assert.Equal("Mikami Yua", cards[0].TextContent.Trim());
        Assert.Equal("Aoi Sora", cards[1].TextContent.Trim());
        Assert.Equal("Remu", cards[2].TextContent.Trim());

        // Sort Recently Added (Newest first by default)
        sortDropdownBtn.Click();
        sortItems = cut.FindAll(".sort-dropdown-item");
        sortItems.Single(b => b.TextContent.Contains("Recently Added")).Click();

        cards = cut.FindAll(".actor-card .actor-name");
        Assert.Equal("Mikami Yua", cards[0].TextContent.Trim());
        Assert.Equal("Remu", cards[1].TextContent.Trim());
        Assert.Equal("Aoi Sora", cards[2].TextContent.Trim());
    }

    [Fact]
    public void SortingByHeight_OrdersByHeightCm_WithMissingHeightAlwaysLast()
    {
        var items = new List<ActorCardModel>
        {
            new(1, "Aoi Sora", 1, true, HeightCm: 158),
            new(2, "Mikami Yua", 1, true, HeightCm: 165),
            new(3, "Remu", 1, true, HeightCm: null),
        };

        ServeCards(items);

        var cut = Render<Actors>();
        var sortDropdownBtn = cut.FindAll(".sort-dropdown-wrapper button")
            .First(b => b.TextContent.Trim().StartsWith("Sort:"));

        // Sort Height (Tallest first by default) - missing height sorts last
        sortDropdownBtn.Click();
        var sortItems = cut.FindAll(".sort-dropdown-item");
        sortItems.Single(b => b.TextContent.Contains("Height")).Click();

        var cards = cut.FindAll(".actor-card .actor-name");
        Assert.Equal("Mikami Yua", cards[0].TextContent.Trim());
        Assert.Equal("Aoi Sora", cards[1].TextContent.Trim());
        Assert.Equal("Remu", cards[2].TextContent.Trim());

        // Click Height a second time -> toggles to shortest first, missing height still last
        sortDropdownBtn.Click();
        sortItems = cut.FindAll(".sort-dropdown-item");
        sortItems.Single(b => b.TextContent.Contains("Height")).Click();

        cards = cut.FindAll(".actor-card .actor-name");
        Assert.Equal("Aoi Sora", cards[0].TextContent.Trim());
        Assert.Equal("Mikami Yua", cards[1].TextContent.Trim());
        Assert.Equal("Remu", cards[2].TextContent.Trim());
    }

    [Fact]
    public void SortingByCupSize_OrdersByLengthThenValue_WithMissingCupSizeAlwaysLast()
    {
        var items = new List<ActorCardModel>
        {
            new(1, "Aoi Sora", 1, true, CupSize: "C"),
            new(2, "Mikami Yua", 1, true, CupSize: "AA"),
            new(3, "Remu", 1, true, CupSize: "B"),
            new(4, "Someone Else", 1, true, CupSize: null),
        };

        ServeCards(items);

        var cut = Render<Actors>();
        var sortDropdownBtn = cut.FindAll(".sort-dropdown-wrapper button")
            .First(b => b.TextContent.Trim().StartsWith("Sort:"));

        // Sort Cup Size (largest first by default): two-letter "AA" ranks above single letters,
        // then "C" above "B" alphabetically; missing cup size sorts last.
        sortDropdownBtn.Click();
        var sortItems = cut.FindAll(".sort-dropdown-item");
        sortItems.Single(b => b.TextContent.Contains("Cup Size")).Click();

        var cards = cut.FindAll(".actor-card .actor-name");
        Assert.Equal("Mikami Yua", cards[0].TextContent.Trim());
        Assert.Equal("Aoi Sora", cards[1].TextContent.Trim());
        Assert.Equal("Remu", cards[2].TextContent.Trim());
        Assert.Equal("Someone Else", cards[3].TextContent.Trim());

        // Click Cup Size a second time -> toggles to smallest first, missing cup size still last
        sortDropdownBtn.Click();
        sortItems = cut.FindAll(".sort-dropdown-item");
        sortItems.Single(b => b.TextContent.Contains("Cup Size")).Click();

        cards = cut.FindAll(".actor-card .actor-name");
        Assert.Equal("Remu", cards[0].TextContent.Trim());
        Assert.Equal("Aoi Sora", cards[1].TextContent.Trim());
        Assert.Equal("Mikami Yua", cards[2].TextContent.Trim());
        Assert.Equal("Someone Else", cards[3].TextContent.Trim());
    }

    [Fact]
    public void SortingByHeight_ShowsHeightBadgeOnCards_ButNotForOtherSorts()
    {
        var items = new List<ActorCardModel>
        {
            new(1, "Aoi Sora", 1, true, HeightCm: 158),
            new(2, "Remu", 1, true, HeightCm: null),
        };

        ServeCards(items);

        var cut = Render<Actors>();

        // Default sort (Name) - no sort-value badge on any card
        Assert.Empty(cut.FindAll(".actor-sort-value-pill"));

        var sortDropdownBtn = cut.FindAll(".sort-dropdown-wrapper button")
            .First(b => b.TextContent.Trim().StartsWith("Sort:"));
        sortDropdownBtn.Click();
        cut.FindAll(".sort-dropdown-item").Single(b => b.TextContent.Contains("Height")).Click();

        // Height badge shown only for the actor with a recorded height
        var badges = cut.FindAll(".actor-sort-value-pill");
        Assert.Single(badges);
        Assert.Equal("158 cm", badges[0].TextContent.Trim());

        // ...but every card reserves the line, so all cards stay the same height for the virtualized grid.
        Assert.Equal(2, cut.FindAll(".actor-card .actor-sort-value-row").Count);
    }

    [Fact]
    public void SortingByCupSize_ShowsCupSizeBadgeOnCards_ButNotForOtherSorts()
    {
        var items = new List<ActorCardModel>
        {
            new(1, "Aoi Sora", 1, true, CupSize: "D"),
            new(2, "Remu", 1, true, CupSize: null),
        };

        ServeCards(items);

        var cut = Render<Actors>();

        // Default sort (Name) - no sort-value badge on any card
        Assert.Empty(cut.FindAll(".actor-sort-value-pill"));

        var sortDropdownBtn = cut.FindAll(".sort-dropdown-wrapper button")
            .First(b => b.TextContent.Trim().StartsWith("Sort:"));
        sortDropdownBtn.Click();
        cut.FindAll(".sort-dropdown-item").Single(b => b.TextContent.Contains("Cup Size")).Click();

        // Cup Size badge shown only for the actor with a recorded cup size
        var badges = cut.FindAll(".actor-sort-value-pill");
        Assert.Single(badges);
        Assert.Equal("Cup D", badges[0].TextContent.Trim());
    }

    [Fact]
    public void Virtualization_RendersInitialWindow_AndSpacersHoldDatasetAttributes()
    {
        var items = Enumerable.Range(0, 100)
            .Select(i => new ActorCardModel(i + 1, $"Actor {i:D2}", 1, false))
            .ToList();

        ServeCards(items);

        var cut = Render<Actors>();

        var spacers = cut.FindAll(".virtualized-grid-spacer");
        Assert.Equal(2, spacers.Count);

        var leadingSpacer = spacers[0];
        Assert.Equal("0", leadingSpacer.GetAttribute("data-window-start"));
        Assert.Equal("60", leadingSpacer.GetAttribute("data-window-count"));
        Assert.Equal("100", leadingSpacer.GetAttribute("data-total-count"));

        var cards = cut.FindAll(".actor-card");
        Assert.Equal(60, cards.Count);
        Assert.Equal("Actor 00", cards[0].QuerySelector(".actor-name")?.TextContent.Trim());
        Assert.Equal("Actor 59", cards[59].QuerySelector(".actor-name")?.TextContent.Trim());
    }

    [Fact]
    public async Task Virtualization_SetVisibleRange_SlidesWindow_AndUpdatesSpacerAttributes()
    {
        var items = Enumerable.Range(0, 100)
            .Select(i => new ActorCardModel(i + 1, $"Actor {i:D2}", 1, false))
            .ToList();

        ServeCards(items);

        var cut = Render<Actors>();

        await cut.InvokeAsync(() => cut.Instance.SetVisibleRange(20, 30, 4));

        var leadingSpacer = cut.FindAll(".virtualized-grid-spacer")[0];
        Assert.Equal("20", leadingSpacer.GetAttribute("data-window-start"));
        Assert.Equal("30", leadingSpacer.GetAttribute("data-window-count"));
        Assert.Equal("100", leadingSpacer.GetAttribute("data-total-count"));

        var cards = cut.FindAll(".actor-card");
        Assert.Equal(30, cards.Count);
        Assert.Equal("Actor 20", cards[0].QuerySelector(".actor-name")?.TextContent.Trim());
        Assert.Equal("Actor 49", cards[29].QuerySelector(".actor-name")?.TextContent.Trim());
    }

    [Fact]
    public async Task Virtualization_Filtering_ResetsWindowStart()
    {
        var items = Enumerable.Range(0, 100)
            .Select(i => new ActorCardModel(i + 1, $"Actor {i:D2}", i % 2 == 0 ? 5 : 0, false))
            .ToList();

        ServeCards(items);

        var cut = Render<Actors>();

        await cut.InvokeAsync(() => cut.Instance.SetVisibleRange(40, 20, 4));

        var leadingSpacer = cut.FindAll(".virtualized-grid-spacer")[0];
        Assert.Equal("40", leadingSpacer.GetAttribute("data-window-start"));

        // Toggle a filter (e.g. Has Movies)
        ToggleFilter(cut, "Has Movies");

        leadingSpacer = cut.FindAll(".virtualized-grid-spacer")[0];
        Assert.Equal("0", leadingSpacer.GetAttribute("data-window-start"));
        Assert.Equal("50", leadingSpacer.GetAttribute("data-total-count"));
    }

    [Fact]
    public void Virtualization_InitializesFromWindowStartCookie()
    {
        var httpContextAccessor = Substitute.For<IHttpContextAccessor>();
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers.Cookie = "javbuddy-actors-window-start=16";
        httpContextAccessor.HttpContext.Returns(httpContext);
        Services.AddSingleton(httpContextAccessor);

        var items = Enumerable.Range(0, 100)
            .Select(i => new ActorCardModel(i + 1, $"Actor {i:D2}", 1, false))
            .ToList();

        ServeCards(items);

        var cut = Render<Actors>();

        var spacers = cut.FindAll(".virtualized-grid-spacer");
        Assert.Equal("16", spacers[0].GetAttribute("data-window-start"));

        var cards = cut.FindAll(".actor-card");
        Assert.Equal("Actor 16", cards[0].QuerySelector(".actor-name")?.TextContent.Trim());
    }

    [Fact]
    public void ViewStateCookie_RestoresFavoritesOnlyFilterOnFreshLoad()
    {
        var httpContextAccessor = Substitute.For<IHttpContextAccessor>();
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers.Cookie = "javbuddy-actors-view=" + Uri.EscapeDataString("""{"FavoritesOnly":true}""");
        httpContextAccessor.HttpContext.Returns(httpContext);
        Services.AddSingleton(httpContextAccessor);

        var items = new List<ActorCardModel>
        {
            new(1, "Mikami Yua", 5, true, IsFavorite: true),
            new(2, "Remu", 0, false, IsFavorite: false),
        };
        ServeCards(items);

        var cut = Render<Actors>();

        var cards = cut.FindAll(".actor-card");
        Assert.Single(cards);
        Assert.Contains("Mikami Yua", cards[0].TextContent);
    }

    [Fact]
    public void ChangingFilter_WritesViewStateCookie()
    {
        // Loose mode: the default Strict JSInterop throws on the unconfigured lsJsonCookie.set call.
        JSInterop.Mode = JSRuntimeMode.Loose;

        var items = new List<ActorCardModel>
        {
            new(1, "Mikami Yua", 5, true, IsFavorite: true),
            new(2, "Remu", 0, false, IsFavorite: false),
        };
        ServeCards(items);

        var cut = Render<Actors>();
        ToggleFilter(cut, "Favorites only");

        cut.WaitForAssertion(
            () => Assert.Contains(JSInterop.Invocations, inv => inv.Identifier == "lsJsonCookie.set" && inv.Arguments.Any(a => a?.ToString() == "javbuddy-actors-view")));
    }

    [Fact]
    public void CupSizeFilter_FiltersActors_AndUpdatesCounter()
    {
        var items = new List<ActorCardModel>
        {
            new(1, "Actor C", 1, false, CupSize: "C"),
            new(2, "Actor D", 1, false, CupSize: "D"),
            new(3, "Actor Unknown", 1, false, CupSize: null),
        };

        ServeCards(items);

        var cut = Render<Actors>();

        Assert.Equal(3, cut.FindAll(".actor-card").Count);

        // Open Filter dropdown and expand Cup Size group
        EnsureFilterDropdownOpen(cut);
        var cupGroup = cut.FindAll(".sort-dropdown-item").First(b => b.TextContent.Contains("Cup Size"));
        cupGroup.Click();

        // Select "C"
        var cOption = cut.FindAll(".filter-chip").First(b => b.TextContent.Trim() == "C");
        cOption.Click();

        // Filter button should reflect (1)
        var filterBtn = cut.FindAll(".sort-dropdown-wrapper button")
            .First(b => b.TextContent.Trim().StartsWith("Filter"));
        Assert.Contains("(1)", filterBtn.TextContent);

        // Only Actor C is shown
        var cards = cut.FindAll(".actor-card");
        Assert.Single(cards);
        Assert.Contains("Actor C", cards[0].TextContent);

        // Select "D" as well
        EnsureFilterDropdownOpen(cut);
        var dOption = cut.FindAll(".filter-chip").First(b => b.TextContent.Trim() == "D");
        dOption.Click();

        // Filter button should reflect (2)
        filterBtn = cut.FindAll(".sort-dropdown-wrapper button")
            .First(b => b.TextContent.Trim().StartsWith("Filter"));
        Assert.Contains("(2)", filterBtn.TextContent);

        // Both Actor C and Actor D are shown
        cards = cut.FindAll(".actor-card");
        Assert.Equal(2, cards.Count);

        // Clear filters
        EnsureFilterDropdownOpen(cut);
        var clearBtn = cut.Find(".dropdown-clear-btn");
        clearBtn.Click();

        // All 3 actors return
        Assert.Equal(3, cut.FindAll(".actor-card").Count);
    }

    [Fact]
    public void HeightFilter_FiltersActors_AndUpdatesCounter()
    {
        var items = new List<ActorCardModel>
        {
            new(1, "Actor Short", 1, false, HeightCm: 145),
            new(2, "Actor Tall", 1, false, HeightCm: 170),
            new(3, "Actor Unknown", 1, false, HeightCm: null),
        };

        ServeCards(items);

        var cut = Render<Actors>();

        Assert.Equal(3, cut.FindAll(".actor-card").Count);

        // Open Filter dropdown and expand the Height group
        EnsureFilterDropdownOpen(cut);
        var heightGroup = cut.FindAll(".sort-dropdown-item").First(b => b.TextContent.Contains("Height"));
        heightGroup.Click();

        // Drag the max thumb down to 150 (excludes Actor Tall and the unknown-height actor)
        var maxThumb = cut.FindAll(".range-thumb-input")[1];
        maxThumb.Change("150");

        // Filter button should reflect (1)
        var filterBtn = cut.FindAll(".sort-dropdown-wrapper button")
            .First(b => b.TextContent.Trim().StartsWith("Filter"));
        Assert.Contains("(1)", filterBtn.TextContent);

        // Only Actor Short is shown
        var cards = cut.FindAll(".actor-card");
        Assert.Single(cards);
        Assert.Contains("Actor Short", cards[0].TextContent);

        // Clear filters
        EnsureFilterDropdownOpen(cut);
        var clearBtn = cut.Find(".dropdown-clear-btn");
        clearBtn.Click();

        // All 3 actors return
        Assert.Equal(3, cut.FindAll(".actor-card").Count);
    }

    [Fact]
    public void HeightFilter_HiddenWhenNoActorHasRecordedHeight()
    {
        var items = new List<ActorCardModel>
        {
            new(1, "Actor A", 1, false),
            new(2, "Actor B", 1, false),
        };

        ServeCards(items);

        var cut = Render<Actors>();

        EnsureFilterDropdownOpen(cut);

        Assert.DoesNotContain(cut.FindAll(".sort-dropdown-item"), b => b.TextContent.Contains("Height"));
    }

    [Fact]
    public void StatusFilter_CyclesBetweenActiveAndRetired()
    {
        var items = new List<ActorCardModel>
        {
            new(1, "Active Actor", 5, true, IsRetired: false),
            new(2, "Retired Actor", 0, false, IsRetired: true),
        };

        ServeCards(items);

        var cut = Render<Actors>();

        // Retired actor card has .actor-retired-pill
        Assert.NotNull(cut.Find(".actor-retired-pill"));

        // Click 1: All -> Active only (Active Actor only)
        ToggleFilter(cut, "Status: All");

        var cards = cut.FindAll(".actor-card .actor-name");
        Assert.Single(cards);
        Assert.Equal("Active Actor", cards[0].TextContent.Trim());

        // Click 2: Active only -> Retired only (Retired Actor only)
        ToggleFilter(cut, "Active only");

        cards = cut.FindAll(".actor-card .actor-name");
        Assert.Single(cards);
        Assert.Contains("Retired Actor", cards[0].TextContent);

        // Click 3: Retired only -> All (both actors)
        ToggleFilter(cut, "Retired only");

        Assert.Equal(2, cut.FindAll(".actor-card").Count);
    }

    [Fact]
    public void ActorName_RendersNameText_AndRetiredPillWhenRetired()
    {
        var items = new List<ActorCardModel>
        {
            new(1, "Active Actor", 5, true, IsRetired: false),
            new(2, "Retired Actor", 3, false, IsRetired: true),
        };

        ServeCards(items);

        var cut = Render<Actors>();

        var cards = cut.FindAll(".actor-card");
        Assert.Equal(2, cards.Count);

        // Active actor has .actor-name-text but no .actor-retired-pill
        var activeName = cards[0].QuerySelector(".actor-name");
        Assert.NotNull(activeName);
        var activeNameText = activeName.QuerySelector(".actor-name-text");
        Assert.NotNull(activeNameText);
        Assert.Equal("Active Actor", activeNameText.TextContent.Trim());
        Assert.Null(activeName.QuerySelector(".actor-retired-pill"));

        // Retired actor has .actor-name-text and .actor-retired-pill
        var retiredName = cards[1].QuerySelector(".actor-name");
        Assert.NotNull(retiredName);
        var retiredNameText = retiredName.QuerySelector(".actor-name-text");
        Assert.NotNull(retiredNameText);
        Assert.Equal("Retired Actor", retiredNameText.TextContent.Trim());
        var pill = retiredName.QuerySelector(".actor-retired-pill");
        Assert.NotNull(pill);
        Assert.Equal("Retired", pill.TextContent.Trim());
    }

    [Fact]
    public void OptionsModal_CardSizeSlider_ResizesTheGrid_AndIsOnlyOfferedInGridView()
    {
        ServeCards(new List<ActorCardModel> { new(1, "Mikami Yua", 1, true) });

        var cut = Render<Actors>();
        Assert.Empty(cut.FindAll("input[type=range]"));
        Assert.Contains("size-2", cut.Find(".actor-grid").ClassList);

        cut.FindAll("button").Single(b => b.TextContent == "Options").Click();
        Assert.Contains("Actor Options", cut.Find(".modal-shell-title").TextContent);

        var slider = cut.Find("#actor-card-size");
        Assert.Equal("2", slider.GetAttribute("value"));
        slider.Input("0");
        Assert.Contains("size-0", cut.Find(".actor-grid").ClassList);

        cut.FindAll("button").Single(b => b.TextContent == "Close").Click();
        Assert.Empty(cut.FindAll(".modal-shell-panel"));

        cut.FindAll("button").Single(b => b.TextContent == "Table").Click();
        Assert.DoesNotContain(cut.FindAll("button"), b => b.TextContent == "Options");
    }

    [Fact]
    public void CardSizeSlider_WritesTheViewStateCookieOnlyWhenCommitted()
    {
        ServeCards(new List<ActorCardModel> { new(1, "Mikami Yua", 1, true) });

        var cut = Render<Actors>();
        cut.FindAll("button").Single(b => b.TextContent == "Options").Click();
        var slider = cut.Find("#actor-card-size");

        int CookieWrites() => JSInterop.Invocations.Count(inv =>
            inv.Identifier == "lsJsonCookie.set" && inv.Arguments.Any(a => a?.ToString() == "javbuddy-actors-view"));
        var baseline = CookieWrites();

        slider.Input("0");
        slider.Input("1");
        Assert.Contains("size-1", cut.Find(".actor-grid").ClassList);
        Assert.Equal(baseline, CookieWrites());

        slider.Change("1");
        Assert.Equal(baseline + 1, CookieWrites());
    }

    [Fact]
    public void TableView_HeaderAndEveryRowShareTheColumnTemplate()
    {
        ServeCards(new List<ActorCardModel> { new(1, "Mikami Yua", 5, true), new(2, "Remu", 0, false) });
        var cut = Render<Actors>();

        cut.FindAll("button").First(b => b.TextContent.Trim() == "Table").Click();

        var templates = cut.FindAll(".actor-row").Select(r => r.GetAttribute("style")).Distinct().ToList();
        Assert.Equal(2, cut.FindAll(".actor-row:not(.actor-table-header)").Count);
        var template = Assert.Single(templates);
        Assert.Equal("grid-template-columns: 32px minmax(180px, 2fr) 75px 80px 75px 110px minmax(160px, 1.5fr)", template);
    }

    [Fact]
    public void TheAttentionChipCounts_CountUnidentifiedPerformersOnlyWhileTheyAreShown()
    {
        ServeCards(new List<ActorCardModel>
        {
            new(1, "Mikami Yua", 1, false),
            new(2, "Redhead (ABC-123)", 1, false, IsPlaceholder: true),
        });
        var cut = Render<Actors>();

        Assert.Equal("1", cut.Find(".actor-attention-chip b").TextContent);

        ToggleFilter(cut, "Show unidentified");

        Assert.Equal("2", cut.Find(".actor-attention-chip b").TextContent);
        Assert.Equal(2, cut.FindAll(".actor-card").Count);
    }

    [Fact]
    public void AHeightRangeRestoredFromTheSavedView_FiltersOnTheFirstLoad()
    {
        var short1 = new ActorCardModel(1, "Short One", 1, false, HeightCm: 150);
        var tall = new ActorCardModel(2, "Tall One", 1, false, HeightCm: 180);
        ServeCards(new List<ActorCardModel> { short1, tall });
        var httpContextAccessor = Substitute.For<IHttpContextAccessor>();
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers.Cookie = "javbuddy-actors-view=" + Uri.EscapeDataString("""{"HeightMin":170}""");
        httpContextAccessor.HttpContext.Returns(httpContext);
        Services.AddSingleton(httpContextAccessor);

        var cut = Render<Actors>();

        Assert.Equal(["Tall One"], cut.FindAll(".actor-card .actor-name-text").Select(n => n.TextContent.Trim()));
    }

    [Fact]
    public void TheTableViewHasNoFavoriteHeartForAnUnidentifiedPerformer()
    {
        ServeCards(new List<ActorCardModel>
        {
            new(1, "Mikami Yua", 1, false),
            new(2, "Redhead (ABC-123)", 1, false, IsPlaceholder: true),
        });
        var cut = Render<Actors>();
        ToggleFilter(cut, "Show unidentified");
        cut.FindAll("button").First(b => b.TextContent.Trim() == "Table").Click();

        var rows = cut.FindAll(".actor-row").Where(r => !r.ClassList.Contains("actor-table-header")).ToList();
        Assert.Equal(2, rows.Count);
        Assert.Single(rows, r => r.QuerySelector(".actor-row-favorite") is not null);
    }

    [Fact]
    public void ThePrerender_HandsOverTheCountsAndTheFirstWindow()
    {
        Interactive = false;
        ServeCards([.. Enumerable.Range(1, 200).Select(i => new ActorCardModel(i, $"三上悠亜 {i:000}", 1, false, HeightCm: 150 + i % 20, CupSize: "F"))]);

        var cut = Render<Actors>();

        var handedOver = CompressedJson.FromBytes<Actors.ActorsFirstScreen>(cut.Instance.PrerenderedFirstScreen!)!;
        Assert.Equal((200, 200, 0, 60), (handedOver.Facets.ActorCount, handedOver.FilteredCount, handedOver.WindowStart, handedOver.Cards.Count));
        Assert.Equal(new Actors.HeightRange(150, 169), handedOver.HeightBounds);
        Assert.Contains("F", handedOver.Facets.CupSizes);
        Assert.Equal(("三上悠亜 001", 151), (handedOver.Cards[0].DisplayName, handedOver.Cards[0].HeightCm));
    }

    [Fact]
    public void TheScreenHandedOverByThePrerender_ShowsAtOnce_WithoutLoadingItAgain()
    {
        var facets = new ActorListFacets(200, 200, 7, 0, 0, 0, null, ["F"]);
        // bUnit doesn't supply [PersistentState] values, so the component starts with them.
        ComponentFactories.Add(() => new Actors
        {
            PrerenderedFirstScreen = CompressedJson.ToBytes(new Actors.ActorsFirstScreen(
                false, facets, new(150, 169), 60, 200, [new(61, "Aoi", 1, true), new(62, "Mana", 5, true)])),
        });

        var cut = Render<Actors>();

        Assert.Equal(["Aoi", "Mana"], cut.FindAll(".actor-card .actor-name-text").Select(n => n.TextContent.Trim()));
        Assert.Equal("60", cut.Find(".virtualized-grid-spacer").GetAttribute("data-window-start"));
        Assert.Contains("No photo 7", cut.Find(".actor-attention-chips").TextContent);
        Assert.Empty(actorService.ReceivedCalls());
    }

    [Fact]
    public void AnUnreadableHandover_LoadsTheListInstead()
    {
        ServeCards([new(1, "Aoi", 1, true)]);
        ComponentFactories.Add(() => new Actors { PrerenderedFirstScreen = "{\"not\":\"compressed\"}"u8.ToArray() });

        var cut = Render<Actors>();

        Assert.Equal("Aoi", cut.Find(".actor-card .actor-name-text").TextContent.Trim());
    }
}

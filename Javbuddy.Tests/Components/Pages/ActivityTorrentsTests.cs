using System.Text.Json;
using Bunit;
using Javbuddy.Components.Pages;
using Javbuddy.Models;
using Javbuddy.Services.QBittorrent;
using Javbuddy.Services.Torrents;
using Javbuddy.Tests.TestSupport;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Javbuddy.Tests.Components.Pages;

/// <summary>Activity &gt; Torrents: the per-row action (open a tracked torrent's movie and sort page, ask an untracked
/// finished torrent for its movie code, nothing for one still downloading), taking a torrent over then opening the sort
/// wizard, and the filters and sort read from and written to the URL.</summary>
public class ActivityTorrentsTests : BunitContext
{
    private readonly ITorrentTakeoverService takeover = Substitute.For<ITorrentTakeoverService>();

    public ActivityTorrentsTests()
    {
        Services.AddSingleton(takeover);
        Services.AddSingleton(Substitute.For<IQBittorrentClient>());
        Services.AddSingleton(TestServices.TorrentChangeNotifier());
        // Loose: a bare URL reads the saved view from the browser; unconfigured, that's "nothing saved".
        JSInterop.Mode = JSRuntimeMode.Loose;
        Nav.NavigateTo("/activity/torrents");
    }

    private void Saved(string? json) => JSInterop.Setup<string?>("lsJsonCookie.get", "javbuddy-torrents-view").SetResult(json);

    private ClientTorrentQuery[] Saves() =>
        [.. JSInterop.Invocations.Where(i => i.Identifier == "lsJsonCookie.set")
            .Select(i => JsonSerializer.Deserialize<ClientTorrentQuery>((string)i.Arguments[1]!)!)];

    private static ClientTorrent Item(string hash, string name, double progress = 1, int? trackedId = null, string? trackedCode = null,
        string? suggested = null, string category = "", long size = 0) =>
        new(new QBittorrentTorrentDto { Hash = hash, Name = name, Progress = progress, Category = category, Size = size, SavePath = "/dl" },
            trackedId, trackedCode, suggested);

    private NavigationManager Nav => Services.GetRequiredService<NavigationManager>();

    private string[] RowNames(IRenderedComponent<ActivityTorrents> cut) =>
        [.. cut.FindAll(".activity-row-torrents:not(.activity-header) .activity-torrent-name > span:first-child").Select(e => e.TextContent.Trim())];

    private void List(params ClientTorrent[] items) =>
        takeover.ListAsync(Arg.Any<CancellationToken>()).Returns(new ClientTorrentList(true, null, [.. items]));

    [Fact]
    public void UntilTheListLoads_TheFiltersAndTableStandWithSlots_NotNoTorrents()
    {
        var pending = new TaskCompletionSource<ClientTorrentList>();
        takeover.ListAsync(Arg.Any<CancellationToken>()).Returns(pending.Task);
        Saved(null);

        var cut = Render<ActivityTorrents>();

        Assert.NotNull(cut.Find(".activity-count-badge .skeleton"));
        Assert.Contains("Category", cut.Find("[aria-busy] .activity-header").TextContent);
        Assert.NotEmpty(cut.FindAll("[aria-busy] .activity-row-torrents .skeleton"));
        Assert.DoesNotContain("No torrents in qBittorrent", cut.Markup);
        Assert.DoesNotContain("Loading…", cut.Markup);

        pending.SetResult(new ClientTorrentList(true, null, []));

        cut.WaitForAssertion(() => Assert.Contains("No torrents in qBittorrent", cut.Markup));
        Assert.Empty(cut.FindAll(".skeleton"));
    }

    [Fact]
    public void Rows_ShowTheRightActionPerTorrent()
    {
        List(
            Item("t", "Tracked", trackedId: 7, trackedCode: "ABP-123"),
            Item("u", "[site] SIVR-505", suggested: "SIVR-505"),
            Item("d", "Downloading", progress: 0.5));

        var cut = Render<ActivityTorrents>();

        var rows = cut.FindAll(".activity-row-torrents:not(.activity-header)");
        Assert.Equal("/activity/sort/7?from=torrents", rows[0].QuerySelector("a.activity-sort-link")!.GetAttribute("href"));
        Assert.Equal("/movies/ABP-123", rows[0].QuerySelector("a.activity-movie-link")!.GetAttribute("href"));
        Assert.NotNull(rows[1].QuerySelector("button.activity-sort-link"));
        Assert.Null(rows[2].QuerySelector(".activity-sort-link"));
        Assert.Contains("Downloading", rows[2].TextContent);
    }

    [Fact]
    public void Sort_PrefillsTheSuggestedCode_TakesTheTorrentOver_AndOpensTheWizard()
    {
        List(Item("u", "[site] SIVR-505", suggested: "SIVR-505"));
        takeover.TakeOverAsync("u", "SIVR-505", Arg.Any<CancellationToken>()).Returns(new TorrentTakeoverResult(true, null, new TorrentDownload { Id = 42 }));

        var cut = Render<ActivityTorrents>();
        cut.Find("button.activity-sort-link").Click();
        Assert.Equal("SIVR-505", cut.Find(".activity-takeover-form input").GetAttribute("value"));
        cut.Find(".activity-takeover-form").Submit();

        Assert.EndsWith("/activity/sort/42?from=torrents", Services.GetRequiredService<NavigationManager>().Uri);
    }

    [Fact]
    public async Task Sort_WithoutACodeInTheName_TakesTheOneOfItsFiles_UnlessTheUserTypesOne()
    {
        List(Item("u", "Pack 701-800"));
        var pending = new TaskCompletionSource<string?>();
        takeover.SuggestCodeFromFilesAsync("u", Arg.Any<CancellationToken>()).Returns(Task.FromResult<string?>("ABCD-701"), pending.Task);
        var cut = Render<ActivityTorrents>();

        cut.Find("button.activity-sort-link").Click();
        Assert.Equal("ABCD-701", cut.Find(".activity-takeover-form input").GetAttribute("value"));

        cut.Find(".activity-takeover-form button[type=button]").Click();
        cut.Find("button.activity-sort-link").Click();
        cut.Find(".activity-takeover-form input").Input("ABCD-750");
        await cut.InvokeAsync(() => pending.SetResult("ABCD-701"));
        Assert.Equal("ABCD-750", cut.Find(".activity-takeover-form input").GetAttribute("value"));
    }

    [Fact]
    public void Sort_Failure_ShowsTheErrorAndStaysOnThePage()
    {
        List(Item("u", "x", suggested: "ABP-123"));
        takeover.TakeOverAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(TorrentTakeoverResult.Failure("qBittorrent no longer has this torrent."));

        var cut = Render<ActivityTorrents>();
        cut.Find("button.activity-sort-link").Click();
        cut.Find(".activity-takeover-form").Submit();

        Assert.Contains("qBittorrent no longer has this torrent.", cut.Markup);
        Assert.DoesNotContain("/activity/sort/", Services.GetRequiredService<NavigationManager>().Uri);
    }

    private static ClientTorrent[] Many(int count) =>
        [.. Enumerable.Range(0, count).Select(i => Item($"h{i:D3}", $"Torrent {i:D3}", category: i % 2 == 0 ? "even" : "odd", size: i))];

    private static string? ShowMoreText(IRenderedComponent<ActivityTorrents> cut) =>
        cut.FindAll(".activity-torrents-more button").SingleOrDefault()?.TextContent.Trim();

    [Fact]
    public void ALongList_ShowsAHundredRowsAtATime_WhileTheCountsCoverAllOfIt()
    {
        List(Many(250));
        Nav.NavigateTo("/activity/torrents?sort=name");

        var cut = Render<ActivityTorrents>();

        Assert.Equal(Enumerable.Range(0, 100).Select(i => $"Torrent {i:D3}"), RowNames(cut));
        Assert.Equal("250 of 250", cut.Find(".activity-filter-count").TextContent);
        Assert.Equal("Show more (150 more)", ShowMoreText(cut));

        cut.Find(".activity-torrents-more button").Click();
        Assert.Equal(200, RowNames(cut).Length);
        Assert.Equal("Show more (50 more)", ShowMoreText(cut));

        cut.Find(".activity-torrents-more button").Click();
        Assert.Equal(Enumerable.Range(0, 250).Select(i => $"Torrent {i:D3}"), RowNames(cut));
        Assert.Null(ShowMoreText(cut));
    }

    [Fact]
    public void ExactlyOnePage_HasNoShowMore()
    {
        List(Many(100));

        var cut = Render<ActivityTorrents>();

        Assert.Equal(100, RowNames(cut).Length);
        Assert.Null(ShowMoreText(cut));
    }

    [Fact]
    public void FiltersAndSort_WorkOnTheWholeList_AndStartOverAtTheFirstHundred()
    {
        List(Many(250));
        Nav.NavigateTo("/activity/torrents?sort=name");
        var cut = Render<ActivityTorrents>();
        cut.Find(".activity-torrents-more button").Click();
        Assert.Equal(200, RowNames(cut).Length);

        cut.FindAll(".activity-sort-btn").Single(b => b.TextContent.Trim().StartsWith("Size", StringComparison.Ordinal)).Click();
        cut.WaitForAssertion(() => Assert.Equal("Torrent 249", RowNames(cut)[0]));
        Assert.Equal(100, RowNames(cut).Length);

        cut.Find(".activity-torrents-more button").Click();
        cut.Find("select[aria-label=Category]").Change("odd");
        cut.WaitForAssertion(() => Assert.Equal("125 of 250", cut.Find(".activity-filter-count").TextContent));
        Assert.Equal(100, RowNames(cut).Length);
        Assert.Equal("Show more (25 more)", ShowMoreText(cut));
    }

    [Fact]
    public async Task ARefresh_KeepsTheRowsShown_AndTheRowWhoseCodeFormIsOpen()
    {
        var items = Many(250);
        List(items);
        Nav.NavigateTo("/activity/torrents?sort=name");
        var cut = Render<ActivityTorrents>();
        cut.FindAll("button.activity-sort-link")[0].Click();
        cut.Find(".activity-takeover-form input").Input("ABCD-123");

        // The torrent is renamed in qBittorrent, so it now sorts last.
        List([Item("h000", "ZZZ renamed"), .. items.Skip(1)]);
        await cut.Find("button[aria-label=Refresh]").ClickAsync(new());

        Assert.Equal(101, RowNames(cut).Length);
        Assert.Equal("ZZZ renamed", RowNames(cut)[^1]);
        Assert.Equal("ABCD-123", cut.Find(".activity-takeover-form input").GetAttribute("value"));
        Assert.Equal("Show more (149 more)", ShowMoreText(cut));

        cut.Find(".activity-torrents-more button").Click();
        await cut.Find("button[aria-label=Refresh]").ClickAsync(new());
        Assert.Equal(201, RowNames(cut).Length);
    }

    [Fact]
    public void ListFailure_ShowsTheError()
    {
        takeover.ListAsync(Arg.Any<CancellationToken>()).Returns(new ClientTorrentList(false, "down", []));

        var cut = Render<ActivityTorrents>();

        Assert.Contains("Couldn't list qBittorrent's torrents: down", cut.Markup);
    }

    [Fact]
    public void Header_ShowsTheCountAndDescription()
    {
        List(Item("a", "A"), Item("b", "B"));

        var cut = Render<ActivityTorrents>();

        Assert.Equal("Torrents", cut.Find("h1.activity-torrents-title").TextContent);
        Assert.Equal("2", cut.Find(".activity-count-badge").TextContent);
        Assert.Contains("including ones Javbuddy didn't grab", cut.Find(".info-tip").GetAttribute("data-tip"));
        Assert.NotNull(cut.Find("button.activity-icon-btn[aria-label=Refresh]"));
    }

    [Fact]
    public void FiltersAndSort_AreReadFromTheUrl()
    {
        List(Item("a", "Movies small", category: "movies", size: 1), Item("b", "Movies big", category: "movies", size: 9), Item("c", "Linux", category: "linux"));
        Nav.NavigateTo("/activity/torrents?category=movies&sort=size&dir=asc");

        var cut = Render<ActivityTorrents>();

        Assert.Equal(["Movies small", "Movies big"], RowNames(cut));
        Assert.Contains("2 of 3", cut.Find(".activity-filter-count").TextContent);
        Assert.Equal("ascending", cut.Find(".activity-sortable-active").GetAttribute("aria-sort"));
    }

    [Fact]
    public void ChangingAFilter_PutsItInTheUrl()
    {
        List(Item("a", "A", category: "movies"));
        Nav.NavigateTo("/activity/torrents");

        var cut = Render<ActivityTorrents>();
        cut.Find("select[aria-label=Category]").Change("movies");

        Assert.EndsWith("/activity/torrents?category=movies", Nav.Uri);
    }

    [Fact]
    public void ClickingAHeader_SortsByIt_AndAgainReverses()
    {
        List(Item("a", "A"));
        Nav.NavigateTo("/activity/torrents");

        var cut = Render<ActivityTorrents>();
        cut.FindAll(".activity-sort-btn").Single(h => h.TextContent.Contains("Size")).Click();
        Assert.EndsWith("/activity/torrents?sort=size", Nav.Uri);

        cut.FindAll(".activity-sort-btn").Single(h => h.TextContent.Contains("Size")).Click();
        Assert.EndsWith("?sort=size&dir=asc", Nav.Uri);
    }

    [Fact]
    public void NoMatches_ShowsAMessageAndClearFilters()
    {
        List(Item("a", "A"));
        Nav.NavigateTo("/activity/torrents?status=error&sort=name");

        var cut = Render<ActivityTorrents>();

        Assert.Contains("No torrents match these filters", cut.Markup);
        cut.FindAll("button").Single(b => b.TextContent == "Clear filters").Click();
        Assert.EndsWith("/activity/torrents?sort=name", Nav.Uri);
    }

    [Fact]
    public void SortHeaders_AreButtonsInsideColumnHeaders()
    {
        List(Item("a", "A"));

        var cut = Render<ActivityTorrents>();

        var active = cut.Find(".activity-sortable-active");
        Assert.Equal("columnheader", active.GetAttribute("role"));
        Assert.Equal("descending", active.GetAttribute("aria-sort"));
        Assert.Equal("button", active.QuerySelector("button.activity-sort-btn")!.GetAttribute("type"));
    }

    [Fact]
    public void FilterValueMissingFromTheList_StillShowsInItsSelect()
    {
        List(Item("a", "A", category: "movies"));
        Nav.NavigateTo("/activity/torrents?category=gone");

        var cut = Render<ActivityTorrents>();

        Assert.Contains(cut.FindAll("select[aria-label=Category] option"), o => o.GetAttribute("value") == "gone");
        Assert.Contains("No torrents match these filters", cut.Markup);
    }

    [Fact]
    public void NumericStatusInTheUrl_IsIgnored()
    {
        List(Item("a", "A"));
        Nav.NavigateTo("/activity/torrents?status=7");

        var cut = Render<ActivityTorrents>();

        Assert.Equal(["A"], RowNames(cut));
    }

    [Fact]
    public void BareUrl_RestoresTheSavedFiltersAndSort_AndShowsThemInTheUrl()
    {
        List(Item("a", "Movies small", category: "movies", size: 1), Item("b", "Movies big", category: "movies", size: 9), Item("c", "Linux", category: "linux"));
        Saved(JsonSerializer.Serialize(new ClientTorrentQuery("movies", Category: "movies", Sort: ClientTorrentSort.Size, Descending: false)));
        Nav.NavigateTo("/activity/torrents");

        var cut = Render<ActivityTorrents>();

        cut.WaitForAssertion(() => Assert.Equal(["Movies small", "Movies big"], RowNames(cut)));
        Assert.EndsWith("/activity/torrents?q=movies&category=movies&sort=size&dir=asc", Nav.Uri);
        Assert.Equal("movies", cut.Find("input[type=search]").GetAttribute("value"));
    }

    [Fact]
    public void UrlWithParameters_WinsOverTheSavedView_AndDoesNotOverwriteIt()
    {
        List(Item("a", "A", size: 1), Item("b", "B", size: 9));
        Saved(JsonSerializer.Serialize(new ClientTorrentQuery(Status: ClientTorrentStatus.Error)));
        Nav.NavigateTo("/activity/torrents?sort=size");

        var cut = Render<ActivityTorrents>();

        Assert.Equal(["B", "A"], RowNames(cut));
        Assert.EndsWith("/activity/torrents?sort=size", Nav.Uri);
        Assert.Empty(Saves());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("""{"Status":99,"Category":""}""")]
    public void NothingUsableSaved_ShowsTheDefaults(string? saved)
    {
        List(Item("a", "A"));
        Saved(saved);
        Nav.NavigateTo("/activity/torrents");

        var cut = Render<ActivityTorrents>();

        cut.WaitForAssertion(() => Assert.Equal(["A"], RowNames(cut)));
        Assert.EndsWith("/activity/torrents", Nav.Uri);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"Search":"  "}""")]
    public void NothingToRestore_WithAnUnrelatedUrlParameter_StillShowsTheList(string saved)
    {
        List(Item("a", "A"));
        Saved(saved);
        Nav.NavigateTo("/activity/torrents?from=a%20link");

        var cut = Render<ActivityTorrents>();

        cut.WaitForAssertion(() => Assert.Equal(["A"], RowNames(cut)));
    }

    [Fact]
    public void ALongSearch_IsSavedCutShort()
    {
        List(Item("a", "A"));
        var cut = Render<ActivityTorrents>();

        Nav.NavigateTo($"/activity/torrents?q={new string('x', 500)}");

        cut.WaitForAssertion(() => Assert.Equal(new string('x', 200), Saves().Last().Search));
    }

    [Fact]
    public void MenuLinkWhileOnThePage_ShowsAndSavesTheDefaults()
    {
        List(Item("a", "A"));
        Nav.NavigateTo("/activity/torrents?status=error&sort=name");
        var cut = Render<ActivityTorrents>();

        Nav.NavigateTo("/activity/torrents");

        cut.WaitForAssertion(() => Assert.Equal(new ClientTorrentQuery(), Saves().Last()));
        Assert.Equal(["A"], RowNames(cut));
    }

    [Fact]
    public void ChangingTheView_SavesIt()
    {
        List(Item("a", "A", category: "movies"));
        Nav.NavigateTo("/activity/torrents");

        var cut = Render<ActivityTorrents>();
        cut.Find("select[aria-label=Category]").Change("movies");

        cut.WaitForAssertion(() => Assert.Equal(new ClientTorrentQuery(Category: "movies"), Saves().Last()));
    }

    [Fact]
    public void ClearFilters_SavesOnlyTheSort_AndDoesNotBringTheFiltersBack()
    {
        List(Item("a", "A"));
        Saved(JsonSerializer.Serialize(new ClientTorrentQuery(Status: ClientTorrentStatus.Error, Sort: ClientTorrentSort.Name, Descending: false)));
        Nav.NavigateTo("/activity/torrents");
        var cut = Render<ActivityTorrents>();

        cut.WaitForElement(".activity-filters .btn-link").Click();

        cut.WaitForAssertion(() => Assert.Equal(new ClientTorrentQuery(Sort: ClientTorrentSort.Name, Descending: false), Saves().Last()));
        Assert.EndsWith("/activity/torrents?sort=name", Nav.Uri);
    }

    [Fact]
    public void LeavingThePage_DoesNotSaveTheDefaultsOverTheView()
    {
        List(Item("a", "A"));
        Nav.NavigateTo("/activity/torrents?sort=name");
        var cut = Render<ActivityTorrents>();

        Nav.NavigateTo("/activity/queue");

        cut.WaitForAssertion(() => Assert.Empty(Saves()));
    }

    [Fact]
    public async Task ACodeThatCantBeSuggested_SaysWhy_AndTheFormStays()
    {
        List(Item("u", "x"));
        takeover.SuggestCodeFromFilesAsync("u", Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("database is locked"));
        var cut = Render<ActivityTorrents>();

        await cut.Find("button.activity-sort-link").ClickAsync();

        Assert.Equal("Couldn't suggest a code: database is locked", cut.Find(".text-danger").TextContent);
        Assert.Single(cut.FindAll(".activity-takeover-form"));
    }

    [Fact]
    public async Task Refresh_ThatThrows_SaysWhy_AndReleasesTheButton()
    {
        List(Item("u", "x"));
        var cut = Render<ActivityTorrents>();
        takeover.ListAsync(Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("database is locked"));

        await cut.Find("button[aria-label=Refresh]").ClickAsync();

        Assert.Equal("Could not refresh the torrents: database is locked", cut.Find(".alert-danger").TextContent);
        Assert.False(cut.Find("button[aria-label=Refresh]").HasAttribute("disabled"));

        List(Item("u", "x"));
        await cut.Find("button[aria-label=Refresh]").ClickAsync();
        Assert.Empty(cut.FindAll(".alert-danger"));
    }

    [Fact]
    public async Task ARefreshOvertakenByANewerLoad_ThatFailsLate_ShowsNothing()
    {
        List(Item("u", "x"));
        var cut = Render<ActivityTorrents>();
        var first = new TaskCompletionSource<ClientTorrentList>();
        takeover.ListAsync(Arg.Any<CancellationToken>()).Returns(first.Task, Task.FromResult(new ClientTorrentList(true, null, [Item("n", "newer")])));
        cut.Find("button[aria-label=Refresh]").Click();
        Services.GetRequiredService<TorrentChangeNotifier>().NotifyChanged();
        cut.WaitForAssertion(() => Assert.Equal(["newer"], RowNames(cut)));

        await cut.InvokeAsync(() => first.SetException(new InvalidOperationException("database is locked")));

        Assert.Empty(cut.FindAll(".alert-danger"));
        Assert.Equal(["newer"], RowNames(cut));
        Assert.False(Renderer.UnhandledException.IsCompleted);
    }
}

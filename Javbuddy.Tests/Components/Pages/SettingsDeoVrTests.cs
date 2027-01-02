using System.Text.Json;
using Bunit;
using Javbuddy.Components.Pages;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.DeoVr;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Playback;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Javbuddy.Tests.Components.Pages;

public class SettingsDeoVrTests : InteractiveBunitContext
{
    private readonly TestDbContextFactory dbFactory = TestDbContextFactory.ForComponents();

    public SettingsDeoVrTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddSingleton<IDbContextFactory<AppDbContext>>(dbFactory);
        Services.AddSingleton<IDeoVrGroupService>(new DeoVrGroupService(dbFactory));
        Services.AddSingleton<IMovieGridQueryService>(TestServices.MovieGridQueryService(dbFactory));
        Services.AddSingleton(TimeProvider.System);
        Services.AddSingleton(StandIns.WatchHistory());
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) dbFactory.Dispose();
        base.Dispose(disposing);
    }

    private IRenderedComponent<SettingsDeoVr> RenderPage(Dictionary<string, string?>? env = null)
    {
        Services.AddSingleton<IDeoVrSettingsService>(
            new DeoVrSettingsService(dbFactory, TestConfig.Of(env ?? []), new DeoVrEnabledCache()));
        var cut = Render<SettingsDeoVr>();
        cut.WaitForElement("#deovr-enabled");
        return cut;
    }

    /// <summary>Waits for the group editor and its match count. The library options load on the thread pool, so the click
    /// that opens it returns before.</summary>
    private static void WaitForEditor(IRenderedComponent<SettingsDeoVr> cut)
    {
        cut.WaitForAssertion(() => Assert.Contains("with a local file match.", cut.Find(".deovr-match-count").TextContent, StringComparison.Ordinal));
        // Let the load's last continuation finish: while it holds the dispatcher, a click would only be queued.
        cut.InvokeAsync(() => { }).GetAwaiter().GetResult();
    }

    [Fact]
    public void UntilTheSettingsLoad_TheCardsStandWithSlots_NotNoGroups()
    {
        var pending = new TaskCompletionSource<DeoVrSettings>();
        var settings = Substitute.For<IDeoVrSettingsService>();
        settings.GetStoredAsync(Arg.Any<CancellationToken>()).Returns(pending.Task);
        settings.GetEffectiveAsync(Arg.Any<CancellationToken>()).Returns(new DeoVrSettings());
        Services.AddSingleton(settings);

        var cut = Render<SettingsDeoVr>();

        Assert.Equal(["Connection", "Groups"], cut.FindAll(".deovr-card[aria-busy] .card-title").Select(t => t.TextContent));
        Assert.True(cut.Find(".deovr-card[aria-busy] button").HasAttribute("disabled"));
        Assert.Empty(cut.FindAll(".deovr-no-groups"));
        Assert.DoesNotContain("Loading…", cut.Markup);

        pending.SetResult(new DeoVrSettings());

        cut.WaitForElement("#deovr-enabled");
        Assert.Empty(cut.FindAll("[aria-busy]"));
    }

    [Fact]
    public void TheHandedOverFirstScreen_RoundTripsThroughJson_WithTheGroupsFilters()
    {
        var filter = new MovieGridFilter(
            Studios: ["S1"], Features: [MovieFeatureFilterOption.HasScenes], ActorIds: [3, 4], MatchAllGenres: true,
            ActorAttributes: ActorAttributeSelection.Empty with { CupSizes = ["E"] },
            Counts: MovieCountSelection.Empty with { Scenes = new IntRange(2, null) },
            ExcludedContentTypes: [MovieContentType.Uncensored]);
        var screen = new SettingsDeoVr.DeoVrFirstScreen(
            new DeoVrSettings { Enabled = true }, new DeoVrSettings { Enabled = true },
            [new DeoVrGroupDefinition(1, "VR", filter, new MovieGridSort("added", true, 0))]);

        var back = HandoverJson.RoundTrip(screen);

        var group = Assert.Single(back.Groups);
        Assert.True(back.Stored.Enabled);
        Assert.Equal(("VR", new MovieGridSort("added", true, 0)), (group.Name, group.Sort));
        // What the editor compares (and saves): the filter serialized as the group store keeps it.
        Assert.Equal(DeoVrGroupFilter.Serialize(filter), DeoVrGroupFilter.Serialize(group.Filter));
    }

    [Fact]
    public async Task SavingTheForm_EnablesDeoVr_AndShowsTheAddressToOpen()
    {
        var cut = RenderPage();
        Assert.False(cut.Find("#deovr-enabled").HasAttribute("checked"));
        Assert.DoesNotContain("In DeoVR, open", cut.Markup, StringComparison.Ordinal);

        cut.Find("#deovr-enabled").Change(true);
        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Equal("http://localhost/deovr", cut.Find(".deovr-address").TextContent));
        await using var db = await dbFactory.CreateDbContextAsync();
        var row = Assert.Single(db.DeoVrSettings);
        Assert.True(row.Enabled);
        Assert.Empty(cut.FindAll("#deovr-public-url"));
    }

    [Fact]
    public void AFieldSetByTheEnvironment_IsReadOnlyWithANote()
    {
        var cut = RenderPage(new() { ["DeoVr:Enabled"] = "true" });

        var toggle = cut.Find("#deovr-enabled");
        Assert.True(toggle.HasAttribute("disabled"));
        Assert.True(toggle.HasAttribute("checked"));
        Assert.Contains("DeoVr__Enabled", cut.Markup, StringComparison.Ordinal);
        Assert.True(cut.Find("button[type=submit]").HasAttribute("disabled"));
    }

    [Fact]
    public async Task AddingAGroup_SavesItWithTheChosenActor_AndListsIt()
    {
        int amyId;
        await using (var db = await dbFactory.CreateDbContextAsync())
        {
            var amy = new Actor { FirstName = "Amy" };
            var mide = new Movie { Code = "MIDE-400", Status = MovieStatus.Got };
            var ssni = new Movie { Code = "SSNI-081", Status = MovieStatus.Got };
            mide.MovieActors.Add(new MovieActor { Actor = amy });
            ssni.MovieActors.Add(new MovieActor { Actor = new Actor { FirstName = "Bea" } });
            db.Movies.AddRange(mide, ssni, new Movie { Code = "ABC-001", Status = MovieStatus.Missing });
            await db.SaveChangesAsync();
            db.MovieFiles.AddRange(
                new MovieFile { MovieId = mide.Id, FileName = "MIDE-400.mkv", IsPrimary = true },
                new MovieFile { MovieId = ssni.Id, FileName = "SSNI-081.mkv", IsPrimary = true });
            await db.SaveChangesAsync();
            amyId = amy.Id;
        }
        var cut = RenderPage();

        cut.FindAll("button").Single(b => b.TextContent.Contains("Add group", StringComparison.Ordinal)).Click();
        WaitForEditor(cut);
        Assert.Contains("2 Got movies with a local file match.", cut.Find(".deovr-match-count").TextContent, StringComparison.Ordinal);
        Assert.Empty(cut.FindAll(".deovr-editor .btn-group")); // no All/Missing/Got buttons
        cut.Find("#deovr-group-name").Input("Amy");
        cut.FindAll(".deovr-editor button").First(b => b.TextContent.StartsWith("Filter", StringComparison.Ordinal)).Click();
        cut.FindAll(".sort-dropdown-item").Single(b => b.TextContent.Trim().StartsWith("Actor", StringComparison.Ordinal)).Click();
        cut.FindAll(".sort-dropdown-item").Single(b => b.TextContent.Trim().StartsWith("Name", StringComparison.Ordinal)).Click();
        cut.FindAll(".sort-dropdown-subitem").Single(b => b.TextContent.Trim() == "Amy").Click();
        cut.WaitForAssertion(() => Assert.Contains("1 Got movie with a local file match.", cut.Find(".deovr-match-count").TextContent, StringComparison.Ordinal));
        cut.FindAll("button").Single(b => b.TextContent == "Save group").Click();

        cut.WaitForAssertion(() => Assert.Contains("Amy", cut.FindAll(".deovr-group")[1].TextContent, StringComparison.Ordinal));
        var group = (await new DeoVrGroupService(dbFactory).ListAsync())[1];
        Assert.Equal(("Amy", null), (group.Name, group.Filter.Status));
        Assert.Equal([amyId], group.Filter.ActorIds!);
        Assert.Empty(cut.FindAll(".deovr-editor"));
    }

    [Fact]
    public async Task EditingAGroupAndSavingWithoutChanges_KeepsItsSavedFilterAndSort()
    {
        var filter = new MovieGridFilter(
            Libraries: ["/lib/a", "/lib/b"],
            Resolutions: [MovieResolutionFilterOption.FourK],
            ScanTypes: [MovieScanTypeFilterOption.Interlaced],
            ContentTypes: [MovieContentType.Uncensored],
            Codecs: ["HEVC"],
            Studios: ["Moodyz"],
            Genres: ["Drama"],
            Features: [MovieFeatureFilterOption.HasSubtitles],
            Text: "abc",
            NfoDriftKinds: [NfoDriftKind.Unreadable],
            ActorAttributes: new ActorAttributeSelection { CupSizes = ["E"], Height = new IntRange(150, null) },
            ActorIds: [7],
            Counts: new MovieCountSelection { Scenes = new IntRange(1, null) },
            Ranges: new MovieRangeSelection { RuntimeMinutes = new IntRange(90, 150) },
            ExcludedStudios: ["Idea Pocket"],
            ExcludedGenres: ["Solo"],
            ExcludedActorIds: [9],
            Watched: new WatchedSelection { Plays = new IntRange(2, null), Last = LastWatchedFilter.PastMonth },
            VrFormats: ["VR180 SBS", "Flat"],
            ExcludedLibraries: ["/lib/c"]);
        var groups = new DeoVrGroupService(dbFactory);
        var id = await groups.SaveAsync(0, "Rich", filter, "code", false);
        var cut = RenderPage();

        cut.FindAll(".deovr-group").Single(g => g.TextContent.Contains("Rich", StringComparison.Ordinal))
            .QuerySelectorAll("button").Single(b => b.TextContent == "Edit").Click();
        WaitForEditor(cut);
        cut.FindAll("button").Single(b => b.TextContent == "Save group").Click();

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".deovr-editor")));
        var saved = (await groups.ListAsync()).Single(g => g.Id == id);
        Assert.Equal(("code", false), (saved.Sort.Field, saved.Sort.Descending));
        // Every filter field, so a new one can't be dropped unnoticed: it has to be set above and survive the editor,
        // or be listed as something a DeoVR group doesn't have.
        string[] notInDeoVr =
        [
            nameof(MovieGridFilter.Status), nameof(MovieGridFilter.CodePrefix), nameof(MovieGridFilter.ActorTagIds),
            nameof(MovieGridFilter.ExcludedActorTagIds), nameof(MovieGridFilter.ExcludedContentTypes),
            nameof(MovieGridFilter.MatchAllGenres), nameof(MovieGridFilter.MatchAllActorTags),
            nameof(MovieGridFilter.NonFavoritesOnly), nameof(MovieGridFilter.Labels),
            nameof(MovieGridFilter.Series), nameof(MovieGridFilter.Directors),
            nameof(MovieGridFilter.ReleasedFrom), nameof(MovieGridFilter.ReleasedTo),
            nameof(MovieGridFilter.MovieOrClipPlayed),
        ];
        foreach (var property in typeof(MovieGridFilter).GetProperties().Where(p => !notInDeoVr.Contains(p.Name)))
        {
            var expected = property.GetValue(filter);
            Assert.True(expected is not null, $"Set {property.Name} in this test's filter.");
            Assert.Equal(JsonSerializer.Serialize(expected), JsonSerializer.Serialize(property.GetValue(saved.Filter)));
        }
    }

    [Fact]
    public async Task WithEveryGroupDeleted_WarnsThatDeoVrListsNothing()
    {
        await new DeoVrGroupService(dbFactory).DeleteAsync(DeoVrGroup.AllMovies.Id);

        var cut = RenderPage();

        Assert.Contains("DeoVR has nothing to list", cut.Find(".deovr-no-groups").TextContent, StringComparison.Ordinal);
        Assert.Empty(cut.FindAll(".deovr-group"));
    }

    [Fact]
    public void SavingAGroupWithoutAName_ShowsAnError()
    {
        var cut = RenderPage();

        cut.FindAll("button").Single(b => b.TextContent.Contains("Add group", StringComparison.Ordinal)).Click();
        WaitForEditor(cut);
        cut.FindAll("button").Single(b => b.TextContent == "Save group").Click();

        Assert.Contains("Give the group a name.", cut.Find(".alert-danger").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DeletingAGroup_AsksFirst_ThenRemovesIt()
    {
        var groups = new DeoVrGroupService(dbFactory);
        await groups.SaveAsync(0, "B", new MovieGridFilter(), "added", true);
        var cut = RenderPage();
        Assert.Equal("All movies", cut.FindAll(".deovr-group")[0].TextContent.Trim()[..10]);

        cut.FindAll(".deovr-group")[0].QuerySelectorAll("button").Single(b => b.TextContent == "Delete").Click();
        cut.Find(".delete-confirm-confirm-btn").Click();

        cut.WaitForAssertion(() => Assert.Equal(["B"], cut.FindAll(".deovr-group").Select(g => g.TextContent.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)[0])));
        Assert.Equal(["B"], (await groups.ListAsync()).Select(g => g.Name));
    }

    /// <summary>"title" was a sort until #626: input kept by the browser across the update falls back to the default.</summary>
    [Theory]
    [InlineData("code", false, "code", false)]
    [InlineData("title", false, "added", true)]
    public async Task AResumedCircuit_BringsBackANewGroupsInput(string sortField, bool sortDescending, string expectedField, bool expectedDescending)
    {
        CircuitSnapshot.Of(("deovr-group", new { id = 0, name = "" }), ("deovr-group-input", new { name = "Typed", filter = new { text = "abc" }, sortField, sortDescending })).Start(this);

        var cut = RenderPage();
        WaitForEditor(cut);

        Assert.Equal("New group", cut.Find(".deovr-editor h6").TextContent);
        Assert.Equal("Typed", cut.Find(".deovr-name").GetAttribute("value"));
        cut.FindAll("button").Single(b => b.TextContent == "Save group").Click();
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".deovr-editor")));
        var group = (await new DeoVrGroupService(dbFactory).ListAsync()).Single(g => g.Name == "Typed");
        Assert.Equal(("abc", expectedField, expectedDescending), (group.Filter.Text, group.Sort.Field, group.Sort.Descending));
    }

    [Fact]
    public void AResumedCircuit_WhoseGroupWasDeletedMeanwhile_SaysSo_AndDoesNotPutItsInputInAnother()
    {
        CircuitSnapshot.Of(("deovr-group", new { id = 999, name = "Gone" }), ("deovr-group-input", new { name = "Typed" })).Start(this);

        var cut = RenderPage();
        Assert.Contains("\"Gone\" was deleted", cut.Find(".alert-danger").TextContent);
        Assert.Empty(cut.FindAll(".deovr-editor"));

        cut.FindAll("button").Single(b => b.TextContent == "Edit").Click();
        WaitForEditor(cut);
        Assert.Equal("All movies", cut.Find(".deovr-name").GetAttribute("value"));
    }

    [Fact]
    public void AGroupThatCantBeOpened_SaysWhy()
    {
        var query = Substitute.For<IMovieGridQueryService>();
        query.GetLibraryOptionsAsync(Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("database is locked"));
        Services.AddSingleton(query);
        var cut = RenderPage();

        cut.FindAll("button").Single(b => b.TextContent.Contains("Add group", StringComparison.Ordinal)).Click();

        cut.WaitForAssertion(() => Assert.Equal("Could not open the group: database is locked", cut.Find(".alert-danger").TextContent));
        Assert.Empty(cut.FindAll(".deovr-editor"));
    }

    [Fact]
    public void AMatchCountThatFails_SaysWhy_InsteadOfCountingForever()
    {
        var query = Substitute.For<IMovieGridQueryService>();
        var real = TestServices.MovieGridQueryService(dbFactory);
        query.GetLibraryOptionsAsync(Arg.Any<CancellationToken>()).Returns(_ => real.GetLibraryOptionsAsync());
        query.GetActorOptionsWithFilesAsync(Arg.Any<CancellationToken>()).Returns(_ => real.GetActorOptionsWithFilesAsync());
        query.CountWithFilesAsync(default!).ThrowsAsyncForAnyArgs(new InvalidOperationException("database is locked"));
        Services.AddSingleton(query);
        var cut = RenderPage();

        cut.FindAll("button").Single(b => b.TextContent.Contains("Add group", StringComparison.Ordinal)).Click();

        cut.WaitForAssertion(() => Assert.Equal("Could not count the movies: database is locked", cut.Find(".deovr-editor .alert-danger").TextContent));
        Assert.DoesNotContain("Counting…", cut.Markup);
    }
}

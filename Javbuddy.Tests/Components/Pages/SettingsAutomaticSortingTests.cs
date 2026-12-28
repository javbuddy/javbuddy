using AngleSharp.Html.Dom;
using Bunit;
using Javbuddy.Components.Pages;
using Javbuddy.Models;
using Javbuddy.Services.Prowlarr;
using Javbuddy.Services.Torrents.SortQueue;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace Javbuddy.Tests.Components.Pages;

public sealed class SettingsAutomaticSortingTests : InteractiveBunitContext
{
    private readonly TestDbContextFactory dbFactory = TestDbContextFactory.ForComponents();

    private readonly IProwlarrClient prowlarr = Substitute.For<IProwlarrClient>();

    private readonly BunitJSModuleInterop script;

    public SettingsAutomaticSortingTests()
    {
        script = JSInterop.SetupModule("./Components/Pages/SettingsAutomaticSorting.razor.js");
        script.Mode = JSRuntimeMode.Loose;
        prowlarr.GetTorrentIndexersAsync(Arg.Any<CancellationToken>()).Returns([]);
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing) dbFactory.Dispose();
    }

    private AutomaticSortSettingsService UseSettings(params (string Key, string? Value)[] config)
    {
        var configuration = TestConfig.Of(config.ToDictionary(c => c.Key, c => c.Value));
        var service = new AutomaticSortSettingsService(dbFactory, configuration, TestServices.TorrentChangeNotifier());
        Services.AddSingleton<IConfiguration>(configuration);
        Services.AddSingleton<IAutomaticSortSettingsService>(service);
        Services.AddSingleton(prowlarr);
        return service;
    }

    private static readonly (string, string?)[] TwoDestinations =
    [
        ("Javinizer:DestinationAliases:0:Name", "jav"), ("Javinizer:DestinationAliases:0:Path", "/media/jav"),
        ("Javinizer:DestinationAliases:1:Name", "vr"), ("Javinizer:DestinationAliases:1:Path", "/media/vr"),
    ];

    private static bool IsChecked(IRenderedComponent<SettingsAutomaticSorting> cut, string id) => ((IHtmlInputElement)cut.Find("#" + id)).IsChecked;

    [Fact]
    public async Task SortingAndDeletingStartOff_AndTheFormSavesEverything()
    {
        using (var db = dbFactory.CreateDbContext())
        {
            db.TorrentDownloads.Add(new TorrentDownload { Movie = new Movie { Code = "ABCD-123" }, MovieCode = "ABCD-123", Indexer = "Indexer A" });
            db.SaveChanges();
        }

        var service = UseSettings(TwoDestinations);
        var cut = Render<SettingsAutomaticSorting>();
        Assert.True(IsChecked(cut, "automatic-prepare"));
        Assert.True(IsChecked(cut, "automatic-only-missing"));
        Assert.False(IsChecked(cut, "automatic-sort"));
        Assert.False(IsChecked(cut, "automatic-delete"));

        cut.Find("#automatic-sort").Change(true);
        cut.Find("#automatic-delete").Change(true);
        cut.Find("#automatic-destination").Change("/media/vr");
        cut.Find("#automatic-indexer-0").Change(true);
        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Contains("Saved.", cut.Markup));
        var saved = await service.GetEffectiveAsync();
        Assert.Equal((true, true, true, "/media/vr"), (saved.PrepareFinished, saved.SortWhenReady, saved.DeleteAfterSorting, saved.Destination));
        Assert.Equal(["Indexer A"], saved.ExcludedIndexers);
        Assert.True(IsChecked(cut, "automatic-indexer-0"));
    }

    [Fact]
    public void LeavingWarns_OnlyWhileSomethingIsUnsaved()
    {
        UseSettings(TwoDestinations);
        var cut = Render<SettingsAutomaticSorting>();
        bool Unsaved() => (bool)script.Invocations["setUnsaved"].Last().Arguments[0]!;
        cut.WaitForAssertion(() => Assert.False(Unsaved()));

        cut.Find("#automatic-delete").Change(true);
        Assert.True(Unsaved());

        cut.Find("form").Submit();
        cut.WaitForAssertion(() => Assert.Contains("Saved.", cut.Markup));
        cut.WaitForAssertion(() => Assert.False(Unsaved()));
    }

    [Fact]
    public void SortingWithoutLookingUp_SaysWhatIsSorted()
    {
        UseSettings(TwoDestinations);
        var cut = Render<SettingsAutomaticSorting>();
        cut.Find("#automatic-sort").Change(true);
        Assert.Empty(cut.FindAll(".automatic-only-looked-up"));

        cut.Find("#automatic-prepare").Change(false);

        Assert.StartsWith("Only downloads you look up yourself are sorted", cut.Find(".automatic-only-looked-up").TextContent);
    }

    [Fact]
    public void OpenedFromASortPage_LeadsBackThere()
    {
        UseSettings(TwoDestinations);
        Services.GetRequiredService<Microsoft.AspNetCore.Components.NavigationManager>().NavigateTo(SettingsAutomaticSorting.UrlFromSort(7));

        Assert.Equal("/activity/sort/7", Render<SettingsAutomaticSorting>().Find(".automatic-toolbar a").GetAttribute("href"));
    }

    [Fact]
    public void AFieldSetByItsEnvironmentVariable_IsReadOnly()
    {
        UseSettings([.. TwoDestinations, ("AutomaticSorting:SortWhenReady", "true")]);

        var cut = Render<SettingsAutomaticSorting>();

        Assert.True(IsChecked(cut, "automatic-sort"));
        Assert.True(cut.Find("#automatic-sort").HasAttribute("disabled"));
        Assert.Contains("AutomaticSorting__SortWhenReady", cut.Markup);
        Assert.False(cut.Find("#automatic-delete").HasAttribute("disabled"));
    }

    [Fact]
    public void WithoutADestination_ItSaysWhatIsMissing()
    {
        UseSettings();

        var cut = Render<SettingsAutomaticSorting>();

        Assert.Empty(cut.FindAll("#automatic-destination"));
        Assert.Contains("Javinizer__DestinationAliases", cut.Markup);
    }

    [Fact]
    public async Task SeedRules_NeedATrackerAndAGoal()
    {
        var service = UseSettings(TwoDestinations);
        var cut = Render<SettingsAutomaticSorting>();

        cut.FindAll("button").Single(b => b.TextContent == "Add a tracker").Click();
        cut.Find(".automatic-seed-rule input").Change(" Indexer A ");
        cut.Find("form").Submit();
        cut.WaitForAssertion(() => Assert.Contains("each line needs a tracker and a ratio or days", cut.Markup));

        cut.FindAll(".automatic-seed-rule input")[1].Change("1.5");
        cut.Find("form").Submit();
        cut.WaitForAssertion(() => Assert.Contains("Saved.", cut.Markup));
        Assert.Equal([new SeedRule { Tracker = "Indexer A", Ratio = 1.5 }], (await service.GetEffectiveAsync()).SeedRules);

        cut.Find("button[aria-label='Remove Indexer A']").Click();
        cut.Find("form").Submit();
        cut.WaitForAssertion(() => Assert.Contains("Saved.", cut.Markup));
        Assert.Empty((await service.GetStoredAsync()).SeedRules);
    }

    [Fact]
    public async Task AResumedCircuit_BringsBackTheUnsavedInput()
    {
        var service = UseSettings([.. TwoDestinations, ("AutomaticSorting:DeleteAfterSorting", "false")]);
        await service.SaveAsync(new AutomaticSortSettings { PrepareFinished = false });
        CircuitSnapshot.Of(("automatic-sorting-settings", new { sortWhenReady = true, deleteAfterSorting = true, seedRules = new[] { new { tracker = "Indexer A", days = 7 } } })).Start(this);

        var cut = Render<SettingsAutomaticSorting>();

        Assert.True(IsChecked(cut, "automatic-sort"));
        Assert.False(IsChecked(cut, "automatic-prepare"));
        cut.Find("form").Submit();
        cut.WaitForAssertion(() => Assert.Contains("Saved.", cut.Markup));
        var saved = await service.GetStoredAsync();
        Assert.Equal((true, false, false), (saved.SortWhenReady, saved.PrepareFinished, saved.DeleteAfterSorting));
        Assert.Equal([new SeedRule { Tracker = "Indexer A", Days = 7 }], saved.SeedRules);
    }

    [Fact]
    public async Task ProwlarrsIndexers_AreOfferedInBothLists_WithoutThePageWaitingForThem()
    {
        var service = UseSettings(TwoDestinations);
        await service.SaveAsync(new AutomaticSortSettings { ExcludedIndexers = ["indexer b", "Old one"] });
        var answer = new TaskCompletionSource<IReadOnlyList<string>>();
        prowlarr.GetTorrentIndexersAsync(Arg.Any<CancellationToken>()).Returns(answer.Task);

        var cut = Render<SettingsAutomaticSorting>();
        Assert.Equal(["indexer b", "Old one"], Offered());
        cut.Find("#automatic-sort").Change(true);

        answer.SetResult(["Indexer A", "Indexer B"]);

        cut.WaitForAssertion(() => Assert.Equal(["Indexer A", "indexer b", "Old one"], Offered()));
        Assert.Equal(Offered(), cut.FindAll("label[for^='automatic-indexer-']").Select(l => l.TextContent));
        Assert.Equal((false, true), (IsChecked(cut, "automatic-indexer-0"), IsChecked(cut, "automatic-indexer-1")));
        cut.Find("#automatic-indexer-0").Change(true);
        cut.Find("form").Submit();
        cut.WaitForAssertion(() => Assert.Contains("Saved.", cut.Markup));
        var saved = await service.GetStoredAsync();
        Assert.True(saved.SortWhenReady);
        Assert.Equal(["indexer b", "Old one", "Indexer A"], saved.ExcludedIndexers);

        IEnumerable<string?> Offered() => cut.FindAll("#automatic-seed-trackers option").Select(o => o.GetAttribute("value"));
    }

    [Fact]
    public void WithoutAnyIndexer_ItSaysWhereTheyComeFrom()
    {
        UseSettings(TwoDestinations);

        var cut = Render<SettingsAutomaticSorting>();

        cut.WaitForAssertion(() => Assert.Contains("The ones set up in Prowlarr show up here", cut.Markup));
    }
}

using AngleSharp.Html.Dom;
using Bunit;
using Javbuddy.Components.Pages;
using Javbuddy.Models;
using Javbuddy.Services.Torrents.SortQueue;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Javbuddy.Tests.Components.Pages;

public sealed class SettingsAutomaticSortingTests : InteractiveBunitContext
{
    private readonly TestDbContextFactory dbFactory = TestDbContextFactory.ForComponents();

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
}

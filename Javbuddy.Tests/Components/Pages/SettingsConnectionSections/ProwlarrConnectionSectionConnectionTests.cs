using Bunit;
using Javbuddy.Components.Pages.SettingsConnectionSections;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Prowlarr;
using Javbuddy.Services.Settings;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace Javbuddy.Tests.Components.Pages.SettingsConnectionSections;

public class ProwlarrConnectionSectionConnectionTests : InteractiveBunitContext
{
    private readonly TestDbContextFactory dbFactory = TestDbContextFactory.ForComponents();

    protected override void Dispose(bool disposing)
    {
        if (disposing) dbFactory.Dispose();
        base.Dispose(disposing);
    }

    private IProwlarrClient SetUpServices(IConfiguration? configuration = null)
    {
        Services.AddSingleton<IDbContextFactory<AppDbContext>>(dbFactory);
        Services.AddSingleton<IConnectionSettingsSaveService>(TestServices.ConnectionSettingsSaveService(dbFactory));
        Services.AddSingleton(configuration ?? TestConfig.Empty);

        var prowlarrClient = Substitute.For<IProwlarrClient>();
        prowlarrClient.GetTorrentIndexersAsync(Arg.Any<CancellationToken>()).Returns(["Alpha", "Beta"]);
        Services.AddSingleton(prowlarrClient);
        return prowlarrClient;
    }

    [Fact]
    public void WhenConnectionSucceeds_RendersVersion()
    {
        var prowlarrClient = SetUpServices();
        prowlarrClient.TestConnectionAsync(Arg.Any<CancellationToken>())
            .Returns(new ConnectionTestResult(true, "Connected successfully.", "1.24.3.4754"));

        var cut = Render<ProwlarrConnectionSection>();
        var testButton = cut.FindAll("button").First(b => b.TextContent.Trim() == "Test connection");
        testButton.Click();

        cut.WaitForAssertion(() =>
        {
            var alert = cut.Find(".alert-success");
            Assert.Contains("Connected successfully.", alert.TextContent);
            Assert.Contains("Server version:", alert.TextContent);
            Assert.Contains("1.24.3.4754", alert.TextContent);
        });
    }

    [Fact]
    public void WhenConnectionSucceeds_WithoutVersion_OnlyRendersSuccessMessage()
    {
        var prowlarrClient = SetUpServices();
        prowlarrClient.TestConnectionAsync(Arg.Any<CancellationToken>())
            .Returns(new ConnectionTestResult(true, "Connected successfully."));

        var cut = Render<ProwlarrConnectionSection>();
        var testButton = cut.FindAll("button").First(b => b.TextContent.Trim() == "Test connection");
        testButton.Click();

        cut.WaitForAssertion(() =>
        {
            var alert = cut.Find(".alert-success");
            Assert.Contains("Connected successfully.", alert.TextContent);
            Assert.DoesNotContain("Server version:", alert.TextContent);
        });
    }

    [Fact]
    public void WhenConnectionFails_RendersDangerAlert_WithoutDetails()
    {
        var prowlarrClient = SetUpServices();
        prowlarrClient.TestConnectionAsync(Arg.Any<CancellationToken>())
            .Returns(new ConnectionTestResult(false, "Reached the server, but the API key was rejected."));

        var cut = Render<ProwlarrConnectionSection>();
        var testButton = cut.FindAll("button").First(b => b.TextContent.Trim() == "Test connection");
        testButton.Click();

        cut.WaitForAssertion(() =>
        {
            var alert = cut.Find(".alert-danger");
            Assert.Contains("Reached the server, but the API key was rejected.", alert.TextContent);
            Assert.DoesNotContain("Server version:", cut.Markup);
        });
    }

    [Fact]
    public async Task WhenEnvConfigured_TestConnection_DoesNotPersistTheEnvValuesToTheDatabase()
    {
        Services.AddSingleton<IDbContextFactory<AppDbContext>>(dbFactory);
        Services.AddSingleton<IConnectionSettingsSaveService>(TestServices.ConnectionSettingsSaveService(dbFactory));
        Services.AddSingleton<IConfiguration>(TestConfig.Of(
            ("Prowlarr:BaseUrl", "http://env:9696"),
            ("Prowlarr:ApiKey", "env-secret")));
        var prowlarrClient = Substitute.For<IProwlarrClient>();
        prowlarrClient.TestConnectionAsync(Arg.Any<CancellationToken>()).Returns(new ConnectionTestResult(true, "Connected successfully.", "1.0"));
        Services.AddSingleton(prowlarrClient);

        var cut = Render<ProwlarrConnectionSection>();
        cut.FindAll("button").First(b => b.TextContent.Trim() == "Test connection").Click();

        cut.WaitForAssertion(() => Assert.Contains("Connected successfully.", cut.Markup));
        // The editable external URL is saved first; the env-locked fields are not.
        await using var db = await dbFactory.CreateDbContextAsync();
        var row = await db.ProwlarrSettings.SingleOrDefaultAsync();
        Assert.Null(row?.BaseUrl);
        Assert.Null(row?.ApiKey);
    }

    [Fact]
    public async Task WhenOnlyTheApiKeyComesFromTheEnvironment_TheUrlIsSavedAndTheKeyIsNot()
    {
        Services.AddSingleton<IDbContextFactory<AppDbContext>>(dbFactory);
        Services.AddSingleton<IConnectionSettingsSaveService>(TestServices.ConnectionSettingsSaveService(dbFactory));
        Services.AddSingleton<IConfiguration>(TestConfig.Of(("Prowlarr:ApiKey", "env-secret")));
        Services.AddSingleton(Substitute.For<IProwlarrClient>());

        var cut = Render<ProwlarrConnectionSection>();
        var inputs = cut.FindAll("input.form-control");
        Assert.Equal([false, false, true], inputs.Select(i => i.HasAttribute("disabled")));
        Assert.DoesNotContain("env-secret", cut.Markup);
        cut.FindAll("input.form-control")[0].Change("http://prowlarr:9696");
        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Contains("Saved.", cut.Markup));
        await using var db = await dbFactory.CreateDbContextAsync();
        var row = await db.ProwlarrSettings.SingleAsync();
        Assert.Equal(("http://prowlarr:9696", null), (row.BaseUrl, row.ApiKey));
    }

    [Fact]
    public void WhenTheClientThrows_TestingIsCleared()
    {
        var prowlarrClient = SetUpServices();
        prowlarrClient.TestConnectionAsync(Arg.Any<CancellationToken>()).Returns<ConnectionTestResult>(_ => throw new InvalidOperationException("boom"));

        var cut = Render<ProwlarrConnectionSection>();
        try { cut.FindAll("button").First(b => b.TextContent.Trim() == "Test connection").Click(); } catch (InvalidOperationException) { }

        Assert.DoesNotContain("Testing…", cut.Markup);
    }

    [Fact]
    public async Task TheSearchForWantedMovies_IsOffAtFirst_AndSavedWhenTicked()
    {
        SetUpServices();
        var cut = Render<ProwlarrConnectionSection>();
        Assert.False(cut.Find("#prowlarr-search-wanted").HasAttribute("checked"));

        cut.Find("#prowlarr-search-wanted").Change(true);
        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Contains("Saved.", cut.Markup));
        await using var db = await dbFactory.CreateDbContextAsync();
        Assert.True((await db.ProwlarrSettings.SingleAsync()).SearchWantedMovies);
    }

    [Fact]
    public async Task HowTheSearchWorks_ShowsOnlyWhileItIsOn_AndIsSaved()
    {
        SetUpServices();
        var cut = Render<ProwlarrConnectionSection>();
        Assert.Empty(cut.FindAll(".wanted-search"));

        cut.Find("#prowlarr-search-wanted").Change(true);
        Assert.False(cut.Find(".wanted-search details").HasAttribute("open"));
        cut.Find("#prowlarr-search-interval").Change("6");
        cut.Find("#prowlarr-minimum-seeders").Change("3");
        cut.Find("#prowlarr-searches-per-run").Change("25");
        cut.Find("#prowlarr-search-again").Change("Weekly");
        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Contains("Saved.", cut.Markup));
        await using var db = await dbFactory.CreateDbContextAsync();
        var row = await db.ProwlarrSettings.SingleAsync();
        Assert.Equal((6, 3, 25, WantedSearchAgain.Weekly), (row.SearchIntervalHours, row.MinimumSeeders, row.SearchesPerRun, row.SearchAgain));
        Assert.Empty(row.SearchIndexers);
    }

    [Fact]
    public async Task UntickingAllIndexers_ListsThemTicked_AndSavesTheOnesLeft()
    {
        SetUpServices();
        var cut = Render<ProwlarrConnectionSection>();
        cut.Find("#prowlarr-search-wanted").Change(true);
        cut.WaitForAssertion(() => Assert.False(cut.Find("#prowlarr-indexers-all").HasAttribute("disabled")));
        Assert.Empty(cut.FindAll("#prowlarr-indexer-0"));

        cut.Find("#prowlarr-indexers-all").Change(false);
        Assert.True(cut.Find("#prowlarr-indexer-0").HasAttribute("checked"));
        cut.Find("#prowlarr-indexer-0").Change(false);
        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Contains("Saved.", cut.Markup));
        await using var db = await dbFactory.CreateDbContextAsync();
        Assert.Equal(["Beta"], (await db.ProwlarrSettings.SingleAsync()).SearchIndexers);

        // None left isn't saved, as that would search all of them; another can still be picked.
        cut.Find("#prowlarr-indexer-1").Change(false);
        cut.Find("form").Submit();
        cut.WaitForAssertion(() => Assert.Contains("at least one indexer", cut.Find("[role=alert]").TextContent));
        cut.Find("#prowlarr-indexer-0").Change(true);
        cut.Find("form").Submit();
        cut.WaitForAssertion(() => Assert.Contains("Saved.", cut.Markup));
        await using var after = await dbFactory.CreateDbContextAsync();
        Assert.Equal(["Alpha"], (await after.ProwlarrSettings.SingleAsync()).SearchIndexers);
    }

    [Fact]
    public async Task AnOlderIndexerRequest_DoesNotReplaceANewerOne()
    {
        var prowlarr = SetUpServices();
        var first = new TaskCompletionSource<IReadOnlyList<string>>();
        prowlarr.GetTorrentIndexersAsync(Arg.Any<CancellationToken>()).Returns(first.Task, Task.FromResult<IReadOnlyList<string>>(["Alpha"]));
        var cut = Render<ProwlarrConnectionSection>();
        cut.Find("#prowlarr-search-wanted").Change(true);

        cut.Find("form").Submit();
        cut.WaitForAssertion(() => Assert.False(cut.Find("#prowlarr-indexers-all").HasAttribute("disabled")));
        await cut.InvokeAsync(() => first.SetResult([]));
        cut.Render();

        Assert.False(cut.Find("#prowlarr-indexers-all").HasAttribute("disabled"));
    }

    [Fact]
    public async Task TestConnection_DoesNotSaveAWrongMinimum_AndTurningTheSearchOffDropsIt()
    {
        var prowlarr = SetUpServices();
        var cut = Render<ProwlarrConnectionSection>();
        cut.Find("#prowlarr-search-wanted").Change(true);
        cut.Find("#prowlarr-minimum-seeders").Change("0");

        cut.FindAll("button").First(b => b.TextContent.Trim() == "Test connection").Click();
        cut.WaitForAssertion(() => Assert.Contains("Minimum seeders", cut.Find("[role=alert]").TextContent));
        await prowlarr.DidNotReceiveWithAnyArgs().TestConnectionAsync();

        cut.Find("#prowlarr-search-wanted").Change(false);
        cut.Find("form").Submit();
        cut.WaitForAssertion(() => Assert.Contains("Saved.", cut.Markup));
        await using var db = await dbFactory.CreateDbContextAsync();
        Assert.Equal(1, (await db.ProwlarrSettings.SingleAsync()).MinimumSeeders);
    }

    [Fact]
    public void IndexersFromNumberedVariables_AreUsedAndLocked()
    {
        SetUpServices(TestConfig.Of(("Prowlarr:SearchWantedMovies", "true"), ("Prowlarr:SearchIndexers:0", "Beta"), ("Prowlarr:SearchIndexers:1", "One, two")));

        var cut = Render<ProwlarrConnectionSection>();

        cut.WaitForAssertion(() => Assert.Equal(["Alpha", "Beta", "One, two"], cut.FindAll("[id^=prowlarr-indexer-] + label").Select(l => l.TextContent)));
        Assert.Equal([false, true, true], cut.FindAll("[id^=prowlarr-indexer-]").Select(i => i.HasAttribute("checked")));
        Assert.True(cut.Find("#prowlarr-indexers-all").HasAttribute("disabled"));
    }

    [Fact]
    public async Task AChangedAdvancedSetting_OpensAdvanced_AndANumberOutsideTheChoicesIsKept()
    {
        SetUpServices();
        await dbFactory.AddAsync(new ProwlarrSettings { SearchWantedMovies = true, SearchesPerRun = 7 });

        var cut = Render<ProwlarrConnectionSection>();

        Assert.True(cut.Find(".wanted-search details").HasAttribute("open"));
        Assert.Contains("Up to 7", cut.Find("#prowlarr-searches-per-run").TextContent);
    }

    [Fact]
    public async Task AMinimumOfNoSeeders_IsNotSaved()
    {
        SetUpServices();
        var cut = Render<ProwlarrConnectionSection>();
        cut.Find("#prowlarr-search-wanted").Change(true);

        cut.Find("#prowlarr-minimum-seeders").Change("0");
        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".validation-message")));
        await using var db = await dbFactory.CreateDbContextAsync();
        Assert.False(await db.ProwlarrSettings.AnyAsync());
    }

    [Theory]
    [InlineData(false, true, true)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    public async Task TurningTheSearchOn_StartsItAtOnce(bool wasOn, bool isOn, bool started)
    {
        SetUpServices();
        var wanted = Substitute.For<IWantedReleaseService>();
        wanted.IsEnabledAsync(Arg.Any<CancellationToken>()).Returns(wasOn, isOn);
        Services.AddSingleton(wanted);
        // A queued run looks its task up by name.
        var task = Substitute.For<Javbuddy.Services.Tasks.IScheduledTask>();
        var lookedUp = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        task.Name.Returns(_ =>
        {
            lookedUp.TrySetResult();
            return "";
        });
        Services.AddSingleton(task);
        var cut = Render<ProwlarrConnectionSection>();

        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Contains("Saved.", cut.Markup));
        // The run starts in the background, without a render for WaitForAssertion to look again on. One that doesn't start
        // would have been queued by now, before "Saved.": waiting for the queue to stop makes sure it had its chance.
        if (started) await lookedUp.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await Services.GetRequiredService<BackgroundJobRunner>().StopAsync(CancellationToken.None);
        Assert.Equal(started, lookedUp.Task.IsCompleted);
    }
}

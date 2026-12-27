using System.Text.RegularExpressions;
using Javbuddy.E2ETests.Fixtures;
using Javbuddy.E2ETests.Fixtures.FakeServices;
using Javbuddy.E2ETests.Support;
using Javbuddy.Models;
using Javbuddy.Services.Javinizer;
using Microsoft.EntityFrameworkCore;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Javbuddy.E2ETests.Flows;

/// <summary>A form's unsaved input comes back when the circuit resumes after a long disconnect, over the values saved
/// meanwhile. The settings tests change the shared database, so each puts back what it found.</summary>
[Collection(E2ECollection.Name)]
public sealed class UnsavedInputResumeFlowTests
{
    private readonly E2EFixture fixture;

    public UnsavedInputResumeFlowTests(E2EFixture fixture)
    {
        this.fixture = fixture;
        fixture.ResetFakes();
    }

    [Fact]
    public async Task ActorEdit_KeepsTheInput_OverWhatWasSavedMeanwhile_AndAReloadDropsIt()
    {
        var actor = await DbSeeding.SeedActorAsync(fixture.DbFactory, "UnsavedInput");
        var page = await fixture.NewPageAsync();
        await page.GotoInteractiveAsync($"/actors/{Uri.EscapeDataString(actor.DisplayName)}/edit");
        await FillAsync(page.Locator("#actor-height"), "163");
        await page.GetByRole(AriaRole.Button, new() { Name = "+ Add dated cup size" }).ClickAsync();
        await FillAsync(page.GetByLabel("Effective from"), "2020-01-01");
        await page.GetByLabel("Cup size from this date").SelectOptionAsync("D");

        await PauseAsync(page);
        await using (var db = await fixture.DbFactory.CreateDbContextAsync())
        {
            await db.Actors.Where(a => a.Id == actor.Id).ExecuteUpdateAsync(a => a.SetProperty(x => x.Waist, 58).SetProperty(x => x.HeightCm, 150));
        }
        await ResumeAsync(page);

        await Expect(page.Locator("#actor-waist")).ToHaveValueAsync("58");
        await Expect(page.Locator("#actor-height")).ToHaveValueAsync("163");
        await Expect(page.GetByLabel("Effective from")).ToHaveValueAsync("2020-01-01");

        // A second disconnect keeps it too.
        await PauseAsync(page);
        await ResumeAsync(page);
        await Expect(page.Locator("#actor-waist")).ToHaveValueAsync("58");
        await Expect(page.Locator("#actor-height")).ToHaveValueAsync("163");

        await page.ReloadAsync();
        await Expect(page.Locator("#actor-height")).ToBeEnabledAsync();
        await Expect(page.Locator("#actor-height")).ToHaveValueAsync("150");
        await page.AssertNoBlazorErrorAsync();
    }

    [Fact]
    public async Task Connections_KeepTheOpenFormsInput_ButNeverATypedKey()
    {
        await DbSeeding.SeedProwlarrSettingsAsync(fixture.App.Services, "http://saved:9696", "saved-key");
        var page = await fixture.NewPageAsync();
        await page.GotoInteractiveAsync("/settings/connections");
        await page.Locator(".status-tile", new() { HasText = "Prowlarr" }).ClickAsync();
        await FillAsync(page.Locator("#prowlarr-base-url"), "http://typed:9696");
        await FillAsync(page.Locator("#prowlarr-api-key"), "typed-key");

        await PauseAsync(page);
        await using (var db = await fixture.DbFactory.CreateDbContextAsync())
        {
            await db.ProwlarrSettings.ExecuteUpdateAsync(s => s.SetProperty(x => x.ExternalUrl, "https://changed.example"));
        }
        await ResumeAsync(page);

        await Expect(page.Locator("#prowlarr-external-url")).ToHaveValueAsync("https://changed.example");
        await Expect(page.Locator("#prowlarr-base-url")).ToHaveValueAsync("http://typed:9696");
        await Expect(page.Locator("#prowlarr-api-key")).ToHaveValueAsync("");
        await Expect(page.Locator(".slide-over-drawer-panel")).ToContainTextAsync("Type it again");

        await page.Locator(".slide-over-drawer-panel").GetByRole(AriaRole.Button, new() { Name = "Save", Exact = true }).ClickAsync();
        await Expect(page.Locator(".slide-over-drawer-panel .alert-success")).ToBeVisibleAsync();
        await using (var db = await fixture.DbFactory.CreateDbContextAsync())
        {
            var saved = await db.ProwlarrSettings.SingleAsync();
            Assert.Equal(("http://typed:9696", "https://changed.example", "saved-key"), (saved.BaseUrl, saved.ExternalUrl, saved.ApiKey));
            await db.ProwlarrSettings.ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task DeoVr_KeepsTheGroupBeingEdited()
    {
        var name = $"Unsaved {Guid.NewGuid():N}"[..16];
        var movie = await DbSeeding.SeedMovieAsync(fixture.DbFactory, $"DVR-{Guid.NewGuid():N}"[..12], status: MovieStatus.Got);
        await using (var db = await fixture.DbFactory.CreateDbContextAsync())
        {
            db.Add(new DeoVrGroup { Name = name });
            db.Add(new MovieFile { MovieId = movie.Id, FileName = "movie.mp4", IsPrimary = true });
            await db.SaveChangesAsync();
        }
        try
        {
            var page = await fixture.NewPageAsync();
            await page.GotoInteractiveAsync("/settings/deovr");
            await page.Locator(".deovr-group", new() { HasText = name }).GetByRole(AriaRole.Button, new() { Name = "Edit" }).ClickAsync();
            await Expect(page.Locator(".deovr-match-count")).ToHaveTextAsync(new Regex("^[1-9]"));
            await page.Locator(".deovr-name").FillAsync($"{name} typed");
            await page.Locator(".deovr-editor input[type=search]").FillAsync("abc");
            // Debounced: the count for it means that the server has it.
            await Expect(page.Locator(".deovr-match-count")).ToHaveTextAsync("0 Got movies with a local file match.");

            await PauseAsync(page);
            await ResumeAsync(page);

            await Expect(page.Locator(".deovr-name")).ToHaveValueAsync($"{name} typed");
            await Expect(page.Locator(".deovr-editor input[type=search]")).ToHaveValueAsync("abc");
            await Expect(page.Locator(".deovr-editor h6")).ToHaveTextAsync($"Edit {name}");
        }
        finally
        {
            await using var db = await fixture.DbFactory.CreateDbContextAsync();
            await db.DeoVrGroups.Where(g => g.Name.StartsWith(name)).ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task Metadata_KeepsTheOpenDrawersInput()
    {
        var page = await fixture.NewPageAsync();
        await page.GotoInteractiveAsync("/settings/metadata");
        await page.Locator(".status-tile", new() { HasText = "minnano-av.com" }).ClickAsync();
        await FillAsync(page.Locator("#minnano-av-delay"), "1234");

        await PauseAsync(page);
        await ResumeAsync(page);

        await Expect(page.Locator("#minnano-av-delay")).ToHaveValueAsync("1234");
        await page.AssertNoBlazorErrorAsync();
    }

    // A drawer's section loads its own settings, after the page has loaded and opened the drawer again.
    [Fact]
    public async Task Metadata_KeepsTheInputOfASectionInADrawer()
    {
        var page = await fixture.NewPageAsync();
        await page.GotoInteractiveAsync("/settings/metadata");
        await page.Locator(".status-tile", new() { HasText = "Local Library" }).ClickAsync();
        var before = await page.Locator("#trickplay-keyframe-only").IsCheckedAsync();
        await page.Locator("#trickplay-keyframe-only").SetCheckedAsync(!before);

        await PauseAsync(page);
        await ResumeAsync(page);

        await Expect(page.Locator("#trickplay-keyframe-only")).ToBeCheckedAsync(new() { Checked = !before });
        await page.AssertNoBlazorErrorAsync();
    }

    [Fact]
    public async Task Backups_KeepTheInput()
    {
        var page = await fixture.NewPageAsync();
        await page.GotoInteractiveAsync("/system/backups");
        await FillAsync(page.Locator("#backup-retention"), "77");

        await PauseAsync(page);
        await ResumeAsync(page);

        await Expect(page.Locator("#backup-retention")).ToHaveValueAsync("77");
        await page.AssertNoBlazorErrorAsync();
    }

    [Theory]
    [InlineData("/add/new", "Code, e.g. VLVO-135", "NEW-590")]
    [InlineData("/actors/add/new", "First name, e.g. Sora", "Typed")]
    public async Task AddPages_KeepWhatWasTyped(string path, string placeholder, string typed)
    {
        var page = await fixture.NewPageAsync();
        await page.GotoInteractiveAsync(path);
        await FillAsync(page.GetByPlaceholder(placeholder), typed);

        await PauseAsync(page);
        await ResumeAsync(page);

        await Expect(page.GetByPlaceholder(placeholder)).ToHaveValueAsync(typed);
        await page.AssertNoBlazorErrorAsync();
    }

    [Fact]
    public async Task MovieMetadata_ReopensTheEditor_AndStillRefusesToSaveOverANewerValue()
    {
        var movie = await DbSeeding.SeedMovieAsync(fixture.DbFactory, "E2E-RESUME-META", MovieStatus.Got);
        var page = await fixture.NewPageAsync();
        await page.GotoInteractiveAsync($"/movies/{movie.Code}");
        await page.GetByRole(AriaRole.Button, new() { Name = "Edit metadata" }).ClickAsync();
        await FillAsync(page.Locator("#metadata-meta-title"), "My title");

        await PauseAsync(page);
        await using (var db = await fixture.DbFactory.CreateDbContextAsync())
        {
            await db.Movies.Where(m => m.Id == movie.Id).ExecuteUpdateAsync(m => m
                .SetProperty(x => x.MetaTitle, "Title elsewhere").SetProperty(x => x.MetaStudio, "Studio elsewhere"));
        }
        await ResumeAsync(page);

        await Expect(page.Locator("#metadata-meta-title")).ToHaveValueAsync("My title");
        await Expect(page.Locator("#metadata-studio")).ToHaveValueAsync("Studio elsewhere");
        await page.GetByRole(AriaRole.Dialog).GetByRole(AriaRole.Button, new() { Name = "Save", Exact = true }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Dialog).GetByRole(AriaRole.Alert)).ToContainTextAsync("Display Title is now “Title elsewhere”");
        await page.AssertNoBlazorErrorAsync();
    }

    [Fact]
    public async Task TorrentSort_ReopensTheMetadataEditor_WithTheEdits()
    {
        const string code = "E2E-RESUME-SORT";
        var movie = await DbSeeding.SeedMovieAsync(fixture.DbFactory, code);
        var download = await DbSeeding.SeedTorrentDownloadAsync(fixture.DbFactory, movie);
        await using (var db = await fixture.DbFactory.CreateDbContextAsync())
        {
            await db.TorrentDownloads.Where(t => t.Id == download.Id).ExecuteUpdateAsync(t => t.SetProperty(x => x.JavinizerBatchJobId, code));
        }
        var metadata = FakeJavinizerServer.BuildDefaultMovie(code);
        fixture.FakeJavinizer.BatchResponses[code] = new BatchJobResponseDto
        {
            Id = code,
            Status = JavinizerJobStatus.Completed,
            Destination = "/synthetic-library",
            Results = new() { [code] = new() { ResultId = code, FilePath = $"/synthetic/{code}.mp4", Status = JavinizerJobStatus.Completed, Movie = metadata } },
        };
        var page = await fixture.NewPageAsync();
        await page.GotoInteractiveAsync($"/activity/sort/{download.Id}");
        await page.GetByRole(AriaRole.Button, new() { Name = "Edit Metadata" }).ClickAsync();
        await FillAsync(page.Locator("#sme-title"), "My title");

        await PauseAsync(page);
        metadata.Maker = "Maker elsewhere";
        await ResumeAsync(page);

        await Expect(page.Locator("#sme-title")).ToHaveValueAsync("My title");
        await Expect(page.Locator("#sme-maker")).ToHaveValueAsync("Maker elsewhere");
        await page.AssertNoBlazorErrorAsync();
    }

    // These fields are sent when they are left.
    private static async Task FillAsync(ILocator field, string value)
    {
        await field.FillAsync(value);
        await field.BlurAsync();
    }

    private static async Task PauseAsync(IPage page) =>
        Assert.True(await page.EvaluateAsync<bool>("async () => await Blazor.pauseCircuit()"));

    // The resumed circuit replaces the page's elements a moment after resumeCircuit answers; until then the old ones still
    // show the input, whatever becomes of it.
    private static async Task ResumeAsync(IPage page)
    {
        var old = await page.Locator("main h1").ElementHandleAsync();
        Assert.True(await page.EvaluateAsync<bool>("async () => await Blazor.resumeCircuit()"));
        await page.WaitForFunctionAsync("old => !old.isConnected && document.querySelector('main h1')", old);
    }
}

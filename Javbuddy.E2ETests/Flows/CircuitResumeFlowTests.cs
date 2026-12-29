using Javbuddy.E2ETests.Fixtures;
using Javbuddy.E2ETests.Support;
using Javbuddy.Models;
using Javbuddy.Services.Scenes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;

namespace Javbuddy.E2ETests.Flows;

/// <summary>A circuit resumed after a long disconnect starts the page again from a snapshot. The data the prerender
/// handed over must not come back with it: it is as old as the page.</summary>
[Collection(E2ECollection.Name)]
public sealed class CircuitResumeFlowTests
{
    private readonly E2EFixture fixture;

    public CircuitResumeFlowTests(E2EFixture fixture)
    {
        this.fixture = fixture;
        fixture.ResetFakes();
    }

    [Theory]
    [InlineData("/movies/tags", "input[aria-label='Select {0}']")]
    [InlineData("/actors", ".actor-name-text:text-is('{0} Resume')")]
    [InlineData("/missing", ".missing-code:text-is('{0}')")]
    [InlineData("/activity/history", ".activity-movie-link:text-is('{0}')")]
    public async Task AResumedPage_ShowsTheListAsItIsNow(string path, string row)
    {
        // Sorts first on every page, by name or by date.
        var name = $"000{Guid.NewGuid():N}"[..12].ToUpperInvariant();
        var page = await OpenAndPauseAsync(path);

        await using (var db = await fixture.DbFactory.CreateDbContextAsync())
        {
            var movie = new Movie { Code = name, Status = MovieStatus.Missing, MetaReleaseDate = new DateTime(2099, 1, 1, 0, 0, 0, DateTimeKind.Utc) };
            db.Add(movie);
            db.Add(new Tag { Name = name });
            db.Add(new Actor { FirstName = "Resume", LastName = name });
            db.Add(new TorrentDownload
            {
                Movie = movie,
                MovieCode = name,
                ReleaseTitle = name,
                Status = TorrentDownloadStatus.Completed,
                GrabbedAt = DateTime.UtcNow.AddYears(1),
                RemovedFromClientAt = DateTime.UtcNow,
            });
            await db.SaveChangesAsync();
        }
        await ResumeAsync(page);

        await Assertions.Expect(page.Locator(string.Format(row, name)).First).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator("#blazor-error-ui")).ToBeHiddenAsync();
    }

    // The player's script kept the page behind it out of reach, although the player was gone.
    [Fact]
    public async Task AMoviePageResumedWithThePlayerOpen_CanBeClicked()
    {
        var movie = await DbSeeding.SeedMovieAsync(fixture.DbFactory, "E2E-RESUME-PLAYER", MovieStatus.Got);
        await DbSeeding.SeedPlayableVideoAsync(fixture.App.Services, fixture.DbFactory, movie);
        var page = await fixture.NewPageAsync();
        await page.GotoInteractiveAsync($"/movies/{movie.Code}");
        await page.Locator("button.movie-scenes-edit-btn").ClickAsync();
        await Assertions.Expect(page.Locator("video.video-player-video")).ToBeVisibleAsync();
        await page.WaitForFunctionAsync("() => document.querySelector('[inert]')");

        Assert.True(await page.EvaluateAsync<bool>("async () => await Blazor.pauseCircuit()"));
        await ResumeAsync(page);

        await Assertions.Expect(page.Locator("video.video-player-video")).ToHaveCountAsync(0);
        await page.GetByRole(AriaRole.Button, new() { Name = "Edit metadata" }).ClickAsync(new() { Timeout = 10000 });
        await Assertions.Expect(page.Locator("#metadata-meta-title")).ToBeVisibleAsync();
    }

    // The old player's scripts kept listening on the window: Space, F and M were claimed for a video and a page that were gone.
    [Fact]
    public async Task APageResumedWithThePlayerOpen_LeavesTheKeysToTheNextPlayer()
    {
        var movie = await DbSeeding.SeedMovieAsync(fixture.DbFactory, "E2E-RESUME-KEYS", MovieStatus.Got);
        await DbSeeding.SeedPlayableVideoAsync(fixture.App.Services, fixture.DbFactory, movie);
        await SetDurationAsync(movie.Id);
        var page = await fixture.NewPageAsync();
        await page.GotoInteractiveAsync($"/movies/{movie.Code}");
        await OpenEditorAsync(page);

        Assert.True(await page.EvaluateAsync<bool>("async () => await Blazor.pauseCircuit()"));
        await ResumeAsync(page);
        await Assertions.Expect(page.Locator(Video)).ToHaveCountAsync(0);
        await page.Locator("button.movie-scenes-edit-btn").WaitForInteractiveAsync();
        await OpenEditorAsync(page);

        await page.Keyboard.PressAsync("Space");
        await page.WaitForFunctionAsync($"() => !document.querySelector('{Video}').paused");
        await page.Keyboard.PressAsync("Space");
        await page.WaitForFunctionAsync($"() => document.querySelector('{Video}').paused");
        await page.Keyboard.PressAsync("f");
        await page.WaitForFunctionAsync("() => document.fullscreenElement?.classList.contains('video-player-column')");
        await page.Keyboard.PressAsync("f");
        await page.WaitForFunctionAsync("() => !document.fullscreenElement");
        await page.Keyboard.PressAsync("m");
        await Assertions.Expect(page.Locator(".scene-editor-item")).ToHaveCountAsync(1);
        await page.AssertNoBlazorErrorAsync();
    }

    // The arrow keys stayed inside the clip that played when the connection went, in every later player.
    [Fact]
    public async Task APageResumedWithAClipOpen_SeeksPastThatClipsEnd()
    {
        var movie = await DbSeeding.SeedMovieAsync(fixture.DbFactory, "E2E-RESUME-CLIP", MovieStatus.Got);
        await DbSeeding.SeedPlayableVideoAsync(fixture.App.Services, fixture.DbFactory, movie);
        await SetDurationAsync(movie.Id);
        using (var scope = fixture.App.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<IMovieHighlightService>().AddHighlightAsync(movie.Id, 0.2, 1, "Short");
        }
        var page = await fixture.NewPageAsync();
        await page.GotoInteractiveAsync($"/movies/{movie.Code}");
        // Loop on, so the clip doesn't close the player before the circuit is paused.
        await page.EvaluateAsync("() => localStorage.setItem('javbuddy-clip-loop', '1')");
        await page.Locator("button.movie-scenes-timeline-pin").ClickAsync();
        await PauseVideoAsync(page);
        await Assertions.Expect(page.Locator(".clip-controls-time")).Not.ToBeEmptyAsync();

        Assert.True(await page.EvaluateAsync<bool>("async () => await Blazor.pauseCircuit()"));
        await ResumeAsync(page);
        await Assertions.Expect(page.Locator(Video)).ToHaveCountAsync(0);
        await page.Locator("button.movie-scenes-edit-btn").WaitForInteractiveAsync();
        await OpenEditorAsync(page);

        await page.EvaluateAsync($"() => document.querySelector('{Video}').currentTime = 0.5");
        await page.Keyboard.PressAsync("ArrowRight");
        await page.WaitForFunctionAsync($"() => document.querySelector('{Video}').currentTime > 2", null, new() { Timeout = 10000 });
    }

    private const string Video = "video.video-player-video";

    private static async Task OpenEditorAsync(IPage page)
    {
        await page.Locator("button.movie-scenes-edit-btn").ClickAsync();
        await PauseVideoAsync(page);
        await Assertions.Expect(page.Locator(".scrub-bar-clock")).Not.ToBeEmptyAsync();
        await page.WaitForSelectorAsync(".video-player-modal-backdrop[data-keys-bound]", new() { State = WaitForSelectorState.Attached });
    }

    private static async Task PauseVideoAsync(IPage page)
    {
        await page.WaitForFunctionAsync($"() => document.querySelector('{Video}')?.readyState >= 2");
        await page.EvaluateAsync($"() => document.querySelector('{Video}').pause()");
    }

    private async Task SetDurationAsync(int movieId)
    {
        await using var db = await fixture.DbFactory.CreateDbContextAsync();
        await db.Movies.Where(m => m.Id == movieId).ExecuteUpdateAsync(m => m.SetProperty(x => x.MediaDurationSeconds, 3));
    }

    [Fact]
    public async Task AResumedActorPage_ShowsTheActorAndPhotosAsTheyAreNow()
    {
        var actor = await SeedActorAsync("ResumeDetail");
        var page = await OpenAndPauseAsync($"/actors/{actor.DisplayName}");

        await SetHeightAsync(actor.Id, 172);
        await DbSeeding.SeedActorPhotosAsync(fixture.DbFactory, actor.Id, 3, [(Guid.NewGuid(), 0.75)]);
        await ResumeAsync(page);

        await Assertions.Expect(page.Locator("main")).ToContainTextAsync("172");
        await Assertions.Expect(page.Locator(".actor-photo-count")).ToHaveTextAsync("(3)");
    }

    [Fact]
    public async Task AResumedActorEditPage_ShowsTheActorAsItIsNow()
    {
        var actor = await SeedActorAsync("ResumeEdit");
        var page = await OpenAndPauseAsync($"/actors/{actor.DisplayName}/edit");

        await SetHeightAsync(actor.Id, 172);
        await ResumeAsync(page);

        await Assertions.Expect(page.Locator("#actor-height")).ToHaveValueAsync("172");
    }

    [Fact]
    public async Task AResumedMoviePage_ShowsTheMovieAndImagesAsTheyAreNow()
    {
        var movie = await DbSeeding.SeedMovieAsync(fixture.DbFactory, "E2E-RESUME-1", MovieStatus.Got);
        await DbSeeding.SeedPlayableVideoAsync(fixture.App.Services, fixture.DbFactory, movie);
        var page = await OpenAndPauseAsync($"/movies/{movie.Code}");

        await using (var db = await fixture.DbFactory.CreateDbContextAsync())
        {
            await db.Movies.Where(m => m.Id == movie.Id).ExecuteUpdateAsync(m => m.SetProperty(x => x.MetaTitle, "Changed while away"));
        }
        var folder = Directory.CreateDirectory(Path.Combine(DbSeeding.PlayableLibraryRoot, movie.Code, "extrafanart")).FullName;
        await File.WriteAllBytesAsync(Path.Combine(folder, "fanart1.png"), Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg=="));
        await ResumeAsync(page);

        await Assertions.Expect(page.Locator("h1")).ToContainTextAsync("Changed while away");
        await Assertions.Expect(page.Locator(".fanart-thumb-cell")).ToHaveCountAsync(1);
    }

    [Fact]
    public async Task AResumedMoviesPage_ShowsTheListAndCountsAsTheyAreNow_StillFiltered()
    {
        var prefix = $"R{Guid.NewGuid():N}"[..9].ToUpperInvariant();
        await DbSeeding.SeedMovieAsync(fixture.DbFactory, $"{prefix}-1", MovieStatus.Missing);
        var page = await OpenAndPauseAsync($"/?q={prefix}");

        await DbSeeding.SeedMovieAsync(fixture.DbFactory, $"{prefix}-2", MovieStatus.Missing);
        await ResumeAsync(page);

        await Assertions.Expect(page.Locator(".poster-card")).ToHaveCountAsync(2);
        await Assertions.Expect(page.Locator("main")).ToContainTextAsync("All (2)");
        await Assertions.Expect(page.Locator("#blazor-error-ui")).ToBeHiddenAsync();
    }

    [Fact]
    public async Task AResumedMoviesPage_KeepsTheSearchTypedOverTheOneInTheAddress()
    {
        var prefix = $"Q{Guid.NewGuid():N}"[..9].ToUpperInvariant();
        foreach (var suffix in new[] { "A", "B", "C" })
        {
            await DbSeeding.SeedMovieAsync(fixture.DbFactory, $"{prefix}{suffix}-1", MovieStatus.Missing);
        }
        var page = await fixture.NewPageAsync();
        await page.GotoInteractiveAsync($"/?q={prefix}A");
        var search = page.Locator("main input[type=search]").First;
        await search.FillAsync($"{prefix}B");
        await Assertions.Expect(page.Locator(".poster-card")).ToContainTextAsync($"{prefix}B-1");
        Assert.True(await page.EvaluateAsync<bool>("async () => await Blazor.pauseCircuit()"));

        await ResumeAsync(page);

        // Its card is there before and after the page has loaded again, so wait for the resumed page to answer first.
        await search.WaitForInteractiveAsync();
        await Assertions.Expect(search).ToHaveValueAsync($"{prefix}B");
        await Assertions.Expect(page.Locator(".poster-card")).ToContainTextAsync($"{prefix}B-1");

        await page.EvaluateAsync("url => Blazor.navigateTo(url)", $"/?q={prefix}C");
        await Assertions.Expect(search).ToHaveValueAsync($"{prefix}C");
        await Assertions.Expect(page.Locator(".poster-card")).ToContainTextAsync($"{prefix}C-1");
    }

    // Clicking the open page's own link hands its data over again, to an instance that has already taken it once.
    [Fact]
    public async Task APageOpenedAgainFromItsOwnLink_ShowsTheDataAsItIsNow_WhenResumed()
    {
        var name = $"Resume {Guid.NewGuid():N}"[..16];
        var page = await fixture.NewPageAsync();
        await page.GotoInteractiveAsync("/settings/deovr");
        await page.EvaluateAsync("() => { window.enhancedLoads = 0; Blazor.addEventListener('enhancedload', () => window.enhancedLoads++); }");
        await page.Locator("a.nav-sublink[href$='settings/deovr']").ClickAsync();
        await page.WaitForFunctionAsync("() => window.enhancedLoads > 0");
        await page.WaitForLoadStateAsync(LoadState.NetworkIdle);
        Assert.True(await page.EvaluateAsync<bool>("async () => await Blazor.pauseCircuit()"));

        await using (var db = await fixture.DbFactory.CreateDbContextAsync())
        {
            db.Add(new DeoVrGroup { Name = name });
            await db.SaveChangesAsync();
        }
        try
        {
            await ResumeAsync(page);

            await Assertions.Expect(page.Locator(".deovr-group", new() { HasText = name })).ToBeVisibleAsync();
        }
        finally
        {
            // The other DeoVR tests share this database.
            await using var db = await fixture.DbFactory.CreateDbContextAsync();
            await db.DeoVrGroups.Where(g => g.Name == name).ExecuteDeleteAsync();
        }
    }

    private async Task<Actor> SeedActorAsync(string firstName)
    {
        var actor = await DbSeeding.SeedActorAsync(fixture.DbFactory, firstName);
        await SetHeightAsync(actor.Id, 151);
        return actor;
    }

    private async Task SetHeightAsync(int actorId, int height)
    {
        await using var db = await fixture.DbFactory.CreateDbContextAsync();
        await db.Actors.Where(a => a.Id == actorId).ExecuteUpdateAsync(a => a.SetProperty(x => x.HeightCm, height));
    }

    // Only an interactive page has a circuit to pause.
    private async Task<IPage> OpenAndPauseAsync(string path)
    {
        var page = await fixture.NewPageAsync();
        await page.GotoInteractiveAsync(path);
        Assert.True(await page.EvaluateAsync<bool>("async () => await Blazor.pauseCircuit()"));
        return page;
    }

    private static async Task ResumeAsync(IPage page) =>
        Assert.True(await page.EvaluateAsync<bool>("async () => await Blazor.resumeCircuit()"));
}

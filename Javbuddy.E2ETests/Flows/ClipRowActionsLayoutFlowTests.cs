using Javbuddy.E2ETests.Fixtures;
using Javbuddy.E2ETests.Support;
using Javbuddy.Models;
using static Microsoft.Playwright.Assertions;

namespace Javbuddy.E2ETests.Flows;

/// <summary>A scene row's favorite, edit and delete buttons sit level with its number and title, so its tags
/// can use the row's full width — a real-layout check bUnit can't make.</summary>
[Collection(E2ECollection.Name)]
public class ClipRowActionsLayoutFlowTests
{
    private const string Video = "video.video-player-video";

    private readonly E2EFixture fixture;

    public ClipRowActionsLayoutFlowTests(E2EFixture fixture)
    {
        this.fixture = fixture;
        fixture.ResetFakes();
    }

    [Fact]
    public async Task SceneRowButtons_SitOnTheTitleLine_AndTheTagsRunUnderThem()
    {
        var movie = await DbSeeding.SeedMovieAsync(fixture.DbFactory, "E2E-ROWBTN-1", MovieStatus.Got);
        await using (var db = await fixture.DbFactory.CreateDbContextAsync())
        {
            var m = (await db.Movies.FindAsync(movie.Id))!;
            m.MediaDurationSeconds = 3;
            var scene = new Scene { MovieId = m.Id, StartSeconds = 0, Title = "Row buttons" };
            foreach (var tagName in new[] { "Cosplay", "Fingering", "Kiss", "Stockings", "Blowjob", "Squirting", "Cowgirl", "Missionary" })
            {
                scene.SceneTags.Add(new SceneTag { Tag = new Tag { Name = $"RB {tagName}" } });
            }
            db.Scenes.Add(scene);
            await db.SaveChangesAsync();
            await DbSeeding.SeedPlayableVideoAsync(fixture.App.Services, fixture.DbFactory, m);
        }

        var page = await fixture.NewPageAsync();
        await page.GotoInteractiveAsync($"/movies/{movie.Code}");
        await page.Locator("button.movie-scenes-edit-btn").ClickAsync();
        await page.WaitForFunctionAsync($"() => {{ const v = document.querySelector('{Video}'); return v && v.readyState >= 2 && !v.error; }}");
        var panel = page.Locator(".video-player-side-panel");
        var row = panel.Locator(".scene-editor-row");
        await Expect(row).ToHaveCountAsync(1);
        await page.ScreenshotAsync(new() { Path = Path.Combine(Path.GetTempPath(), "clip-row-buttons.png") });

        var name = (await row.Locator(".scene-editor-name").BoundingBoxAsync())!;
        var edit = (await panel.Locator(".scene-editor-delete-btn").BoundingBoxAsync())!;
        var rowBox = (await row.BoundingBoxAsync())!;
        var tagBoxes = await row.Locator(".scene-editor-meta-tag").EvaluateAllAsync<double[][]>(
            "ts => ts.map(t => { const r = t.getBoundingClientRect(); return [r.left, r.right, r.top]; })");

        // On the title line: the button's vertical centre is within the title's own height.
        var buttonMid = edit.Y + (edit.Height / 2);
        Assert.InRange(buttonMid, name.Y, name.Y + name.Height);

        // The buttons end at the row's right edge, and the title stops before them.
        Assert.InRange(edit.X + edit.Width, rowBox.X + rowBox.Width - 12, rowBox.X + rowBox.Width + 1);
        Assert.True(name.X + name.Width <= (await panel.Locator(".scene-editor-fav-btn").BoundingBoxAsync())!.X + 1, "the title runs under the buttons");

        // The tags wrap on lines below the buttons, so none is squeezed beside them: all sit under the title line.
        Assert.Equal(8, tagBoxes.Length);
        Assert.All(tagBoxes, t => Assert.True(t[2] >= name.Y + name.Height - 1, "a tag sits on the title line"));
    }

    /// <summary>In the narrow side panel an apex row's buttons (group toggle, favorite, edit, delete) stack in a
    /// column beside it, so its actor and tag chips keep the row's width instead of running under the buttons.</summary>
    [Fact]
    public async Task ApexRowButtons_StackInAColumn_AndNoChipRunsUnderThem()
    {
        var movie = await DbSeeding.SeedMovieAsync(fixture.DbFactory, "E2E-ROWBTN-2", MovieStatus.Got);
        await using (var db = await fixture.DbFactory.CreateDbContextAsync())
        {
            var m = (await db.Movies.FindAsync(movie.Id))!;
            m.MediaDurationSeconds = 3;
            var cum = new Tag { Name = "RB2 Cum" };
            var leader = new MovieApex { MovieId = m.Id, Seconds = 1, CreatedAt = DateTime.UtcNow };
            leader.ApexTags.Add(new ApexTag { Tag = new Tag { Name = "RB2 Facial", ParentTag = cum } });
            leader.ApexTags.Add(new ApexTag { Tag = new Tag { Name = "RB2 Bukkake", ParentTag = cum } });
            db.MovieApexes.Add(leader);
            await db.SaveChangesAsync();
            var second = new MovieApex { MovieId = m.Id, Seconds = 1.5, GroupWithPrevious = true, GroupLeaderId = leader.Id, CreatedAt = DateTime.UtcNow };
            second.ApexTags.Add(new ApexTag { Tag = new Tag { Name = "RB2 Fetish", ParentTag = cum } });
            db.MovieApexes.Add(second);
            await db.SaveChangesAsync();
            await DbSeeding.SeedPlayableVideoAsync(fixture.App.Services, fixture.DbFactory, m);
        }

        var page = await fixture.NewPageAsync();
        await page.GotoInteractiveAsync($"/movies/{movie.Code}");
        await page.Locator("button.movie-scenes-edit-btn").ClickAsync();
        var panel = page.Locator(".video-player-side-panel");
        var follower = panel.Locator(".apex-editor-item").Nth(1);
        await Expect(follower.Locator(".apex-editor-group-btn")).ToBeVisibleAsync();

        var buttons = await follower.Locator(".apex-editor-actions button").EvaluateAllAsync<double[][]>(
            "bs => bs.map(b => { const r = b.getBoundingClientRect(); return [r.left, r.top, r.right, r.bottom]; })");
        Assert.Equal(4, buttons.Length);
        // One column: the same left edge, each below the one before.
        Assert.All(buttons, b => Assert.InRange(b[0], buttons[0][0] - 1, buttons[0][0] + 1));
        for (var i = 1; i < buttons.Length; i++)
        {
            Assert.True(buttons[i][1] >= buttons[i - 1][3] - 1, "the buttons overlap instead of stacking");
        }

        // Every chip in the row ends before the button column starts.
        var actionsLeft = buttons.Min(b => b[0]);
        var chipRights = await follower.Locator(".apex-editor-row .apex-editor-tag, .apex-editor-row .implicit-chip, .apex-editor-row .apex-editor-group-badge")
            .EvaluateAllAsync<double[]>("cs => cs.map(c => c.getBoundingClientRect().right)");
        Assert.NotEmpty(chipRights);
        Assert.All(chipRights, right => Assert.True(right <= actionsLeft + 1, $"a chip ends at {right}, under the buttons at {actionsLeft}"));
    }
}

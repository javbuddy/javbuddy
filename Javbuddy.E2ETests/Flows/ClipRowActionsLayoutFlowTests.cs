using Javbuddy.E2ETests.Fixtures;
using Javbuddy.E2ETests.Support;
using Javbuddy.Models;
using static Microsoft.Playwright.Assertions;

namespace Javbuddy.E2ETests.Flows;

/// <summary>In the narrow side panel a scene's, highlight's and apex's buttons stack in a column beside the row,
/// so its actor and tag chips keep the row's width instead of running under the buttons — a real-layout check
/// bUnit can't make.</summary>
[Collection(E2ECollection.Name)]
public class ClipRowActionsLayoutFlowTests
{
    private readonly E2EFixture fixture;

    public ClipRowActionsLayoutFlowTests(E2EFixture fixture)
    {
        this.fixture = fixture;
        fixture.ResetFakes();
    }

    [Theory]
    [InlineData("scene-editor", ".scene-editor-meta-tag", 3)]
    [InlineData("highlight-editor", ".highlight-editor-tag", 4)]
    [InlineData("apex-editor", ".apex-editor-tag", 4)]
    public async Task RowButtons_StackInAColumn_AndNoChipRunsUnderThem(string prefix, string tagSelector, int buttonCount)
    {
        var code = $"E2E-ROWBTN-{prefix[..2].ToUpperInvariant()}";
        var movie = await DbSeeding.SeedMovieAsync(fixture.DbFactory, code, MovieStatus.Got);
        await using (var db = await fixture.DbFactory.CreateDbContextAsync())
        {
            var m = (await db.Movies.FindAsync(movie.Id))!;
            m.MediaDurationSeconds = 3;
            var cum = new Tag { Name = $"{code} Cum" };
            Tag Child(string name) => new() { Name = $"{code} {name}", ParentTag = cum };

            var scene = new Scene { MovieId = m.Id, StartSeconds = 0, Title = "Row buttons" };
            foreach (var name in new[] { "Facial", "Bukkake", "Fetish" })
            {
                scene.SceneTags.Add(new SceneTag { Tag = Child("S " + name) });
            }
            db.Scenes.Add(scene);

            var highlight = new MovieHighlight { MovieId = m.Id, StartSeconds = 0.5, EndSeconds = 2.5 };
            foreach (var name in new[] { "Facial", "Bukkake", "Fetish" })
            {
                highlight.HighlightTags.Add(new HighlightTag { Tag = Child("H " + name) });
            }
            db.MovieHighlights.Add(highlight);

            // Two overlapping apexes inside the highlight, the second grouped, so its row shows the link button.
            var leader = new MovieApex { MovieId = m.Id, Seconds = 1, CreatedAt = DateTime.UtcNow };
            leader.ApexTags.Add(new ApexTag { Tag = Child("A Facial") });
            db.MovieApexes.Add(leader);
            await db.SaveChangesAsync();
            var second = new MovieApex { MovieId = m.Id, Seconds = 1.5, GroupWithPrevious = true, GroupLeaderId = leader.Id, CreatedAt = DateTime.UtcNow };
            foreach (var name in new[] { "Bukkake", "Fetish" })
            {
                second.ApexTags.Add(new ApexTag { Tag = Child("A " + name) });
            }
            db.MovieApexes.Add(second);
            await db.SaveChangesAsync();
            await DbSeeding.SeedPlayableVideoAsync(fixture.App.Services, fixture.DbFactory, m);
        }

        var page = await fixture.NewPageAsync();
        await page.GotoInteractiveAsync($"/movies/{movie.Code}");
        await page.Locator("button.movie-scenes-edit-btn").ClickAsync();
        var panel = page.Locator(".video-player-side-panel");
        // The last row of its kind: for apexes, the grouped one with the link button.
        var row = panel.Locator($".{prefix}-row").Last;
        await Expect(row).ToBeVisibleAsync();
        await Expect(panel.Locator(".apex-editor-group-btn")).ToBeVisibleAsync();

        var line = row.Locator("xpath=..");
        var buttons = await line.Locator(".clip-row-actions button").EvaluateAllAsync<double[][]>(
            "bs => bs.map(b => { const r = b.getBoundingClientRect(); return [r.left, r.top, r.right, r.bottom]; })");
        Assert.Equal(buttonCount, buttons.Length);
        // One column: the same left edge, each below the one before.
        Assert.All(buttons, b => Assert.InRange(b[0], buttons[0][0] - 1, buttons[0][0] + 1));
        for (var i = 1; i < buttons.Length; i++)
        {
            Assert.True(buttons[i][1] >= buttons[i - 1][3] - 1, "the buttons overlap instead of stacking");
        }

        // Every chip in the row ends before the button column starts.
        var actionsLeft = buttons.Min(b => b[0]);
        var chipRights = await row.Locator($"{tagSelector}, .implicit-chip, .apex-editor-group-badge")
            .EvaluateAllAsync<double[]>("cs => cs.map(c => c.getBoundingClientRect().right)");
        Assert.NotEmpty(chipRights);
        Assert.All(chipRights, right => Assert.True(right <= actionsLeft + 1, $"a chip ends at {right}, under the buttons at {actionsLeft}"));
    }
}

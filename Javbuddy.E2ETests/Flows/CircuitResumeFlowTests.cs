using Javbuddy.E2ETests.Fixtures;
using Javbuddy.E2ETests.Support;
using Javbuddy.Models;
using Microsoft.Playwright;

namespace Javbuddy.E2ETests.Flows;

/// <summary>A circuit resumed after a long disconnect starts the page again from a snapshot. The list the prerender handed
/// over must not come back with it: it is as old as the page.</summary>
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
        var page = await fixture.NewPageAsync();
        // Only an interactive page has a circuit to pause.
        await page.GotoInteractiveAsync(path);
        Assert.True(await page.EvaluateAsync<bool>("async () => await Blazor.pauseCircuit()"));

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
        Assert.True(await page.EvaluateAsync<bool>("async () => await Blazor.resumeCircuit()"));

        await Assertions.Expect(page.Locator(string.Format(row, name)).First).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator("#blazor-error-ui")).ToBeHiddenAsync();
    }
}

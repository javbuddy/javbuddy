using Javbuddy.E2ETests.Fixtures;
using Javbuddy.E2ETests.Fixtures.FakeServices;
using Javbuddy.E2ETests.Support;
using Javbuddy.Models;
using Javbuddy.Services.Javinizer;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Javbuddy.E2ETests.Flows;

/// <summary>Opening a sort whose casts conflict with javinizer-go's actors, over the real HTTP client: a tracked actor's alias
/// is settled without asking, an unknown name is decided on the page, and only then can the movie be sorted.</summary>
[Collection(E2ECollection.Name)]
public class TorrentSortActorConflictFlowTests(E2EFixture fixture)
{
    [Fact]
    public async Task KnownAliasIsSettled_UnknownNameIsDecidedOnThePage()
    {
        fixture.ResetFakes();
        const string code = "E2E-SORT-CONFLICT-1";
        var movie = await DbSeeding.SeedMovieAsync(fixture.DbFactory, code);
        var download = await DbSeeding.SeedTorrentDownloadAsync(fixture.DbFactory, movie);
        await using (var db = await fixture.DbFactory.CreateDbContextAsync())
        {
            (await db.TorrentDownloads.FindAsync(download.Id))!.JavinizerBatchJobId = code;
            db.Actors.Add(new Actor { FirstName = "Known", LastName = "Conflictactor", Aliases = { new ActorAlias { Name = "Conflict Alias" } } });
            await db.SaveChangesAsync();
        }

        var metadata = FakeJavinizerServer.BuildDefaultMovie(code);
        fixture.FakeJavinizer.BatchResponses[code] = new BatchJobResponseDto
        {
            Id = code,
            Status = JavinizerJobStatus.Completed,
            Destination = "/synthetic-library",
            Results = new()
            {
                // As javinizer-go leaves it after refusing to organize.
                [code] = new BatchFileResultDto
                {
                    ResultId = code,
                    FilePath = $"/synthetic-downloads/{code}.mp4",
                    Status = JavinizerJobStatus.Completed,
                    ErrorCode = JavinizerFileErrorCode.ActorConflict,
                    Error = "apply blocked by an open credit collision",
                    Movie = metadata,
                },
            },
        };
        List<string> allowed = [JavinizerConflictResolution.KeepKnown, JavinizerConflictResolution.UseScraped, JavinizerConflictResolution.AddAlias, JavinizerConflictResolution.Reassign];
        fixture.FakeJavinizer.ActressConflicts[metadata.Code!] =
        [
            new() { Id = 1, Field = JavinizerConflictField.Name, ReportedValue = "Conflict Alias", CanonicalValue = "Conflictactor Known", AllowedResolutions = allowed },
            new() { Id = 2, Field = JavinizerConflictField.Name, ReportedValue = "Somebody New", CanonicalValue = "Somebody Else", AllowedResolutions = allowed },
        ];

        var page = await fixture.NewPageAsync();
        try
        {
            await page.GotoInteractiveAsync($"/activity/sort/{download.Id}");
            var notice = page.Locator(".sort-actor-conflict");
            await Expect(notice).ToHaveCountAsync(1);
            await Expect(notice).ToContainTextAsync("Somebody New");
            Assert.Equal([(1L, JavinizerConflictResolution.AddAlias)], fixture.FakeJavinizer.ResolvedConflicts);

            var sort = page.GetByRole(AriaRole.Button, new() { Name = "Sort into library" });
            await Expect(page.Locator(".sort-open-questions")).ToContainTextAsync("1 thing to settle");
            await Expect(sort).ToBeDisabledAsync();

            await notice.GetByRole(AriaRole.Button, new() { Name = "Same person, add as alias" }).ClickAsync();
            await Expect(notice).ToHaveCountAsync(0);
            await Expect(sort).ToBeEnabledAsync();
            await Expect(page.Locator(".sort-preview-tree")).ToContainTextAsync(code);
            await page.AssertNoBlazorErrorAsync();
        }
        finally
        {
            await page.CloseAsync();
        }
    }
}

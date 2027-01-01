using Javbuddy.E2ETests.Fixtures;
using Javbuddy.E2ETests.Support;
using Javbuddy.Models;
using Javbuddy.Services.QBittorrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Javbuddy.E2ETests.Flows;

/// <summary>A queue of more rows than fit into the circuit's start message: it stays on screen, where it was, while the
/// page opens.</summary>
[Collection(E2ECollection.Name)]
public sealed class ActivityQueueLongListFlowTests : IAsyncLifetime
{
    private const int Count = 400;

    // What each painted frame showed. Not the posters: the circuit's new lazy images can take a frame to paint, cached or not.
    private const string Recorder = """
        (() => {
            window.queueFrames = [];
            const frame = () => {
                window.queueFrames.push({
                    rows: document.querySelectorAll('.queue-row').length,
                    slots: document.querySelectorAll('.queue-loading-row').length,
                    y: Math.round(scrollY),
                });
                requestAnimationFrame(frame);
            };
            requestAnimationFrame(frame);
        })();
        """;

    private readonly E2EFixture fixture;

    public ActivityQueueLongListFlowTests(E2EFixture fixture)
    {
        this.fixture = fixture;
        fixture.ResetFakes();
    }

    private sealed class Frame
    {
        public int Rows { get; set; }
        public int Slots { get; set; }
        public int Y { get; set; }
        public override string ToString() => $"rows={Rows} slots={Slots} y={Y}";
    }

    public async Task InitializeAsync()
    {
        var random = new Random(1);
        await using var db = await fixture.DbFactory.CreateDbContextAsync();
        for (var i = 0; i < Count; i++)
        {
            var code = $"E2ELONGQ-{i:000}";
            var hash = $"e2elongq{i:000}";
            var title = string.Concat(Enumerable.Range(0, 60).Select(_ => (char)random.Next(0x4E00, 0x6000)));
            fixture.FakeQBittorrent.Torrents.Add(new QBittorrentTorrentDto { Hash = hash, Name = code, State = "stoppedUP", Progress = 1, Tags = code });
            db.TorrentDownloads.Add(new TorrentDownload
            {
                Movie = new Movie { Code = code, MetaTitle = title, Status = MovieStatus.Missing },
                MovieCode = code,
                ReleaseTitle = $"{code} 1080p",
                Hash = hash,
                Status = TorrentDownloadStatus.Completed,
            });
        }
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await using var db = await fixture.DbFactory.CreateDbContextAsync();
        await db.TorrentDownloads.Where(d => d.MovieCode.StartsWith("E2ELONGQ-")).ExecuteDeleteAsync();
        await db.Movies.Where(m => m.Code.StartsWith("E2ELONGQ-")).ExecuteDeleteAsync();
    }

    [Fact]
    public async Task ReloadingAndComingBack_KeepTheRowsAndThePlace()
    {
        const int place = 4000;
        var page = await fixture.NewPageAsync();
        await page.AddInitScriptAsync(Recorder);
        await page.GotoInteractiveAsync("/activity/queue");
        await page.EvaluateAsync($"scrollTo(0, {place})");
        await page.WaitForFunctionAsync($"() => sessionStorage.getItem('page-scroll:/activity/queue') === '{place}'");

        await page.ReloadAsync();
        await AssertSteadyAsync(page, place);

        await page.EvaluateAsync("Blazor.navigateTo('/activity/history')");
        await Expect(page.Locator("h1")).ToHaveTextAsync("History");
        await page.EvaluateAsync("queueFrames.length = 0");
        await page.GoBackAsync();
        await AssertSteadyAsync(page, place);

        await page.EvaluateAsync("Blazor.navigateTo('/activity/history')");
        await Expect(page.Locator("h1")).ToHaveTextAsync("History");
        await page.EvaluateAsync("queueFrames.length = 0");
        await page.EvaluateAsync("Blazor.navigateTo('/activity/queue')");
        await AssertSteadyAsync(page, place);
        await page.AssertNoBlazorErrorAsync();
    }

    // From the first frame with all rows on, until the circuit has taken over and a little after.
    private static async Task AssertSteadyAsync(IPage page, int place)
    {
        await page.Locator(".queue-group-toggle").First.WaitForInteractiveAsync();
        await page.EvaluateAsync("async () => { for (let i = 0; i < 20; i++) await new Promise(requestAnimationFrame); }");
        var frames = await page.EvaluateAsync<Frame[]>("() => queueFrames.splice(0)");
        var shown = frames.SkipWhile(f => f.Rows < Count).ToList();
        Assert.NotEmpty(shown);
        Assert.All(shown, f => Assert.True(f.Rows >= Count && f.Slots == 0 && Math.Abs(f.Y - place) < 5, string.Join("\n", frames.Select(x => x.ToString()).Distinct())));
    }
}

using Bunit;
using Javbuddy.Components.Pages;
using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Common;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Tags;
using Javbuddy.Services.Torrents;
using Javbuddy.Services.Torrents.SortWizard;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace Javbuddy.Tests.Components.Pages;

/// <summary>TorrentSort.razor before the download is there: the wizard's frame while it loads, and a plain message
/// (not a frame that never fills) for a download that doesn't exist.</summary>
public class TorrentSortLoadingTests : BunitContext
{
    private readonly TestDbContextFactory factory = TestDbContextFactory.ForComponents();
    private readonly ITorrentSortService torrentSortService = SortPageFixture.CreateSortService();

    public TorrentSortLoadingTests()
    {
        var state = TestServices.TorrentSortWizardState(torrentSortService, factory);
        Services.AddSingleton(state);
        Services.AddSingleton(TimeProvider.System);
        Services.AddSingleton(TestServices.TorrentChangeNotifier());
        var destinationAccess = Substitute.For<IJavinizerDestinationAccessService>();
        destinationAccess.CheckAsync(default).ReturnsForAnyArgs(DestinationAccessReport.None);
        Services.AddSingleton(destinationAccess);

        // For the metadata editor.
        JSInterop.Mode = JSRuntimeMode.Loose;
        var lookup = Substitute.For<ISortEditorLookupService>();
        lookup.MatchTrackedActorsAsync(default!).ReturnsForAnyArgs([]);
        lookup.ResolveGenresAsync(default!).ReturnsForAnyArgs([]);
        lookup.GetTopTagsAsync(default).ReturnsForAnyArgs([]);
        Services.AddSingleton(lookup);
        Services.AddSingleton(Substitute.For<IActorService>());
        Services.AddSingleton(Substitute.For<ITagService>());
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing) factory.Dispose();
    }

    [Fact]
    public void UntilTheDownloadLoads_ShowsThePagesFrame()
    {
        int id;
        using (var db = factory.CreateDbContext())
        {
            var movie = new Movie { Code = "DEVR-041" };
            db.Movies.Add(movie);
            db.SaveChanges();
            var torrent = new TorrentDownload { MovieId = movie.Id, MovieCode = "DEVR-041", ReleaseTitle = "DEVR-041 release" };
            db.TorrentDownloads.Add(torrent);
            db.SaveChanges();
            id = torrent.Id;
        }
        var baseUrl = new TaskCompletionSource<string?>();
        torrentSortService.GetJavinizerBaseUrlAsync(Arg.Any<CancellationToken>()).Returns(baseUrl.Task);

        var cut = Render<TorrentSort>(p => p.Add(x => x.TorrentDownloadId, id));

        Assert.Equal("/activity/queue", cut.Find(".page-toolbar a").GetAttribute("href"));
        Assert.NotNull(cut.Find("[aria-busy] h1.sort-title .skeleton"));
        Assert.Equal(3, cut.FindAll("[aria-busy] .sort-section").Count);
        Assert.DoesNotContain("Loading…", cut.Markup);
        Assert.DoesNotContain("Download not found", cut.Markup);

        baseUrl.SetResult(null);

        cut.WaitForAssertion(() => Assert.Contains("DEVR-041 release", cut.Markup));
        Assert.Empty(cut.FindAll("[aria-busy] h1.sort-title"));
    }

    [Fact]
    public void AnUnknownDownload_SaysSo()
    {
        torrentSortService.GetJavinizerBaseUrlAsync(Arg.Any<CancellationToken>()).Returns((string?)null);

        var cut = Render<TorrentSort>(p => p.Add(x => x.TorrentDownloadId, 999));

        cut.WaitForAssertion(() => Assert.Contains("Download not found", cut.Markup));
        // Only the toolbar's way back, not a second one below the text.
        Assert.Single(cut.FindAll("a, button"), b => b.TextContent.Contains("Queue", StringComparison.Ordinal));
        Assert.Empty(cut.FindAll(".skeleton"));
    }

    [Fact]
    public void AResumedCircuit_WhoseEditedResultIsGone_SaysSo_AndDoesNotPutItsEditsInAnother()
    {
        var id = SeedJob(Job(JavinizerJobStatus.Completed, "other"));
        Snapshot("gone").Start(this);

        var cut = Render<TorrentSort>(p => p.Add(x => x.TorrentDownloadId, id));

        cut.WaitForAssertion(() => Assert.Contains(EditorLost, cut.Markup));
        Assert.Null(Editor.EditingResultId);
        Assert.Equal("Other", Editor.LoadBuffer!(new() { Title = "Other" }).Title);
        cut.Find("[aria-label=Dismiss]").Click();
        Assert.DoesNotContain(EditorLost, cut.Markup);
    }

    [Fact]
    public void AResumedCircuit_WhoseJobDoesNotLoad_SaysTheEditsAreGone()
    {
        var id = SeedJob(new(false, null, "unreachable"));
        Snapshot("r1").Start(this);

        var cut = Render<TorrentSort>(p => p.Add(x => x.TorrentDownloadId, id));

        cut.WaitForAssertion(() => Assert.Contains(EditorLost, cut.Markup));
    }

    [Fact]
    public void AResumedCircuit_OfACancelledJob_ReopensTheEditor()
    {
        var job = Job(JavinizerJobStatus.Cancelled, "r1");
        var id = SeedJob(job);
        // Answered at once, a job sent to the Scrape step would be back under review before the page looks.
        torrentSortService.PollJobAsync(default).ReturnsForAnyArgs(async _ =>
        {
            await Task.Delay(50);
            return job;
        });
        Snapshot("r1").Start(this);

        var cut = Render<TorrentSort>(p => p.Add(x => x.TorrentDownloadId, id));

        cut.WaitForAssertion(() => Assert.Equal("Typed", Editor.EditingMovie?.Title));
        Assert.DoesNotContain(EditorLost, cut.Markup);
    }

    [Fact]
    public async Task AResumedCircuit_WhoseResultIsUnchanged_SavesTheEdits()
    {
        var id = SeedJob(Job(JavinizerJobStatus.Completed, "r1", revision: 3, castVersion: "a"));
        torrentSortService.UpdateResultAsync(default, default!, default!).ReturnsForAnyArgs(new OperationResult(true, null));
        Snapshot("r1", revision: 3, castVersion: "a").Start(this);
        var cut = Render<TorrentSort>(p => p.Add(x => x.TorrentDownloadId, id));
        cut.WaitForAssertion(() => Assert.Equal("Typed", Editor.EditingMovie?.Title));

        await cut.InvokeAsync(() => Editor.SaveEditedMovieAsync());

        await torrentSortService.Received(1).UpdateResultAsync(id, "r1", Arg.Is<MovieViewDto>(m => m.Title == "Typed"),
            Arg.Any<CancellationToken>(), Arg.Is<IReadOnlyDictionary<string, ulong>?>(r => r!["r1"] == 3));
    }

    [Theory]
    [InlineData(4, "a")]
    [InlineData(3, "b")]
    public async Task AResumedCircuit_WhoseResultWasChangedMeanwhile_ShowsTheEdits_ButDoesNotSaveThem(int revision, string castVersion)
    {
        var id = SeedJob(Job(JavinizerJobStatus.Completed, "r1", (ulong)revision, castVersion));
        var takeSnapshot = Snapshot("r1", revision: 3, castVersion: "a").Start(this);
        var cut = Render<TorrentSort>(p => p.Add(x => x.TorrentDownloadId, id));
        cut.WaitForAssertion(() => Assert.Contains("changed elsewhere while you were disconnected", cut.Markup));
        Assert.Equal("Typed", Editor.EditingMovie?.Title);

        await cut.InvokeAsync(() => Editor.SaveEditedMovieAsync());

        await torrentSortService.DidNotReceiveWithAnyArgs().UpdateResultAsync(default, default!, default!);
        Assert.Contains("changed elsewhere while you were disconnected", cut.Markup);
        // A second disconnect must not make the edits look up to date.
        Assert.Contains("\"revisions\":{\"r1\":3},\"castVersion\":\"a\"", (await takeSnapshot()).Text);

        // Opened again, it starts from the new values and saves.
        await cut.InvokeAsync(() =>
        {
            Editor.CloseEditModal();
            Editor.OpenEditModal("r1", new() { Title = "Stored" });
        });
        Assert.Null(Editor.EditModalError);
        Assert.Equal("Stored", Editor.EditingMovie?.Title);
        torrentSortService.UpdateResultAsync(default, default!, default!).ReturnsForAnyArgs(new OperationResult(true, null));
        await cut.InvokeAsync(() => Editor.SaveEditedMovieAsync());
        await torrentSortService.ReceivedWithAnyArgs(1).UpdateResultAsync(default, default!, default!);
    }

    private const string EditorLost = "any unsaved changes in it are gone";

    private MovieEditModalState Editor => Services.GetRequiredService<TorrentSortWizardState>().EditModal;

    private static CircuitSnapshot Snapshot(string resultId, ulong? revision = null, string? castVersion = null) => CircuitSnapshot.Of(
        ("torrent-sort-editing", new EditedResult(resultId, revision is { } r ? new Dictionary<string, ulong> { [resultId] = r } : null, castVersion)),
        ("torrent-sort-metadata", new { title = "Typed" }));

    private static JavinizerBatchJobResult Job(string status, string resultId, ulong? revision = null, string? castVersion = null) => new(true, new BatchJobResponseDto
    {
        Id = "job",
        Status = status,
        Results = new()
        {
            [resultId] = new()
            {
                ResultId = resultId,
                Status = JavinizerJobStatus.Completed,
                Revision = revision,
                Movie = new() { Title = "Stored", CastVersion = castVersion },
            },
        },
    }, null);

    private int SeedJob(JavinizerBatchJobResult job)
    {
        torrentSortService.SettleActorConflictsAsync(default).ReturnsForAnyArgs([]);
        torrentSortService.PollJobAsync(default).ReturnsForAnyArgs(job);
        torrentSortService.GetResultSourcesAsync(default, default!).ReturnsForAnyArgs(new JavinizerSourcesResult(true, [], null));
        torrentSortService.GetScrapersAsync().ReturnsForAnyArgs(new JavinizerScrapersResult(true, [], null));
        using var db = factory.CreateDbContext();
        var torrent = new TorrentDownload { Movie = new Movie { Code = "DEVR-041" }, MovieCode = "DEVR-041", JavinizerBatchJobId = "job" };
        db.TorrentDownloads.Add(torrent);
        db.SaveChanges();
        return torrent.Id;
    }
}

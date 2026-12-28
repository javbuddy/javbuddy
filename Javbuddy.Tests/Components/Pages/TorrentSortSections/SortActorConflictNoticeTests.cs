using Bunit;
using Javbuddy.Components.Pages.TorrentSortSections;
using Javbuddy.Services.Common;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Torrents;
using Javbuddy.Services.Torrents.SortWizard;
using Javbuddy.Tests.TestSupport;
using NSubstitute;

namespace Javbuddy.Tests.Components.Pages.TorrentSortSections;

public class SortActorConflictNoticeTests : BunitContext
{
    private readonly ITorrentSortService service = Substitute.For<ITorrentSortService>();
    private readonly WizardSession session = new(TestServices.TaskActivityTracker(), TestServices.SortReadinessTracker()) { TorrentDownloadId = 7 };

    private IRenderedComponent<SortActorConflictNotice> RenderNotice(bool identity, params string[] allowed)
    {
        var conflict = new SortActorConflict(5, "abc00123", "ABC-123", identity, "Scraped Name", "Known Name", allowed);
        session.ActorConflicts = [conflict];
        service.PollJobAsync(7, true, Arg.Any<CancellationToken>()).Returns(new JavinizerBatchJobResult(true, new BatchJobResponseDto(), null));
        service.SettleActorConflictsAsync(7, Arg.Any<CancellationToken>()).Returns([conflict]);
        return Render<SortActorConflictNotice>(p => p.Add(x => x.Conflict, conflict).Add(x => x.Review, new ReviewStep(session, service, _ => Task.CompletedTask)));
    }

    [Fact]
    public void OffersOnlyWhatJavinizerAccepts()
    {
        var cut = RenderNotice(identity: true, JavinizerConflictResolution.UseScraped);

        Assert.Equal(["Use Scraped Name"], cut.FindAll("button").Select(b => b.TextContent.Trim()));
    }

    [Fact]
    public void SomeoneElse_SearchesForTheNameAndReassigns()
    {
        service.SearchActressesAsync("Scraped Name", Arg.Any<CancellationToken>()).Returns(new JavinizerActressSearchResult(true, [new() { Id = 12, FirstName = "Right", LastName = "One" }], null));
        service.ResolveActorConflictAsync(5, JavinizerConflictResolution.Reassign, 12, Arg.Any<CancellationToken>()).Returns(OperationResult.Fail("not found"));
        var cut = RenderNotice(identity: false, JavinizerConflictResolution.Reassign);

        cut.Find("button").Click();
        cut.FindAll("button").Single(b => b.TextContent.Contains("Right")).Click();

        service.Received(1).ResolveActorConflictAsync(5, JavinizerConflictResolution.Reassign, 12, Arg.Any<CancellationToken>());
        Assert.Equal("not found", session.ReviewError); // still open, so the refusal is shown
    }
}

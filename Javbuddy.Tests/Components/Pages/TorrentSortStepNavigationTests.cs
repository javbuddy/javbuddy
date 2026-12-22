using Bunit;
using Javbuddy.Components.Pages;
using Javbuddy.Models;
using Javbuddy.Services.Ffmpeg;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.LocalLibrary;
using Javbuddy.Services.Torrents;
using Javbuddy.Services.VrMerge;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace Javbuddy.Tests.Components.Pages;

/// <summary>The steps' Back buttons: each step is a component of its own, so going back has to reach the page, which
/// swaps the step and moves the highlight in the step list.</summary>
public class TorrentSortStepNavigationTests : BunitContext
{
    [Theory]
    [InlineData(WizardStep.Scan, "Back", WizardStep.Merge, "1. Merge")]
    [InlineData(WizardStep.Destination, "Back", WizardStep.Scan, "2. Scan")]
    [InlineData(WizardStep.Preview, "Back to Review", WizardStep.Review, "5. Review")]
    public async Task Back_ShowsThePreviousStep(WizardStep from, string button, WizardStep to, string activeLabel)
    {
        using var factory = TestDbContextFactory.ForComponents();
        int torrentDownloadId;
        using (var db = factory.CreateDbContext())
        {
            var torrent = new TorrentDownload { Movie = new Movie { Code = "ABC-123" }, MovieCode = "ABC-123", SavePath = "/downloads/ABC-123" };
            db.TorrentDownloads.Add(torrent);
            db.SaveChanges();
            torrentDownloadId = torrent.Id;
        }

        var pathMapping = Substitute.For<IPathMappingService>();
        pathMapping.TranslateAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(call => call.Arg<string>());
        var state = new TorrentSortWizardState(
            Substitute.For<ITorrentSortService>(), pathMapping, Substitute.For<ILocalLibraryClient>(), factory,
            new ConfigurationBuilder().Build(), Substitute.For<IVrMergeService>(), Substitute.For<IVrMergeJobTracker>(),
            Substitute.For<IFfmpegBinaryResolver>());
        Services.AddSingleton(state);
        var destinationAccess = Substitute.For<IJavinizerDestinationAccessService>();
        destinationAccess.CheckAsync(Arg.Any<CancellationToken>()).Returns(DestinationAccessReport.None);
        Services.AddSingleton(destinationAccess);

        var cut = Render<TorrentSort>(p => p.Add(x => x.TorrentDownloadId, torrentDownloadId));
        cut.WaitForAssertion(() => Assert.Contains("Folder or file to scan", cut.Markup));
        await cut.InvokeAsync(() =>
        {
            state.Step = from;
            state.Session.NotifyStateChanged();
        });

        cut.FindAll("button").Single(b => b.TextContent.Trim() == button).Click();

        cut.WaitForAssertion(() => Assert.Equal(activeLabel, cut.Find(".sort-step-active").TextContent));
        Assert.Equal(to, state.Step);
    }
}

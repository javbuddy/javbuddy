using Bunit;
using Javbuddy.Components.Pages.TorrentSortSections;
using Javbuddy.Services.Common;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Torrents;
using Javbuddy.Services.Torrents.SortWizard;
using Javbuddy.Tests.TestSupport;
using NSubstitute;

namespace Javbuddy.Tests.Components.Pages.TorrentSortSections;

public class SortScanStepTests : BunitContext
{
    [Theory]
    [InlineData(DestinationAccessProblem.NotAllowed, true)]
    [InlineData(DestinationAccessProblem.Denied, false)]
    public async Task FolderJavinizerMayNotOpen_IsNamed_AndCanOnlyBeAllowedWhenNotDenied(DestinationAccessProblem problem, bool hasButton)
    {
        var service = Substitute.For<ITorrentSortService>();
        service.ScanAsync(Arg.Any<int>(), "/downloads/x", Arg.Any<CancellationToken>()).Returns(new TorrentScanResult(false, null, "403",
            new DestinationAccessIssue(new DestinationAccessPath(DestinationAccessPathKind.DownloadFolder, "", "/downloads"), problem)));
        service.AllowScanFolderAsync("/downloads", Arg.Any<CancellationToken>()).Returns(OperationResult.Ok());
        var step = new ScanStep(new WizardSession(TestServices.TaskActivityTracker()), service);
        step.SetSourcePath("/downloads/x", mapped: false);
        await step.ScanAsync();

        var cut = Render<SortScanStep>(p => p.Add(x => x.Step, step));

        Assert.Equal("/downloads", cut.Find(".sort-scan-access code").TextContent);
        var buttons = cut.FindAll(".sort-scan-access button");
        Assert.Equal(hasButton, buttons.Count == 1);
        Assert.Equal(hasButton, cut.FindAll(".sort-scan-access a[href='/settings/connections']").Count == 1);
        if (!hasButton) return;
        buttons[0].Click();
        await service.Received(1).AllowScanFolderAsync("/downloads", Arg.Any<CancellationToken>());
    }
}

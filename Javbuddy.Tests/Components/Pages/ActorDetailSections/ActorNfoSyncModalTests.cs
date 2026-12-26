using Bunit;
using Javbuddy.Components.Pages.ActorDetailSections;
using Javbuddy.Models;
using Javbuddy.Services.Nfo;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace Javbuddy.Tests.Components.Pages.ActorDetailSections;

public class ActorNfoSyncModalTests : BunitContext
{
    public ActorNfoSyncModalTests() => JSInterop.AllowModalShell();

    [Fact]
    public void Modal_WhenShowFalse_RendersNothing()
    {
        var nfoSyncService = Substitute.For<INfoSyncService>();
        Services.AddSingleton(nfoSyncService);

        var actor = new Actor { Id = 1, FirstName = "Yua", LastName = "Mikami" };
        var cut = Render<ActorNfoSyncModal>(p => p
            .Add(x => x.Show, false)
            .Add(x => x.Actor, actor));

        Assert.Empty(cut.FindAll(".modal-shell-panel"));
    }

    [Fact]
    public void Modal_WhenShowTrue_LoadsAndDisplaysPreview()
    {
        var nfoSyncService = Substitute.For<INfoSyncService>();
        var actor = new Actor { Id = 1, FirstName = "Yua", LastName = "Mikami" };
        var preview = new ActorNfoSyncPreviewResult(
            1,
            "Mikami Yua",
            [
                new ActorNfoMoviePreview(10, "IPX-001", "Movie 1", "/path/1.nfo", ActorNfoMovieStatus.WillUpdate, ["Yua Mikami"], "Mikami Yua"),
                new ActorNfoMoviePreview(11, "IPX-002", "Movie 2", "/path/2.nfo", ActorNfoMovieStatus.UpToDate, ["Mikami Yua"], "Mikami Yua")
            ]);
        nfoSyncService.PreviewSyncActorAsync(1, Arg.Any<IReadOnlyList<string>?>(), Arg.Any<CancellationToken>())
            .Returns(preview);
        Services.AddSingleton(nfoSyncService);

        var cut = Render<ActorNfoSyncModal>(p => p
            .Add(x => x.Show, true)
            .Add(x => x.Actor, actor));

        Assert.Contains("Sync .nfo Files — Mikami Yua", cut.Find(".modal-shell-title").TextContent);
        Assert.Contains("1 need update", cut.Find(".sync-stats-bar").TextContent);
        Assert.Contains("1 up to date", cut.Find(".sync-stats-bar").TextContent);

        var rows = cut.FindAll("tbody tr");
        Assert.Equal(2, rows.Count);
        Assert.Contains("IPX-001", rows[0].TextContent);
        Assert.Contains("Will update", rows[0].TextContent);
        Assert.Contains("IPX-002", rows[1].TextContent);
        Assert.Contains("Up to date", rows[1].TextContent);

        var syncBtn = cut.Find(".btn-primary");
        Assert.Contains("Sync 1 .nfo File", syncBtn.TextContent);
        Assert.False(syncBtn.HasAttribute("disabled"));
    }

    [Fact]
    public async Task Modal_WhenSyncClicked_CallsSyncActorAsync()
    {
        var nfoSyncService = Substitute.For<INfoSyncService>();
        var actor = new Actor { Id = 1, FirstName = "Yua", LastName = "Mikami" };
        var preview = new ActorNfoSyncPreviewResult(
            1,
            "Mikami Yua",
            [
                new ActorNfoMoviePreview(10, "IPX-001", "Movie 1", "/path/1.nfo", ActorNfoMovieStatus.WillUpdate, ["Yua Mikami"], "Mikami Yua")
            ]);
        var syncResult = new ActorNfoSyncResult(
            1,
            "Mikami Yua",
            1,
            1,
            0,
            0,
            0,
            [new ActorNfoMovieResult(10, "IPX-001", "/path/1.nfo", ActorNfoMovieStatus.WillUpdate, "Updated")]);

        nfoSyncService.PreviewSyncActorAsync(1, Arg.Any<IReadOnlyList<string>?>(), Arg.Any<CancellationToken>())
            .Returns(preview);
        nfoSyncService.SyncActorAsync(1, Arg.Any<IReadOnlyList<string>?>(), Arg.Any<CancellationToken>())
            .Returns(syncResult);
        Services.AddSingleton(nfoSyncService);

        var cut = Render<ActorNfoSyncModal>(p => p
            .Add(x => x.Show, true)
            .Add(x => x.Actor, actor));

        var syncBtn = cut.Find(".btn-primary");
        await cut.InvokeAsync(() => syncBtn.Click());

        await nfoSyncService.Received(1).SyncActorAsync(1, Arg.Any<IReadOnlyList<string>?>(), Arg.Any<CancellationToken>());
        Assert.Contains("Sync complete! Updated 1 .nfo file", cut.Find(".alert-success").TextContent);
    }

    [Fact]
    public async Task Modal_WhenCloseClicked_InvokesOnClose()
    {
        var nfoSyncService = Substitute.For<INfoSyncService>();
        var actor = new Actor { Id = 1, FirstName = "Yua", LastName = "Mikami" };
        var preview = new ActorNfoSyncPreviewResult(1, "Yua Mikami", []);
        nfoSyncService.PreviewSyncActorAsync(1, Arg.Any<IReadOnlyList<string>?>(), Arg.Any<CancellationToken>())
            .Returns(preview);
        Services.AddSingleton(nfoSyncService);

        bool closed = false;
        var cut = Render<ActorNfoSyncModal>(p => p
            .Add(x => x.Show, true)
            .Add(x => x.Actor, actor)
            .Add(x => x.OnClose, () => closed = true));

        var closeBtn = cut.Find(".modal-shell-close-btn");
        await cut.InvokeAsync(() => closeBtn.Click());

        Assert.True(closed);
    }

    [Fact]
    public void UntilThePreviewLoads_ShowsTheTableFrameWithSlots_NotTheEmptyMessage()
    {
        var nfoSyncService = Substitute.For<INfoSyncService>();
        var pending = new TaskCompletionSource<ActorNfoSyncPreviewResult>();
        nfoSyncService.PreviewSyncActorAsync(1, Arg.Any<IReadOnlyList<string>?>(), Arg.Any<CancellationToken>())
            .Returns(pending.Task);
        Services.AddSingleton(nfoSyncService);

        var cut = Render<ActorNfoSyncModal>(p => p
            .Add(x => x.Show, true)
            .Add(x => x.Actor, new Actor { Id = 1, FirstName = "Yua", LastName = "Mikami" }));

        Assert.Equal("true", cut.Find(".sync-preview-loading").GetAttribute("aria-busy"));
        Assert.Contains("Current in .nfo", cut.Find("thead").TextContent);
        Assert.Equal(8, cut.FindAll("tbody tr").Count);
        Assert.NotNull(cut.Find(".sync-stats-bar .skeleton"));
        Assert.DoesNotContain("No movies linked to this actor.", cut.Markup);
        Assert.DoesNotContain("Loading", cut.Markup);
        var syncButton = cut.Find(".btn-primary");
        Assert.True(syncButton.HasAttribute("disabled"));
        Assert.Equal("Sync .nfo Files", syncButton.TextContent.Trim());

        pending.SetResult(new ActorNfoSyncPreviewResult(
            1,
            "Mikami Yua",
            [new ActorNfoMoviePreview(10, "IPX-001", "Movie 1", "/path/1.nfo", ActorNfoMovieStatus.WillUpdate, ["Yua Mikami"], "Mikami Yua")]));

        cut.WaitForAssertion(() => Assert.Contains("IPX-001", cut.Find("tbody tr").TextContent));
        Assert.Single(cut.FindAll("tbody tr"));
        Assert.Empty(cut.FindAll(".skeleton"));
        Assert.Contains("Sync 1 .nfo File", cut.Find(".btn-primary").TextContent);
        Assert.False(cut.Find(".btn-primary").HasAttribute("disabled"));
    }
}

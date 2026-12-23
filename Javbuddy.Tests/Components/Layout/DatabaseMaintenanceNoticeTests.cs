using Bunit;
using Javbuddy.Components.Layout;
using Javbuddy.Services.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Javbuddy.Tests.Components.Layout;

public class DatabaseMaintenanceNoticeTests : BunitContext
{
    private readonly DatabaseMaintenanceGate gate = new();

    public DatabaseMaintenanceNoticeTests() => Services.AddSingleton(gate);

    [Fact]
    public async Task AnOpenPage_ShowsTheNotice_ForAsLongAsTheVacuumRuns()
    {
        var cut = Render<DatabaseMaintenanceNotice>();
        // Empty but present, or a screen reader wouldn't announce the text when it's added.
        Assert.Equal("", cut.Find("[role=status]").TextContent.Trim());

        var vacuum = await gate.EnterExclusiveAsync();
        cut.WaitForAssertion(() => Assert.Contains("Saves have to wait", cut.Find("[role=status]").TextContent));

        vacuum.Dispose();
        cut.WaitForAssertion(() => Assert.Equal("", cut.Find("[role=status]").TextContent.Trim()));
    }

    [Fact]
    public async Task APageOpenedDuringTheVacuum_ShowsTheNoticeAtOnce()
    {
        using var vacuum = await gate.EnterExclusiveAsync();

        var cut = Render<DatabaseMaintenanceNotice>();

        Assert.NotEmpty(cut.FindAll(".database-maintenance-notice"));
    }

    [Fact]
    public async Task AVacuumStillWaitingForItsTurn_ShowsNothing()
    {
        var cut = Render<DatabaseMaintenanceNotice>();
        using var rescan = await gate.EnterSharedAsync();
        using var cts = new CancellationTokenSource();

        var waiting = gate.EnterExclusiveAsync(cts.Token);

        Assert.Empty(cut.FindAll(".database-maintenance-notice"));
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
    }

    [Fact]
    public async Task AClosedPage_StopsListening()
    {
        var cut = Render<DatabaseMaintenanceNotice>();
        var renders = cut.RenderCount;

        await DisposeComponentsAsync();
        (await gate.EnterExclusiveAsync()).Dispose();

        Assert.Equal(renders, cut.RenderCount);
    }
}

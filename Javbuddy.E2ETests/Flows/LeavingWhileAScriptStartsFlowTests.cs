using Javbuddy.E2ETests.Fixtures;
using Javbuddy.E2ETests.Support;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Javbuddy.E2ETests.Flows;

/// <summary>A page that is left at the moment the server calls its script. Enhanced navigation takes the old page out of the
/// browser before the server hears of it, so such a call arrives with null for an element, and one that throws on it ends
/// the circuit of the page just opened.</summary>
[Collection(E2ECollection.Name)]
public sealed class LeavingWhileAScriptStartsFlowTests
{
    private readonly E2EFixture fixture;

    public LeavingWhileAScriptStartsFlowTests(E2EFixture fixture)
    {
        this.fixture = fixture;
        fixture.ResetFakes();
    }

    [Theory]
    [InlineData("/system/status", "bind")]
    [InlineData("/system/backups", "Blazor._internal.InputFile.init")]
    [InlineData("/system/wrapped/2020", "bind")]
    [InlineData("/settings/automatic-sorting", "guardUnsaved")]
    [InlineData("/activity/queue", "keepFocus")]
    public async Task TheCircuitStaysAlive(string path, string function) =>
        await AssertCircuitSurvivesLeavingAsync(await fixture.NewPageAsync(), path, function);

    /// <summary>Opens <paramref name="path"/>, leaves it while the server's call of <paramref name="function"/> is on its
    /// way, and checks that the circuit still works afterwards.</summary>
    internal static async Task AssertCircuitSurvivesLeavingAsync(IPage page, string path, string function)
    {
        var connection = new CircuitConnection();
        await connection.AttachAsync(page);
        var called = connection.HoldRepliesFromCall(function);
        await page.GotoAsync(path);
        await called;

        await page.EvaluateAsync("() => Blazor.navigateTo('/system/tasks')");
        await Expect(page.Locator("h1", new() { HasText = "Scheduled" })).ToBeVisibleAsync();
        connection.ReleaseReplies();

        // Its Copy button is enabled by the circuit, after a call to the browser and back.
        await page.EvaluateAsync("() => Blazor.navigateTo('/system/status')");
        await Expect(page.GetByTitle("Copy the MCP address")).ToBeEnabledAsync();
        await page.AssertNoBlazorErrorAsync();
        // Once a circuit has ended, the next page can get a new one.
        Assert.Equal(1, connection.Opened);
    }
}

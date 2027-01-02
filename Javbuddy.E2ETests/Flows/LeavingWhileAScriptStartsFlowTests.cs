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

    private const string Focus = "Blazor._internal.domWrapper.focus";

    [Fact]
    public async Task LeavingWhileAnArrowKeyMovesTheFocus_KeepsTheCircuitAlive() =>
        await AssertCircuitSurvivesLeavingAsync(await fixture.NewPageAsync(), "/system/statistics", Focus, async page =>
            await page.GetByRole(AriaRole.Tab).First.PressAsync("ArrowRight"));

    [Fact]
    public async Task LeavingWhileAMenuGivesTheFocusBack_KeepsTheCircuitAlive()
    {
        // Without an actor the page has no toolbar.
        await DbSeeding.SeedActorAsync(fixture.DbFactory, "E2E-LEAVE Sample");
        await AssertCircuitSurvivesLeavingAsync(await fixture.NewPageAsync(), "/actors", Focus, async page =>
        {
            // On the button, whose keys are Blazor's. An error from a key pressed in the menu goes back to the script.
            var button = page.GetByRole(AriaRole.Button, new() { Name = "Sort:" });
            await button.ClickUntilVisibleAsync(page.Locator(".sort-dropdown-menu"));
            await button.PressAsync("Escape");
        });
    }

    /// <summary>Opens <paramref name="path"/>, leaves it while the server's call of <paramref name="function"/> is on its
    /// way, and checks that the circuit still works afterwards.</summary>
    /// <param name="page">A new page.</param>
    /// <param name="path">The page to leave.</param>
    /// <param name="function">The JS function, as .NET names it.</param>
    /// <param name="act">What makes the server call it; null when it does while the page starts.</param>
    internal static async Task AssertCircuitSurvivesLeavingAsync(IPage page, string path, string function, Func<IPage, Task>? act = null)
    {
        var connection = new CircuitConnection();
        await connection.AttachAsync(page);
        if (act is not null) await page.GotoInteractiveAsync(path);
        var called = connection.HoldRepliesFromCall(function);
        if (act is null) await page.GotoAsync(path);
        else await act(page);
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

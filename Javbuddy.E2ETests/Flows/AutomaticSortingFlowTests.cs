using System.Text.RegularExpressions;
using Javbuddy.E2ETests.Fixtures;
using Javbuddy.E2ETests.Support;
using static Microsoft.Playwright.Assertions;

namespace Javbuddy.E2ETests.Flows;

[Collection(E2ECollection.Name)]
public class AutomaticSortingFlowTests(E2EFixture fixture)
{
    [Fact]
    public async Task LeavingWithUnsavedChanges_AsksFirst()
    {
        fixture.ResetFakes();
        var page = await fixture.NewPageAsync();
        List<string> asked = [];
        var leave = false;
        page.Dialog += async (_, dialog) =>
        {
            asked.Add(dialog.Message);
            await (leave ? dialog.AcceptAsync() : dialog.DismissAsync());
        };
        await page.GotoInteractiveAsync("/settings/automatic-sorting");
        var link = page.Locator("nav.nav a", new() { HasText = "Movies" }).First;

        await page.GetByLabel("Delete downloads after sorting").ClickAsync();
        await link.ClickAsync();
        Assert.Equal(["Leave without saving your changes?"], asked);
        await Expect(page).ToHaveURLAsync(new Regex("/settings/automatic-sorting$"));
        await Expect(page.GetByLabel("Delete downloads after sorting")).ToBeCheckedAsync();

        leave = true;
        await link.ClickAsync();
        await Expect(page).Not.ToHaveURLAsync(new Regex("/settings/automatic-sorting$"));
        Assert.Equal(2, asked.Count);

        // Nothing changed: nothing to ask.
        await page.GotoInteractiveAsync("/settings/automatic-sorting");
        await page.Locator("nav.nav a", new() { HasText = "Movies" }).First.ClickAsync();
        await Expect(page).Not.ToHaveURLAsync(new Regex("/settings/automatic-sorting$"));
        Assert.Equal(2, asked.Count);
    }
}

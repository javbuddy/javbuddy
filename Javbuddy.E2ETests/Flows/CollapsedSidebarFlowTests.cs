using System.Text.RegularExpressions;
using Javbuddy.E2ETests.Fixtures;
using Javbuddy.E2ETests.Support;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Javbuddy.E2ETests.Flows;

/// <summary>Which of a section's two links shows is decided by CSS alone, from the attribute the collapse button sets.</summary>
[Collection(E2ECollection.Name)]
public class CollapsedSidebarFlowTests(E2EFixture fixture)
{
    [Fact]
    public async Task SectionIcon_OpensTheNextPage_OnlyWhileTheSidebarIsCollapsed()
    {
        var page = await fixture.NewPageAsync();
        await page.GotoInteractiveAsync("/activity/queue");
        var link = page.Locator("nav.nav a.nav-link:visible").Nth(3);

        await Expect(page.Locator("nav.nav a.nav-link:visible")).ToHaveCountAsync(6);
        await page.Locator("nav.nav a.nav-sublink", new() { HasText = "History" }).ClickAsync();
        await Expect(page).ToHaveURLAsync(new Regex("/activity/history$"));
        await link.ClickAsync();
        await Expect(page).ToHaveURLAsync(new Regex("/activity/queue$"));

        await page.Locator(".sidebar-collapse-toggle").ClickAsync();
        await Expect(page.Locator("nav.nav a.nav-link:visible")).ToHaveCountAsync(6);
        await Expect(page.Locator(".nav-subitems")).ToBeHiddenAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "Activity, next: History" }).ClickAsync();
        await Expect(page).ToHaveURLAsync(new Regex("/activity/history$"));
        await page.GetByRole(AriaRole.Link, new() { Name = "Activity, next: Torrents" }).PressAsync("Enter");
        await Expect(page).ToHaveURLAsync(new Regex("/activity/torrents$"));
        await page.GetByRole(AriaRole.Link, new() { Name = "Activity, next: Queue" }).ClickAsync();
        await Expect(page).ToHaveURLAsync(new Regex("/activity/queue$"));

        // The phone menu has room for the labels, so it stays the full one.
        await page.SetViewportSizeAsync(390, 800);
        await page.GotoInteractiveAsync("/activity/queue");
        await page.Locator(".navbar-toggler").ClickAsync();
        await Expect(page.Locator("nav.nav a.nav-link:visible")).ToHaveCountAsync(6);
        await Expect(link).ToHaveAccessibleNameAsync(new Regex("^Activity"));
        await Expect(page.Locator(".nav-cycle-link:visible")).ToHaveCountAsync(0);
        await Expect(page.Locator(".nav-subitems")).ToBeVisibleAsync();
    }
}

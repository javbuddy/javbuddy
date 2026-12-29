using Javbuddy.E2ETests.Fixtures;
using Javbuddy.E2ETests.Support;
using Javbuddy.Services.MovieDiscovery;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Javbuddy.E2ETests.Flows;

[Collection(E2ECollection.Name)]
public class DiscoverySourcesSettingsTests(E2EFixture fixture)
{
    [Fact]
    public async Task MetadataSettings_ShowsDiscoveryAndSourcesSections_AndSavedSourceTogglesPersist()
    {
        var page = await fixture.NewPageAsync();
        try
        {
            await page.GotoInteractiveAsync("/settings/metadata");

            await Expect(page.Locator("h2.metadata-section-title")).ToHaveTextAsync(["Movies", "Actors", "Discovery", "Sources"]);
            var sources = page.Locator("section.metadata-section", new() { Has = page.GetByRole(AriaRole.Heading, new() { Name = "Sources" }) });
            await Expect(sources.Locator(".status-tile-title", new() { HasText = "r18.dev" })).ToBeVisibleAsync();

            var tile = page.Locator(".status-tile", new() { HasText = "Studio sources" });
            await Expect(tile).ToContainTextAsync("0 of 24 enabled");
            await tile.ClickAsync();
            await page.GetByLabel("Moodyz").CheckAsync();
            await page.GetByRole(AriaRole.Button, new() { Name = "Save", Exact = true }).Last.ClickAsync();
            await Expect(tile).ToContainTextAsync("1 of 24 enabled");

            await page.ReloadAsync();
            await Expect(page.Locator(".status-tile", new() { HasText = "Studio sources" })).ToContainTextAsync("1 of 24 enabled");
        }
        finally
        {
            await page.CloseAsync();
            // The other flows share the app and expect discovery off, its default.
            using var scope = fixture.App.Services.CreateScope();
            var discovery = scope.ServiceProvider.GetRequiredService<IDiscoverySettingsService>();
            await discovery.SaveAsync((await discovery.GetSourcesAsync()).ToDictionary(source => source.SourceName, _ => false));
        }
    }
}

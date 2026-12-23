using Javbuddy.E2ETests.Fixtures;
using Microsoft.Playwright;

namespace Javbuddy.E2ETests.SmokeTests;

/// <summary>Every loading shimmer in the served stylesheets, also one added later, stands still when the browser asks
/// for reduced motion. Needs a real browser: it's the cascade between app.css and the scoped component styles.</summary>
[Collection(E2ECollection.Name)]
public class ReducedMotionTests(E2EFixture fixture)
{
    // Builds an element for each rule that animates a shimmer (told by its keyframes' name) and returns the selectors
    // of those that are visible and moving. Bootstrap's own aren't used.
    private const string MovingShimmers = """
        () => {
            const rules = [];
            const walk = list => {
                for (const rule of list) {
                    if (rule.styleSheet) walk(rule.styleSheet.cssRules);
                    else if (rule.selectorText && /shimmer|skeleton|wave/.test(rule.style.animationName)) rules.push(rule);
                    else if (rule.cssRules) walk(rule.cssRules);
                }
            };
            for (const sheet of document.styleSheets) {
                if (!sheet.href?.includes('bootstrap')) walk(sheet.cssRules);
            }
            return rules.map(rule => rule.selectorText).filter(selector => {
                const [, element, pseudo] = selector.match(/^(.*?)(::?\w+)?$/);
                const node = document.body.appendChild(document.createElement('div'));
                for (const [, name] of element.matchAll(/\.([\w-]+)/g)) node.classList.add(name);
                for (const [, name] of element.matchAll(/\[([\w-]+)\]/g)) node.setAttribute(name, '');
                if (!node.matches(element)) throw new Error(`Can't build an element for ${selector}`);
                const style = getComputedStyle(node, pseudo);
                const moves = style.display !== 'none' && style.animationName !== 'none';
                node.remove();
                return moves;
            });
        }
        """;

    [Fact]
    public async Task LoadingShimmers_StandStill_WithReducedMotion()
    {
        var page = await fixture.NewPageAsync();
        await page.GotoAsync("/settings");

        await page.EmulateMediaAsync(new() { ReducedMotion = ReducedMotion.NoPreference });
        var moving = await page.EvaluateAsync<string[]>(MovingShimmers);
        // The shared Skeleton slot, the poster grid, the scene preview and the stills; proves the check finds them.
        Assert.True(moving.Length >= 4, $"Found only: {string.Join(", ", moving)}");

        await page.EmulateMediaAsync(new() { ReducedMotion = ReducedMotion.Reduce });
        Assert.Empty(await page.EvaluateAsync<string[]>(MovingShimmers));
    }
}

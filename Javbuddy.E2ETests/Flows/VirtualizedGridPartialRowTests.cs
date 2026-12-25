using Javbuddy.E2ETests.Fixtures;

namespace Javbuddy.E2ETests.Flows;

/// <summary>The shared VirtualizedGrid when the loaded window ends partway through a row, as the first 60 items
/// do in seven columns. The real module with a stand-in for .NET, for a fixed column count.</summary>
[Collection(E2ECollection.Name)]
public class VirtualizedGridPartialRowTests(E2EFixture fixture)
{
    [Theory]
    // The one missing item belongs in the row the window already ends in: no extra row, but still loaded.
    [InlineData(61, 0)]
    // Four items fill that row (60 = 8 * 7 + 4, so three fit), and one starts the next.
    [InlineData(64, 1)]
    public async Task WindowEndingMidRow_ReservesOnlyMissingRows_AndLoadsTheRest(int total, int missingRows)
    {
        var page = await fixture.NewPageAsync();
        await page.SetViewportSizeAsync(1280, 720);
        // Any page of this origin without Blazor.
        await page.GotoAsync("/js/app-shell.js");
        var result = await page.EvaluateAsync<int[]>("""
            async total => {
                const settle = () => new Promise(r => requestAnimationFrame(() => requestAnimationFrame(() => setTimeout(r, 50))));
                document.body.innerHTML = `<div id="wrapper"><div id="leading" data-window-start="0" data-window-count="60" data-total-count="${total}"></div>
                    <div class="grid" style="display: grid; grid-template-columns: repeat(7, 100px)">${'<div class="card" style="height: 100px"></div>'.repeat(60)}</div><div id="trailing"></div></div>`;
                const requestedEnds = [];
                const dotNetRef = { invokeMethodAsync: (_, start, count) => { requestedEnds.push(start + count); return Promise.resolve(); } };
                const at = id => document.getElementById(id);
                const grid = await import('/Components/Shared/VirtualizedGrid.razor.js');
                grid.init('partial-row', dotNetRef, at('wrapper'), at('leading'), at('trailing'),
                    { activePath: location.pathname, gridSelector: '.grid', cardSelector: '.card' });
                await settle();
                const trailingHeight = at('trailing').getBoundingClientRect().height;
                window.scrollTo(0, document.documentElement.scrollHeight);
                await settle();
                grid.dispose('partial-row');
                return [Math.round(trailingHeight), Math.max(0, ...requestedEnds)];
            }
            """, total);

        Assert.Equal(missingRows * 100, result[0]);
        Assert.True(result[1] >= total, $"The grid should have asked for all {total} items, but asked up to {result[1]}.");
    }
}

using Javbuddy.E2ETests.Fixtures;
using Javbuddy.E2ETests.Support;

namespace Javbuddy.E2ETests.Flows;

/// <summary>ClipCard.razor.js's measureTagOverflow, run in a real browser on plain tag rows: each row keeps the
/// chips that fit beside its "+N" badge and marks the rest data-cut, both for the rows there when it's bound and for
/// a batch of rows added at once (a Scenes wall window shift), which it measures in phases rather than row by row.
/// bUnit has no layout to measure.</summary>
[Collection(E2ECollection.Name)]
public class ClipCardTagOverflowTests(E2EFixture fixture)
{
    [Fact]
    public async Task RowsPresentAndRowsAddedInABatch_KeepTheChipsThatFitBesideTheBadge()
    {
        var page = await fixture.NewPageAsync();
        await page.GotoInteractiveAsync("/");

        var result = await page.EvaluateAsync<string[]>(
            """
            async () => {
                const { measureTagOverflow } = await import('/Components/Shared/ClipCard.razor.js');
                // The layout ClipCard.razor.css gives the row (its scoped rules don't reach these elements).
                const style = document.body.appendChild(document.createElement('style'));
                style.textContent = `
                    .t-wall .scene-wall-tags-slot { position: relative; height: 18px; }
                    .t-wall .scene-wall-tags { position: absolute; left: 0; right: 0; bottom: 0; display: flex; flex-wrap: nowrap; gap: 4px; height: 18px; overflow: hidden; }
                    .t-wall .scene-wall-tag { flex-shrink: 0; width: 50px; }
                    .t-wall .scene-wall-tag[data-cut] { display: none; }
                    .t-wall .scene-wall-tags-more { display: none; flex-shrink: 0; width: 30px; }
                    .t-wall .scene-wall-tags[data-overflow] .scene-wall-tags-more { display: block; }`;
                const wall = document.body.appendChild(document.createElement('div'));
                wall.className = 't-wall';
                // A card holding its tag slot, as the wall inserts them.
                const card = (width, chips) => {
                    const wrapper = document.createElement('div');
                    const slot = wrapper.appendChild(document.createElement('div'));
                    slot.className = 'scene-wall-tags-slot';
                    slot.style.width = `${width}px`;
                    const row = slot.appendChild(document.createElement('div'));
                    row.className = 'scene-wall-tags';
                    for (let i = 0; i < chips; i++) row.appendChild(document.createElement('span')).className = 'scene-wall-tag';
                    row.appendChild(document.createElement('span')).className = 'scene-wall-tags-more';
                    return wrapper;
                };
                const describe = () => [...wall.querySelectorAll('.scene-wall-tags')].map(row =>
                    `${row.querySelectorAll('.scene-wall-tag:not([data-cut])').length}/${row.querySelectorAll('.scene-wall-tag').length}`
                    + (row.hasAttribute('data-overflow') ? ` ${row.querySelector('.scene-wall-tags-more').dataset.count}` : ''));
                const frames = () => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve)));

                // 200px holds three 50px chips (with 4px gaps) beside a 30px badge, 100px one.
                wall.append(card(200, 2), card(200, 6));
                measureTagOverflow(wall);
                await frames();
                const initial = describe();

                // A window shift: several rows at once.
                const batch = document.createDocumentFragment();
                batch.append(card(100, 3), card(200, 3), card(200, 4));
                wall.appendChild(batch);
                await frames();
                const added = describe();
                wall.remove();
                style.remove();
                return [...initial, '--', ...added];
            }
            """);

        Assert.Equal(["2/2", "3/6 +3", "--", "2/2", "3/6 +3", "1/3 +2", "3/3", "3/4 +1"], result);
    }
}

using Bunit;
using Javbuddy.Components.Shared;
using Javbuddy.Tests.TestSupport;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;

namespace Javbuddy.Tests.Components.Shared;

public class SearchAddBoxTests : BunitContext
{
    public SearchAddBoxTests() => Services.AddSingleton(TimeProvider.System);

    private IRenderedComponent<SearchAddBox<string>> RenderBox(
        Func<string, CancellationToken, Task<IReadOnlyList<string>>> search,
        Action<string>? onAdd = null,
        Action<string>? onFreeText = null) =>
        Render<SearchAddBox<string>>(p =>
        {
            p.Add(x => x.ClassPrefix, "thing-search")
                .Add(x => x.Placeholder, "Find…")
                .Add(x => x.Search, search)
                .Add(x => x.ItemTemplate, item => b => b.AddContent(0, $"<{item}>"))
                .Add(x => x.OnAdd, EventCallback.Factory.Create<string>(this, s => onAdd?.Invoke(s)));
            if (onFreeText is not null) p.Add(x => x.OnAddFreeText, EventCallback.Factory.Create<string>(this, onFreeText));
        });

    private static Task<IReadOnlyList<string>> Results(params string[] items) => Task.FromResult<IReadOnlyList<string>>(items);

    [Fact]
    public void Initially_ShowsThePrefixedInputWithItsPlaceholder_AndNoResults()
    {
        var cut = RenderBox((_, _) => Results());

        Assert.Equal("Find…", cut.Find("input.thing-search-input").GetAttribute("placeholder"));
        Assert.Contains("thing-search", cut.Find(".search-add").ClassList);
        Assert.Empty(cut.FindAll(".thing-search-candidate"));
    }

    [Fact]
    public void Typing_ListsTheSearchResultsThroughTheItemTemplate()
    {
        var cut = RenderBox((_, _) => Results("a", "b"));

        cut.Find("input").Input("x");
        cut.WaitForElements(".thing-search-candidate");

        Assert.Equal(["<a>", "<b>"], cut.FindAll(".thing-search-results .thing-search-candidate").Select(c => c.TextContent.Trim()));
    }

    [Fact]
    public async Task TypingQuickly_SearchesOnceForTheFinalText()
    {
        var time = new SignalingFakeTimeProvider();
        Services.AddSingleton<TimeProvider>(time);
        var terms = new List<string>();
        var cut = RenderBox((term, _) => { terms.Add(term); return Results("a"); });
        var input = cut.Find("input");

        input.Input("s");
        input.Input("so");
        input.Input("sol");
        await time.PauseTypingAsync(keystrokes: 3);
        cut.WaitForElements(".thing-search-candidate");

        Assert.Equal(["sol"], terms);
    }

    [Fact]
    public void BlankInput_ClearsTheResultsWithoutSearching()
    {
        var searches = 0;
        var cut = RenderBox((_, _) => { searches++; return Results("a"); });
        cut.Find("input").Input("x");
        cut.WaitForElements(".thing-search-candidate");

        cut.Find("input").Input("  ");

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".thing-search-candidate")));
        Assert.Equal(1, searches);
    }

    [Fact]
    public void ClickingAResult_RaisesOnAddWithIt_AndResetsTheBox()
    {
        var added = new List<string>();
        var cut = RenderBox((_, _) => Results("a", "b"), added.Add);
        cut.Find("input").Input("x");
        cut.WaitForElements(".thing-search-candidate");

        cut.FindAll(".thing-search-candidate")[1].Click();

        cut.WaitForAssertion(() =>
        {
            Assert.Equal(["b"], added);
            Assert.Empty(cut.FindAll(".thing-search-candidate"));
            Assert.Equal("", cut.Find("input").GetAttribute("value") ?? "");
        });
    }

    [Fact]
    public void Enter_AddsTheTrimmedTextAsIs_OnlyWhenOnAddFreeTextIsSet()
    {
        var typed = new List<string>();
        var cut = RenderBox((_, _) => Results(), onFreeText: typed.Add);
        cut.Find("input").Input("  Brand New ");

        cut.Find("input").KeyDown(new KeyboardEventArgs { Key = "Enter" });

        // A pending debounced search resumes on the thread pool, so an event can be dispatched after it returns.
        cut.WaitForAssertion(() =>
        {
            Assert.Equal(["Brand New"], typed);
            Assert.Equal("", cut.Find("input").GetAttribute("value") ?? "");
        });

        var plain = RenderBox((_, _) => Results());
        plain.Find("input").Input("Brand New");
        plain.Find("input").KeyDown(new KeyboardEventArgs { Key = "Enter" });
        plain.WaitForAssertion(() => Assert.Equal("Brand New", plain.Find("input").GetAttribute("value")));
    }

    [Fact]
    public async Task SearchThatThrows_ShowsTheError_UntilTheNextSearchOrAnEmptyBox()
    {
        var cut = RenderBox((term, _) => term == "bad" ? throw new InvalidOperationException("database is locked") : Results("a"));

        await cut.Find("input").InputAsync("bad");
        Assert.Equal("Could not search: database is locked", cut.Find(".search-add-error").TextContent);

        await cut.Find("input").InputAsync("good");
        Assert.Empty(cut.FindAll(".search-add-error"));
        Assert.Single(cut.FindAll(".thing-search-candidate"));

        // The results of the earlier text can't be added under the error.
        await cut.Find("input").InputAsync("bad");
        Assert.Empty(cut.FindAll(".thing-search-candidate"));
        await cut.Find("input").InputAsync("");
        Assert.Empty(cut.FindAll(".search-add-error"));
    }

    // Keys can't reach a div, and one inside a form mustn't submit it.
    [Fact]
    public void ResultsAreButtons_AndTheInputHasAName()
    {
        var cut = RenderBox((_, _) => Results("a", "b"));
        cut.Find("input").Input("x");
        cut.WaitForElements(".thing-search-candidate");

        Assert.Equal("Find…", cut.Find("input").GetAttribute("aria-label"));
        Assert.Equal(2, cut.FindAll("button[type=button].thing-search-candidate").Count);
    }

    // The pressed button goes away with the results; without this the focus would fall out of a dialog around the box. After
    // a mouse click not into the input, which would swallow the shortcuts of the page around it.
    [Theory]
    [InlineData(0, "input")]
    [InlineData(1, ".search-add")]
    public void AddingAResult_FocusesTheInputAfterAKey_AndTheBoxAfterAClick(long detail, string focused)
    {
        var added = new List<string>();
        var cut = RenderBox((_, _) => Results("a"), added.Add);
        // Read now: bUnit's markup drops the reference when it renders again.
        var expected = cut.Find(focused).GetAttribute("blazor:elementReference");
        cut.Find("input").Input("x");
        cut.WaitForElement(".thing-search-candidate").Click(new MouseEventArgs { Detail = detail });

        cut.WaitForAssertion(() => Assert.Equal(["a"], added));
        Assert.Equal(expected, Assert.IsType<ElementReference>(JSInterop.VerifyFocusAsyncInvoke().Arguments[0]).Id);
    }
}

using Bunit;
using Javbuddy.Components.Shared;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using NSubstitute;

namespace Javbuddy.Tests.Components.Shared;

public class VirtualizedGridTests : BunitContext
{
    private readonly BunitJSModuleInterop module;
    private readonly List<(int Start, int Count, int Columns)> requested = [];
    private TaskCompletionSource? blockLoads;

    public VirtualizedGridTests()
    {
        module = JSInterop.SetupModule("./Components/Shared/VirtualizedGrid.razor.js");
        module.Setup<bool>("init", _ => true).SetResult(true);
        module.SetupVoid("scrollToTop", _ => true).SetVoidResult();
        module.SetupVoid("dispose", _ => true).SetVoidResult();
    }

    private IRenderedComponent<VirtualizedGrid> RenderGrid(bool ready = true) => Render<VirtualizedGrid>(p => p
        .Add(g => g.WindowStart, 12)
        .Add(g => g.WindowCount, 3)
        .Add(g => g.TotalCount, 200)
        .Add(g => g.GridSelector, ".grid")
        .Add(g => g.CardSelector, ".card")
        .Add(g => g.ActivePath, "/things")
        .Add(g => g.Ready, ready)
        .Add(g => g.LoadRange, async (start, count, columns) =>
        {
            requested.Add((start, count, columns));
            if (blockLoads is not null) await blockLoads.Task;
        })
        .AddChildContent("<div class=\"grid\"><div class=\"card\">a</div></div>"));

    [Fact]
    public void RendersTheWindowOnTheLeadingSpacer_AroundTheContent()
    {
        var cut = RenderGrid();

        var spacers = cut.FindAll(".virtualized-grid-spacer");
        Assert.Equal(2, spacers.Count);
        Assert.Equal("12", spacers[0].GetAttribute("data-window-start"));
        Assert.Equal("3", spacers[0].GetAttribute("data-window-count"));
        Assert.Equal("200", spacers[0].GetAttribute("data-total-count"));
        Assert.Single(cut.FindAll(".virtualized-grid .grid .card"));
    }

    [Fact]
    public void StartsTheJs_OnlyOnceReady()
    {
        var cut = RenderGrid(ready: false);
        Assert.DoesNotContain(module.Invocations, i => i.Identifier == "init");

        cut.Render(p => p.Add(g => g.Ready, true));

        var init = Assert.Single(module.Invocations, i => i.Identifier == "init");
        Assert.Equal("/things", init.Arguments[5]!.GetType().GetProperty("activePath")!.GetValue(init.Arguments[5]));
    }

    [Fact]
    public async Task RangesAskedForMidLoad_CoalesceIntoTheNewest()
    {
        var cut = RenderGrid();
        blockLoads = new TaskCompletionSource();

        var first = cut.InvokeAsync(() => cut.Instance.SetVisibleRange(0, 10, 2));
        await cut.InvokeAsync(() => cut.Instance.SetVisibleRange(20, 10, 2));
        await cut.InvokeAsync(() => cut.Instance.SetVisibleRange(40, 10, 2));
        blockLoads.SetResult();
        await first;

        Assert.Equal([(0, 10, 2), (40, 10, 2)], requested);
    }

    // The JS gave up the first request after a reconnect, and got its answer to the second one at once (#475).
    [Fact]
    public async Task ARangeAskedForMidLoad_StillLoads_WhenTheRunningLoadFails()
    {
        var cut = RenderGrid();
        blockLoads = new TaskCompletionSource();
        var first = cut.InvokeAsync(() => cut.Instance.SetVisibleRange(0, 10, 4));
        await cut.InvokeAsync(() => cut.Instance.SetVisibleRange(100, 10, 4));

        var failing = blockLoads;
        blockLoads = null;
        failing.SetException(new InvalidOperationException("database is locked"));
        await first;

        Assert.Equal([(0, 10, 4), (100, 10, 4)], requested);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StartsTheJsAgain_WhenAnAnswerWasLostWithTheConnection(bool importLost)
    {
        var reference = Substitute.For<IJSObjectReference>();
        var js = Substitute.For<IJSRuntime>();
        var imports = 0;
        var inits = 0;
#pragma warning disable BL0016 // Stubbing the calls, not making them.
        js.InvokeAsync<IJSObjectReference>("import", Arg.Any<CancellationToken>(), Arg.Any<object?[]>()).Returns(_ =>
            ++imports == 1 && importLost ? ValueTask.FromCanceled<IJSObjectReference>(new(true)) : ValueTask.FromResult(reference));
        reference.InvokeAsync<bool>("init", Arg.Any<CancellationToken>(), Arg.Any<object?[]>()).Returns(_ =>
            ++inits == 1 && !importLost ? ValueTask.FromCanceled<bool>(new(true)) : ValueTask.FromResult(true));
#pragma warning restore BL0016
        Services.AddSingleton(js);

        var cut = RenderGrid();

        cut.WaitForAssertion(() => Assert.Equal((2, importLost ? 1 : 2), (imports, inits)));
        cut.Render();
        Assert.Equal((2, importLost ? 1 : 2), (imports, inits));
    }

    [Fact]
    public async Task ScrollToTop_BeforeTheJsStarted_RunsOnceItHas()
    {
        var cut = RenderGrid(ready: false);

        await cut.InvokeAsync(() => cut.Instance.ScrollToTopAsync());
        Assert.DoesNotContain(module.Invocations, i => i.Identifier == "scrollToTop");

        cut.Render(p => p.Add(g => g.Ready, true));
        Assert.Single(module.Invocations, i => i.Identifier == "scrollToTop");
    }

    [Fact]
    public async Task Dispose_DetachesThisGridsJsState()
    {
        var cut = RenderGrid();
        var gridId = module.Invocations.Single(i => i.Identifier == "init").Arguments[0];

        await DisposeComponentsAsync();

        var dispose = Assert.Single(module.Invocations, i => i.Identifier == "dispose");
        Assert.Equal(gridId, dispose.Arguments[0]);
    }

    [Fact]
    public async Task Dispose_WhileTheImportIsPending_ReleasesTheModuleOnceItArrives()
    {
        var js = Substitute.For<IJSRuntime>();
        var reference = Substitute.For<IJSObjectReference>();
        var import = new TaskCompletionSource<IJSObjectReference>();
#pragma warning disable BL0016 // Stubbing the call, not making it.
        js.InvokeAsync<IJSObjectReference>("import", Arg.Any<CancellationToken>(), Arg.Any<object?[]>()).Returns(new ValueTask<IJSObjectReference>(import.Task));
#pragma warning restore BL0016
        Services.AddSingleton(js);
        var cut = RenderGrid();

        var disposing = cut.InvokeAsync(() => cut.Instance.DisposeAsync().AsTask());
        import.SetResult(reference);
        await disposing;

        await reference.Received(1).DisposeAsync();
    }

    // A page's reload can finish after the user navigated away and the grid was disposed.
    [Fact]
    public async Task ScrollToTop_AfterDisposal_DoesNothing()
    {
        var reference = ReferenceThatThrowsOnceDisposed(() => ValueTask.FromResult(true));
        var cut = RenderGrid();
        var grid = cut.Instance;

        await DisposeComponentsAsync();
        await grid.ScrollToTopAsync();

        await reference.Received(1).DisposeAsync();
        Assert.DoesNotContain(reference.ReceivedCalls(), c => c.GetArguments() is ["scrollToTop", ..]);
    }

    [Fact]
    public async Task APendingScrollToTop_IsDropped_WhenTheGridIsDisposedWhileTheJsStarts()
    {
        var init = new TaskCompletionSource<bool>();
        var reference = ReferenceThatThrowsOnceDisposed(() => new ValueTask<bool>(init.Task));
        var cut = RenderGrid(ready: false);
        await cut.InvokeAsync(() => cut.Instance.ScrollToTopAsync());
        cut.Render(p => p.Add(g => g.Ready, true));

        await cut.InvokeAsync(() => cut.Instance.DisposeAsync().AsTask());
        await cut.InvokeAsync(() => init.SetResult(true));

        Assert.DoesNotContain(reference.ReceivedCalls(), c => c.GetArguments() is ["scrollToTop", ..]);
    }

    // As the real JSObjectReference does; bUnit's own keeps answering after its disposal.
    private IJSObjectReference ReferenceThatThrowsOnceDisposed(Func<ValueTask<bool>> init)
    {
        var js = Substitute.For<IJSRuntime>();
        var reference = Substitute.For<IJSObjectReference>();
        var released = false;
#pragma warning disable BL0016 // Stubbing the calls, not making them.
        js.InvokeAsync<IJSObjectReference>("import", Arg.Any<CancellationToken>(), Arg.Any<object?[]>()).Returns(ValueTask.FromResult(reference));
        reference.InvokeAsync<bool>("init", Arg.Any<CancellationToken>(), Arg.Any<object?[]>()).Returns(_ => init());
        reference.When(r => r.DisposeAsync()).Do(_ => released = true);
        reference.When(r => r.InvokeAsync<Microsoft.JSInterop.Infrastructure.IJSVoidResult>("scrollToTop", Arg.Any<object?[]>()))
            .Do(_ => ObjectDisposedException.ThrowIf(released, reference));
#pragma warning restore BL0016
        Services.AddSingleton(js);
        return reference;
    }

    public static TheoryData<Exception> FailedImports => new()
    {
        // The circuit is gone, the import timed out on it, or the script couldn't be loaded.
        new JSDisconnectedException("gone"),
        new TaskCanceledException(),
        new JSException("Failed to fetch dynamically imported module"),
    };

    [Theory]
    [MemberData(nameof(FailedImports), DisableDiscoveryEnumeration = true)]
    public async Task Dispose_WhenThePendingImportFails_DoesNotThrow(Exception failure)
    {
        var js = Substitute.For<IJSRuntime>();
        var import = new TaskCompletionSource<IJSObjectReference>();
#pragma warning disable BL0016 // Stubbing the call, not making it.
        js.InvokeAsync<IJSObjectReference>("import", Arg.Any<CancellationToken>(), Arg.Any<object?[]>()).Returns(new ValueTask<IJSObjectReference>(import.Task));
#pragma warning restore BL0016
        Services.AddSingleton(js);
        // Not ready, so only the disposal waits for the import.
        var cut = RenderGrid(ready: false);

        var disposing = cut.InvokeAsync(() => cut.Instance.DisposeAsync().AsTask());
        import.SetException(failure);

        await disposing;
    }

    [Theory]
    [InlineData("60", null, 60)]
    [InlineData("0", null, 0)]
    [InlineData("-5", null, 0)]
    [InlineData("junk", null, 0)]
    [InlineData("60:Yua", null, 0)]
    [InlineData("60:Yua", "Yua", 60)]
    [InlineData("60:Yua", "Mio", 0)]
    [InlineData("60", "Yua", 0)]
    public void ReadWindowStart_TakesOnlyAPositiveStartOfTheSameScope(string cookie, string? scope, int expected)
    {
        var context = new DefaultHttpContext();
        context.Request.Headers.Cookie = $"window-start={cookie}";
        var accessor = Substitute.For<IHttpContextAccessor>();
        accessor.HttpContext.Returns(context);

        Assert.Equal(expected, VirtualizedGrid.ReadWindowStart(accessor, "window-start", scope));
        Assert.Equal(0, VirtualizedGrid.ReadWindowStart(accessor, "other-cookie", scope));
        Assert.Equal(0, VirtualizedGrid.ReadWindowStart(null, "window-start", scope));
    }
}

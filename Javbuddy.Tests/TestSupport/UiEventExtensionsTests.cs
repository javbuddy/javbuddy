using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Web;

namespace Javbuddy.Tests.TestSupport;

public sealed class UiEventExtensionsTests : BunitContext
{
    private sealed class Counter : ComponentBase
    {
        private int count;

        [Parameter] public Func<Task> OnClick { get; set; } = () => Task.CompletedTask;

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenElement(0, "button");
            builder.AddAttribute(1, "onclick", EventCallback.Factory.Create<MouseEventArgs>(this, async () =>
            {
                count++;
                await OnClick();
            }));
            builder.AddContent(2, count);
            builder.CloseElement();
        }
    }

    private sealed class Vanishing : ComponentBase
    {
        private bool gone;

        [Parameter] public Func<Task> OnClick { get; set; } = () => Task.CompletedTask;

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            if (gone) return;
            builder.OpenElement(0, "button");
            builder.AddAttribute(1, "onclick", EventCallback.Factory.Create<MouseEventArgs>(this, () =>
            {
                gone = true;
                return OnClick();
            }));
            builder.CloseElement();
        }
    }

    [Theory]
    [InlineData(100)]
    [InlineData(1500)] // longer than the wait for a handler that is held up
    public async Task Click_WhileTheRendererIsBusy_ReturnsAfterTheHandlerRan(int busyMilliseconds)
    {
        var cut = Render<Counter>();
        using var busy = new ManualResetEventSlim();
        var other = Task.Run(() => cut.InvokeAsync(() =>
        {
            busy.Set();
            Thread.Sleep(busyMilliseconds);
        }));
        busy.Wait();

        cut.Find("button").Click();

        Assert.Equal("1", cut.Find("button").TextContent);
        await other;
    }

    [Fact]
    public void Click_WithAHandlerHeldUp_ReturnsWithThePageAsItIsMeanwhile()
    {
        var hold = new TaskCompletionSource();
        var cut = Render<Counter>(p => p.Add(c => c.OnClick, () => hold.Task));

        cut.Find("button").Click();

        Assert.Equal("1", cut.Find("button").TextContent);
        hold.SetResult();
    }

    [Fact]
    public void Click_ThatRemovesTheElement_AndIsStillHeldUp_Returns()
    {
        var hold = new TaskCompletionSource();
        var cut = Render<Vanishing>(p => p.Add(c => c.OnClick, () => hold.Task));

        cut.Find("button").Click();

        Assert.Empty(cut.FindAll("button"));
        hold.SetResult();
    }

    [Fact]
    public void Click_WithAFailingHandler_Throws()
    {
        var cut = Render<Counter>(p => p.Add(c => c.OnClick, () => throw new InvalidOperationException("no")));

        Assert.Throws<InvalidOperationException>(() => cut.Find("button").Click());
    }
}

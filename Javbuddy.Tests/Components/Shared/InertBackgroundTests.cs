using Bunit;
using Javbuddy.Components.Shared;
using Javbuddy.Tests.TestSupport;

namespace Javbuddy.Tests.Components.Shared;

public class InertBackgroundTests : BunitContext
{
    [Fact]
    public void InitialisesTheModuleWithTheRoot_AndRendersNothing()
    {
        var module = JSInterop.AllowModalShell();

        var cut = Render<InertBackground>(p => p
            .Add(x => x.Root, () => new Microsoft.AspNetCore.Components.ElementReference("backdrop-id")));

        var init = Assert.Single(module.Invocations, i => i.Identifier == "init");
        Assert.Equal("backdrop-id", Assert.IsType<Microsoft.AspNetCore.Components.ElementReference>(init.Arguments[0]).Id);
        Assert.Equal("", cut.Markup.Trim());
    }

    // The host's reference is only set once it has rendered, which is after it rendered this.
    [Fact]
    public void TheRootIsTheHostsElement_OnItsFirstRender()
    {
        var module = JSInterop.AllowModalShell();

        Render<ModalShell>(p => p.Add(x => x.Title, "t"));

        var init = Assert.Single(module.Invocations, i => i.Identifier == "init");
        Assert.NotNull(Assert.IsType<Microsoft.AspNetCore.Components.ElementReference>(init.Arguments[0]).Id);
    }

    // Two calls can reach the browser either way round, so each says which layer opened later.
    [Fact]
    public void ALayerOpenedLater_HasAHigherOrder()
    {
        var module = JSInterop.AllowModalShell();

        Render<ModalShell>(p => p.Add(x => x.Title, "below"));
        Render<ModalShell>(p => p.Add(x => x.Title, "above"));

        var orders = module.Invocations.Where(i => i.Identifier == "init").Select(i => Assert.IsType<long>(i.Arguments[1])).ToList();
        Assert.Equal(2, orders.Count);
        Assert.True(orders[1] > orders[0]);
    }
}

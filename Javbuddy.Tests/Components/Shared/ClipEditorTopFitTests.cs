using Bunit;

namespace Javbuddy.Tests.Components.Shared;

/// <summary>The editor's top-block fit observer (ClipEditor.razor.js's watchTopFit) is torn down by a string key.</summary>
public class ClipEditorTopFitTests : ClipEditorTestBase
{
    [Fact]
    public async Task Dispose_UnwatchesTheTopFitByTheKeyItWasWatchedWith()
    {
        var cut = RenderClipEditor();
        cut.WaitForAssertion(() => Assert.Single(module.Invocations, i => i.Identifier == "watchTopFit"));

        await cut.Instance.DisposeAsync();

        // A string, not the element: the editor is disposed after its element has left the DOM, where Blazor can't
        // resolve it, so the observer on the scroll parent would otherwise stay connected.
        var watch = Assert.Single(module.Invocations, i => i.Identifier == "watchTopFit");
        var unwatch = Assert.Single(module.Invocations, i => i.Identifier == "unwatchTopFit");
        var key = Assert.IsType<string>(watch.Arguments[1]);
        Assert.Equal(key, unwatch.Arguments[0]);
    }
}

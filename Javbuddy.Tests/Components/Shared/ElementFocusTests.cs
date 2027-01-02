using Javbuddy.Components.Shared;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Microsoft.JSInterop.Infrastructure;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Javbuddy.Tests.Components.Shared;

// The calls on the substitute below only arrange and check; none reaches a browser.
#pragma warning disable BL0016

public class ElementFocusTests
{
    private readonly IJSRuntime js = Substitute.For<IJSRuntime>();
    private readonly ElementReference element;

    public ElementFocusTests() => element = new ElementReference("1", new WebElementReferenceContext(js));

    private void FocusThrows(Exception exception) =>
        js.InvokeAsync<IJSVoidResult>(Arg.Any<string>(), Arg.Any<object?[]?>()).ThrowsAsync(exception);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TryFocus_FocusesTheElement(bool preventScroll)
    {
        await element.TryFocusAsync(preventScroll);

        await js.Received(1).InvokeAsync<IJSVoidResult>(Arg.Any<string>(), Arg.Is<object?[]?>(a => a!.SequenceEqual(new object?[] { element, preventScroll })));
    }

    [Fact]
    public async Task TryFocus_IgnoresAnElementThatIsGone()
    {
        FocusThrows(new JSException("Unable to focus an invalid element."));

        await element.TryFocusAsync();
    }

    [Fact]
    public async Task TryFocus_IgnoresACircuitThatIsGone()
    {
        FocusThrows(new JSDisconnectedException("The circuit is gone."));

        await element.TryFocusAsync();
    }

    [Fact]
    public async Task TryFocus_LeavesOtherFailuresToTheCaller()
    {
        FocusThrows(new InvalidOperationException());

        await Assert.ThrowsAsync<InvalidOperationException>(() => element.TryFocusAsync());
    }
}

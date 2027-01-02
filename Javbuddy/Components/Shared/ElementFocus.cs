using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace Javbuddy.Components.Shared;

/// <summary>Moves the focus, unless the user is leaving. Blazor's own <c>FocusAsync</c> throws when the element is gone, which
/// ends the circuit: enhanced navigation takes a page out of the browser before the server hears of it, so that is the
/// circuit of the page just opened (#846).</summary>
public static class ElementFocus
{
    /// <summary>Puts the focus on <paramref name="element"/>, or does nothing when it or the circuit is gone.</summary>
    public static async Task TryFocusAsync(this ElementReference element, bool preventScroll = false)
    {
        try
        {
            await element.FocusAsync(preventScroll);
        }
        catch (JSException)
        {
            // The page was left meanwhile.
        }
        catch (JSDisconnectedException)
        {
        }
    }

    /// <summary>Gives the focus back to the button of a menu that closes from the keyboard. Call it before the render that
    /// removes the menu, and await it after: with its focused entry gone, the focus would fall to the page.</summary>
    public static Task ToMenuButtonAsync(ElementReference button) => button.TryFocusAsync(preventScroll: true);
}

using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace Javbuddy.Components.Pages.MovieDetailSections;

/// <summary>Gives the focus back to the button of a menu that closes from the keyboard. Call it before the render that removes
/// the menu, and await it after: with its focused entry gone, the focus would fall to the page.</summary>
internal static class MenuFocus
{
    public static async Task ToButtonAsync(ElementReference button)
    {
        try
        {
            await button.FocusAsync(preventScroll: true);
        }
        catch (JSException)
        {
            // The page was left meanwhile.
        }
        catch (JSDisconnectedException)
        {
        }
    }
}

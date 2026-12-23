using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components.Web;

// In the root test namespace on purpose: the compiler looks there before it looks at "using Bunit", so every test's
// element.Click() is this one.
namespace Javbuddy.Tests;

/// <summary>bUnit's synchronous event helpers, but they return only once the handler has finished. bUnit's own ones just
/// queue the event when the renderer is busy (a page still loading its data re-renders on another thread), so the assert
/// on the next line could see the page as it was before the click, now and then and mostly on a slow CI machine.
/// Input stays bUnit's: those handlers wait for a pause in the typing, and tests look at the page before that.</summary>
internal static class UiEventExtensions
{
    /// <summary>How long to wait for a handler that a test holds up on purpose, to look at the page meanwhile.</summary>
    private static readonly TimeSpan HeldHandlerWait = TimeSpan.FromMilliseconds(500);

    public static void Click(this IElement element) => Finish(element.ClickAsync(new MouseEventArgs()));

    public static void Change(this IElement element, string value) => Finish(element.ChangeAsync(value));

    public static void Change(this IElement element, bool value) => Finish(element.ChangeAsync(value));

    public static void Submit(this IElement element) => Finish(element.SubmitAsync());

    public static void KeyDown(this IElement element, KeyboardEventArgs args) => Finish(element.KeyDownAsync(args));

    private static void Finish(Task handler)
    {
        // WhenAny never throws, so a failed handler is rethrown below as it was thrown.
        if (Task.WhenAny(handler, Task.Delay(HeldHandlerWait)).GetAwaiter().GetResult() == handler)
        {
            handler.GetAwaiter().GetResult();
        }
    }
}

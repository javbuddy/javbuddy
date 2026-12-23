using System.Reflection;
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

    /// <summary>How long to wait for the renderer to get to the event at all; only reached if something blocks it.</summary>
    private static readonly TimeSpan BusyRendererWait = TimeSpan.FromSeconds(10);

    /// <summary>bUnit's own way from an element to its test context. It is internal there, so a bUnit update that drops it
    /// fails every test using these helpers right here.</summary>
    private static readonly Func<INode, BunitContext?> ContextOf = typeof(BunitContext).Assembly
        .GetType("Bunit.AngleSharpExtensions", throwOnError: true)!
        .GetMethod("GetBunitContext", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, [typeof(INode)])!
        .CreateDelegate<Func<INode, BunitContext?>>();

    public static void Click(this IElement element) => Finish(element, () => element.ClickAsync(new MouseEventArgs()));

    public static void Change(this IElement element, string value) => Finish(element, () => element.ChangeAsync(value));

    public static void Change(this IElement element, bool value) => Finish(element, () => element.ChangeAsync(value));

    public static void Submit(this IElement element) => Finish(element, () => element.SubmitAsync());

    public static void KeyDown(this IElement element, KeyboardEventArgs args) => Finish(element, () => element.KeyDownAsync(args));

    private static void Finish(IElement element, Func<Task> raise)
    {
        // Looked up first: the event may remove the element from the page.
        var context = ContextOf(element);
        var handler = raise();

        // Queued behind the handler, so once this has run the handler has too, at least up to its first real wait. Without
        // it, a slow machine could use up the wait below while the event was still in the queue.
        if (!handler.IsCompleted && context is not null)
        {
            var reached = context.Renderer.Dispatcher.InvokeAsync(() => { });
            Task.WhenAny(handler, reached, Task.Delay(BusyRendererWait)).GetAwaiter().GetResult();
        }

        // WhenAny never throws, so a failed handler is rethrown below as it was thrown.
        if (Task.WhenAny(handler, Task.Delay(HeldHandlerWait)).GetAwaiter().GetResult() == handler)
        {
            handler.GetAwaiter().GetResult();
        }
    }
}

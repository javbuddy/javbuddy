using Microsoft.JSInterop;

namespace Javbuddy.Components.Shared;

/// <summary>A component's own JS module (<c>X.razor.js</c>): imports it on first use, calls it and releases it. A call
/// into a circuit that is already gone is ignored, since nobody is left to see its effect; every other failure is the
/// caller's. The owner's <c>DisposeAsync</c> calls one of the overloads here.</summary>
/// <param name="path">The module's address, as <c>import</c> takes it.</param>
public sealed class JsModule(string path) : IAsyncDisposable
{
    private IJSObjectReference? module;

    /// <summary>Whether an import has finished. Stays true once disposed, when calls throw
    /// <see cref="ObjectDisposedException"/>.</summary>
    public bool IsLoaded => module is not null;

    /// <summary>The module, imported now when it isn't loaded yet; a failed import is tried again by the next call. Throws
    /// <see cref="JSDisconnectedException"/> when the circuit is gone, so it's for a caller that makes several calls, wants
    /// an answer or handles more failures than that one, in a try block of its own.</summary>
#pragma warning disable BL0016 // The caller's try block.
    public async Task<IJSObjectReference> ImportAsync(IJSRuntime js) =>
        module ??= await js.InvokeAsync<IJSObjectReference>("import", path);
#pragma warning restore BL0016

    /// <summary>Calls <paramref name="function"/>, importing the module first when needed.</summary>
    /// <param name="js">The circuit's JS runtime.</param>
    /// <param name="function">The exported function.</param>
    /// <param name="args">Its arguments, read after the import: a render meanwhile may have changed them (an
    /// <c>ElementReference</c> parameter is unset until the host renders again).</param>
    public async Task InvokeVoidAsync(IJSRuntime js, string function, Func<object?[]>? args = null)
    {
        try
        {
            var loaded = await ImportAsync(js);
            await loaded.InvokeVoidAsync(function, args?.Invoke() ?? []);
        }
        catch (JSDisconnectedException)
        {
        }
    }

    /// <summary>Calls <paramref name="function"/>, or does nothing when the module was never loaded.</summary>
    public async Task InvokeVoidIfLoadedAsync(string function, params object?[] args)
    {
        if (module is null) return;

        try
        {
            await module.InvokeVoidAsync(function, args);
        }
        catch (JSDisconnectedException)
        {
        }
    }

    /// <summary>Releases the module, if it was loaded.</summary>
    public async ValueTask DisposeAsync()
    {
        if (module is null) return;

        try
        {
            await module.DisposeAsync();
        }
        catch (JSDisconnectedException)
        {
        }
    }

    /// <summary>Calls the module's own teardown <paramref name="function"/>, then releases the module; neither when it was
    /// never loaded.</summary>
    public async ValueTask DisposeAsync(string function, params object?[] args)
    {
        await InvokeVoidIfLoadedAsync(function, args);
        await DisposeAsync();
    }
}

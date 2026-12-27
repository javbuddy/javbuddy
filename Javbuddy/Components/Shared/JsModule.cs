using Microsoft.JSInterop;

namespace Javbuddy.Components.Shared;

/// <summary>A component's own JS module (<c>X.razor.js</c>): imports it on first use, calls it and releases it. A call
/// into a circuit that is already gone, or made once the owner has disposed this, is ignored, since nobody is left to see
/// its effect; every other failure is the caller's. The owner's <c>DisposeAsync</c> calls one of the overloads here, always:
/// an import may still be on its way.</summary>
/// <param name="path">The module's address, as <c>import</c> takes it.</param>
public sealed class JsModule(string path) : IAsyncDisposable
{
    private readonly List<IJSObjectReference> bindings = [];
    private IJSObjectReference? module;
    private Task? importing;
    private bool disposed;

    /// <summary>Whether an import has finished. Stays true once disposed.</summary>
    public bool IsLoaded => module is not null;

#pragma warning disable BL0016 // The callers' try blocks.
    /// <summary>The module, imported now when it isn't loaded yet; a failed import is tried again by the next call. Throws
    /// <see cref="JSDisconnectedException"/> when the circuit is gone, so it's for a caller that makes several calls, wants
    /// an answer or handles more failures than that one, in a try block of its own. The user can leave during any of those
    /// calls, which disposes the owner and this (#598): this method and the reference it returned then throw that same
    /// exception, and an import that arrives afterwards is released.</summary>
    public async Task<IJSObjectReference> ImportAsync(IJSRuntime js)
    {
        ThrowIfDisposed();
        if (module is null)
        {
            // Shared by the renders that ask for it meanwhile; one that has ended without a module failed.
            if (importing is null or { IsCompleted: true }) importing = LoadAsync(js);
            await importing;
            ThrowIfDisposed();
        }
        return new OwnedReference(this, module!);
    }

    private async Task LoadAsync(IJSRuntime js)
    {
        var imported = await js.InvokeAsync<IJSObjectReference>("import", path);
        if (disposed) await imported.DisposeAsync();
        else module = imported;
    }

    private static async Task UnbindAsync(IJSObjectReference binding)
    {
        await binding.InvokeVoidAsync("unbind");
        await binding.DisposeAsync();
    }
#pragma warning restore BL0016

    private void ThrowIfDisposed()
    {
        if (disposed) throw new JSDisconnectedException($"The component that uses {path} was disposed.");
    }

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

    /// <summary>Calls <paramref name="function"/>, which binds listeners and returns an object whose <c>unbind()</c>
    /// removes them, importing the module first when needed. They stay bound until this is disposed; a binding that
    /// arrives after that is removed at once.</summary>
    /// <inheritdoc cref="InvokeVoidAsync"/>
    public async Task BindAsync(IJSRuntime js, string function, Func<object?[]>? args = null)
    {
        try
        {
            var loaded = await ImportAsync(js);
            var binding = await loaded.InvokeAsync<IJSObjectReference>(function, args?.Invoke() ?? []);
            if (disposed) await UnbindAsync(binding);
            else bindings.Add(binding);
        }
        catch (JSDisconnectedException)
        {
        }
    }

    /// <summary>Calls <paramref name="function"/>, or does nothing when the module was never loaded.</summary>
    public async Task InvokeVoidIfLoadedAsync(string function, params object?[] args)
    {
        if (module is null || disposed) return;

        try
        {
            await module.InvokeVoidAsync(function, args);
        }
        catch (JSDisconnectedException)
        {
        }
    }

    /// <summary>Removes what <see cref="BindAsync"/> bound and releases the module, if it was loaded.</summary>
    public async ValueTask DisposeAsync()
    {
        disposed = true;
        if (module is null) return;

        try
        {
            foreach (var binding in bindings) await UnbindAsync(binding);
            bindings.Clear();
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
        // Started before anything else can be stopped by the disposal, so it still reaches the module.
        var teardown = InvokeVoidIfLoadedAsync(function, args);
        disposed = true;
        try
        {
            await teardown;
        }
        finally
        {
            await DisposeAsync();
        }
    }

    /// <summary>The module as its owner gets it: once the owner has disposed it, a call fails like one into a circuit that
    /// is gone, which every caller handles, instead of with an <see cref="ObjectDisposedException"/>.</summary>
    private sealed class OwnedReference(JsModule owner, IJSObjectReference reference) : IJSObjectReference
    {
        private IJSObjectReference Reference
        {
            get
            {
                owner.ThrowIfDisposed();
                return reference;
            }
        }

#pragma warning disable BL0016 // The callers' try blocks.
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) =>
            Reference.InvokeAsync<TValue>(identifier, args);

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) =>
            Reference.InvokeAsync<TValue>(identifier, cancellationToken, args);

        public ValueTask<IJSObjectReference> InvokeConstructorAsync(string identifier, object?[]? args) =>
            Reference.InvokeConstructorAsync(identifier, args);

        public ValueTask<IJSObjectReference> InvokeConstructorAsync(string identifier, CancellationToken cancellationToken, object?[]? args) =>
            Reference.InvokeConstructorAsync(identifier, cancellationToken, args);

        public ValueTask<TValue> GetValueAsync<TValue>(string identifier) => Reference.GetValueAsync<TValue>(identifier);

        public ValueTask<TValue> GetValueAsync<TValue>(string identifier, CancellationToken cancellationToken) =>
            Reference.GetValueAsync<TValue>(identifier, cancellationToken);

        public ValueTask SetValueAsync<TValue>(string identifier, TValue value) => Reference.SetValueAsync(identifier, value);

        public ValueTask SetValueAsync<TValue>(string identifier, TValue value, CancellationToken cancellationToken) =>
            Reference.SetValueAsync(identifier, value, cancellationToken);
#pragma warning restore BL0016

        public ValueTask DisposeAsync() => reference.DisposeAsync();
    }
}

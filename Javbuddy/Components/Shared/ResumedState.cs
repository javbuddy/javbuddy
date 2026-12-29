using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace Javbuddy.Components.Shared;

/// <summary>A piece of a page's state, such as which drawer is open, that comes back when its circuit is resumed after a
/// long disconnect, and only then: an ordinary visit, a reload or an in-app navigation starts without it. For a form's
/// input use <see cref="UnsavedInput{T}"/>. Dispose it with the component: a second one under the same key would fail the
/// whole snapshot.
///
/// The snapshot is Blazor's, taken when the circuit is evicted (kept in the server's memory) or paused (sent to the
/// browser, encrypted), so never put a key or password in it.</summary>
public sealed class ResumedState<T> : IDisposable where T : class
{
    private readonly PersistingComponentStateSubscription? subscription;

    /// <summary>What was kept, or null when this isn't a resumed circuit.</summary>
    public T? Value { get; private set; }

    /// <param name="services">The component's services; <see cref="PersistentComponentState"/> is optional, as bUnit has none.</param>
    /// <param name="key">The state's key in the snapshot, unique in the app.</param>
    /// <param name="current">Reads the state to keep, or null for nothing.</param>
    public ResumedState(IServiceProvider services, string key, Func<T?> current)
    {
        if (services.GetService<PersistentComponentState>() is not { } state) return;

        // Blazor can only infer the render mode of a callback that belongs to a component, and this one doesn't.
        subscription = state.RegisterOnPersisting(() =>
        {
            if (current() is { } value) state.PersistAsJson(key, value);
            return Task.CompletedTask;
        }, RenderMode.InteractiveServer);
        // Runs at once, on a resumed circuit only.
        state.RegisterOnRestoring(() => Value = Take(state, key), new RestoreOptions { RestoreBehavior = RestoreBehavior.SkipInitialValue });
    }

    // A snapshot the browser kept can be from an older build; an exception here would kill the circuit.
    private static T? Take(PersistentComponentState state, string key)
    {
        try
        {
            return state.TryTakeFromJson<T>(key, out var value) ? value : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public void Dispose() => subscription?.Dispose();
}

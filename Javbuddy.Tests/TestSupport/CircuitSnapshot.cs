using System.Text;
using System.Text.Json;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Javbuddy.Tests.TestSupport;

/// <summary>What Blazor keeps of a circuit through a long disconnect, for the tests of what a page puts in it and takes back.
/// It uses Blazor's own state manager, as bUnit's stand-in can't tell a resumed circuit from an ordinary visit.</summary>
public sealed class CircuitSnapshot : IPersistentComponentStateStore
{
    private Dictionary<string, byte[]> entries = [];

    /// <summary>A snapshot with these values, each under its key.</summary>
    public static CircuitSnapshot Of(params (string Key, object Value)[] values) =>
        new() { entries = values.ToDictionary(v => v.Key, v => JsonSerializer.SerializeToUtf8Bytes(v.Value, JsonSerializerOptions.Web)) };

    /// <summary>All that is in it, as text.</summary>
    public string Text => string.Join('\n', entries.OrderBy(e => e.Key, StringComparer.Ordinal).Select(e => $"{e.Key}: {Encoding.UTF8.GetString(e.Value)}"));

    /// <summary>Gives <paramref name="context"/> a circuit that starts from this snapshot: a resumed one, or an ordinary
    /// visit with <paramref name="resumed"/> false. Call it before the first render; the function returned takes the
    /// circuit's own snapshot, once.</summary>
    public Func<Task<CircuitSnapshot>> Start(BunitContext context, bool resumed = true)
    {
        var manager = new ComponentStatePersistenceManager(NullLogger<ComponentStatePersistenceManager>.Instance);
        manager.RestoreStateAsync(this, resumed ? RestoreContext.LastSnapshot : RestoreContext.InitialValue).GetAwaiter().GetResult();
        context.Services.AddSingleton(manager.State);
        return async () =>
        {
            var next = new CircuitSnapshot();
            await manager.PersistStateAsync(next, context.Renderer);
            return next;
        };
    }

    Task<IDictionary<string, byte[]>> IPersistentComponentStateStore.GetPersistedStateAsync() =>
        Task.FromResult<IDictionary<string, byte[]>>(new Dictionary<string, byte[]>(entries));

    Task IPersistentComponentStateStore.PersistStateAsync(IReadOnlyDictionary<string, byte[]> state)
    {
        entries = state.ToDictionary();
        return Task.CompletedTask;
    }
}

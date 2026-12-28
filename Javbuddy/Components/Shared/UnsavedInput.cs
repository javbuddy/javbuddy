using System.Text.Json;
using System.Text.Json.Nodes;

namespace Javbuddy.Components.Shared;

/// <summary>Brings a form's unsaved input back when its circuit is resumed after a long disconnect (see
/// <see cref="ResumedState{T}"/>). Only the fields that differ from the saved values are kept, and they are put over the
/// values as they are saved now, so a field the user didn't touch shows, and saves, what it was changed to meanwhile.
/// Create it in OnInitialized and dispose it with the component.</summary>
/// <typeparam name="T">What the form edits; it is copied as JSON. In a nested object or a dictionary each entry counts as
/// a field of its own, a list as one.</typeparam>
public sealed class UnsavedInput<T> : IDisposable where T : class
{
    private readonly Func<T?> current;
    private readonly IReadOnlyCollection<string>? fields;
    private readonly ResumedState<JsonObject> resumed;
    private JsonObject? edits;
    private JsonObject? saved;

    /// <param name="services">The component's services.</param>
    /// <param name="key">The form's key in the snapshot, unique in the app.</param>
    /// <param name="current">Reads what the form holds now, or null while there is no form.</param>
    /// <param name="fields">The properties to keep; all of them without it. Required for a <typeparamref name="T"/> that has
    /// a key or password, which must not be in it: the snapshot can leave the server.</param>
    public UnsavedInput(IServiceProvider services, string key, Func<T?> current, IReadOnlyCollection<string>? fields = null)
    {
        this.current = current;
        this.fields = fields;
        resumed = new(services, key, Edits);
        edits = resumed.Value;
    }

    /// <summary>Takes the values as they are saved now, which the input is compared with from here on, and returns what the
    /// form is to show: those values, with the unsaved input over them the first time on a resumed circuit.</summary>
    public T Load(T values)
    {
        saved = ToJson(values);
        if (edits is null) return values;

        var merged = saved.DeepClone().AsObject();
        Merge(merged, Kept(edits));
        edits = null;
        try
        {
            return merged.Deserialize<T>(JsonSerializerOptions.Web) ?? values;
        }
        catch (JsonException)
        {
            // Input kept by an older build, in another format.
            return values;
        }
    }

    /// <summary>Whether the form holds something that isn't saved.</summary>
    public bool HasEdits => Edits() is not null;

    /// <summary>Discards the input a resumed circuit brought back: what it belongs to is gone.</summary>
    public void Drop() => edits = null;

    /// <summary>What the form holds has just been saved.</summary>
    public void MarkSaved()
    {
        if (current() is { } values) saved = ToJson(values);
    }

    public void Dispose() => resumed.Dispose();

    // Without saved values yet, the page was disconnected again while it was loading: pass on what it got.
    private JsonObject? Edits() => saved is null ? edits : current() is { } values ? Differences(saved, Kept(ToJson(values))) : null;

    private static JsonObject ToJson(T values) => JsonSerializer.SerializeToNode(values, JsonSerializerOptions.Web)!.AsObject();

    private JsonObject Kept(JsonObject values) => fields is null
        ? values
        : new JsonObject(values
            .Where(v => fields.Contains(v.Key, StringComparer.OrdinalIgnoreCase))
            .Select(v => KeyValuePair.Create(v.Key, v.Value?.DeepClone())));

    private static JsonObject? Differences(JsonObject from, JsonObject to)
    {
        var differences = new JsonObject();
        foreach (var (name, value) in to)
        {
            if (from.TryGetPropertyValue(name, out var before) && JsonNode.DeepEquals(before, value)) continue;
            if (before is not JsonObject oldEntry || value is not JsonObject newEntry) differences[name] = value?.DeepClone();
            else if (Differences(oldEntry, newEntry) is { } nested) differences[name] = nested;
        }
        return differences.Count == 0 ? null : differences;
    }

    private static void Merge(JsonObject into, JsonObject edits)
    {
        foreach (var (name, value) in edits)
        {
            if (into[name] is JsonObject target && value is JsonObject nested) Merge(target, nested);
            else into[name] = value?.DeepClone();
        }
    }
}

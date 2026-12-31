namespace Javbuddy.Services.Infrastructure;

/// <summary>The fields of an integration's settings row that environment variables can override, one variable per
/// field. This is the precedence rule for every integration with a Settings form: each variable that is set (not blank,
/// and well-formed) overrides its own field and locks it in the form, and every other field comes from the saved row.
/// Environment values are never written to the database: <see cref="ForSave"/> keeps the saved value of a locked
/// field. A field may also have a deprecated key, read when its current key is unset (see
/// <see cref="DeprecatedKeysInUse"/>).</summary>
public sealed class EnvFieldSet<TSettings> where TSettings : class, new()
{
    private sealed record Field(
        string Name,
        string Key,
        string? DeprecatedKey,
        Func<IConfiguration, string, bool> IsSetAt,
        Action<IConfiguration, string, TSettings> ApplyFrom,
        Action<TSettings, TSettings> Copy);

    private readonly List<Field> fields = [];

    /// <summary>The fields, by property name.</summary>
    public IEnumerable<string> Names => fields.Select(f => f.Name);

    /// <summary>A text field (URL, key, category): set when non-blank.</summary>
    public EnvFieldSet<TSettings> Text(string name, string key, Func<TSettings, string?> get, Action<TSettings, string?> set, string? deprecatedKey = null)
    {
        fields.Add(new Field(name, key, deprecatedKey,
            (config, k) => !string.IsNullOrWhiteSpace(config[k]),
            (config, k, target) => set(target, config[k]),
            (source, target) => set(target, get(source))));
        return this;
    }

    /// <summary>A switch, read by <see cref="EnvConfig.GetBool"/>.</summary>
    public EnvFieldSet<TSettings> Switch(string name, string key, Func<TSettings, bool> get, Action<TSettings, bool> set, string? deprecatedKey = null)
    {
        fields.Add(new Field(name, key, deprecatedKey,
            (config, k) => EnvConfig.GetBool(config, k) is not null,
            (config, k, target) => set(target, EnvConfig.GetBool(config, k)!.Value),
            (source, target) => set(target, get(source))));
        return this;
    }

    /// <summary>Several names, in any form <see cref="EnvConfig.GetList"/> reads, separated by commas in one string: set when there is at least one.</summary>
    public EnvFieldSet<TSettings> List(string name, string key, Func<TSettings, List<string>> get, Action<TSettings, List<string>> set)
    {
        fields.Add(new Field(name, key, null,
            (config, k) => EnvConfig.GetList(config, k, Split).Count > 0,
            (config, k, target) => set(target, EnvConfig.GetList(config, k, Split)),
            (source, target) => set(target, [.. get(source)])));
        return this;

        static List<string> Split(string raw) => [.. raw.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)];
    }

    /// <summary>One of <typeparamref name="TEnum"/>'s members, read by <see cref="EnvConfig.GetEnum"/>.</summary>
    public EnvFieldSet<TSettings> Choice<TEnum>(string name, string key, Func<TSettings, TEnum> get, Action<TSettings, TEnum> set) where TEnum : struct, Enum
    {
        fields.Add(new Field(name, key, null,
            (config, k) => EnvConfig.GetEnum<TEnum>(config, k) is not null,
            (config, k, target) => set(target, EnvConfig.GetEnum<TEnum>(config, k)!.Value),
            (source, target) => set(target, get(source))));
        return this;
    }

    /// <summary>A whole number from <paramref name="minimum"/> to <paramref name="maximum"/>, read by <see cref="EnvConfig.GetInt"/>.</summary>
    public EnvFieldSet<TSettings> Number(string name, string key, Func<TSettings, int> get, Action<TSettings, int> set, int minimum, string? deprecatedKey = null, int maximum = int.MaxValue)
    {
        fields.Add(new Field(name, key, deprecatedKey,
            (config, k) => EnvConfig.GetInt(config, k, minimum, maximum) is not null,
            (config, k, target) => set(target, EnvConfig.GetInt(config, k, minimum, maximum)!.Value),
            (source, target) => set(target, get(source))));
        return this;
    }

    /// <summary>The configuration key a field is read from right now: its current key, else its deprecated key
    /// when only that one is set, else null (not set).</summary>
    private static string? SourceKey(IConfiguration configuration, Field field) =>
        field.IsSetAt(configuration, field.Key) ? field.Key
        : field.DeprecatedKey is { } old && field.IsSetAt(configuration, old) ? old
        : null;

    private Field Get(string name) =>
        fields.Find(f => f.Name == name) ?? throw new ArgumentException($"No environment field {name}.", nameof(name));

    /// <summary>Whether the field (by property name) is set by its environment variable, so the form locks it.</summary>
    public bool IsSet(IConfiguration configuration, string name) => SourceKey(configuration, Get(name)) is not null;

    /// <summary>The environment variable name (<c>Section__Key</c>) that sets the field now, or null when it isn't set.</summary>
    public string? SetVariableName(IConfiguration configuration, string name) =>
        SourceKey(configuration, Get(name)) is { } key ? EnvVarName(key) : null;

    public bool AnySet(IConfiguration configuration) => fields.Exists(f => SourceKey(configuration, f) is not null);

    /// <summary>Whether every field is set by the environment, so the saved row can't contribute anything.</summary>
    public bool AllSet(IConfiguration configuration) => fields.TrueForAll(f => SourceKey(configuration, f) is not null);

    /// <summary>The environment variable names (<c>Section__Key</c>) of the fields set now, as the user set them.</summary>
    public IReadOnlyList<string> SetVariableNames(IConfiguration configuration) =>
        fields.Select(f => SourceKey(configuration, f)).OfType<string>().Select(EnvVarName).ToList();

    /// <summary>Each deprecated key that holds a value, with its replacement (which wins when both are set).</summary>
    public IEnumerable<(string Deprecated, string Replacement)> DeprecatedKeysInUse(IConfiguration configuration) =>
        fields.Where(f => f.DeprecatedKey is not null && EnvConfig.IsPresent(configuration, f.DeprecatedKey))
            .Select(f => (f.DeprecatedKey!, f.Key));

    /// <summary>The effective settings: a new object with the saved row's fields (or the defaults when there is no
    /// row), each one set by the environment replaced by the environment's value.</summary>
    public TSettings Merge(IConfiguration configuration, TSettings? stored)
    {
        var merged = new TSettings();
        foreach (var field in fields)
        {
            if (SourceKey(configuration, field) is { } key)
                field.ApplyFrom(configuration, key, merged);
            else if (stored is not null)
                field.Copy(stored, merged);
        }
        return merged;
    }

    /// <summary>What a form save should write: the form's values for the editable fields and the saved row's own
    /// value (or the default) for each locked one, so an environment value never reaches the database.</summary>
    public TSettings ForSave(IConfiguration configuration, TSettings form, TSettings? stored)
    {
        var toSave = new TSettings();
        var defaults = new TSettings();
        foreach (var field in fields)
        {
            field.Copy(SourceKey(configuration, field) is null ? form : stored ?? defaults, toSave);
        }
        return toSave;
    }

    private static string EnvVarName(string key) => key.Replace(":", "__", StringComparison.Ordinal);
}

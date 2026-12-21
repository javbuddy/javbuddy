using Javbuddy.Services.Infrastructure;

namespace Javbuddy.Components.Shared;

/// <summary>The state of a Settings form whose fields environment variables can each override (see
/// <see cref="EnvFieldSet{TSettings}"/>): the form shows the settings in effect, locks each field set by the
/// environment, and saves the editable fields only, keeping the saved row's own value for the locked ones.</summary>
public sealed class EnvFieldForm<TSettings>(EnvFieldSet<TSettings> fields, IConfiguration configuration) where TSettings : class, new()
{
    private TSettings? stored;

    /// <summary>The form model: the settings in effect. Null until <see cref="Load"/>.</summary>
    public TSettings? Settings { get; private set; }

    public IReadOnlyList<string> EnvVariables => fields.SetVariableNames(configuration);

    public bool AnyLocked => fields.AnySet(configuration);

    public bool AllLocked => fields.AllSet(configuration);

    public bool IsLocked(string field) => fields.IsSet(configuration, field);

    /// <summary>Fills the form from the saved row (or its unsaved defaults) with the environment's values over it.</summary>
    public void Load(TSettings storedRow)
    {
        stored = storedRow;
        Settings = fields.Merge(configuration, storedRow);
    }

    /// <summary>The row to save: the form's editable fields, and the saved values of the locked ones.</summary>
    public TSettings ToSave() => fields.ForSave(configuration, Settings!, stored);
}

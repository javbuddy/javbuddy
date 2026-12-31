using System.ComponentModel.DataAnnotations;
using Javbuddy.Services.Infrastructure;

namespace Javbuddy.Components.Shared;

/// <summary>A form field that holds a secret (API key, token): <paramref name="Name"/> is the settings property name,
/// as registered in the <see cref="EnvFieldSet{TSettings}"/>.</summary>
public sealed record SecretField<TSettings>(string Name, Func<TSettings, string?> Get, Action<TSettings, string?> Set);

/// <summary>A URL field of the form, checked on save to be an absolute http(s) address.</summary>
public sealed record UrlField<TSettings>(string Name, string Label, Func<TSettings, string?> Get);

/// <summary>What was done to a secret field and not saved yet, without what was typed.</summary>
/// <param name="Clear">Whether the saved secret is to be removed; otherwise a new one was typed.</param>
public sealed record UnsavedSecret(bool Clear);

/// <summary>The state of a Settings form whose fields environment variables can each override (see
/// <see cref="EnvFieldSet{TSettings}"/>): the form shows the settings in effect, locks each field set by the
/// environment, and saves the editable fields only, keeping the saved row's own value for the locked ones.
/// A secret field is write-only: its value, stored or from the environment, is never loaded into <see cref="Settings"/>
/// (so it never reaches the page); the field starts empty, a blank save keeps the saved secret, a typed value replaces
/// it, and <see cref="ToggleClearSecret"/> removes it.</summary>
/// <param name="validate">A check of the form's own before a save: what is wrong, or null.</param>
public sealed class EnvFieldForm<TSettings>(EnvFieldSet<TSettings> fields, IConfiguration configuration, SecretField<TSettings>? secret = null, IReadOnlyList<UrlField<TSettings>>? urls = null, Func<TSettings, string?>? validate = null) where TSettings : class, new()
{
    private TSettings? stored;

    /// <summary>The form model: the settings in effect, minus the secret (always empty here until the user types one).
    /// Null until <see cref="Load"/>.</summary>
    public TSettings? Settings { get; private set; }

    public IReadOnlyList<string> EnvVariables => fields.SetVariableNames(configuration);

    public bool AnyLocked => fields.AnySet(configuration);

    public bool AllLocked => fields.AllSet(configuration);

    public bool IsLocked(string field) => fields.IsSet(configuration, field);

    /// <summary>The fields the user can change here, without the secret.</summary>
    public IReadOnlyList<string> EditableNames => [.. fields.Names.Where(name => name != secret?.Name && !IsLocked(name))];

    /// <summary>Whether the environment sets the secret, so it can't be edited here.</summary>
    public bool SecretLocked => secret is not null && IsLocked(secret.Name);

    /// <summary>The environment variable that sets the secret, e.g. <c>Prowlarr__ApiKey</c>; null when not env-set.</summary>
    public string? SecretEnvVariable => secret is null ? null : fields.SetVariableName(configuration, secret.Name);

    /// <summary>Whether a secret is saved in the database (not just the environment).</summary>
    public bool HasStoredSecret => secret is not null && !string.IsNullOrEmpty(stored is null ? null : secret.Get(stored));

    /// <summary>Whether the next save removes the saved secret.</summary>
    public bool ClearRequested { get; private set; }

    /// <summary>What the user typed into the secret field; blank means keep the saved secret.</summary>
    public string? SecretInput
    {
        get => secret is null || Settings is null ? null : secret.Get(Settings);
        set
        {
            if (secret is not null && Settings is not null)
            {
                secret.Set(Settings, value);
                if (!string.IsNullOrEmpty(value))
                    ClearRequested = SecretLost = false;
            }
        }
    }

    /// <summary>Whether the user had typed a secret that a long disconnect dropped; until they type it again or save.</summary>
    public bool SecretLost { get; private set; }

    /// <summary>The secret field's unsaved change, or null without one.</summary>
    public UnsavedSecret? UnsavedSecret =>
        ClearRequested ? new(Clear: true) : SecretLost || !string.IsNullOrEmpty(SecretInput) ? new(Clear: false) : null;

    /// <summary>The first problem with a field the form can edit, as a message; null when they're all fine.</summary>
    public string? Error { get; private set; }

    /// <summary>Fills the form from the saved row (or its unsaved defaults) with the environment's values over it.</summary>
    public void Load(TSettings storedRow)
    {
        stored = storedRow;
        Settings = fields.Merge(configuration, storedRow);
        ResetSecretInput();
    }

    /// <summary>Puts unsaved input back into the form just loaded. A typed secret can't be: only that there was one.</summary>
    public void Restore(TSettings input, UnsavedSecret? unsavedSecret)
    {
        Settings = input;
        if (SecretLocked || unsavedSecret is null) return;
        ClearRequested = unsavedSecret.Clear && HasStoredSecret;
        SecretLost = !unsavedSecret.Clear;
    }

    public void ToggleClearSecret()
    {
        ClearRequested = !ClearRequested;
        SecretLost = false;
        if (ClearRequested)
            SecretInput = null;
    }

    /// <summary>The row to save: the form's editable fields, and the saved values of the locked ones. A blank secret
    /// keeps the saved one.</summary>
    public TSettings ToSave()
    {
        var toSave = fields.ForSave(configuration, Settings!, stored);
        if (secret is not null && !SecretLocked && string.IsNullOrEmpty(secret.Get(toSave)))
            secret.Set(toSave, ClearRequested || stored is null ? null : secret.Get(stored));
        return toSave;
    }

    /// <summary>Validates the editable fields, re-reads the saved row through <paramref name="reload"/>, then saves
    /// <see cref="ToSave"/> through <paramref name="save"/>. Returns false (with <see cref="Error"/> set, nothing
    /// saved) when one is wrong, such as a URL that isn't an absolute http(s) address. The re-read means "keep" (a blank secret, a locked field)
    /// keeps what is saved now, not what was saved when the form opened, so a key saved meanwhile from another tab
    /// isn't silently reverted or wiped.</summary>
    public async Task<bool> SaveAsync(Func<Task<TSettings>> reload, Func<TSettings, Task> save)
    {
        Error = FirstUrlError() ?? FirstAnnotationError() ?? validate?.Invoke(Settings!);
        if (Error is not null)
            return false;

        stored = await reload();
        var row = ToSave();
        await save(row);
        stored = row;
        ClearRequested = SecretLost = false;
        ResetSecretInput();
        return true;
    }

    private void ResetSecretInput()
    {
        if (secret is not null && Settings is not null)
            secret.Set(Settings, null);
    }

    // "Test connection" saves too, without the validation a submitted form gets.
    private string? FirstAnnotationError()
    {
        var results = new List<ValidationResult>();
        Validator.TryValidateObject(Settings!, new ValidationContext(Settings!), results, validateAllProperties: true);
        var editable = fields.Names.Where(name => !IsLocked(name)).ToHashSet();
        return results.FirstOrDefault(r => r.MemberNames.Any(editable.Contains))?.ErrorMessage;
    }

    private string? FirstUrlError()
    {
        foreach (var url in urls ?? [])
        {
            if (!IsLocked(url.Name) && !ConnectionUrl.IsValidOrEmpty(url.Get(Settings!)))
                return $"{url.Label} must be an absolute http:// or https:// address, e.g. http://localhost:9696.";
        }
        return null;
    }
}

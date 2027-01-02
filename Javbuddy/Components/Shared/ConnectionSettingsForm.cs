using Javbuddy.Services.Infrastructure;
using Microsoft.AspNetCore.Components;

namespace Javbuddy.Components.Shared;

/// <summary>What every integration's section does around its <see cref="ConnectionSettingsCard{TSettings}"/>: load the
/// saved row into <paramref name="fields"/>, save it, test the connection with what is saved, and keep the state the
/// card shows meanwhile. It also brings the form's unsaved input back after a long disconnect (see
/// <see cref="UnsavedInput{T}"/>), but a secret the user typed only as a note to type it again.</summary>
public sealed class ConnectionSettingsForm<TSettings, TResult>(
    IServiceProvider services,
    EnvFieldForm<TSettings> fields,
    Func<Task<TSettings>> load,
    Func<TSettings, Task> save,
    Func<Task<TResult>> test) : IDisposable where TSettings : class, new() where TResult : ConnectionTestResult
{
    private readonly UnsavedInput<TSettings> unsaved = new(services, $"connection-{typeof(TSettings).Name}", () => fields.Settings, fields.EditableNames);
    private readonly ResumedState<UnsavedSecret> unsavedSecret = new(services, $"connection-{typeof(TSettings).Name}-secret", () => fields.UnsavedSecret);

    public TResult? TestResult { get; private set; }

    /// <summary><see cref="TestResult"/> as the card takes it.</summary>
    public (bool Success, string Message)? TestSummary => TestResult is null ? null : (TestResult.Success, TestResult.Message);

    public bool Testing { get; private set; }

    public bool Saved { get; private set; }

    /// <summary>Fills the form from the saved row (or its unsaved defaults), and returns that row.</summary>
    public async Task<TSettings> LoadAsync()
    {
        var stored = await load();
        fields.Load(stored);
        fields.Restore(unsaved.Load(fields.Settings!), unsavedSecret.Value);
        return stored;
    }

    /// <summary>Saves the editable fields. False when one is wrong, such as a malformed URL, and nothing was saved.</summary>
    public async Task<bool> SaveAsync()
    {
        Saved = false;
        TestResult = null;
        Saved = await fields.SaveAsync(load, save);
        if (Saved) unsaved.MarkSaved();
        return Saved;
    }

    /// <summary><see cref="SaveAsync()"/> for the Save button: raises <paramref name="onSaved"/> when the form was saved.</summary>
    public async Task SaveAsync(EventCallback onSaved)
    {
        if (await SaveAsync()) await onSaved.InvokeAsync();
    }

    public async Task TestAsync()
    {
        Testing = true;
        TestResult = null;
        try
        {
            // Save what's editable first; environment values are never written to the database.
            if (!fields.AllLocked && !await SaveAsync())
            {
                return;
            }
            TestResult = await test();
        }
        finally
        {
            Testing = false;
        }
    }

    public void Dispose()
    {
        unsaved.Dispose();
        unsavedSecret.Dispose();
    }
}

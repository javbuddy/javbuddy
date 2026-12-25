using Javbuddy.Services.Infrastructure;

namespace Javbuddy.Components.Shared;

/// <summary>What every integration's section does around its <see cref="ConnectionSettingsCard{TSettings}"/>: load the
/// saved row into <paramref name="fields"/>, save it, test the connection with what is saved, and keep the state the
/// card shows meanwhile.</summary>
public sealed class ConnectionSettingsForm<TSettings, TResult>(
    EnvFieldForm<TSettings> fields,
    Func<Task<TSettings>> load,
    Func<TSettings, Task> save,
    Func<Task<TResult>> test) where TSettings : class, new() where TResult : ConnectionTestResult
{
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
        return stored;
    }

    /// <summary>Saves the editable fields. False when a URL is malformed and nothing was saved.</summary>
    public async Task<bool> SaveAsync()
    {
        Saved = false;
        TestResult = null;
        Saved = await fields.SaveAsync(load, save);
        return Saved;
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
}

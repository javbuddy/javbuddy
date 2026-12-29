namespace Javbuddy.Services.Infrastructure;

/// <summary>Settings a form edits whose fields can each be set by an environment variable instead, which wins over the
/// saved value.</summary>
public interface IEnvOverridableSettingsService<TSettings> where TSettings : class
{
    /// <summary>The settings in effect: each field from its environment variable when set, else the
    /// saved row, else the defaults.</summary>
    Task<TSettings> GetEffectiveAsync(CancellationToken ct = default);

    /// <summary>The saved row (or the defaults), for the Settings form.</summary>
    Task<TSettings> GetStoredAsync(CancellationToken ct = default);

    Task SaveAsync(TSettings settings, CancellationToken ct = default);

    /// <summary>Whether a field (by its property name) is set by its environment variable, so
    /// the Settings form shows it read-only.</summary>
    bool IsSetByEnvironment(string field);
}

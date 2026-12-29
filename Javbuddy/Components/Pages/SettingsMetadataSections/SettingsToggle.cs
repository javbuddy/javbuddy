namespace Javbuddy.Components.Pages.SettingsMetadataSections;

/// <summary>One checkbox of a <see cref="SettingsToggleForm{TSettings}"/>.</summary>
/// <param name="Id">The checkbox's element id.</param>
/// <param name="Field">The setting's property name, which its environment variable ends in.</param>
public sealed record SettingsToggle<TSettings>(
    string Id,
    string Field,
    Func<TSettings, bool> Get,
    Action<TSettings, bool> Set,
    string Label,
    string Help);

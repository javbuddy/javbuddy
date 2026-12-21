namespace Javbuddy.Services.Infrastructure;

/// <summary>The User-Agent Javbuddy identifies itself with on outgoing requests, carrying the app's own version (the
/// assembly version, from <c>&lt;Version&gt;</c> in Directory.Build.props) rather than a hard-coded one.</summary>
public static class AppUserAgent
{
    public const string ProjectUrl = "https://github.com/javbuddy/javbuddy";

    /// <summary>The app version as <c>major.minor.patch</c>, e.g. <c>0.16.1</c>.</summary>
    public static readonly string ProductVersion =
        typeof(AppUserAgent).Assembly.GetName().Version is { } version ? version.ToString(3) : "0.0.0";

    /// <summary><c>Javbuddy/0.16.1 (+https://github.com/javbuddy/javbuddy)</c>.</summary>
    public static readonly string Value = $"Javbuddy/{ProductVersion} (+{ProjectUrl})";
}

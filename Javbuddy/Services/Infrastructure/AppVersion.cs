using System.Reflection;

namespace Javbuddy.Services.Infrastructure;

/// <summary>The running build as shown to people: the version and the commit it was built from. Every build of
/// <c>main</c> between two releases has the last release's version, so only the commit tells them apart.</summary>
public static class AppVersion
{
    private const int ShortRevisionLength = 7;

    /// <summary>E.g. <c>0.21.0 (4bfab2f)</c>, or just <c>0.21.0</c> for a build that doesn't know its commit.</summary>
    public static readonly string Display = Format(
        typeof(AppVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion);

    /// <summary>The SDK writes the informational version as <c>version+commit</c>, or without the second part.</summary>
    public static string Format(string? informationalVersion)
    {
        if (string.IsNullOrWhiteSpace(informationalVersion)) return AppUserAgent.ProductVersion;

        var parts = informationalVersion.Split('+', 2);
        return parts is [var version, { Length: > 0 } revision]
            ? $"{version} ({revision[..Math.Min(revision.Length, ShortRevisionLength)]})"
            : parts[0];
    }
}

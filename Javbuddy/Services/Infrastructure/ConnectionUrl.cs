namespace Javbuddy.Services.Infrastructure;

/// <summary>Checks for the Base/External URLs of an integration's settings.</summary>
public static class ConnectionUrl
{
    /// <summary>Whether <paramref name="url"/> is blank (not set) or an absolute http(s) address. Anything else, such as
    /// <c>192.168.1.5:9696</c> or <c>localhost:9696</c> (no scheme), would fail every request to the integration.</summary>
    public static bool IsValidOrEmpty(string? url) =>
        string.IsNullOrWhiteSpace(url)
        || (Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && !string.IsNullOrEmpty(uri.Host));
}

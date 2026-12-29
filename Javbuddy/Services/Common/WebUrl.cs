namespace Javbuddy.Services.Common;

public static class WebUrl
{
    /// <summary>Whether <paramref name="url"/> is an absolute http(s) address. Check one that came with metadata before
    /// sending the browser there: it could just as well be a <c>javascript:</c> or <c>file:</c> one.</summary>
    public static bool IsHttp(string? url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
}

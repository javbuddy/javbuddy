namespace Javbuddy.Services.Infrastructure;

/// <summary>The absolute address a request came in on (scheme, host and path base, without a trailing slash), for links
/// a client follows back to Javbuddy: DeoVR's JSON and the OpenAPI document's server.</summary>
public static class RequestBaseUrl
{
    public const string ForwardedProtoHeader = "X-Forwarded-Proto";

    /// <summary>A reverse proxy that terminates HTTPS forwards plain http, so its X-Forwarded-Proto (the first value,
    /// when it's http or https) wins over the request's own scheme; otherwise the client would be sent http:// links a
    /// browser blocks as mixed content, or DeoVR may refuse.</summary>
    public static string From(string scheme, string host, string pathBase, string? forwardedProto)
    {
        var forwarded = forwardedProto?.Split(',')[0].Trim();
        if (string.Equals(forwarded, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) || string.Equals(forwarded, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
        {
            scheme = forwarded!.ToLowerInvariant();
        }
        return $"{scheme}://{host}{pathBase}";
    }

    public static string From(HttpRequest request) => From(
        request.Scheme, request.Host.ToString(), request.PathBase.ToString(), request.Headers[ForwardedProtoHeader].FirstOrDefault());
}

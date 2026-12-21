namespace Javbuddy.Services.Infrastructure;

/// <summary>The absolute address a request came in on (scheme, host and path base, without a trailing slash), for links
/// a client follows back to Javbuddy: DeoVR's JSON and the OpenAPI document's server. Behind a TLS-terminating reverse
/// proxy the scheme and host are the forwarded ones, because the forwarded-headers middleware
/// (<c>Startup/ForwardedHeadersSetup</c>) has already applied them to the request.</summary>
public static class RequestBaseUrl
{
    public static string From(HttpRequest request) => $"{request.Scheme}://{request.Host}{request.PathBase}";
}

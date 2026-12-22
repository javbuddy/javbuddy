namespace Javbuddy.Startup.Api;

internal static class ApiHttpContextExtensions
{
    /// <summary>The path prefix the app is served under ("" at a host's root), which the API's links and
    /// <c>Location</c> headers start with.</summary>
    internal static string ApiPathBase(this HttpContext http) => http.Request.PathBase.Value ?? "";
}

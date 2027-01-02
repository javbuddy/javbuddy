using Javbuddy.Services.Api;
using Javbuddy.Startup.Api;

namespace Javbuddy.Startup;

/// <summary>The public JSON API, <c>/api/v1</c>: thin adapters over the services, returning the contracts in
/// Services/Api. Every route needs the API key (see <see cref="ApiEndpoints.AuthorizationPolicy"/>). Without a key
/// configured nothing under <c>/api</c> is mapped, docs included, so it all answers 404.</summary>
public static class ApiEndpoints
{
    public const string Root = "/api/v1";
    public const string DocumentName = "v1";
    public const string AuthenticationScheme = "ApiKey";
    public const string AuthorizationPolicy = "Api";

    /// <summary>Whether the request is for the API's part of the URL space (<c>/api</c>, docs included, and the MCP
    /// server at <c>/mcp</c>), which answers errors as ProblemDetails rather than with the app's HTML not-found
    /// page.</summary>
    public static bool IsApiRequest(HttpRequest request) =>
        request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase) || McpEndpoints.IsMcpRequest(request);

    public static void MapApiEndpoints(this WebApplication app)
    {
        if (ApiEnvConfig.GetKey(app.Configuration) is null) return;

        var api = app.MapGroup(Root)
            .RequireAuthorization(AuthorizationPolicy)
            .DisableAntiforgery()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            // Any route that saves, while database maintenance runs (ApiMaintenanceErrors); with Retry-After.
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        api.MapSystemApiEndpoints();
        api.MapStatisticsApiEndpoints();
        api.MapSearchApiEndpoints();
        api.MapMovieApiEndpoints();
        api.MapMovieWriteApiEndpoints();
        api.MapClipApiEndpoints();
        api.MapActorApiEndpoints();
        api.MapActorWriteApiEndpoints();
        api.MapActorPhotoApiEndpoints();
        api.MapTagApiEndpoints();
        api.MapTagWriteApiEndpoints();
        api.MapCatalogApiEndpoints();
        api.MapDiscoverWriteApiEndpoints();
        api.MapReleaseApiEndpoints();
        api.MapActivityApiEndpoints();

        app.MapApiDocsEndpoints();
    }
}

using Javbuddy.Services.Infrastructure;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;
using Scalar.AspNetCore;

namespace Javbuddy.Startup;

/// <summary>The API's OpenAPI document (<c>/api/v1/openapi.json</c>) and its Scalar reference UI
/// (<c>/api/docs</c>). Both are anonymous, since a browser can't send a header on a plain page load: they describe the
/// API, never data, and every call made from Scalar still needs the key. Mapped only when a key is configured.</summary>
public static class ApiDocsEndpoints
{
    public const string ApiKeySecurityScheme = "ApiKey";
    public const string BearerSecurityScheme = "Bearer";
    private const string OpenApiRoutePattern = "/api/{documentName}/openapi.json";

    public static IServiceCollection AddApiDocs(this IServiceCollection services) =>
        services.AddOpenApi(ApiEndpoints.DocumentName, options =>
        {
            // Only the API: the app's media, DeoVR and download routes are minimal APIs too.
            options.ShouldInclude = description => description.RelativePath?.StartsWith(ApiEndpoints.Root[1..] + "/", StringComparison.Ordinal) == true;
            options.AddDocumentTransformer<ApiKeySecurityTransformer>();
            options.AddDocumentTransformer<ServerUrlTransformer>();
        });

    public static void MapApiDocsEndpoints(this WebApplication app)
    {
        app.MapOpenApi(OpenApiRoutePattern).AllowAnonymous();

        // "Try it" asks for the key and sends it as X-Api-Key. The configured key is never put in the page.
        app.MapScalarApiReference("/api/docs", options => options
                .WithTitle("Javbuddy API")
                .WithOpenApiRoutePattern(OpenApiRoutePattern)
                .AddPreferredSecuritySchemes(ApiKeySecurityScheme)
                .AddApiKeyAuthentication(ApiKeySecurityScheme, _ => { })
                // Nothing of Scalar's own service in a self-hosted app: no developer toolbar (it advertises deploying
                // on Scalar), no telemetry, and no AI chat or MCP integration (both Scalar cloud features).
                .HideDeveloperTools()
                .DisableTelemetry()
                .DisableAgent()
                .DisableMcp())
            .AllowAnonymous();
    }

    /// <summary>Sets the document's one server to the address the document was requested on, with the scheme from a
    /// reverse proxy's X-Forwarded-Proto: the default uses the request's own scheme, which is http behind a proxy that
    /// terminates HTTPS, and a browser then blocks Scalar's calls to it as mixed content.</summary>
    private sealed class ServerUrlTransformer(IHttpContextAccessor httpContextAccessor) : IOpenApiDocumentTransformer
    {
        public Task TransformAsync(OpenApiDocument document, OpenApiDocumentTransformerContext context, CancellationToken cancellationToken)
        {
            if (httpContextAccessor.HttpContext?.Request is { } request)
            {
                document.Servers = [new OpenApiServer { Url = RequestBaseUrl.From(request) }];
            }
            return Task.CompletedTask;
        }
    }

    /// <summary>Declares the API key, as the X-Api-Key header or as an HTTP bearer token, and requires one of them on
    /// every operation (two requirements, so either satisfies it).</summary>
    private sealed class ApiKeySecurityTransformer : IOpenApiDocumentTransformer
    {
        public Task TransformAsync(OpenApiDocument document, OpenApiDocumentTransformerContext context, CancellationToken cancellationToken)
        {
            document.Info.Title = "Javbuddy API";

            document.Components ??= new OpenApiComponents();
            document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
            document.Components.SecuritySchemes[ApiKeySecurityScheme] = new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.ApiKey,
                In = ParameterLocation.Header,
                Name = ApiKeyAuthentication.HeaderName,
                Description = "The key set in Api__Key.",
            };
            document.Components.SecuritySchemes[BearerSecurityScheme] = new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.Http,
                Scheme = "bearer",
                Description = "The key set in Api__Key, as Authorization: Bearer <key>.",
            };

            foreach (var operation in document.Paths.Values.SelectMany(path => path.Operations?.Values ?? Enumerable.Empty<OpenApiOperation>()))
            {
                operation.Security ??= [];
                operation.Security.Add(new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference(ApiKeySecurityScheme, document)] = [] });
                operation.Security.Add(new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference(BearerSecurityScheme, document)] = [] });
            }
            return Task.CompletedTask;
        }
    }
}

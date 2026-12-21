using Javbuddy.Services.Mcp;

namespace Javbuddy.Startup;

/// <summary>The MCP server at <c>/mcp</c>: a second adapter over the same services and contracts as the REST API, as
/// task-shaped tools for an LLM client. Streamable HTTP, stateless, behind the same API key and policy as
/// <c>/api/v1</c>. Registered and mapped only when <see cref="McpEnvConfig.IsEnabled"/>; otherwise <c>/mcp</c>
/// answers 404.</summary>
public static class McpEndpoints
{
    public const string Route = "/mcp";

    /// <summary>The read tools and the reversible, non-destructive writes: always on while the server is.</summary>
    public static readonly IReadOnlyList<Type> ToolTypes =
    [
        typeof(McpSystemTools),
        typeof(McpMovieTools),
        typeof(McpMovieWriteTools),
        typeof(McpLibraryTools),
        typeof(McpLibraryWriteTools),
        typeof(McpActorPhotoTools),
        typeof(McpDownloadTools),
    ];

    /// <summary>The destructive tools, offered only with <c>Mcp__AllowDestructive=true</c>: grabbing a release (starts a
    /// real download), removing a download from qBittorrent, deleting or merging movies, actors and tags in Javbuddy, ignoring
    /// tags (which deletes them and keeps metadata from adding them again), and
    /// deleting an actor's photos and albums or their uploaded portrait. Whatever lands here never deletes files in the
    /// media library or writes .nfo files: removing a download keeps its downloaded data, deleting a movie keeps its
    /// folder, and merging actors leaves their .nfo files alone.</summary>
    public static readonly IReadOnlyList<Type> DestructiveToolTypes =
    [
        typeof(McpDownloadDestructiveTools),
        typeof(McpLibraryDestructiveTools),
        typeof(McpActorPhotoDestructiveTools),
    ];

    /// <summary>Whether the request is for the MCP endpoint, which answers errors without the app's HTML pages.</summary>
    public static bool IsMcpRequest(HttpRequest request) => request.Path.StartsWithSegments(Route, StringComparison.OrdinalIgnoreCase);

    public static IServiceCollection AddJavbuddyMcp(this IServiceCollection services, IConfiguration configuration)
    {
        if (!McpEnvConfig.IsEnabled(configuration)) return services;

        var mcp = services.AddMcpServer(options =>
            {
                options.ServerInfo = new() { Name = "Javbuddy", Version = Services.Api.ApiSystemOperations.Version };
                options.ServerInstructions =
                    "Javbuddy tracks a JAV movie library (wanted and owned movies, actors, tags, clips). Find movies with "
                    + "search_library, check_codes or list_movies, then act on them by id. Releases are found with search_releases "
                    + "and downloads followed with get_download_queue. No tool deletes files in the media library or writes .nfo files.";
            })
            // Stateless: every request stands alone, so nothing is kept between calls and any instance can answer.
            .WithHttpTransport(options => options.Stateless = true)
            .AddAuthorizationFilters()
            // Closed-set arguments are checked against their schema's enum before a tool runs (McpEnumArgumentFilter).
            .WithRequestFilters(filters => filters.AddCallToolFilter(McpEnumArgumentFilter.Apply))
            // Named, so it binds to the overload taking tool types, not WithTools<T>(T target) with the list as T.
            .WithTools(toolTypes: ToolTypes);

        if (McpEnvConfig.AllowDestructive(configuration) && DestructiveToolTypes.Count > 0)
        {
            mcp.WithTools(toolTypes: DestructiveToolTypes);
        }
        return services;
    }

    public static void MapMcpEndpoints(this WebApplication app)
    {
        if (!McpEnvConfig.IsEnabled(app.Configuration)) return;

        app.MapMcp(Route)
            .RequireAuthorization(ApiEndpoints.AuthorizationPolicy)
            .DisableAntiforgery();
    }
}

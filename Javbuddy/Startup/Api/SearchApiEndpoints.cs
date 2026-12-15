using Javbuddy.Services.Api;
using Javbuddy.Services.Movies;

namespace Javbuddy.Startup.Api;

/// <summary><c>/api/v1/search</c>: the header search; <c>/api/v1/parse</c>: the code in a release or file name.</summary>
public static class SearchApiEndpoints
{
    public const int DefaultLimit = 10;
    public const int MaxLimit = 50;

    public static void MapSearchApiEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/search", SearchAsync)
            .WithTags("Search")
            .WithSummary("Movies (by code or title) and actors (by name) matching the text, prefix matches first")
            .Produces<SearchResponse>()
            .ProducesValidationProblem();

        api.MapGet("/parse", ParseAsync)
            .WithTags("Search")
            .WithSummary("The release code in a release or file name, and whether the library has it")
            .WithDescription("The status is the same as /movies/status gives. A title with no code in it gives a null code and untracked.")
            .Produces<ParseResult>()
            .ProducesValidationProblem();
    }

    /// <param name="title">A release or file name, e.g. "[Group] ABP-123 1080p.mp4".</param>
    public static async Task<IResult> ParseAsync(string? title, ILibraryCodeStatusService statuses, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["title"] = ["title is required."] });
        }

        var code = CodeNormalization.ExtractMovieCode(title);
        var status = code is null ? null : (await statuses.GetStatusesAsync([code], ct))[0];
        return TypedResults.Ok(ApiMappers.ToParseResult(code, status));
    }

    /// <param name="q">The text to look for.</param>
    /// <param name="limit">The most movies, and the most actors, to return (1–50, default 10).</param>
    public static async Task<IResult> SearchAsync(HttpContext http, string? q, int? limit, ISearchService search, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(q))
        {
            errors["q"] = ["q is required."];
        }
        var resolvedLimit = limit ?? DefaultLimit;
        if (resolvedLimit is < 1 or > MaxLimit)
        {
            errors["limit"] = [$"limit must be between 1 and {MaxLimit}."];
        }
        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var results = await search.SearchAsync(q!.Trim(), resolvedLimit, ct);
        return TypedResults.Ok(ApiMappers.ToSearchResponse(results, http.Request.PathBase.Value ?? ""));
    }
}

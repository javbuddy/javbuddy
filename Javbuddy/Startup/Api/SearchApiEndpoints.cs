using Javbuddy.Services.Api;
using Javbuddy.Services.Movies;

namespace Javbuddy.Startup.Api;

/// <summary><c>/api/v1/search</c>: the header search; <c>/api/v1/parse</c>: the code in a release or file name.</summary>
public static class SearchApiEndpoints
{
    public static void MapSearchApiEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/search", SearchAsync)
            .WithTags("Search")
            .WithSummary("Movies (by code, hyphens and spaces ignored, or title) and actors (by name, Japanese name or alias) matching the text: the movie whose code was given first, then codes and names starting with the text")
            .WithDescription("movieTotal and actorTotal count all matches, also those take leaves out.")
            .Produces<SearchResponse>()
            .ProducesValidationProblem();

        api.MapGet("/parse", ParseAsync)
            .WithTags("Search")
            .WithSummary("The release code in a release or file name, and whether the library has it")
            .WithDescription("The status is the same as /movies/status gives. A title with no code in it gives a null code and untracked.")
            .Produces<ParseResult>()
            .ProducesValidationProblem();
    }

    /// <param name="title">A release or file name, e.g. "[Group] VLVO-135 1080p.mp4".</param>
    public static Task<IResult> ParseAsync([ApiNotNull] string? title, ILibraryCodeStatusService statuses, CancellationToken ct) =>
        ApiSystemOperations.ParseAsync(title, statuses, ct).ToResultAsync(TypedResults.Ok);

    /// <param name="q">The text to look for.</param>
    /// <param name="take">The most movies, and the most actors, to return (1–50, default 10).</param>
    public static Task<IResult> SearchAsync([ApiNotNull] string? q, [ApiLimits(Min = 1, Max = ApiSystemOperations.MaxSearchTake), ApiDefault(ApiSystemOperations.DefaultSearchTake)] int? take, ISearchService search, CancellationToken ct) =>
        ApiSystemOperations.SearchAsync(q, take, search, ct).ToResultAsync(TypedResults.Ok);
}

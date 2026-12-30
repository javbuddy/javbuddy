using System.Collections.Concurrent;
using Javbuddy.Services.Javinizer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Javbuddy.E2ETests.Fixtures.FakeServices;

/// <summary>Fake javinizer-go: scrape, connection checks, and sorting: arranged folders and jobs. Organizing only marks the job
/// as organized; no file exists or is moved.</summary>
public sealed class FakeJavinizerServer : FakeHttpServer
{
    public const string ApiToken = "fake-javinizer-token";
    public const string Version = "1.5.1";

    /// <summary>Scrape responses keyed by code (case-insensitive). A code not present here gets
    /// an auto-generated minimal movie from <see cref="BuildDefaultMovie"/> so most tests don't
    /// need to arrange one explicitly.</summary>
    public ConcurrentDictionary<string, MovieViewDto> ScrapeResponses { get; } =
        new(StringComparer.OrdinalIgnoreCase);

    public ConcurrentDictionary<string, BatchJobResponseDto> BatchResponses { get; } = new();

    /// <summary>What a folder holds, by its path. A file's movie is what a scan says about it.</summary>
    public ConcurrentDictionary<string, List<FileInfoDto>> Folders { get; } = new();

    /// <summary>The open actor conflicts by the movie's content id; resolving one removes it and records the decision.</summary>
    public ConcurrentDictionary<string, List<ActressConflictDto>> ActressConflicts { get; } = new();

    /// <summary>Where a result would be sorted to, by its id. One not here goes to a folder and file named after it.</summary>
    public ConcurrentDictionary<string, OrganizePreviewResponseDto> Previews { get; } = new();

    public ConcurrentQueue<(long Id, string Resolution)> ResolvedConflicts { get; } = new();

    /// <summary>When set, /api/v1/scrape returns this error for every code instead of a movie.</summary>
    public string? ScrapeError { get; set; }

    /// <summary>Controls whether GET /api/v1/config (Test Connection) reports success.</summary>
    public bool ConnectionSucceeds { get; set; } = true;

    /// <summary>The Authorization header of the most recent request, for tests that want to
    /// assert the app actually sent the configured API token.</summary>
    public string? LastAuthorizationHeader { get; private set; }

    protected override void MapEndpoints(WebApplication app)
    {
        app.MapGet("/api/v1/batch/{jobId}", (string jobId) =>
            BatchResponses.TryGetValue(jobId, out var job) ? Results.Ok(job) : Results.NotFound());

        app.MapPost("/api/v1/browse", (BrowseRequestDto request) => Folders.TryGetValue(request.Path, out var items)
            ? Results.Ok(new BrowseResponseDto { CurrentPath = request.Path, ParentPath = request.Path[..request.Path.LastIndexOf('/')], Items = items })
            : Results.NotFound(new ErrorResponseDto { Error = "Path does not exist" }));

        app.MapPost("/api/v1/scan", (ScanRequestDto request) => Folders.ContainsKey(request.Path)
            ? Results.Ok(new ScanResponseDto
            {
                Files = [.. Folders.Where(f => f.Key == request.Path || (request.Recursive && f.Key.StartsWith(request.Path + "/", StringComparison.Ordinal)))
                    .SelectMany(f => f.Value).Where(i => i.Matched)]
            })
            : Results.NotFound(new ErrorResponseDto { Error = "Path does not exist" }));

        app.MapPost("/api/v1/batch/scrape", (BatchScrapeRequestDto request) =>
        {
            var jobId = $"job-{Guid.NewGuid():N}";
            BatchResponses[jobId] = new BatchJobResponseDto
            {
                Id = jobId,
                Status = JavinizerJobStatus.Completed,
                TotalFiles = request.Files.Count,
                Completed = request.Files.Count,
                Destination = request.Destination,
                Results = request.Files.ToDictionary(f => f, f =>
                {
                    var code = Folders.Values.SelectMany(i => i).First(i => i.Path == f).MovieId!;
                    return new BatchFileResultDto { ResultId = code, FilePath = f, MovieId = code, Status = JavinizerJobStatus.Completed, Movie = BuildDefaultMovie(code) };
                }),
            };
            return Results.Ok(new BatchScrapeResponseDto { JobId = jobId });
        });

        app.MapPost("/api/v1/batch/{jobId}/organize", (string jobId) =>
        {
            if (!BatchResponses.TryGetValue(jobId, out var job)) return Results.NotFound();
            job.Status = JavinizerJobStatus.Organized;
            return Results.Ok(new { message = "Organization started" });
        });

        app.MapGet("/api/v1/jobs/{jobId}/operations", (string jobId) => BatchResponses.TryGetValue(jobId, out var job)
            ? Results.Ok(new JobOperationsResponseDto
            {
                JobStatus = job.Status,
                Operations = job.Status != JavinizerJobStatus.Organized ? [] : [.. (job.Results?.Values ?? Enumerable.Empty<BatchFileResultDto>()).Where(r => r.FilePath is not null)
                    .Select((r, i) => new JobOperationDto { Id = i + 1, OriginalPath = r.FilePath!, RevertStatus = JavinizerRevertStatus.Applied })]
            })
            : Results.NotFound());

        app.MapPost("/api/v1/batch/{jobId}/results/{resultId}/preview", (string jobId, string resultId) =>
            BatchResponses.TryGetValue(jobId, out var job) && job.Results?.Values.Any(r => r.ResultId == resultId) == true
                ? Results.Ok(Previews.GetValueOrDefault(resultId) ?? new OrganizePreviewResponseDto { FolderName = resultId, FileName = $"{resultId}.mp4" })
                : Results.NotFound());

        app.MapGet("/api/v1/actresses/collisions", (string movie_id) =>
            Results.Ok(new ActressConflictListDto { Conflicts = ActressConflicts.GetValueOrDefault(movie_id) ?? [] }));

        app.MapPost("/api/v1/actresses/collisions/{id:long}/resolve", (long id, ResolveActressConflictRequestDto request) =>
        {
            foreach (var (movieId, conflicts) in ActressConflicts)
            {
                ActressConflicts[movieId] = conflicts.Where(c => c.Id != id).ToList();
            }
            ResolvedConflicts.Enqueue((id, request.Resolution));
            return Results.Ok(new { resolved = true, remaining_open = 0 });
        });

        app.MapPost("/api/v1/scrape", async (HttpContext ctx) =>
        {
            LastAuthorizationHeader = ctx.Request.Headers.Authorization;

            var request = await ctx.Request.ReadFromJsonAsync<ScrapeRequestDto>();
            var code = request?.Id ?? string.Empty;

            if (ScrapeError is not null)
            {
                return Results.Json(new ErrorResponseDto { Error = ScrapeError }, statusCode: StatusCodes.Status502BadGateway);
            }

            var movie = ScrapeResponses.GetOrAdd(code, BuildDefaultMovie);
            return Results.Ok(new ScrapeResponseDto { Cached = false, Movie = movie, SourcesUsed = 1 });
        });

        app.MapGet("/api/v1/config", (HttpContext ctx) =>
        {
            LastAuthorizationHeader = ctx.Request.Headers.Authorization;
            return ConnectionSucceeds ? Results.Ok() : Results.Unauthorized();
        });

        app.MapGet("/api/v1/version", (HttpContext ctx) =>
        {
            LastAuthorizationHeader = ctx.Request.Headers.Authorization;
            return ConnectionSucceeds
                ? Results.Ok(new JavinizerVersionResponseDto { Current = Version })
                : Results.Unauthorized();
        });
    }

    public static MovieViewDto BuildDefaultMovie(string code) => new()
    {
        Id = code,
        Code = code.ToLowerInvariant().Replace("-", ""),
        DisplayTitle = $"Test Movie {code}",
        Title = $"Test Movie {code}",
        ReleaseDate = new DateTime(2024, 1, 1),
        ReleaseYear = 2024,
        Runtime = 120,
        Director = "Test Director",
        Maker = "Test Studio",
        Label = "Test Studio",
        Actresses = [new ActressViewDto { FirstName = "Test", LastName = "Actress" }],
        Genres = [new GenreViewDto { Name = "Test Genre" }],
    };

    public override void Reset()
    {
        ScrapeResponses.Clear();
        BatchResponses.Clear();
        Folders.Clear();
        ActressConflicts.Clear();
        Previews.Clear();
        ResolvedConflicts.Clear();
        ScrapeError = null;
        ConnectionSucceeds = true;
        LastAuthorizationHeader = null;
    }
}

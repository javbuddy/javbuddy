using Javbuddy.Models;
using Javbuddy.Services.MovieDiscovery;
using Javbuddy.Services.Movies;

namespace Javbuddy.Services.Api;

/// <summary>Movies &gt; Discover's decisions on a new studio release, shared by the REST discover routes and the MCP
/// discovery tools. An unknown candidate is <see cref="ApiErrorKind.NotFound"/>.</summary>
public static class ApiDiscoveryOperations
{
    public static ApiError CandidateNotFound(int id) => ApiError.NotFound($"No discovered release has the id {id}.");

    /// <summary>One page of the releases awaiting a decision, newest first. <paramref name="studio"/> keeps one
    /// studio's: its name as the releases give it, or its Discover source's name (e.g. S1), case ignored.</summary>
    public static async Task<ApiOutcome<Page<DiscoverCandidateItem>>> ListAsync(string? studio, int? skip, int? take, IMovieDiscoveryService discovery, string pathBase, CancellationToken ct)
    {
        if (!ApiPaging.TryResolve(skip, take, out var resolvedSkip, out var resolvedTake, out var errors))
        {
            return ApiError.Invalid(errors);
        }
        IEnumerable<DiscoveredMovieCandidateView> views = await discovery.GetCandidatesAsync(ct);
        if (!string.IsNullOrWhiteSpace(studio))
        {
            var name = studio.Trim();
            views = views.Where(v =>
                string.Equals(v.Candidate.Studio, name, StringComparison.OrdinalIgnoreCase)
                || string.Equals(v.Candidate.SourceName, name, StringComparison.OrdinalIgnoreCase));
        }
        var matching = views.ToList();
        return ApiOutcome.Ok(new Page<DiscoverCandidateItem>(
            [.. matching.Skip(resolvedSkip).Take(resolvedTake).Select(v => ApiMappers.ToDiscoverCandidateItem(v, pathBase))],
            matching.Count,
            resolvedSkip,
            resolvedTake));
    }

    /// <summary>Everything known about one discovered release, whatever its status.</summary>
    public static async Task<ApiOutcome<DiscoverCandidate>> GetAsync(int candidateId, IMovieDiscoveryService discovery, string pathBase, CancellationToken ct) =>
        await discovery.GetCandidateViewAsync(candidateId, ct) is { } view
            ? ApiOutcome.Ok(ApiMappers.ToDiscoverCandidate(view, pathBase))
            : CandidateNotFound(candidateId);

    /// <summary>Adds the candidate to the library as wanted, unless the library already tracks it: the service's
    /// outcome says which (the release leaves the Discover list either way).</summary>
    public static async Task<ApiOutcome<MovieAddOutcome>> AddAsync(int candidateId, IMovieDiscoveryService discovery, CancellationToken ct)
    {
        if (await discovery.GetCandidateAsync(candidateId, ct) is null)
        {
            return CandidateNotFound(candidateId);
        }
        return ApiOutcome.Ok(await discovery.AddCandidateAsync(candidateId, ct));
    }

    /// <summary>Dismisses the candidate so later scans don't bring it back. Dismissing a dismissed one changes nothing;
    /// one already added to the library is a conflict.</summary>
    public static async Task<ApiOutcome<bool>> DismissAsync(int candidateId, IMovieDiscoveryService discovery, CancellationToken ct)
    {
        if (await discovery.GetCandidateAsync(candidateId, ct) is not { } candidate)
        {
            return CandidateNotFound(candidateId);
        }
        if (candidate.Status == DiscoveredMovieStatus.Added)
        {
            return ApiError.Conflict($"{candidate.Code} was already added to the library.");
        }
        if (candidate.Status != DiscoveredMovieStatus.Dismissed)
        {
            await discovery.DismissCandidateAsync(candidateId, ct);
        }
        return ApiOutcome.Ok(true);
    }
}

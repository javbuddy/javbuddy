namespace Javbuddy.Services.Prowlarr;

/// <summary>What a search for a movie's releases found, most seeders first; <see cref="Releases"/> is null when it failed.
/// <see cref="DisabledIndexers"/> are the ones Prowlarr skipped.</summary>
public sealed record ReleaseSearchResult(IReadOnlyList<ReleaseResourceDto>? Releases, string? ErrorMessage, IReadOnlyList<ProwlarrDisabledIndexer> DisabledIndexers)
{
    /// <summary>False when nothing was found because Prowlarr had no indexer it could search. Only checked while the search for wanted
    /// movies is on, which is all that needs to know.</summary>
    public bool AnyIndexerSearched { get; init; } = true;
}

/// <summary>The release search shared by the search dialog, the API and the MCP tools.</summary>
public interface IReleaseSearchService
{
    Task<bool> IsConfiguredAsync(CancellationToken ct = default);

    /// <summary>Searches Prowlarr for a movie's code. What it finds for a wanted movie is remembered
    /// (<see cref="IWantedReleaseService"/>).</summary>
    Task<ReleaseSearchResult> SearchAsync(string code, CancellationToken ct = default);
}

public sealed class ReleaseSearchService(IProwlarrClient prowlarr, IWantedReleaseService wantedReleases, ILogger<ReleaseSearchService> logger) : IReleaseSearchService
{
    public async Task<bool> IsConfiguredAsync(CancellationToken ct = default) => await prowlarr.GetBaseUrlAsync(ct) is not null;

    public async Task<ReleaseSearchResult> SearchAsync(string code, CancellationToken ct = default)
    {
        var disabledTask = prowlarr.GetDisabledIndexersAsync(ct);
        var result = await prowlarr.SearchAsync(code, ct);
        var disabled = await disabledTask;
        var releases = result.Success ? result.Releases?.OrderByDescending(r => r.Seeders ?? 0).ToList() : null;
        if (releases is null) return new ReleaseSearchResult(null, result.ErrorMessage, disabled);

        // Asked after the search: Prowlarr doesn't report an indexer that failed in it, but blocks it.
        var searched = releases.Count > 0 || !await wantedReleases.IsEnabledAsync(ct) || await prowlarr.HasSearchableIndexerAsync(ct);
        if (searched) await RememberAsync(code, releases, ct);
        return new ReleaseSearchResult(releases, result.ErrorMessage, disabled) { AnyIndexerSearched = searched };
    }

    // The releases found are worth showing even when this fails.
    private async Task RememberAsync(string code, List<ReleaseResourceDto> releases, CancellationToken ct)
    {
        try
        {
            await wantedReleases.RecordSearchAsync(code, releases, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Could not store what the search for {Code} found.", code);
        }
    }
}

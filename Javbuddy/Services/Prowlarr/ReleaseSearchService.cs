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

    /// <summary>The same for the search for wanted movies, with only the indexers chosen for it. Its result has no
    /// <see cref="ReleaseSearchResult.DisabledIndexers"/>.</summary>
    Task<ReleaseSearchResult> SearchWantedAsync(string code, CancellationToken ct = default);
}

public sealed class ReleaseSearchService(IProwlarrClient prowlarr, IWantedReleaseService wantedReleases, ILogger<ReleaseSearchService> logger) : IReleaseSearchService
{
    public async Task<bool> IsConfiguredAsync(CancellationToken ct = default) => await prowlarr.GetBaseUrlAsync(ct) is not null;

    public async Task<ReleaseSearchResult> SearchAsync(string code, CancellationToken ct = default)
    {
        var disabledTask = prowlarr.GetDisabledIndexersAsync(ct);
        var result = await prowlarr.SearchAsync(code, ct);
        return await FinishAsync(code, result, await disabledTask, await wantedReleases.GetOptionsAsync(ct), ct);
    }

    public async Task<ReleaseSearchResult> SearchWantedAsync(string code, CancellationToken ct = default)
    {
        var options = await wantedReleases.GetOptionsAsync(ct);
        return await FinishAsync(code, await prowlarr.SearchAsync(code, options?.Indexers ?? [], ct), [], options, ct, background: true);
    }

    private async Task<ReleaseSearchResult> FinishAsync(
        string code, ProwlarrSearchResult result, IReadOnlyList<ProwlarrDisabledIndexer> disabled, WantedReleaseOptions? options, CancellationToken ct, bool background = false)
    {
        var releases = result.Success ? result.Releases?.OrderByDescending(r => r.Seeders ?? 0).ToList() : null;
        if (releases is null) return new ReleaseSearchResult(null, result.ErrorMessage, disabled);

        // Asked after the search: Prowlarr doesn't report an indexer that failed in it, but blocks it.
        bool? searched = result.AnyIndexerSearched;
        if (searched is true && options is not null && !releases.Any(options.Covers)) searched = await prowlarr.HasSearchableIndexerAsync(options.Indexers, ct);
        // Whether nothing was found is unknown. The user still sees what the search returned; the background one counts it as failed.
        if (searched is null && background) return new ReleaseSearchResult(null, "Could not ask Prowlarr which indexers it can search.", disabled);
        if (searched is true) await RememberAsync(code, releases, ct);
        return new ReleaseSearchResult(releases, result.ErrorMessage, disabled) { AnyIndexerSearched = searched is true };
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

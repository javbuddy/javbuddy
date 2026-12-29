namespace Javbuddy.Services.Prowlarr;

/// <summary>What a search for a movie's releases found, most seeders first; <see cref="Releases"/> is null when it failed.
/// <see cref="DisabledIndexers"/> are the ones Prowlarr skipped.</summary>
public sealed record ReleaseSearchResult(IReadOnlyList<ReleaseResourceDto>? Releases, string? ErrorMessage, IReadOnlyList<ProwlarrDisabledIndexer> DisabledIndexers);

/// <summary>The release search shared by the search dialog, the API and the MCP tools.</summary>
public interface IReleaseSearchService
{
    Task<bool> IsConfiguredAsync(CancellationToken ct = default);

    /// <summary>Searches Prowlarr for a movie's code.</summary>
    Task<ReleaseSearchResult> SearchAsync(string code, CancellationToken ct = default);
}

public sealed class ReleaseSearchService(IProwlarrClient prowlarr) : IReleaseSearchService
{
    public async Task<bool> IsConfiguredAsync(CancellationToken ct = default) => await prowlarr.GetBaseUrlAsync(ct) is not null;

    public async Task<ReleaseSearchResult> SearchAsync(string code, CancellationToken ct = default)
    {
        var disabledTask = prowlarr.GetDisabledIndexersAsync(ct);
        var result = await prowlarr.SearchAsync(code, ct);
        var disabled = await disabledTask;
        var releases = result.Success ? result.Releases?.OrderByDescending(r => r.Seeders ?? 0).ToList() : null;
        return new ReleaseSearchResult(releases, result.ErrorMessage, disabled);
    }
}

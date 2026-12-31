using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Reflection;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Prowlarr;

public sealed record ProwlarrSearchResult(bool Success, List<ReleaseResourceDto>? Releases, string? ErrorMessage)
{
    /// <summary>False when Prowlarr said that none of the chosen indexers can be searched right now. It doesn't say so when
    /// it was to search all of them (<see cref="IProwlarrClient.HasSearchableIndexerAsync"/>).</summary>
    public bool AnyIndexerSearched { get; init; } = true;
}

/// <summary>An indexer Prowlarr skips when searching. <see cref="DisabledTill"/> is null for one switched off
/// in Prowlarr (<c>enable: false</c>); otherwise Prowlarr blocked it temporarily after repeated failures.</summary>
public sealed record ProwlarrDisabledIndexer(int Id, string Name, DateTime? DisabledTill = null)
{
    public string Reason => DisabledTill is null
        ? "disabled in Prowlarr"
        : "temporarily disabled by Prowlarr after repeated failures";
}

public interface IProwlarrClient
{
    Task<string?> GetBaseUrlAsync(CancellationToken ct = default);
    Task<string?> GetExternalUrlAsync(CancellationToken ct = default);

    /// <summary>The releases Prowlarr's indexers have for the query, without usenet ones, which Javbuddy can't grab. Can take
    /// up to <see cref="ProwlarrClient.SearchTimeout"/>. An empty query returns each indexer's newest releases, about one
    /// page of them. An indexer that failed is only missing from the result: Prowlarr doesn't say so.</summary>
    Task<ProwlarrSearchResult> SearchAsync(string query, CancellationToken ct = default);

    /// <summary>The same with only the named <paramref name="indexers"/>; all of them when there are none. It fails when
    /// Prowlarr has no torrent indexer by any of the names.</summary>
    Task<ProwlarrSearchResult> SearchAsync(string query, IReadOnlyCollection<string> indexers, CancellationToken ct = default);
    Task<ConnectionTestResult> TestConnectionAsync(CancellationToken ct = default);

    /// <summary>The indexers Prowlarr would skip in a search. Empty when Prowlarr is not configured or can't be
    /// reached — those cases have their own connection handling.</summary>
    Task<IReadOnlyList<ProwlarrDisabledIndexer>> GetDisabledIndexersAsync(CancellationToken ct = default);

    /// <summary>Whether Prowlarr has a torrent indexer it wouldn't skip in a search, among the named <paramref name="indexers"/>
    /// or, without any, among all. Null when it can't be asked.</summary>
    Task<bool?> HasSearchableIndexerAsync(IReadOnlyCollection<string> indexers, CancellationToken ct = default);

    /// <summary>The names of the torrent indexers set up in Prowlarr, as its search results have them. Empty when Prowlarr is not
    /// configured or can't be reached.</summary>
    Task<IReadOnlyList<string>> GetTorrentIndexersAsync(CancellationToken ct = default);
}

/// <summary>Reads Prowlarr connection settings from environment variables / appsettings ("Prowlarr:BaseUrl",
/// "Prowlarr:ExternalUrl", "Prowlarr:ApiKey" and those of the search for wanted movies — standard .NET env form
/// "Prowlarr__BaseUrl" etc.), each overriding its own
/// Settings field (see <see cref="EnvFieldSet{TSettings}"/>).</summary>
public static class ProwlarrEnvConfig
{
    private sealed record SearchNumber(string Name, Func<ProwlarrSettings, int> Get, Action<ProwlarrSettings, int> Set);

    private static readonly SearchNumber[] SearchNumbers =
    [
        new(nameof(ProwlarrSettings.SearchIntervalHours), s => s.SearchIntervalHours, (s, v) => s.SearchIntervalHours = v),
        new(nameof(ProwlarrSettings.SearchesPerRun), s => s.SearchesPerRun, (s, v) => s.SearchesPerRun = v),
        new(nameof(ProwlarrSettings.MinimumSeeders), s => s.MinimumSeeders, (s, v) => s.MinimumSeeders = v),
    ];

    /// <summary>The keys of the search's whole numbers, with the range each takes: the one the form checks.</summary>
    public static IEnumerable<(string Key, int Minimum, int Maximum)> NumberRanges => SearchNumbers.Select(n =>
    {
        var range = typeof(ProwlarrSettings).GetProperty(n.Name)!.GetCustomAttribute<RangeAttribute>()!;
        return ($"Prowlarr:{n.Name}", (int)range.Minimum, (int)range.Maximum);
    });

    public static readonly EnvFieldSet<ProwlarrSettings> Fields = WithSearchNumbers(new EnvFieldSet<ProwlarrSettings>()
        .Text(nameof(ProwlarrSettings.BaseUrl), "Prowlarr:BaseUrl", s => s.BaseUrl, (s, v) => s.BaseUrl = v)
        .Text(nameof(ProwlarrSettings.ExternalUrl), "Prowlarr:ExternalUrl", s => s.ExternalUrl, (s, v) => s.ExternalUrl = v)
        .Text(nameof(ProwlarrSettings.ApiKey), "Prowlarr:ApiKey", s => s.ApiKey, (s, v) => s.ApiKey = v)
        .Switch(nameof(ProwlarrSettings.SearchWantedMovies), "Prowlarr:SearchWantedMovies", s => s.SearchWantedMovies, (s, v) => s.SearchWantedMovies = v)
        .List(nameof(ProwlarrSettings.SearchIndexers), "Prowlarr:SearchIndexers", s => s.SearchIndexers, (s, v) => s.SearchIndexers = v)
        .Choice(nameof(ProwlarrSettings.SearchAgain), "Prowlarr:SearchAgain", s => s.SearchAgain, (s, v) => s.SearchAgain = v));

    private static EnvFieldSet<ProwlarrSettings> WithSearchNumbers(EnvFieldSet<ProwlarrSettings> fields)
    {
        foreach (var (number, (key, minimum, maximum)) in SearchNumbers.Zip(NumberRanges))
        {
            fields.Number(number.Name, key, number.Get, number.Set, minimum, maximum: maximum);
        }
        return fields;
    }

    public static bool HasRequiredFields(ProwlarrSettings settings) =>
        !string.IsNullOrWhiteSpace(settings.BaseUrl) && !string.IsNullOrWhiteSpace(settings.ApiKey);

    /// <summary>Whether any connection field is set by the environment.</summary>
    public static bool IsSet(IConfiguration configuration) => Fields.AnySet(configuration);
}

public sealed class ProwlarrClient(IHttpClientFactory httpClientFactory, IDbContextFactory<AppDbContext> dbFactory, IConfiguration configuration, TimeProvider timeProvider)
    : ApiClientBase<ProwlarrSettings>(httpClientFactory, dbFactory, configuration, ProwlarrEnvConfig.Fields, ProwlarrEnvConfig.HasRequiredFields), IProwlarrClient
{
    /// <summary>Prowlarr answers only when its slowest indexer has, so a shorter one would lose what the others found.</summary>
    public static readonly TimeSpan SearchTimeout = TimeSpan.FromMinutes(2);

    protected override string ServiceName => "Prowlarr";

    // The message of Prowlarr's SearchFailedException for a search with indexerIds.
    private const string NoChosenIndexerMessage = "all selected indexers being unavailable";

    public Task<ProwlarrSearchResult> SearchAsync(string query, CancellationToken ct = default) => SearchAsync(query, [], ct);

    public async Task<ProwlarrSearchResult> SearchAsync(string query, IReadOnlyCollection<string> indexers, CancellationToken ct = default)
    {
        var settings = await GetSettingsAsync(ct);
        if (settings is null)
        {
            return new ProwlarrSearchResult(false, null, "Prowlarr is not configured. Set a base URL and API key in Settings.");
        }

        return await ExecuteAsync(SearchTimeout, ct,
            async (client, token) =>
            {
                // Its own limit of 100 seconds would come first.
                client.Timeout = Timeout.InfiniteTimeSpan;
                var url = CombineUrl(settings.BaseUrl!, "/api/v1/search") + $"?query={Uri.EscapeDataString(query)}&type=search";
                if (indexers.Count > 0)
                {
                    if (await GetIndexersAsync(settings, client, token) is not { } known)
                    {
                        return new ProwlarrSearchResult(false, null, "Prowlarr's indexers could not be read.");
                    }
                    var chosen = Chosen(known, indexers).ToList();
                    // Not all of them instead: they were left out on purpose.
                    if (chosen.Count == 0)
                    {
                        return new ProwlarrSearchResult(false, null, "Prowlarr has none of the indexers chosen in Settings > Connections > Prowlarr.");
                    }
                    url += string.Concat(chosen.Select(i => $"&indexerIds={i.Id}"));
                }
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.Add("X-Api-Key", settings.ApiKey);

                using var response = await client.SendAsync(request, token);

                if (!response.IsSuccessStatusCode)
                {
                    var errorMessage = await ReadErrorAsync(response, token);
                    if (indexers.Count > 0 && response.StatusCode == HttpStatusCode.BadRequest && errorMessage.Contains(NoChosenIndexerMessage, StringComparison.OrdinalIgnoreCase))
                    {
                        return new ProwlarrSearchResult(true, [], null) { AnyIndexerSearched = false };
                    }
                    return new ProwlarrSearchResult(false, null, $"Prowlarr returned {(int)response.StatusCode}: {errorMessage}");
                }

                var releases = await response.Content.ReadFromJsonAsync<List<ReleaseResourceDto>>(cancellationToken: token);
                return new ProwlarrSearchResult(true, [.. (releases ?? []).Where(r => !IsUsenet(r.Protocol))], null);
            },
            message => new ProwlarrSearchResult(false, null, message));
    }

    public async Task<IReadOnlyList<string>> GetTorrentIndexersAsync(CancellationToken ct = default)
    {
        var settings = await GetSettingsAsync(ct);
        if (settings is null) return [];

        return await ExecuteAsync<IReadOnlyList<string>>(TimeSpan.FromSeconds(10), ct,
            async (client, token) => [.. (await GetIndexersAsync(settings, client, token) ?? [])
                .Where(i => !string.IsNullOrWhiteSpace(i.Name) && !IsUsenet(i.Protocol))
                .Select(i => i.Name!)
                .Order(StringComparer.OrdinalIgnoreCase)],
            _ => []);
    }

    /// <summary>The torrent indexers with one of the names; all of them without any.</summary>
    private static IEnumerable<ProwlarrIndexerDto> Chosen(IEnumerable<ProwlarrIndexerDto> indexers, IReadOnlyCollection<string> names) =>
        indexers.Where(i => !IsUsenet(i.Protocol) && (names.Count == 0 || names.Contains(i.Name, StringComparer.OrdinalIgnoreCase)));

    private static bool IsUsenet(string? protocol) => string.Equals(protocol, "usenet", StringComparison.OrdinalIgnoreCase);

    /// <summary>Null when Prowlarr refused.</summary>
    private static async Task<List<ProwlarrIndexerDto>?> GetIndexersAsync(ProwlarrSettings settings, HttpClient client, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, CombineUrl(settings.BaseUrl!, "/api/v1/indexer"));
        request.Headers.Add("X-Api-Key", settings.ApiKey);
        using var response = await client.SendAsync(request, ct);
        return response.IsSuccessStatusCode ? await ReadListAsync<ProwlarrIndexerDto>(response, ct) : null;
    }

    public async Task<IReadOnlyList<ProwlarrDisabledIndexer>> GetDisabledIndexersAsync(CancellationToken ct = default)
    {
        var settings = await GetSettingsAsync(ct);
        if (settings is null)
        {
            return [];
        }

        return await ExecuteAsync<IReadOnlyList<ProwlarrDisabledIndexer>>(TimeSpan.FromSeconds(10), ct,
            async (client, token) =>
            {
                if (await GetIndexersAsync(settings, client, token) is not { } indexers) return [];

                var blockedTill = await GetBlockedTillAsync(settings, client, token);
                return indexers
                    .Select(i => !i.Enable
                        ? new ProwlarrDisabledIndexer(i.Id, i.Name ?? $"#{i.Id}")
                        : blockedTill.TryGetValue(i.Id, out var till) ? new ProwlarrDisabledIndexer(i.Id, i.Name ?? $"#{i.Id}", till) : null)
                    .OfType<ProwlarrDisabledIndexer>()
                    .OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            },
            _ => []);
    }

    public async Task<bool?> HasSearchableIndexerAsync(IReadOnlyCollection<string> indexers, CancellationToken ct = default)
    {
        var settings = await GetSettingsAsync(ct);
        if (settings is null) return false;

        return await ExecuteAsync(TimeSpan.FromSeconds(10), ct,
            async (client, token) =>
            {
                if (await GetIndexersAsync(settings, client, token) is not { } known) return (bool?)null;
                var blockedTill = await GetBlockedTillAsync(settings, client, token);
                return Chosen(known, indexers).Any(i => i.Enable && !blockedTill.ContainsKey(i.Id));
            },
            _ => null);
    }

    /// <summary>Until when Prowlarr skips an indexer, by its id. Prowlarr keeps enable=true on an indexer it blocked after
    /// failures and just skips it until disabledTill, so that comes from the separate status endpoint. Best-effort: empty when
    /// Prowlarr refuses, and the manually disabled ones are still known.</summary>
    private async Task<Dictionary<int, DateTime>> GetBlockedTillAsync(ProwlarrSettings settings, HttpClient client, CancellationToken ct)
    {
        var blockedTill = new Dictionary<int, DateTime>();
        using var request = new HttpRequestMessage(HttpMethod.Get, CombineUrl(settings.BaseUrl!, "/api/v1/indexerstatus"));
        request.Headers.Add("X-Api-Key", settings.ApiKey);
        using var response = await client.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode) return blockedTill;

        foreach (var status in await ReadListAsync<ProwlarrIndexerStatusDto>(response, ct))
        {
            if (status.DisabledTill is { } till && till.ToUniversalTime() > timeProvider.GetUtcNow().UtcDateTime)
            {
                blockedTill[status.IndexerId] = till;
            }
        }
        return blockedTill;
    }

    private static async Task<List<T>> ReadListAsync<T>(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            return await response.Content.ReadFromJsonAsync<List<T>>(cancellationToken: ct) ?? [];
        }
        catch (System.Text.Json.JsonException)
        {
            return [];
        }
    }

    public Task<ConnectionTestResult> TestConnectionAsync(CancellationToken ct = default) =>
        RunConnectionTestAsync("Set a base URL and API key first.",
            async (settings, client, token) =>
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, CombineUrl(settings.BaseUrl!, "/api/v1/system/status"));
                request.Headers.Add("X-Api-Key", settings.ApiKey);

                using var response = await client.SendAsync(request, token);
                if (response.IsSuccessStatusCode)
                {
                    string? version = null;
                    var status = await ReadJsonLenientAsync<ProwlarrSystemStatusDto>(response, token);
                    version = status?.Version;

                    return new ConnectionTestResult(true, "Connected successfully.", version);
                }

                if (response.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
                {
                    return new ConnectionTestResult(false, "Reached the server, but the API key was rejected.");
                }

                var errorMessage = await ReadErrorAsync(response, token);
                return new ConnectionTestResult(false, $"Server returned {(int)response.StatusCode}: {errorMessage}");
            },
            message => new ConnectionTestResult(false, message),
            ct);

    private static Task<string> ReadErrorAsync(HttpResponseMessage response, CancellationToken ct) =>
        ReadJsonErrorAsync<ProwlarrErrorDto>(response, e => e.Message, ct);
}

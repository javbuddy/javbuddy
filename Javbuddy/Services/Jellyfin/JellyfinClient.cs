using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.MediaServer;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Jellyfin;

/// <summary>Generic media server abstraction enabling media servers (Jellyfin, and
/// in the future Plex, Emby) to be used interchangeably for "Open in …" item links.</summary>
public interface IMediaServerClient
{
    Task<bool> IsEnabledAsync(CancellationToken ct = default);
    /// <summary>Searches the whole server for a movie by code. An empty result (not an error) when the integration is disabled.</summary>
    Task<MediaServerLookupResult> LookupMovieAsync(string query, CancellationToken ct = default);
    Task<string?> GetWebUrlAsync(string itemId, string? serverId = null, CancellationToken ct = default);
    /// <summary>The web address item links start with (the external URL, else the base URL), or null when the
    /// integration is off or not configured. For building many links at once without re-reading settings per link.</summary>
    Task<string?> GetWebBaseUrlAsync(CancellationToken ct = default);
    Task<MediaServerTestResult> TestConnectionAsync(CancellationToken ct = default);
    Task<string?> GetExternalUrlAsync(CancellationToken ct = default);
}

/// <summary>A person lookup's outcome. <paramref name="Success"/> with no person means Jellyfin answered that it has
/// none by that name; false means it couldn't be asked.</summary>
public record JellyfinPersonLookupResult(bool Success, JellyfinPersonDto? Person);

public enum JellyfinLinkState
{
    /// <summary>Jellyfin couldn't be asked, or its answer settles nothing.</summary>
    Unknown,
    Found,
    /// <summary>The server the link was made on answered that it has no such item.</summary>
    Gone,
}

/// <summary>What Jellyfin says about the item a movie is linked to; <paramref name="Item"/> is set when it was found.</summary>
public record JellyfinLinkedItemResult(JellyfinLinkState State, MediaServerItemDto? Item = null);

public interface IJellyfinClient : IMediaServerClient
{
    /// <summary>The settings the lookups below take, read once for a run of many; null when the integration is off or
    /// not configured.</summary>
    Task<JellyfinSettings?> GetLookupSettingsAsync(CancellationToken ct = default);

    /// <summary><see cref="IMediaServerClient.LookupMovieAsync"/> with settings already read.</summary>
    Task<MediaServerLookupResult> LookupMovieAsync(string query, JellyfinSettings settings, CancellationToken ct = default);

    /// <summary>Reads the item a movie is linked to by its id. <see cref="JellyfinLinkState.Unknown"/> on any failed or
    /// incomplete answer, on another server than the link's, and while Jellyfin scans its library.</summary>
    Task<JellyfinLinkedItemResult> GetLinkedItemAsync(string itemId, string? serverId, CancellationToken ct = default);

    /// <summary>Finds a person by exact name (ignoring case).</summary>
    Task<JellyfinPersonLookupResult> LookupPersonAsync(string name, JellyfinSettings settings, CancellationToken ct = default);

    /// <summary>The server's id, read from <c>/System/Info</c> (cached per base URL). Contacts Jellyfin, so only the link sync should call it.</summary>
    Task<string?> GetServerIdAsync(CancellationToken ct = default);
}

/// <summary>Reads Jellyfin settings from environment variables / appsettings ("Jellyfin:Enabled", "Jellyfin:BaseUrl",
/// "Jellyfin:ExternalUrl", "Jellyfin:ApiKey" — standard .NET env form "Jellyfin__BaseUrl" etc.), each overriding its own
/// Settings field (see <see cref="EnvFieldSet{TSettings}"/>).</summary>
public static class JellyfinEnvConfig
{
    public static readonly EnvFieldSet<JellyfinSettings> Fields = new EnvFieldSet<JellyfinSettings>()
        .Switch(nameof(JellyfinSettings.Enabled), "Jellyfin:Enabled", s => s.Enabled, (s, v) => s.Enabled = v)
        .Text(nameof(JellyfinSettings.BaseUrl), "Jellyfin:BaseUrl", s => s.BaseUrl, (s, v) => s.BaseUrl = v)
        .Text(nameof(JellyfinSettings.ExternalUrl), "Jellyfin:ExternalUrl", s => s.ExternalUrl, (s, v) => s.ExternalUrl = v)
        .Text(nameof(JellyfinSettings.ApiKey), "Jellyfin:ApiKey", s => s.ApiKey, (s, v) => s.ApiKey = v);

    public static bool? GetEnabled(IConfiguration configuration) => EnvConfig.GetBool(configuration, "Jellyfin:Enabled");

    /// <summary>Whether a base URL and API key are both usable (enabled or not).</summary>
    public static bool HasRequiredFields(JellyfinSettings settings) =>
        !string.IsNullOrWhiteSpace(settings.BaseUrl) && !string.IsNullOrWhiteSpace(settings.ApiKey);

    /// <summary>Whether any field is set by the environment.</summary>
    public static bool IsSet(IConfiguration configuration) => Fields.AnySet(configuration);
}

public class JellyfinClient(IHttpClientFactory httpClientFactory, IDbContextFactory<AppDbContext> dbFactory, IConfiguration configuration)
    : ApiClientBase<JellyfinSettings>(httpClientFactory, dbFactory, configuration), IJellyfinClient
{
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);

    /// <summary>For all requests of <see cref="GetLinkedItemAsync"/> together: a rescan waits for them after its search.</summary>
    private static readonly TimeSpan LinkCheckTimeout = TimeSpan.FromSeconds(15);

    private readonly EffectiveSettingsResolver<JellyfinSettings> settingsResolver = new(
        dbFactory,
        configuration,
        JellyfinEnvConfig.Fields,
        (db, ct) => db.JellyfinSettings.ReadSingleRowAsync(ct),
        JellyfinEnvConfig.HasRequiredFields);

    private string? cachedServerId;
    private string? cachedServerIdBaseUrl;

    protected override string ServiceName => "Jellyfin";

    protected override Task<JellyfinSettings?> GetSettingsAsync(CancellationToken ct) => settingsResolver.ResolveAsync(ct);

    public async Task<bool> IsEnabledAsync(CancellationToken ct = default) => await GetLookupSettingsAsync(ct) is not null;

    public async Task<JellyfinSettings?> GetLookupSettingsAsync(CancellationToken ct = default)
    {
        if (JellyfinEnvConfig.GetEnabled(Configuration) == false) return null;

        var settings = await settingsResolver.ResolveMergedAsync(ct);
        return settings.Enabled && JellyfinEnvConfig.HasRequiredFields(settings) ? settings : null;
    }

    public async Task<MediaServerLookupResult> LookupMovieAsync(string query, CancellationToken ct = default) =>
        await GetLookupSettingsAsync(ct) is { } settings
            ? await LookupMovieAsync(query, settings, ct)
            : new MediaServerLookupResult(true, new List<MediaServerItemDto>(), null);

    public Task<MediaServerLookupResult> LookupMovieAsync(string query, JellyfinSettings settings, CancellationToken ct = default) =>
        ExecuteAsync(RequestTimeout, ct,
            async (client, token) =>
            {
                // Leave out what Jellyfin adds by default (image tags, user data, the total count) and ask for the path
                // and original title it doesn't, which JellyfinMetadataMapper.FindMatch checks. searchTerm is a substring
                // match on the name and original title, so a search returns a handful of items in one request.
                var url = CombineUrl(settings.BaseUrl!, "/Items")
                    + $"?recursive=true&includeItemTypes=Movie&enableImages=false&enableUserData=false&enableTotalRecordCount=false&fields=Path,OriginalTitle"
                    + $"&searchTerm={Uri.EscapeDataString(query)}";
                using var response = await GetAsync(client, url, settings.ApiKey!, token);

                if (!response.IsSuccessStatusCode)
                {
                    return new MediaServerLookupResult(false, null, $"Jellyfin returned {(int)response.StatusCode}: {response.ReasonPhrase}");
                }

                var body = await response.Content.ReadFromJsonAsync<JellyfinQueryResultDto>(cancellationToken: token);
                var items = (body?.Items ?? []).Cast<MediaServerItemDto>().ToList();
                return new MediaServerLookupResult(true, items, null);
            },
            message => new MediaServerLookupResult(false, null, message));

    public async Task<JellyfinLinkedItemResult> GetLinkedItemAsync(string itemId, string? serverId, CancellationToken ct = default)
    {
        var unknown = new JellyfinLinkedItemResult(JellyfinLinkState.Unknown);
        // Jellyfin ignores an id it can't parse and then lists everything, so such an id is never sent.
        if (!Guid.TryParse(itemId, out var id) || id == Guid.Empty || string.IsNullOrWhiteSpace(serverId)
            || await GetLookupSettingsAsync(ct) is not { } settings)
        {
            return unknown;
        }

        return await ExecuteAsync(LinkCheckTimeout, ct,
            async (client, token) =>
            {
                async Task<T?> ReadAsync<T>(string path) where T : class
                {
                    using var response = await GetAsync(client, CombineUrl(settings.BaseUrl!, path), settings.ApiKey!, token);
                    return response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync<T>(cancellationToken: token) : null;
                }

                // Read afresh, not from the cache: another server may answer at this address by now.
                var server = await ReadAsync<JellyfinSystemInfoDto>("/System/Info");
                if (!string.Equals(server?.Id, serverId, StringComparison.OrdinalIgnoreCase)) return unknown;

                // During a library scan items can be missing that are back when it ends.
                var tasks = await ReadAsync<List<JellyfinTaskDto>>("/ScheduledTasks");
                if (tasks?.FirstOrDefault(t => t.Key == "RefreshLibrary")?.State != "Idle") return unknown;

                var found = (await ReadAsync<JellyfinQueryResultDto>(
                    $"/Items?ids={id:N}&enableImages=false&enableUserData=false&enableTotalRecordCount=false&fields=Path,OriginalTitle"))?.Items;
                if (found is null) return unknown;
                if (found.FirstOrDefault(i => Guid.TryParse(i.Id, out var foundId) && foundId == id) is { } item)
                {
                    return new JellyfinLinkedItemResult(JellyfinLinkState.Found, item);
                }
                if (found.Count > 0) return unknown;

                // The list also leaves out an item hidden behind another version of the same movie (Jellyfin 12). Only this
                // request, which looks the id itself up, answers 404 when there's really no such item.
                using var ancestors = await GetAsync(client, CombineUrl(settings.BaseUrl!, $"/Items/{id:N}/Ancestors"), settings.ApiKey!, token);
                // Jellyfin's own 404 is JSON, unlike the error page of most proxies in front of it.
                if (ancestors.StatusCode != System.Net.HttpStatusCode.NotFound
                    || ancestors.Content.Headers.ContentType?.MediaType?.EndsWith("json", StringComparison.OrdinalIgnoreCase) != true)
                {
                    return unknown;
                }

                // With a user's access token in place of an API key, 404 can also mean that the user may not see the item.
                // An API key belongs to no user, for which this request answers 400.
                using var user = await GetAsync(client, CombineUrl(settings.BaseUrl!, "/Users/Me"), settings.ApiKey!, token);
                return user.StatusCode == System.Net.HttpStatusCode.BadRequest ? new JellyfinLinkedItemResult(JellyfinLinkState.Gone) : unknown;
            },
            _ => unknown);
    }

    /// <summary>GET with the API key in the Authorization header (<c>MediaBrowser Token="…"</c>), so it
    /// never appears in a URL that HttpClient logging, traces or proxies would record.</summary>
    private static async Task<HttpResponseMessage> GetAsync(HttpClient client, string url, string apiKey, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("Authorization", $"MediaBrowser Token=\"{apiKey.Replace("\"", "")}\"");
        return await client.SendAsync(request, ct);
    }

    public async Task<string?> GetServerIdAsync(CancellationToken ct = default)
    {
        if (!await IsEnabledAsync(ct)) return null;
        var settings = await GetSettingsAsync(ct);
        if (settings is null || string.IsNullOrWhiteSpace(settings.BaseUrl)) return null;

        if (cachedServerId is not null && cachedServerIdBaseUrl == settings.BaseUrl)
        {
            return cachedServerId;
        }

        var result = await ExecuteAsync(TimeSpan.FromSeconds(15), ct,
            async (client, token) =>
            {
                var url = CombineUrl(settings.BaseUrl!, "/System/Info");
                using var response = await GetAsync(client, url, settings.ApiKey!, token);
                if (!response.IsSuccessStatusCode)
                {
                    return null;
                }

                var info = await response.Content.ReadFromJsonAsync<JellyfinSystemInfoDto>(cancellationToken: token);
                return info?.Id;
            },
            _ => null);

        if (!string.IsNullOrWhiteSpace(result))
        {
            cachedServerId = result;
            cachedServerIdBaseUrl = settings.BaseUrl;
            return result;
        }

        return null;
    }

    /// <summary>Builds the "Open in Jellyfin" URL from stored ids only; never contacts Jellyfin.
    /// Null when the integration is off or no <paramref name="serverId"/> is stored.</summary>
    public async Task<string?> GetWebUrlAsync(string itemId, string? serverId = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(serverId)) return null;
        return await GetWebBaseUrlAsync(ct) is { } webBase ? BuildWebUrl(webBase, itemId, serverId) : null;
    }

    public async Task<string?> GetWebBaseUrlAsync(CancellationToken ct = default) =>
        await IsEnabledAsync(ct) ? await GetExternalUrlAsync(ct) : null;

    /// <summary>The "Open in Jellyfin" URL for an item, from a web base <see cref="GetWebBaseUrlAsync"/> returned.</summary>
    public static string BuildWebUrl(string webBase, string itemId, string serverId) =>
        $"{webBase.TrimEnd('/')}/web/index.html#!/details?id={Uri.EscapeDataString(itemId)}&serverId={Uri.EscapeDataString(serverId)}";

    public async Task<JellyfinPersonLookupResult> LookupPersonAsync(string name, JellyfinSettings settings, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(name)) return new JellyfinPersonLookupResult(true, null);

        return await ExecuteAsync(RequestTimeout, ct,
            async (client, token) =>
            {
                var trimmed = name.Trim();
                var url = CombineUrl(settings.BaseUrl!, $"/Persons/{Uri.EscapeDataString(trimmed)}");

                using var response = await GetAsync(client, url, settings.ApiKey!, token);
                if (response.IsSuccessStatusCode)
                {
                    return new JellyfinPersonLookupResult(true, await response.Content.ReadFromJsonAsync<JellyfinPersonDto>(cancellationToken: token));
                }

                var searchUrl = CombineUrl(settings.BaseUrl!, "/Persons")
                    + $"?searchTerm={Uri.EscapeDataString(trimmed)}&limit=5";

                using var searchResponse = await GetAsync(client, searchUrl, settings.ApiKey!, token);
                if (!searchResponse.IsSuccessStatusCode) return new JellyfinPersonLookupResult(false, null);

                var queryResult = await searchResponse.Content.ReadFromJsonAsync<JellyfinQueryResultDto>(cancellationToken: token);
                var matched = queryResult?.Items?
                    .FirstOrDefault(i => string.Equals(i.Name, trimmed, StringComparison.OrdinalIgnoreCase));
                return new JellyfinPersonLookupResult(true, matched is null || string.IsNullOrWhiteSpace(matched.Id)
                    ? null
                    : new JellyfinPersonDto { Id = matched.Id, Name = matched.Name, ServerId = matched.ServerId });
            },
            _ => new JellyfinPersonLookupResult(false, null));
    }

    public async Task<MediaServerTestResult> TestConnectionAsync(CancellationToken ct = default)
    {
        var settings = await GetSettingsAsync(ct);
        if (settings is null)
        {
            return new MediaServerTestResult(false, "Set a base URL and API key first.");
        }

        return await ExecuteAsync(TimeSpan.FromSeconds(15), ct,
            async (client, token) =>
            {
                var url = CombineUrl(settings.BaseUrl!, "/System/Info");
                using var response = await GetAsync(client, url, settings.ApiKey!, token);

                if (response.IsSuccessStatusCode)
                {
                    string? serverId = null;
                    string? version = null;
                    var info = await ReadJsonLenientAsync<JellyfinSystemInfoDto>(response, token);
                    if (!string.IsNullOrWhiteSpace(info?.Id))
                    {
                        cachedServerId = info.Id;
                        cachedServerIdBaseUrl = settings.BaseUrl;
                        serverId = info.Id;
                    }
                    if (!string.IsNullOrWhiteSpace(info?.Version))
                    {
                        version = info.Version;
                    }

                    return new MediaServerTestResult(true, "Connected successfully.", version, serverId);
                }

                if (response.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
                {
                    return new MediaServerTestResult(false, "Reached the server, but the API key was rejected.");
                }

                return new MediaServerTestResult(false, $"Server returned {(int)response.StatusCode}: {response.ReasonPhrase}");
            },
            message => new MediaServerTestResult(false, message));
    }
}

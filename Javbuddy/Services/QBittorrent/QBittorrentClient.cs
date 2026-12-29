using System.Net;
using System.Net.Http.Headers;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Common;
using Javbuddy.Services.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.QBittorrent;

/// <summary>Outcome of deleting a torrent; <see cref="ErrorMessage"/> says why it wasn't, without qBittorrent's address
/// (the API passes it on). <see cref="Unreachable"/>: qBittorrent gave no answer at all, so asking for another torrent
/// would most likely fail the same way.</summary>
public sealed record QBittorrentDeleteResult(bool Success, string? ErrorMessage = null, bool Unreachable = false);

/// <summary>Outcome of listing one torrent's files; <see cref="Success"/> false means qBittorrent couldn't be queried
/// or doesn't have the torrent.</summary>
public sealed record QBittorrentFilesResult(bool Success, List<QBittorrentFileDto> Files, string? ErrorMessage = null)
{
    public static QBittorrentFilesResult Failure(string message) => new(false, [], message);
}

/// <summary>Outcome of listing a folder on qBittorrent's side; <see cref="Success"/> false means it couldn't be listed. A
/// folder that doesn't exist is a success without files.</summary>
public sealed record QBittorrentFolderResult(bool Success, List<string> FileNames, string? ErrorMessage = null)
{
    public static QBittorrentFolderResult Failure(string message) => new(false, [], message);
}

/// <summary>Outcome of listing torrents. <see cref="Success"/> false means qBittorrent couldn't be
/// queried (not configured, API key rejected, non-2xx, timeout/unreachable) — distinct from a
/// successful query that returned no torrents, so callers must not treat it as "nothing exists".
/// <see cref="NotConfigured"/> tells the first of those apart, which is no error.</summary>
public sealed record QBittorrentTorrentsResult(bool Success, List<QBittorrentTorrentDto> Torrents, string? ErrorMessage = null, bool NotConfigured = false)
{
    public static QBittorrentTorrentsResult WithoutSettings() => new(false, [], "qBittorrent is not configured.", NotConfigured: true);

    public static QBittorrentTorrentsResult Failure(string message) => new(false, [], message);
}

public interface IQBittorrentClient
{
    Task<string?> GetBaseUrlAsync(CancellationToken ct = default);
    Task<string?> GetExternalUrlAsync(CancellationToken ct = default);

    /// <summary>The category Javbuddy files its grabs under (env or Settings), or null when none is configured.</summary>
    Task<string?> GetCategoryAsync(CancellationToken ct = default);
    Task<ConnectionTestResult> TestConnectionAsync(CancellationToken ct = default);

    /// <summary>Adds a torrent. A failure is an <see cref="OperationResult.IsIntegrationFailure"/> when qBittorrent couldn't
    /// be asked or answered an error, and a plain refusal when it won't take this torrent (it has it already, or the file
    /// isn't a torrent).
    /// For magnet links only — qBittorrent resolves these itself via DHT/trackers, so
    /// handing it the URL is safe regardless of qBittorrent's network position.</summary>
    Task<OperationResult> AddMagnetAsync(string movieCode, string magnetUrl, CancellationToken ct = default);

    /// <summary>For .torrent files fetched from an indexer/Prowlarr download URL: the caller
    /// must download the file itself (from wherever it can reach that URL) and upload the raw
    /// bytes here, rather than passing the URL through for qBittorrent to fetch — that URL is
    /// often only reachable from this app's network position, not qBittorrent's (e.g. a
    /// Prowlarr instance bound to 127.0.0.1 when qBittorrent runs on a different host).</summary>
    Task<OperationResult> AddTorrentFileAsync(string movieCode, string fileName, byte[] torrentFileBytes, CancellationToken ct = default);

    /// <summary>Torrents in the configured category, or every torrent when no category is set.</summary>
    Task<QBittorrentTorrentsResult> GetTorrentsAsync(CancellationToken ct = default);

    /// <summary>Every torrent in qBittorrent, whatever the configured category.</summary>
    Task<QBittorrentTorrentsResult> GetAllTorrentsAsync(CancellationToken ct = default);

    /// <summary>The torrents with these hashes (case-insensitive), whatever their category. A hash qBittorrent
    /// doesn't know is simply missing from the result.</summary>
    Task<QBittorrentTorrentsResult> GetTorrentsByHashAsync(IReadOnlyCollection<string> hashes, CancellationToken ct = default);
    Task<QBittorrentDeleteResult> DeleteTorrentAsync(string hash, bool deleteFiles = false, CancellationToken ct = default);

    /// <summary>The torrent's files (GET /api/v2/torrents/files), each named relative to its save path and including
    /// the torrent's own folder. Empty while a magnet is still fetching its metadata.</summary>
    Task<QBittorrentFilesResult> GetTorrentFilesAsync(string hash, CancellationToken ct = default);

    /// <summary>The names of the files directly in a folder, given and read as qBittorrent sees it
    /// (GET /api/v2/app/getDirectoryContent). Without hidden files.</summary>
    Task<QBittorrentFolderResult> GetFolderFilesAsync(string folder, CancellationToken ct = default);
}

/// <summary>Reads qBittorrent settings from environment variables / appsettings ("QBittorrent:BaseUrl",
/// "QBittorrent:ExternalUrl", "QBittorrent:ApiKey", "QBittorrent:Category" — standard .NET env form
/// "QBittorrent__BaseUrl" etc.), each overriding its own Settings field (see <see cref="EnvFieldSet{TSettings}"/>).
/// Category is optional: the connection works without one.</summary>
public static class QBittorrentEnvConfig
{
    public static readonly EnvFieldSet<QBittorrentSettings> Fields = new EnvFieldSet<QBittorrentSettings>()
        .Text(nameof(QBittorrentSettings.BaseUrl), "QBittorrent:BaseUrl", s => s.BaseUrl, (s, v) => s.BaseUrl = v)
        .Text(nameof(QBittorrentSettings.ExternalUrl), "QBittorrent:ExternalUrl", s => s.ExternalUrl, (s, v) => s.ExternalUrl = v)
        .Text(nameof(QBittorrentSettings.ApiKey), "QBittorrent:ApiKey", s => s.ApiKey, (s, v) => s.ApiKey = v)
        .Text(nameof(QBittorrentSettings.Category), "QBittorrent:Category", s => s.Category, (s, v) => s.Category = v);

    public static bool HasRequiredFields(QBittorrentSettings settings) =>
        !string.IsNullOrWhiteSpace(settings.BaseUrl) && !string.IsNullOrWhiteSpace(settings.ApiKey);

    /// <summary>Whether any field is set by the environment.</summary>
    public static bool IsSet(IConfiguration configuration) => Fields.AnySet(configuration);
}

/// <summary>Talks to qBittorrent's WebUI API v2, authenticating every request with the WebUI API key
/// (<c>Authorization: Bearer</c>, qBittorrent 5.2.0 or later): no login call and no session cookie.
/// A key-authenticated request is exempt from qBittorrent's CSRF Referer check, and a wrong key doesn't
/// count towards its WebUI IP ban, so a rejected key is simply reported on every call.
/// Newly added torrents aren't returned with a hash, so grabs are correlated to a live torrent
/// later by tagging them with the movie's code (see QBittorrentSyncTask). If a Category is
/// configured, every torrent added here also gets tagged with it and GetTorrentsAsync is
/// scoped to it, so this app's downloads don't mix with unrelated torrents in the same
/// qBittorrent instance. GetAllTorrentsAsync and GetTorrentsByHashAsync ignore the category,
/// for Activity &gt; Torrents and for torrents taken over from it.</summary>
public sealed class QBittorrentClient(IHttpClientFactory httpClientFactory, IDbContextFactory<AppDbContext> dbFactory, IConfiguration configuration, ILogger<QBittorrentClient> logger) : ApiClientBase<QBittorrentSettings>(httpClientFactory, dbFactory, configuration, QBittorrentEnvConfig.Fields, QBittorrentEnvConfig.HasRequiredFields), IQBittorrentClient
{
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);

    public const string NotConfiguredMessage = "Set a base URL and API key first.";
    public const string ApiKeyRejectedMessage = "qBittorrent rejected the API key. Check the key; API keys need qBittorrent 5.2.0 or later.";

    public const string NotAddedMessage = "qBittorrent didn't add the torrent; it probably has it already.";

    protected override string ServiceName => "qBittorrent";
    protected override string HttpClientName => "QBittorrent";

    public async Task<string?> GetCategoryAsync(CancellationToken ct = default)
    {
        var category = (await GetSettingsAsync(ct))?.Category;
        return string.IsNullOrWhiteSpace(category) ? null : category.Trim();
    }

    public Task<ConnectionTestResult> TestConnectionAsync(CancellationToken ct = default) =>
        RunConnectionTestAsync(NotConfiguredMessage,
            async (settings, client, token) =>
            {
                using var request = BuildRequest(HttpMethod.Get, settings, "/api/v2/app/version");
                using var response = await client.SendAsync(request, token);
                if (IsRejected(response))
                {
                    return new ConnectionTestResult(false, ApiKeyRejectedMessage);
                }

                if (response.IsSuccessStatusCode)
                {
                    string? version = null;
                    try
                    {
                        var rawVersion = (await response.Content.ReadAsStringAsync(token)).Trim();
                        if (!string.IsNullOrWhiteSpace(rawVersion))
                        {
                            version = rawVersion;
                        }
                    }
                    catch
                    {
                        // Best-effort extraction; connection itself succeeded.
                    }

                    return new ConnectionTestResult(true, "Connected successfully.", version);
                }

                return new ConnectionTestResult(false, $"Server returned {(int)response.StatusCode}.");
            },
            message => new ConnectionTestResult(false, message),
            ct);

    public Task<OperationResult> AddMagnetAsync(string movieCode, string magnetUrl, CancellationToken ct = default) =>
        AddAsync(movieCode, settings =>
        {
            var fields = new Dictionary<string, string> { ["urls"] = magnetUrl, ["tags"] = movieCode };
            if (!string.IsNullOrWhiteSpace(settings.Category)) fields["category"] = settings.Category;
            return new FormUrlEncodedContent(fields);
        }, ct);

    public Task<OperationResult> AddTorrentFileAsync(string movieCode, string fileName, byte[] torrentFileBytes, CancellationToken ct = default) =>
        AddAsync(movieCode, settings =>
        {
            var content = new MultipartFormDataContent();
            var fileContent = new ByteArrayContent(torrentFileBytes);
            fileContent.Headers.ContentType = new MediaTypeHeaderValue("application/x-bittorrent");
            content.Add(fileContent, "torrents", UploadFileName(fileName));
            content.Add(new StringContent(movieCode), "tags");
            if (!string.IsNullOrWhiteSpace(settings.Category)) content.Add(new StringContent(settings.Category), "category");
            return content;
        }, ct);

    /// <summary>The name to upload a .torrent file under. It comes from the indexer or the release's title, and one that is
    /// blank or has a quote, a backslash or a control character in it makes building the form throw.</summary>
    private static string UploadFileName(string fileName)
    {
        const string extension = ".torrent";
        var name = fileName.EndsWith(extension, StringComparison.OrdinalIgnoreCase) ? fileName[..^extension.Length] : fileName;
        name = string.Concat(name.Select(c => char.IsControl(c) || c is '"' or '\\' ? '_' : c)).Trim();
        return (name.Length == 0 ? "release" : name) + extension;
    }

    /// <summary>Shared add flow: make sure the movie-code tag (and category, if
    /// configured) exist, then submit the caller-built content — either a magnet URL or an
    /// uploaded .torrent file, already including the tags/category fields — to
    /// /api/v2/torrents/add.</summary>
    private async Task<OperationResult> AddAsync(string movieCode, Func<QBittorrentSettings, HttpContent> buildAddContent, CancellationToken ct)
    {
        var settings = await GetSettingsAsync(ct);
        if (settings is null)
        {
            return OperationResult.IntegrationFailure("qBittorrent is not configured. Set a base URL and API key in Settings.");
        }

        return await ExecuteAsync(RequestTimeout, ct,
            async (client, token) =>
            {
                try
                {
                    return await SubmitAsync(client, settings, movieCode, buildAddContent, token);
                }
                catch (HttpRequestException ex)
                {
                    // The exception's own message names the host and port, and the API passes this one on.
                    logger.LogWarning(ex, "Could not reach qBittorrent to add a torrent for {MovieCode}", movieCode);
                    return OperationResult.IntegrationFailure("Could not reach qBittorrent.");
                }
            },
            OperationResult.IntegrationFailure);
    }

    private static async Task<OperationResult> SubmitAsync(HttpClient client, QBittorrentSettings settings, string movieCode, Func<QBittorrentSettings, HttpContent> buildAddContent, CancellationToken token)
    {
        // Idempotent — makes sure the movie-code tag exists before tagging the new torrent
        // with it, so QBittorrentSyncTask can later correlate this grab to a live torrent.
        using (var createTagsRequest = BuildRequest(HttpMethod.Post, settings, "/api/v2/torrents/createTags",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["tags"] = movieCode })))
        using (var createTagsResponse = await client.SendAsync(createTagsRequest, token))
        {
            // Otherwise best-effort — some qBittorrent versions auto-create tags on add anyway.
            if (IsRejected(createTagsResponse)) return OperationResult.IntegrationFailure(ApiKeyRejectedMessage);
        }

        var category = settings.Category;
        if (!string.IsNullOrWhiteSpace(category))
        {
            // Idempotent — qBittorrent errors if the category doesn't exist yet on add, and
            // answers 409 if it's already there.
            using var createCategoryRequest = BuildRequest(HttpMethod.Post, settings, "/api/v2/torrents/createCategory",
                new FormUrlEncodedContent(new Dictionary<string, string> { ["category"] = category }));
            using var createCategoryResponse = await client.SendAsync(createCategoryRequest, token);
            if (IsRejected(createCategoryResponse)) return OperationResult.IntegrationFailure(ApiKeyRejectedMessage);
        }

        using var addRequest = BuildRequest(HttpMethod.Post, settings, "/api/v2/torrents/add", buildAddContent(settings));
        using var addResponse = await client.SendAsync(addRequest, token);
        if (IsRejected(addResponse)) return OperationResult.IntegrationFailure(ApiKeyRejectedMessage);

        // 5.2.0 and later (the first with API keys) answer 409, without a reason, when they added nothing,
        // which for a single torrent nearly always means it is already there.
        if (addResponse.StatusCode == HttpStatusCode.Conflict) return new OperationResult(false, NotAddedMessage);

        var body = await addResponse.Content.ReadAsStringAsync(token);
        if (!addResponse.IsSuccessStatusCode)
        {
            var message = $"qBittorrent returned {(int)addResponse.StatusCode}: {body}";
            // 415: the uploaded file isn't a valid torrent, so the release is at fault.
            return addResponse.StatusCode == HttpStatusCode.UnsupportedMediaType
                ? new OperationResult(false, message)
                : OperationResult.IntegrationFailure(message);
        }

        // How a version before 5.2.0 says the same, with a 200. It doesn't know API keys, but lets Javbuddy in when
        // its authentication is bypassed for Javbuddy's address, and the grab would then count as sent.
        if (body.Trim() == "Fails.") return new OperationResult(false, NotAddedMessage);

        return new OperationResult(true, null);
    }

    public async Task<QBittorrentTorrentsResult> GetTorrentsAsync(CancellationToken ct = default)
    {
        var settings = await GetSettingsAsync(ct);
        if (settings is null) return QBittorrentTorrentsResult.WithoutSettings();

        // Scoped to our category (when one is configured) so torrents added outside this app don't
        // show up in the Queue/History pages or get touched by the sync. The parameter is left out
        // entirely without a category: an empty "category=" means "uncategorized" to qBittorrent.
        var query = string.IsNullOrWhiteSpace(settings.Category)
            ? null
            : $"category={Uri.EscapeDataString(settings.Category)}";
        return await QueryTorrentsAsync(settings, query, ct);
    }

    public async Task<QBittorrentTorrentsResult> GetAllTorrentsAsync(CancellationToken ct = default)
    {
        var settings = await GetSettingsAsync(ct);
        if (settings is null) return QBittorrentTorrentsResult.WithoutSettings();
        return await QueryTorrentsAsync(settings, null, ct);
    }

    public async Task<QBittorrentTorrentsResult> GetTorrentsByHashAsync(IReadOnlyCollection<string> hashes, CancellationToken ct = default)
    {
        if (hashes.Count == 0) return new QBittorrentTorrentsResult(true, []);

        var settings = await GetSettingsAsync(ct);
        if (settings is null) return QBittorrentTorrentsResult.WithoutSettings();

        // qBittorrent takes a "|"-separated list and matches it case-insensitively.
        return await QueryTorrentsAsync(settings, $"hashes={Uri.EscapeDataString(string.Join('|', hashes))}", ct);
    }

    private Task<QBittorrentTorrentsResult> QueryTorrentsAsync(QBittorrentSettings settings, string? query, CancellationToken ct) =>
        ExecuteAsync(RequestTimeout, ct,
            async (client, token) =>
            {
                var infoPath = query is null ? "/api/v2/torrents/info" : $"/api/v2/torrents/info?{query}";
                using var request = BuildRequest(HttpMethod.Get, settings, infoPath);
                using var response = await client.SendAsync(request, token);
                if (IsRejected(response)) return QBittorrentTorrentsResult.Failure(ApiKeyRejectedMessage);
                if (!response.IsSuccessStatusCode) return QBittorrentTorrentsResult.Failure($"qBittorrent returned {(int)response.StatusCode}.");

                var torrents = await response.Content.ReadFromJsonAsync<List<QBittorrentTorrentDto>>(cancellationToken: token);
                return new QBittorrentTorrentsResult(true, torrents ?? []);
            },
            QBittorrentTorrentsResult.Failure);

    public async Task<QBittorrentFilesResult> GetTorrentFilesAsync(string hash, CancellationToken ct = default)
    {
        var settings = await GetSettingsAsync(ct);
        if (settings is null) return QBittorrentFilesResult.Failure("qBittorrent is not configured.");

        return await ExecuteAsync(RequestTimeout, ct,
            async (client, token) =>
            {
                using var request = BuildRequest(HttpMethod.Get, settings, $"/api/v2/torrents/files?hash={Uri.EscapeDataString(hash)}");
                using var response = await client.SendAsync(request, token);
                if (IsRejected(response)) return QBittorrentFilesResult.Failure(ApiKeyRejectedMessage);
                if (response.StatusCode == HttpStatusCode.NotFound) return QBittorrentFilesResult.Failure("qBittorrent no longer has this torrent.");
                if (!response.IsSuccessStatusCode) return QBittorrentFilesResult.Failure($"qBittorrent returned {(int)response.StatusCode}.");

                var files = await response.Content.ReadFromJsonAsync<List<QBittorrentFileDto>>(cancellationToken: token);
                return new QBittorrentFilesResult(true, files ?? []);
            },
            QBittorrentFilesResult.Failure);
    }

    public async Task<QBittorrentFolderResult> GetFolderFilesAsync(string folder, CancellationToken ct = default)
    {
        var settings = await GetSettingsAsync(ct);
        if (settings is null) return QBittorrentFolderResult.Failure("qBittorrent is not configured.");

        return await ExecuteAsync(RequestTimeout, ct,
            async (client, token) =>
            {
                using var request = BuildRequest(HttpMethod.Get, settings, $"/api/v2/app/getDirectoryContent?mode=files&dirPath={Uri.EscapeDataString(folder)}");
                using var response = await client.SendAsync(request, token);
                if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    // qBittorrent says in its own language that the folder doesn't exist. The bare status text is a
                    // version that doesn't have this call (before 5.0), which says nothing about the folder.
                    var reason = (await response.Content.ReadAsStringAsync(token)).Trim();
                    if (reason is not ("" or "Not Found")) return new QBittorrentFolderResult(true, []);
                }

                // Not IsRejected: newer versions also answer 403 for a folder they may not read.
                if (!response.IsSuccessStatusCode) return QBittorrentFolderResult.Failure($"qBittorrent returned {(int)response.StatusCode}.");

                var paths = await response.Content.ReadFromJsonAsync<List<string>>(cancellationToken: token);
                return new QBittorrentFolderResult(true, (paths ?? []).Select(p => p[(p.LastIndexOf('/') + 1)..]).ToList());
            },
            QBittorrentFolderResult.Failure);
    }

    public async Task<QBittorrentDeleteResult> DeleteTorrentAsync(string hash, bool deleteFiles = false, CancellationToken ct = default)
    {
        var settings = await GetSettingsAsync(ct);
        if (settings is null) return new QBittorrentDeleteResult(false, "qBittorrent is not configured.");

        return await ExecuteAsync(RequestTimeout, ct,
            async (client, token) =>
            {
                using var request = BuildRequest(HttpMethod.Post, settings, "/api/v2/torrents/delete",
                    new FormUrlEncodedContent(new Dictionary<string, string>
                    {
                        ["hashes"] = hash,
                        ["deleteFiles"] = deleteFiles ? "true" : "false"
                    }));
                try
                {
                    using var response = await client.SendAsync(request, token);
                    if (IsRejected(response)) return new QBittorrentDeleteResult(false, ApiKeyRejectedMessage);
                    return response.IsSuccessStatusCode
                        ? new QBittorrentDeleteResult(true)
                        : new QBittorrentDeleteResult(false, $"qBittorrent answered {(int)response.StatusCode}.");
                }
                catch (HttpRequestException)
                {
                    // The exception's own message names the host and port.
                    return new QBittorrentDeleteResult(false, "Could not reach qBittorrent.", Unreachable: true);
                }
            },
            message => new QBittorrentDeleteResult(false, message, Unreachable: true));
    }

    private static HttpRequestMessage BuildRequest(HttpMethod method, QBittorrentSettings settings, string pathAndQuery, HttpContent? content = null)
    {
        var request = new HttpRequestMessage(method, CombineUrl(settings.BaseUrl!, pathAndQuery)) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.ApiKey!.Trim());
        return request;
    }

    /// <summary>qBittorrent answers 403 for a wrong API key, and 401 when it refuses the request before
    /// authenticating it (host header validation); a server older than 5.2.0 doesn't know API keys and answers 403 too.</summary>
    private static bool IsRejected(HttpResponseMessage response) =>
        response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden;
}

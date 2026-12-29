using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Common;
using Javbuddy.Services.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Javinizer;

/// <summary>Why a scrape gave no metadata.</summary>
public enum JavinizerScrapeFailure
{
    /// <summary>javinizer-go couldn't be reached, answered an error or timed out: this says nothing about the code. Also
    /// what a failure counts as when nothing says otherwise, so an outage never passes for an unknown release.</summary>
    Failed,

    /// <summary>javinizer-go answered 404: it found no such release. Not proof that there is none: it answers the same
    /// when its sources blocked or rate-limited it, or are turned off. Only sources that were all unreachable can give a
    /// 504 instead, and not in 1.7.0.</summary>
    NotFound,

    /// <summary>javinizer-go has no base URL and token, so it wasn't asked.</summary>
    NotConfigured,
}

/// <summary><paramref name="Failure"/> only means something when <paramref name="Success"/> is false.</summary>
public sealed record JavinizerScrapeResult(bool Success, MovieViewDto? Movie, string? ErrorMessage, JavinizerScrapeFailure Failure = JavinizerScrapeFailure.Failed);

public sealed record JavinizerScanResult(bool Success, ScanResponseDto? Data, string? ErrorMessage);
public sealed record JavinizerBrowseResult(bool Success, BrowseResponseDto? Data, string? ErrorMessage);
public sealed record JavinizerBatchScrapeResult(bool Success, BatchScrapeResponseDto? Data, string? ErrorMessage);
/// <summary><paramref name="NotFound"/>: javinizer-go answered, but no longer has the job (deleted or pruned).
/// <paramref name="Unreachable"/>: the failure isn't about this job, so asking for another one would fail too: no usable
/// answer, a proxy's error, or a rejected token.</summary>
public sealed record JavinizerBatchJobResult(bool Success, BatchJobResponseDto? Data, string? ErrorMessage, bool NotFound = false, bool Unreachable = false);
public sealed record JavinizerJobOperationsResult(bool Success, JobOperationsResponseDto? Data, string? ErrorMessage);
public sealed record JavinizerOrganizePreviewResult(bool Success, OrganizePreviewResponseDto? Data, string? ErrorMessage);
public sealed record JavinizerSourcesResult(bool Success, List<ScraperSourceResultDto>? Results, string? ErrorMessage);
public sealed record JavinizerFieldOverrideResult(bool Success, FieldOverrideResponseDto? Data, string? ErrorMessage);
public sealed record JavinizerScrapersResult(bool Success, List<ScraperInfoDto>? Scrapers, string? ErrorMessage);
public sealed record JavinizerActressConflictsResult(bool Success, List<ActressConflictDto>? Conflicts, string? ErrorMessage);
public sealed record JavinizerActressSearchResult(bool Success, List<ActressViewDto>? Actresses, string? ErrorMessage);
public sealed record JavinizerPosterCropResult(bool Success, PosterCropResponseDto? Data, string? ErrorMessage);
public sealed record JavinizerSecurityConfigResult(bool Success, JavinizerSecurityConfigDto? Security, string? ErrorMessage);
/// <summary><paramref name="Status"/>: what javinizer-go answered; null when it didn't.</summary>
public sealed record JavinizerProfileResult(bool Success, JavinizerProfileDto? Profile, string? ErrorMessage, HttpStatusCode? Status = null);
public sealed record JavinizerBytesResult(bool Success, byte[]? Bytes, string? ContentType, string? ErrorMessage, bool NotFound = false);

/// <summary>A named organize destination offered to the user in TorrentSort's Destination step,
/// e.g. Name "jav", Path "/media/jav" (as javinizer-go sees it).</summary>
public sealed record DestinationAlias(string Name, string Path);

/// <summary>Reads javinizer-go connection settings from environment variables / appsettings
/// ("Javinizer:BaseUrl", "Javinizer:ExternalUrl", "Javinizer:ApiKey", "Javinizer:DestinationAliases" — standard .NET env
/// form "Javinizer__BaseUrl", "Javinizer__DestinationAliases__0__Name" etc.). Each connection variable overrides its own
/// Settings field (see <see cref="EnvFieldSet{TSettings}"/>). "Javinizer:ApiToken" is the deprecated name of
/// "Javinizer:ApiKey", still read when the new one is unset.</summary>
public static class JavinizerEnvConfig
{
    public static readonly EnvFieldSet<JavinizerSettings> Fields = new EnvFieldSet<JavinizerSettings>()
        .Text(nameof(JavinizerSettings.BaseUrl), "Javinizer:BaseUrl", s => s.BaseUrl, (s, v) => s.BaseUrl = v)
        .Text(nameof(JavinizerSettings.ExternalUrl), "Javinizer:ExternalUrl", s => s.ExternalUrl, (s, v) => s.ExternalUrl = v)
        .Text(nameof(JavinizerSettings.ApiToken), "Javinizer:ApiKey", s => s.ApiToken, (s, v) => s.ApiToken = v, deprecatedKey: "Javinizer:ApiToken");

    /// <summary>Whether a base URL and API key are both usable.</summary>
    public static bool HasRequiredFields(JavinizerSettings settings) =>
        !string.IsNullOrWhiteSpace(settings.BaseUrl) && !string.IsNullOrWhiteSpace(settings.ApiToken);

    public static List<DestinationAlias> GetDestinationAliases(IConfiguration configuration) =>
        configuration.GetSection("Javinizer:DestinationAliases").Get<List<DestinationAlias>>()?
            .Where(a => !string.IsNullOrWhiteSpace(a.Name) && !string.IsNullOrWhiteSpace(a.Path))
            .ToList()
        ?? [];

    /// <summary>Whether any connection field is set by the environment.</summary>
    public static bool IsSet(IConfiguration configuration) => Fields.AnySet(configuration);
}

public interface IJavinizerClient
{
    Task<string?> GetBaseUrlAsync(CancellationToken ct = default);
    Task<string?> GetExternalUrlAsync(CancellationToken ct = default);
    Task<JavinizerScrapeResult> ScrapeAsync(string code, CancellationToken ct = default);
    Task<ConnectionTestResult> TestConnectionAsync(CancellationToken ct = default);

    Task<JavinizerScanResult> ScanAsync(string path, bool recursive, CancellationToken ct = default);
    /// <summary>Lists one folder. Like a scan, only inside javinizer-go's allowed directories.</summary>
    Task<JavinizerBrowseResult> BrowseAsync(string path, CancellationToken ct = default);
    Task<JavinizerBatchScrapeResult> BatchScrapeAsync(BatchScrapeRequestDto request, CancellationToken ct = default);
    Task<JavinizerBatchJobResult> GetBatchJobAsync(string jobId, bool includeData, CancellationToken ct = default);
    /// <summary>What a job did to each file, and whether that was reverted since. The batch endpoint doesn't tell: it
    /// leaves <c>reverted_count</c> at 0, and a job of which only some movies were reverted stays "organized".</summary>
    Task<JavinizerJobOperationsResult> GetJobOperationsAsync(string jobId, CancellationToken ct = default);
    Task<JavinizerOrganizePreviewResult> PreviewOrganizeAsync(string jobId, string resultId, OrganizePreviewRequestDto request, CancellationToken ct = default);
    Task<OperationResult> OrganizeAsync(string jobId, OrganizePreviewRequestDto request, CancellationToken ct = default);
    Task<OperationResult> RescrapeAsync(string jobId, string resultId, BatchRescrapeRequestDto request, CancellationToken ct = default);
    Task<OperationResult> ExcludeResultAsync(string jobId, string resultId, CancellationToken ct = default);
    Task<OperationResult> UpdateResultAsync(string jobId, string resultId, MovieViewDto movie, CancellationToken ct = default, IReadOnlyDictionary<string, ulong>? expectedResultRevisions = null);
    Task<OperationResult> SetPosterFromUrlAsync(string jobId, string resultId, string url, CancellationToken ct = default);
    Task<JavinizerSourcesResult> GetResultSourcesAsync(string jobId, string resultId, CancellationToken ct = default);
    Task<JavinizerFieldOverrideResult> OverrideFieldAsync(string jobId, string resultId, string field, string source, CancellationToken ct = default);
    Task<JavinizerScrapersResult> GetScrapersAsync(CancellationToken ct = default);

    /// <summary>The open conflicts between a movie's scraped cast and javinizer-go's actress database.
    /// <paramref name="contentId"/> is <see cref="MovieViewDto.Code"/>.</summary>
    Task<JavinizerActressConflictsResult> GetActressConflictsAsync(string contentId, CancellationToken ct = default);

    /// <summary><paramref name="resolution"/> is a <see cref="JavinizerConflictResolution"/>; reassigning needs a target.</summary>
    Task<OperationResult> ResolveActressConflictAsync(long conflictId, string resolution, int? targetActressId = null, CancellationToken ct = default);
    Task<JavinizerActressSearchResult> SearchActressesAsync(string query, CancellationToken ct = default);
    /// <summary>A job's temp poster: <c>{movieId}-full.jpg</c> (the uncropped source) when
    /// <paramref name="fullSize"/>, else the cropped <c>{movieId}.jpg</c>.</summary>
    Task<JavinizerBytesResult> GetTempPosterAsync(string jobId, string movieId, bool fullSize, CancellationToken ct = default);
    Task<JavinizerPosterCropResult> CropPosterAsync(string jobId, string resultId, PosterCropRequestDto request, CancellationToken ct = default);
    /// <summary>The <c>api.security</c> block of javinizer-go's running config (<c>GET /api/v1/config</c>).</summary>
    Task<JavinizerSecurityConfigResult> GetSecurityConfigAsync(CancellationToken ct = default);
    /// <summary>Replaces javinizer-go's allowed/denied directories and UNC settings
    /// (<c>PUT /api/v1/config/security</c>, which hot-reloads) and returns what it persisted.</summary>
    Task<JavinizerSecurityConfigResult> UpdateSecurityConfigAsync(JavinizerSecurityConfigDto security, CancellationToken ct = default);
    /// <summary>A profile by its id or slug; status 404 when there is none.</summary>
    Task<JavinizerProfileResult> GetProfileAsync(string idOrSlug, CancellationToken ct = default);
    /// <summary>Creates a profile; status 409 when its slug is taken.</summary>
    Task<JavinizerProfileResult> CreateProfileAsync(JavinizerProfileDto profile, CancellationToken ct = default);
    /// <summary>Replaces the whole profile with this <see cref="JavinizerProfileDto.Id"/>.</summary>
    Task<JavinizerProfileResult> UpdateProfileAsync(JavinizerProfileDto profile, CancellationToken ct = default);
    /// <summary>Moves a job that isn't running or organized to another profile (id or slug). Its metadata edits and poster
    /// crops stay.</summary>
    Task<OperationResult> SetJobProfileAsync(string jobId, string idOrSlug, CancellationToken ct = default);
}

public sealed class JavinizerClient(IHttpClientFactory httpClientFactory, IDbContextFactory<AppDbContext> dbFactory, IConfiguration configuration)
    : ApiClientBase<JavinizerSettings>(httpClientFactory, dbFactory, configuration, JavinizerEnvConfig.Fields, JavinizerEnvConfig.HasRequiredFields), IJavinizerClient
{
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(60);

    protected override string ServiceName => "javinizer-go";

    public async Task<JavinizerScrapeResult> ScrapeAsync(string code, CancellationToken ct = default)
    {
        var settings = await GetSettingsAsync(ct);
        if (settings is null)
        {
            return new JavinizerScrapeResult(false, null, "javinizer-go is not configured. Set a base URL and API token in Settings.", JavinizerScrapeFailure.NotConfigured);
        }

        return await ExecuteAsync(RequestTimeout, ct,
            async (client, token) =>
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, CombineUrl(settings.BaseUrl!, "/api/v1/scrape"))
                {
                    Content = JsonContent.Create(new ScrapeRequestDto { Id = code })
                };
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.ApiToken);

                using var response = await client.SendAsync(request, token);

                if (!response.IsSuccessStatusCode)
                {
                    // Only the scrape route's own 404 is about the code. One without an error message comes from
                    // something else (a reverse proxy whose backend is down); one with a path is javinizer-go's answer
                    // to an address it doesn't have (a base URL ending in /api/v1).
                    ErrorResponseDto? error = null;
                    var errorMessage = await ReadJsonErrorAsync<ErrorResponseDto>(response, e => (error = e).Describe(), token);
                    var failure = response.StatusCode == HttpStatusCode.NotFound && error is { Path: null } && error.Describe() is not null
                        ? JavinizerScrapeFailure.NotFound
                        : JavinizerScrapeFailure.Failed;
                    return new JavinizerScrapeResult(false, null, $"javinizer-go returned {(int)response.StatusCode}: {errorMessage}", failure);
                }

                var body = await response.Content.ReadFromJsonAsync<ScrapeResponseDto>(cancellationToken: token);
                if (body?.Movie is null)
                {
                    return new JavinizerScrapeResult(false, null, "javinizer-go returned no metadata for this code.");
                }

                return new JavinizerScrapeResult(true, body.Movie, null);
            },
            message => new JavinizerScrapeResult(false, null, message));
    }

    public Task<ConnectionTestResult> TestConnectionAsync(CancellationToken ct = default) =>
        RunConnectionTestAsync("Set a base URL and API token first.",
            async (settings, client, token) =>
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, CombineUrl(settings.BaseUrl!, "/api/v1/version"));
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.ApiToken);

                using var response = await client.SendAsync(request, token);
                if (response.IsSuccessStatusCode)
                {
                    string? version = null;
                    var status = await ReadJsonLenientAsync<JavinizerVersionResponseDto>(response, token);
                    version = status?.EffectiveVersion;

                    return new ConnectionTestResult(true, "Connected successfully.", version);
                }

                if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
                {
                    // Fallback to /api/v1/config for older instances or mocks without /api/v1/version
                    using var fallbackRequest = new HttpRequestMessage(HttpMethod.Get, CombineUrl(settings.BaseUrl!, "/api/v1/config"));
                    fallbackRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.ApiToken);

                    using var fallbackResponse = await client.SendAsync(fallbackRequest, token);
                    if (fallbackResponse.IsSuccessStatusCode)
                    {
                        return new ConnectionTestResult(true, "Connected successfully.");
                    }
                }

                if (response.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
                {
                    return new ConnectionTestResult(false, "Reached the server, but the API token was rejected.");
                }

                var errorMessage = await ReadErrorAsync(response, token);
                return new ConnectionTestResult(false, $"Server returned {(int)response.StatusCode}: {errorMessage}");
            },
            message => new ConnectionTestResult(false, message),
            ct);

    public async Task<JavinizerScanResult> ScanAsync(string path, bool recursive, CancellationToken ct = default)
    {
        var (success, body, error) = await SendAsync<ScanResponseDto>(
            HttpMethod.Post, "/api/v1/scan", new ScanRequestDto { Path = path, Recursive = recursive }, ct);
        return new JavinizerScanResult(success, body, error);
    }

    public async Task<JavinizerBrowseResult> BrowseAsync(string path, CancellationToken ct = default)
    {
        var (success, body, error) = await SendAsync<BrowseResponseDto>(
            HttpMethod.Post, "/api/v1/browse", new BrowseRequestDto { Path = path }, ct);
        return new JavinizerBrowseResult(success, body, error);
    }

    public async Task<JavinizerBatchScrapeResult> BatchScrapeAsync(BatchScrapeRequestDto request, CancellationToken ct = default)
    {
        var (success, body, error) = await SendAsync<BatchScrapeResponseDto>(HttpMethod.Post, "/api/v1/batch/scrape", request, ct);
        return new JavinizerBatchScrapeResult(success, body, error);
    }

    public async Task<JavinizerBatchJobResult> GetBatchJobAsync(string jobId, bool includeData, CancellationToken ct = default)
    {
        var path = $"/api/v1/batch/{Uri.EscapeDataString(jobId)}" + (includeData ? "?include_data=true" : "");
        var (success, body, error, status) = await SendWithStatusAsync<BatchJobResponseDto>(HttpMethod.Get, path, null, ct);
        // About a job itself, javinizer-go only answers 404 or 500 here.
        var unreachable = !success && status is null or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests
            or HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout;
        return new JavinizerBatchJobResult(success, body, error, status == HttpStatusCode.NotFound, unreachable);
    }

    public async Task<JavinizerJobOperationsResult> GetJobOperationsAsync(string jobId, CancellationToken ct = default)
    {
        var path = $"/api/v1/jobs/{Uri.EscapeDataString(jobId)}/operations";
        var (success, body, error) = await SendAsync<JobOperationsResponseDto>(HttpMethod.Get, path, null, ct);
        return new JavinizerJobOperationsResult(success, body, error);
    }

    public async Task<JavinizerOrganizePreviewResult> PreviewOrganizeAsync(string jobId, string resultId, OrganizePreviewRequestDto request, CancellationToken ct = default)
    {
        var path = $"/api/v1/batch/{Uri.EscapeDataString(jobId)}/results/{Uri.EscapeDataString(resultId)}/preview";
        var (success, body, error) = await SendAsync<OrganizePreviewResponseDto>(HttpMethod.Post, path, request, ct);
        return new JavinizerOrganizePreviewResult(success, body, error);
    }

    public async Task<OperationResult> OrganizeAsync(string jobId, OrganizePreviewRequestDto request, CancellationToken ct = default)
    {
        var path = $"/api/v1/batch/{Uri.EscapeDataString(jobId)}/organize";
        var (success, _, error) = await SendAsync<JsonElement>(HttpMethod.Post, path, request, ct);
        return new OperationResult(success, error);
    }

    public async Task<OperationResult> RescrapeAsync(string jobId, string resultId, BatchRescrapeRequestDto request, CancellationToken ct = default)
    {
        var path = $"/api/v1/batch/{Uri.EscapeDataString(jobId)}/results/{Uri.EscapeDataString(resultId)}/rescrape";
        var (success, _, error) = await SendAsync<JsonElement>(HttpMethod.Post, path, request, ct);
        return new OperationResult(success, error);
    }

    public async Task<OperationResult> ExcludeResultAsync(string jobId, string resultId, CancellationToken ct = default)
    {
        var path = $"/api/v1/batch/{Uri.EscapeDataString(jobId)}/results/{Uri.EscapeDataString(resultId)}/exclude";
        var (success, _, error) = await SendAsync<JsonElement>(HttpMethod.Post, path, null, ct);
        return new OperationResult(success, error);
    }

    public async Task<OperationResult> UpdateResultAsync(string jobId, string resultId, MovieViewDto movie, CancellationToken ct = default, IReadOnlyDictionary<string, ulong>? expectedResultRevisions = null)
    {
        var path = $"/api/v1/batch/{Uri.EscapeDataString(jobId)}/results/{Uri.EscapeDataString(resultId)}";
        var request = new UpdateMovieRequestDto { Movie = movie, ExpectedResultRevisions = expectedResultRevisions };
        var (success, _, error) = await SendAsync<JsonElement>(HttpMethod.Patch, path, request, ct);
        return new OperationResult(success, error);
    }

    public async Task<OperationResult> SetPosterFromUrlAsync(string jobId, string resultId, string url, CancellationToken ct = default)
    {
        var path = $"/api/v1/batch/{Uri.EscapeDataString(jobId)}/results/{Uri.EscapeDataString(resultId)}/poster-from-url";
        var request = new PosterFromUrlRequestDto { Url = url };
        var (success, _, error) = await SendAsync<JsonElement>(HttpMethod.Post, path, request, ct);
        return new OperationResult(success, error);
    }

    public async Task<JavinizerSourcesResult> GetResultSourcesAsync(string jobId, string resultId, CancellationToken ct = default)
    {
        var path = $"/api/v1/batch/{Uri.EscapeDataString(jobId)}/results/{Uri.EscapeDataString(resultId)}/sources";
        var (success, body, error) = await SendAsync<SourceResultsResponseDto>(HttpMethod.Get, path, null, ct);
        return new JavinizerSourcesResult(success, success ? body?.Results ?? [] : null, error);
    }

    public async Task<JavinizerFieldOverrideResult> OverrideFieldAsync(string jobId, string resultId, string field, string source, CancellationToken ct = default)
    {
        var path = $"/api/v1/batch/{Uri.EscapeDataString(jobId)}/results/{Uri.EscapeDataString(resultId)}/field-override";
        var request = new FieldOverrideRequestDto { Field = field, Source = source };
        var (success, body, error) = await SendAsync<FieldOverrideResponseDto>(HttpMethod.Post, path, request, ct);
        return new JavinizerFieldOverrideResult(success, body, error);
    }

    public async Task<JavinizerScrapersResult> GetScrapersAsync(CancellationToken ct = default)
    {
        var (success, body, error) = await SendAsync<AvailableScrapersResponseDto>(HttpMethod.Get, "/api/v1/scrapers", null, ct);
        return new JavinizerScrapersResult(success, success ? body?.Scrapers ?? [] : null, error);
    }

    public async Task<JavinizerActressConflictsResult> GetActressConflictsAsync(string contentId, CancellationToken ct = default)
    {
        var path = $"/api/v1/actresses/collisions?movie_id={Uri.EscapeDataString(contentId)}";
        var (success, body, error) = await SendAsync<ActressConflictListDto>(HttpMethod.Get, path, null, ct);
        return new JavinizerActressConflictsResult(success, success ? body?.Conflicts ?? [] : null, error);
    }

    public async Task<OperationResult> ResolveActressConflictAsync(long conflictId, string resolution, int? targetActressId = null, CancellationToken ct = default)
    {
        var path = FormattableString.Invariant($"/api/v1/actresses/collisions/{conflictId}/resolve");
        var request = new ResolveActressConflictRequestDto { Resolution = resolution, TargetActressId = targetActressId };
        var (success, _, error) = await SendAsync<JsonElement>(HttpMethod.Post, path, request, ct);
        return new OperationResult(success, error);
    }

    public async Task<JavinizerActressSearchResult> SearchActressesAsync(string query, CancellationToken ct = default)
    {
        var path = $"/api/v1/actresses/search?q={Uri.EscapeDataString(query)}";
        var (success, body, error) = await SendAsync<List<ActressViewDto>>(HttpMethod.Get, path, null, ct);
        return new JavinizerActressSearchResult(success, success ? body ?? [] : null, error);
    }

    /// <summary>The full-size poster source javinizer-go measures manual crops against (its own
    /// review UI loads the same file). The temp route needs the API token, so the bytes come
    /// through Javbuddy rather than straight to the browser.</summary>
    public async Task<JavinizerBytesResult> GetTempPosterAsync(string jobId, string movieId, bool fullSize, CancellationToken ct = default)
    {
        var settings = await GetSettingsAsync(ct);
        if (settings is null)
        {
            return new JavinizerBytesResult(false, null, null, "javinizer-go is not configured. Set a base URL and API token in Settings.");
        }

        var path = $"/api/v1/temp/posters/{Uri.EscapeDataString(jobId)}/{Uri.EscapeDataString(movieId)}{(fullSize ? "-full" : "")}.jpg";
        return await ExecuteAsync(RequestTimeout, ct,
            async (client, token) =>
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, CombineUrl(settings.BaseUrl!, path));
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.ApiToken);
                // Headers only, so the body is streamed through the size cap instead of buffered whole first.
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
                if (!response.IsSuccessStatusCode)
                {
                    var errorMessage = await ReadErrorAsync(response, token);
                    return new JavinizerBytesResult(false, null, null, $"javinizer-go returned {(int)response.StatusCode}: {errorMessage}", response.StatusCode == HttpStatusCode.NotFound);
                }

                var bytes = await BoundedHttpContent.ReadBytesAsync(response.Content, BoundedHttpContent.MaxImageBytes, token);
                return new JavinizerBytesResult(true, bytes, response.Content.Headers.ContentType?.MediaType ?? "image/jpeg", null);
            },
            message => new JavinizerBytesResult(false, null, null, message));
    }

    public async Task<JavinizerPosterCropResult> CropPosterAsync(string jobId, string resultId, PosterCropRequestDto request, CancellationToken ct = default)
    {
        var path = $"/api/v1/batch/{Uri.EscapeDataString(jobId)}/results/{Uri.EscapeDataString(resultId)}/poster-crop";
        var (success, body, error) = await SendAsync<PosterCropResponseDto>(HttpMethod.Post, path, request, ct);
        return new JavinizerPosterCropResult(success, body, error);
    }

    public async Task<JavinizerSecurityConfigResult> GetSecurityConfigAsync(CancellationToken ct = default)
    {
        var (success, body, error) = await SendAsync<JavinizerConfigDto>(HttpMethod.Get, "/api/v1/config", null, ct);
        if (success && body?.Api?.Security is null)
        {
            return new JavinizerSecurityConfigResult(false, null, "javinizer-go's config has no api.security block.");
        }
        return new JavinizerSecurityConfigResult(success, body?.Api?.Security?.WithoutNulls(), error);
    }

    public async Task<JavinizerSecurityConfigResult> UpdateSecurityConfigAsync(JavinizerSecurityConfigDto security, CancellationToken ct = default)
    {
        var (success, body, error) = await SendAsync<JavinizerSecurityResponseDto>(HttpMethod.Put, "/api/v1/config/security", security, ct);
        return new JavinizerSecurityConfigResult(success, body?.Security?.WithoutNulls(), error);
    }

    public Task<JavinizerProfileResult> GetProfileAsync(string idOrSlug, CancellationToken ct = default) =>
        SendProfileAsync(HttpMethod.Get, $"/api/v1/profiles/{Uri.EscapeDataString(idOrSlug)}", null, ct);

    public Task<JavinizerProfileResult> CreateProfileAsync(JavinizerProfileDto profile, CancellationToken ct = default) =>
        SendProfileAsync(HttpMethod.Post, "/api/v1/profiles", profile, ct);

    // Unlike GET, PUT only finds a profile by its id, not by its slug.
    public Task<JavinizerProfileResult> UpdateProfileAsync(JavinizerProfileDto profile, CancellationToken ct = default) =>
        SendProfileAsync(HttpMethod.Put, $"/api/v1/profiles/{Uri.EscapeDataString(profile.Id ?? "")}", profile, ct);

    private async Task<JavinizerProfileResult> SendProfileAsync(HttpMethod method, string path, JavinizerProfileDto? profile, CancellationToken ct)
    {
        var (success, body, error, status) = await SendWithStatusAsync<JavinizerProfileDto>(method, path, profile, ct);
        return new JavinizerProfileResult(success, body, error, status);
    }

    public async Task<OperationResult> SetJobProfileAsync(string jobId, string idOrSlug, CancellationToken ct = default)
    {
        var path = $"/api/v1/batch/{Uri.EscapeDataString(jobId)}/profile";
        var (success, _, error) = await SendAsync<JsonElement>(HttpMethod.Patch, path, new UpdateJobProfileRequestDto { ProfileId = idOrSlug }, ct);
        return new OperationResult(success, error);
    }

    /// <summary>Shared plumbing for the batch-job endpoints above: settings lookup, Bearer auth,
    /// and the existing ReadErrorAsync error path — the same pattern ScrapeAsync/TestConnectionAsync
    /// use, factored out because every batch-job call shares it.</summary>
    private async Task<(bool Success, T? Body, string? ErrorMessage)> SendAsync<T>(HttpMethod method, string path, object? requestBody, CancellationToken ct)
    {
        var (success, body, error, _) = await SendWithStatusAsync<T>(method, path, requestBody, ct);
        return (success, body, error);
    }

    /// <summary><see cref="SendAsync"/>, plus the response's status code; null when there was no response.</summary>
    private async Task<(bool Success, T? Body, string? ErrorMessage, HttpStatusCode? Status)> SendWithStatusAsync<T>(HttpMethod method, string path, object? requestBody, CancellationToken ct)
    {
        var settings = await GetSettingsAsync(ct);
        if (settings is null)
        {
            return (false, default, "javinizer-go is not configured. Set a base URL and API token in Settings.", null);
        }

        return await ExecuteAsync<(bool Success, T? Body, string? ErrorMessage, HttpStatusCode? Status)>(RequestTimeout, ct,
            async (client, token) =>
            {
                using var request = new HttpRequestMessage(method, CombineUrl(settings.BaseUrl!, path));
                if (requestBody is not null)
                {
                    request.Content = JsonContent.Create(requestBody);
                }
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.ApiToken);

                using var response = await client.SendAsync(request, token);

                if (!response.IsSuccessStatusCode)
                {
                    var errorMessage = await ReadErrorAsync(response, token);
                    return (false, default(T), $"javinizer-go returned {(int)response.StatusCode}: {errorMessage}", response.StatusCode);
                }

                var body = await response.Content.ReadFromJsonAsync<T>(cancellationToken: token);
                return (true, body, (string?)null, response.StatusCode);
            },
            message => (false, default(T), message, null));
    }

    private static Task<string> ReadErrorAsync(HttpResponseMessage response, CancellationToken ct) =>
        ReadJsonErrorAsync<ErrorResponseDto>(response, e => e.Describe(), ct);
}

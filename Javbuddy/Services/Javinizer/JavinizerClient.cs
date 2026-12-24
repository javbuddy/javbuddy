using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Common;
using Javbuddy.Services.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Javinizer;

public record JavinizerScrapeResult(bool Success, MovieViewDto? Movie, string? ErrorMessage);
public record JavinizerTestResult(bool Success, string Message, string? Version = null);

public record JavinizerScanResult(bool Success, ScanResponseDto? Data, string? ErrorMessage);
public record JavinizerBatchScrapeResult(bool Success, BatchScrapeResponseDto? Data, string? ErrorMessage);
/// <summary><paramref name="NotFound"/>: javinizer-go answered, but no longer has the job (deleted or pruned).</summary>
public record JavinizerBatchJobResult(bool Success, BatchJobResponseDto? Data, string? ErrorMessage, bool NotFound = false);
public record JavinizerJobOperationsResult(bool Success, JobOperationsResponseDto? Data, string? ErrorMessage);
public record JavinizerOrganizePreviewResult(bool Success, OrganizePreviewResponseDto? Data, string? ErrorMessage);
public record JavinizerExcludeResult(bool Success, string? ErrorMessage);
public record JavinizerUpdateResult(bool Success, string? ErrorMessage);
public record JavinizerPosterFromUrlResult(bool Success, string? ErrorMessage);
public record JavinizerSourcesResult(bool Success, List<ScraperSourceResultDto>? Results, string? ErrorMessage);
public record JavinizerFieldOverrideResult(bool Success, FieldOverrideResponseDto? Data, string? ErrorMessage);
public record JavinizerScrapersResult(bool Success, List<ScraperInfoDto>? Scrapers, string? ErrorMessage);
public record JavinizerPosterCropResult(bool Success, PosterCropResponseDto? Data, string? ErrorMessage);
public record JavinizerSecurityConfigResult(bool Success, JavinizerSecurityConfigDto? Security, string? ErrorMessage);
/// <summary><paramref name="Status"/>: what javinizer-go answered; null when it didn't.</summary>
public record JavinizerProfileResult(bool Success, JavinizerProfileDto? Profile, string? ErrorMessage, HttpStatusCode? Status = null);
public record JavinizerBytesResult(bool Success, byte[]? Bytes, string? ContentType, string? ErrorMessage, bool NotFound = false);

/// <summary>A named organize destination offered to the user in TorrentSort's Destination step,
/// e.g. Name "jav", Path "/media/jav" (as javinizer-go sees it).</summary>
public record DestinationAlias(string Name, string Path);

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
    Task<JavinizerTestResult> TestConnectionAsync(CancellationToken ct = default);

    Task<JavinizerScanResult> ScanAsync(string path, bool recursive, CancellationToken ct = default);
    Task<JavinizerBatchScrapeResult> BatchScrapeAsync(BatchScrapeRequestDto request, CancellationToken ct = default);
    Task<JavinizerBatchJobResult> GetBatchJobAsync(string jobId, bool includeData, CancellationToken ct = default);
    /// <summary>What a job did to each file, and whether that was reverted since. The batch endpoint doesn't tell: it
    /// leaves <c>reverted_count</c> at 0, and a job of which only some movies were reverted stays "organized".</summary>
    Task<JavinizerJobOperationsResult> GetJobOperationsAsync(string jobId, CancellationToken ct = default);
    Task<JavinizerOrganizePreviewResult> PreviewOrganizeAsync(string jobId, string resultId, OrganizePreviewRequestDto request, CancellationToken ct = default);
    Task<OperationResult> OrganizeAsync(string jobId, OrganizePreviewRequestDto request, CancellationToken ct = default);
    Task<OperationResult> RescrapeAsync(string jobId, string resultId, BatchRescrapeRequestDto request, CancellationToken ct = default);
    Task<JavinizerExcludeResult> ExcludeResultAsync(string jobId, string resultId, CancellationToken ct = default);
    Task<JavinizerUpdateResult> UpdateResultAsync(string jobId, string resultId, MovieViewDto movie, CancellationToken ct = default, IReadOnlyDictionary<string, ulong>? expectedResultRevisions = null);
    Task<JavinizerPosterFromUrlResult> SetPosterFromUrlAsync(string jobId, string resultId, string url, CancellationToken ct = default);
    Task<JavinizerSourcesResult> GetResultSourcesAsync(string jobId, string resultId, CancellationToken ct = default);
    Task<JavinizerFieldOverrideResult> OverrideFieldAsync(string jobId, string resultId, string field, string source, CancellationToken ct = default);
    Task<JavinizerScrapersResult> GetScrapersAsync(CancellationToken ct = default);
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

public class JavinizerClient(IHttpClientFactory httpClientFactory, IDbContextFactory<AppDbContext> dbFactory, IConfiguration configuration)
    : ApiClientBase<JavinizerSettings>(httpClientFactory, dbFactory, configuration), IJavinizerClient
{
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(60);

    private readonly EffectiveSettingsResolver<JavinizerSettings> settingsResolver = new(
        dbFactory,
        configuration,
        JavinizerEnvConfig.Fields,
        (db, ct) => db.JavinizerSettings.ReadSingleRowAsync(ct),
        JavinizerEnvConfig.HasRequiredFields);

    protected override string ServiceName => "javinizer-go";

    protected override Task<JavinizerSettings?> GetSettingsAsync(CancellationToken ct) => settingsResolver.ResolveAsync(ct);

    public async Task<JavinizerScrapeResult> ScrapeAsync(string code, CancellationToken ct = default)
    {
        var settings = await GetSettingsAsync(ct);
        if (settings is null)
        {
            return new JavinizerScrapeResult(false, null, "javinizer-go is not configured. Set a base URL and API token in Settings.");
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
                    var errorMessage = await ReadErrorAsync(response, token);
                    return new JavinizerScrapeResult(false, null, $"javinizer-go returned {(int)response.StatusCode}: {errorMessage}");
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

    public async Task<JavinizerTestResult> TestConnectionAsync(CancellationToken ct = default)
    {
        var settings = await GetSettingsAsync(ct);
        if (settings is null)
        {
            return new JavinizerTestResult(false, "Set a base URL and API token first.");
        }

        return await ExecuteAsync(TimeSpan.FromSeconds(15), ct,
            async (client, token) =>
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, CombineUrl(settings.BaseUrl!, "/api/v1/version"));
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.ApiToken);

                using var response = await client.SendAsync(request, token);
                if (response.IsSuccessStatusCode)
                {
                    string? version = null;
                    var status = await ReadJsonLenientAsync<JavinizerVersionResponseDto>(response, token);
                    version = status?.EffectiveVersion;

                    return new JavinizerTestResult(true, "Connected successfully.", version);
                }

                if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
                {
                    // Fallback to /api/v1/config for older instances or mocks without /api/v1/version
                    using var fallbackRequest = new HttpRequestMessage(HttpMethod.Get, CombineUrl(settings.BaseUrl!, "/api/v1/config"));
                    fallbackRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.ApiToken);

                    using var fallbackResponse = await client.SendAsync(fallbackRequest, token);
                    if (fallbackResponse.IsSuccessStatusCode)
                    {
                        return new JavinizerTestResult(true, "Connected successfully.");
                    }
                }

                if (response.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
                {
                    return new JavinizerTestResult(false, "Reached the server, but the API token was rejected.");
                }

                var errorMessage = await ReadErrorAsync(response, token);
                return new JavinizerTestResult(false, $"Server returned {(int)response.StatusCode}: {errorMessage}");
            },
            message => new JavinizerTestResult(false, message));
    }

    public async Task<JavinizerScanResult> ScanAsync(string path, bool recursive, CancellationToken ct = default)
    {
        var (success, body, error) = await SendAsync<ScanResponseDto>(
            HttpMethod.Post, "/api/v1/scan", new ScanRequestDto { Path = path, Recursive = recursive }, ct);
        return new JavinizerScanResult(success, body, error);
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
        return new JavinizerBatchJobResult(success, body, error, status == HttpStatusCode.NotFound);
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

    public async Task<JavinizerExcludeResult> ExcludeResultAsync(string jobId, string resultId, CancellationToken ct = default)
    {
        var path = $"/api/v1/batch/{Uri.EscapeDataString(jobId)}/results/{Uri.EscapeDataString(resultId)}/exclude";
        var (success, _, error) = await SendAsync<JsonElement>(HttpMethod.Post, path, null, ct);
        return new JavinizerExcludeResult(success, error);
    }

    public async Task<JavinizerUpdateResult> UpdateResultAsync(string jobId, string resultId, MovieViewDto movie, CancellationToken ct = default, IReadOnlyDictionary<string, ulong>? expectedResultRevisions = null)
    {
        var path = $"/api/v1/batch/{Uri.EscapeDataString(jobId)}/results/{Uri.EscapeDataString(resultId)}";
        var request = new UpdateMovieRequestDto { Movie = movie, ExpectedResultRevisions = expectedResultRevisions };
        var (success, _, error) = await SendAsync<JsonElement>(HttpMethod.Patch, path, request, ct);
        return new JavinizerUpdateResult(success, error);
    }

    public async Task<JavinizerPosterFromUrlResult> SetPosterFromUrlAsync(string jobId, string resultId, string url, CancellationToken ct = default)
    {
        var path = $"/api/v1/batch/{Uri.EscapeDataString(jobId)}/results/{Uri.EscapeDataString(resultId)}/poster-from-url";
        var request = new PosterFromUrlRequestDto { Url = url };
        var (success, _, error) = await SendAsync<JsonElement>(HttpMethod.Post, path, request, ct);
        return new JavinizerPosterFromUrlResult(success, error);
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

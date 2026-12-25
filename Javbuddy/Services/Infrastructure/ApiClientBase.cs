using System.Text.Json;
using Javbuddy.Data;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Infrastructure;

/// <summary>Shared plumbing for the external-integration clients (Javinizer, Jellyfin,
/// Prowlarr, QBittorrent): the settings in effect, URL joining, base/external URL resolution, and the
/// CTS-timeout + "timed out"/"could not reach"/"unexpected response" error-mapping wrapper that used to be hand-copied
/// into every method of every client. Auth and per-endpoint request/response shape stay in the
/// derived client, since those genuinely differ per integration (Bearer token, API-key header,
/// API-key query param).</summary>
public abstract class ApiClientBase<TSettings>(
    IHttpClientFactory httpClientFactory,
    IDbContextFactory<AppDbContext> dbFactory,
    IConfiguration configuration,
    EnvFieldSet<TSettings> envFields,
    Func<TSettings, bool> hasRequiredFields) where TSettings : class, IHasConnectionUrls, new()
{
    private static readonly TimeSpan ConnectionTestTimeout = TimeSpan.FromSeconds(15);

    private readonly EffectiveSettingsResolver<TSettings> settingsResolver = new(
        dbFactory,
        configuration,
        envFields,
        (db, ct) => db.Set<TSettings>().ReadSingleRowAsync(ct),
        hasRequiredFields);

    protected IHttpClientFactory HttpClientFactory { get; } = httpClientFactory;
    protected IDbContextFactory<AppDbContext> DbFactory { get; } = dbFactory;
    protected IConfiguration Configuration { get; } = configuration;

    /// <summary>Display name used in generated error messages, e.g. "javinizer-go", "Jellyfin".</summary>
    protected abstract string ServiceName { get; }

    /// <summary>Named HttpClient to resolve (Startup/ServiceRegistration.cs registers "", "NoRedirect", "QBittorrent").
    /// Defaults to the unnamed client.</summary>
    protected virtual string HttpClientName => "";

    /// <summary>This integration's settings in effect (see <see cref="EffectiveSettingsResolver{TSettings}"/>), or
    /// null when they lack a required field.</summary>
    protected virtual Task<TSettings?> GetSettingsAsync(CancellationToken ct) => settingsResolver.ResolveAsync(ct);

    /// <summary>The settings in effect whether or not they are complete.</summary>
    protected Task<TSettings> GetMergedSettingsAsync(CancellationToken ct) => settingsResolver.ResolveMergedAsync(ct);

    public async Task<string?> GetBaseUrlAsync(CancellationToken ct = default)
    {
        var settings = await GetSettingsAsync(ct);
        return settings?.BaseUrl?.TrimEnd('/');
    }

    public async Task<string?> GetExternalUrlAsync(CancellationToken ct = default)
    {
        var settings = await GetSettingsAsync(ct);
        var url = !string.IsNullOrWhiteSpace(settings?.ExternalUrl) ? settings.ExternalUrl : settings?.BaseUrl;
        return url?.TrimEnd('/');
    }

    protected HttpClient CreateClient() => HttpClientFactory.CreateClient(HttpClientName);

    /// <summary>Joins <paramref name="path"/> onto the base URL. A base URL that isn't an absolute http(s) address
    /// (<c>192.168.1.5:9696</c>, <c>localhost:9696</c>) throws <see cref="InvalidBaseUrlException"/>, which
    /// <see cref="ExecuteAsync{T}"/> reports as "Invalid base URL for X" instead of letting HttpClient fail on it.</summary>
    protected static string CombineUrl(string baseUrl, string path) =>
        !string.IsNullOrWhiteSpace(baseUrl) && ConnectionUrl.IsValidOrEmpty(baseUrl)
            ? baseUrl.Trim().TrimEnd('/') + path
            : throw new InvalidBaseUrlException();

    private sealed class InvalidBaseUrlException : Exception;

    /// <summary>Runs <paramref name="action"/> against a fresh client under a CTS linked to
    /// <paramref name="ct"/> and canceled after <paramref name="timeout"/>. A timeout or
    /// unreachable-server failure is mapped to <paramref name="onFailure"/> with the wording
    /// every client already used ("Request to X timed out." / "Could not reach X: ...").</summary>
    protected async Task<T> ExecuteAsync<T>(
        TimeSpan timeout,
        CancellationToken ct,
        Func<HttpClient, CancellationToken, Task<T>> action,
        Func<string, T> onFailure)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);

        try
        {
            var client = CreateClient();
            return await action(client, cts.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return onFailure($"Request to {ServiceName} timed out.");
        }
        catch (InvalidBaseUrlException)
        {
            return onFailure($"Invalid base URL for {ServiceName}.");
        }
        catch (HttpRequestException ex)
        {
            return onFailure($"Could not reach {ServiceName}: {ex.Message}");
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            // A 2xx with a non-JSON body (an HTML proxy/login page) or an unsupported content type.
            return onFailure($"Unexpected response from {ServiceName}.");
        }
    }

    /// <summary>A client's connection test: <paramref name="onFailure"/> with <paramref name="notConfiguredMessage"/>
    /// when the settings lack a required field, else <paramref name="test"/> through
    /// <see cref="ExecuteAsync{T}"/>.</summary>
    protected async Task<TResult> RunConnectionTestAsync<TResult>(
        string notConfiguredMessage,
        Func<TSettings, HttpClient, CancellationToken, Task<TResult>> test,
        Func<string, TResult> onFailure,
        CancellationToken ct) where TResult : ConnectionTestResult
    {
        var settings = await GetSettingsAsync(ct);
        if (settings is null)
        {
            return onFailure(notConfiguredMessage);
        }

        return await ExecuteAsync(ConnectionTestTimeout, ct, (client, token) => test(settings, client, token), onFailure);
    }

    /// <summary>Best-effort read of a success body whose content is optional (a version string on a
    /// connection test). A body that isn't JSON at all (an HTML proxy/login page) still throws
    /// <see cref="JsonException"/>, so <see cref="ExecuteAsync{T}"/> reports it as an unexpected response;
    /// only schema drift (valid JSON of the wrong shape) is tolerated and yields null.</summary>
    protected static async Task<T?> ReadJsonLenientAsync<T>(HttpResponseMessage response, CancellationToken ct) where T : class
    {
        var text = await response.Content.ReadAsStringAsync(ct);
        using var document = JsonDocument.Parse(text);
        try
        {
            return document.Deserialize<T>(JsonSerializerOptions.Web);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Reads a structured JSON error body for a non-success response, falling back to
    /// <see cref="HttpResponseMessage.ReasonPhrase"/> if the body isn't present/parseable or
    /// <paramref name="selectMessage"/> returns null. Cancellation is rethrown rather than treated
    /// as an unparseable body, so <see cref="ExecuteAsync{T}"/> still reports a timeout as a timeout
    /// and caller cancellation still propagates.</summary>
    protected static async Task<string> ReadJsonErrorAsync<TError>(HttpResponseMessage response, Func<TError, string?> selectMessage, CancellationToken ct)
    {
        try
        {
            var error = await response.Content.ReadFromJsonAsync<TError>(cancellationToken: ct);
            return (error is not null ? selectMessage(error) : null) ?? response.ReasonPhrase ?? "unknown error";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return response.ReasonPhrase ?? "unknown error";
        }
    }
}

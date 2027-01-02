using System.Net;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Common;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Metrics;
using Javbuddy.Services.Prowlarr;
using Javbuddy.Services.QBittorrent;
using Microsoft.EntityFrameworkCore;
using OpenTelemetry;

namespace Javbuddy.Services.Torrents;

/// <summary>A release qBittorrent took. <see cref="DownloadId"/> is the download that tracks it, in the queue until it is sorted or
/// removed.</summary>
public sealed record TorrentGrabbed(int DownloadId) : OperationResult(true);

public interface ITorrentGrabService
{
    /// <summary>Sends the release to qBittorrent and tracks it: a success is a <see cref="TorrentGrabbed"/>. A failure is an
    /// <see cref="OperationResult.IsIntegrationFailure"/> when qBittorrent or the indexer failed, and a plain refusal when
    /// the release itself can't be grabbed (no usable link, gone from the indexer, already in qBittorrent).</summary>
    /// <param name="onSending">Called right before qBittorrent is asked: when this throws without having called it,
    /// qBittorrent can't have the torrent.</param>
    Task<OperationResult> GrabAsync(Movie movie, ReleaseResourceDto release, CancellationToken ct = default, Action? onSending = null);
}

/// <summary>Sends a Prowlarr search result to qBittorrent and records it as a TorrentDownload
/// row (Status = Queued, Hash unset) so it shows up in Activity &gt; Queue right away —
/// QBittorrentSyncTask fills in the Hash/live progress on its next run.
///
/// A release's "MagnetUrl"/"DownloadUrl" fields are not trustworthy by name alone — some
/// indexers (nyaa/sukebei-based ones via Prowlarr, notably) put an http(s) proxy link in
/// *both* fields rather than a literal `magnet:` URI, because they don't host a .torrent file
/// and Prowlarr itself has to resolve the magnet server-side. Handing an http(s) URL straight
/// to qBittorrent's `urls` param asks qBittorrent to fetch it itself — which fails silently
/// (qBittorrent still reports "Ok.") whenever that URL is only reachable from this app's own
/// network position (e.g. a Prowlarr instance bound to 127.0.0.1) and not from wherever
/// qBittorrent runs. So only a URL that already starts with "magnet:" is passed straight
/// through; anything else is fetched by this app first, which either turns out to *redirect* to
/// a magnet URI (handled the same way) or serves an actual .torrent file, whose raw bytes are
/// then uploaded to qBittorrent directly instead of asking it to fetch the URL.</summary>
public sealed class TorrentGrabService(
    IQBittorrentClient qBittorrentClient,
    IHttpClientFactory httpClientFactory,
    IDbContextFactory<AppDbContext> dbFactory,
    TorrentChangeNotifier changeNotifier,
    JavbuddyMetrics metrics,
    DatabaseMaintenanceGate maintenanceGate,
    ILogger<TorrentGrabService> logger) : ITorrentGrabService
{
    public const string UnusableLinkMessage = "The release's download link can't be used: only http, https and magnet links work.";

    private const string NoRedirectClientName = "NoRedirect";
    private const int MaxRedirects = 5;
    /// <summary>A real .torrent file is a few hundred KB at most.</summary>
    private const long MaxTorrentFileBytes = 10L * 1024 * 1024;
    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromSeconds(30);

    public async Task<OperationResult> GrabAsync(Movie movie, ReleaseResourceDto release, CancellationToken ct = default, Action? onSending = null)
    {
        if (string.IsNullOrWhiteSpace(movie.Code))
        {
            return RecordOutcome(new OperationResult(false, "This movie has no code to tag the download with."));
        }

        var url = !string.IsNullOrWhiteSpace(release.MagnetUrl) ? release.MagnetUrl : release.DownloadUrl;
        if (string.IsNullOrWhiteSpace(url))
        {
            return RecordOutcome(new OperationResult(false, "This release has no magnet or download URL."));
        }

        // Refused before qBittorrent gets the torrent when the row that tracks it couldn't be saved.
        using var access = maintenanceGate.EnterSharedOrThrow();
        OperationResult addResult;

        if (url.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))
        {
            onSending?.Invoke();
            addResult = await qBittorrentClient.AddMagnetAsync(movie.Code, url, ct);
        }
        else
        {
            var resolved = await ResolveDownloadUrlAsync(url, release.Title, ct);
            if (resolved.Failure is not null)
            {
                return RecordOutcome(resolved.Failure);
            }

            onSending?.Invoke();
            addResult = resolved.MagnetUrl is not null
                ? await qBittorrentClient.AddMagnetAsync(movie.Code, resolved.MagnetUrl, ct)
                : await qBittorrentClient.AddTorrentFileAsync(movie.Code, resolved.FileName!, resolved.Bytes!, ct);
        }

        if (!addResult.Success)
        {
            return RecordOutcome(addResult with { ErrorMessage = addResult.ErrorMessage ?? "qBittorrent rejected the torrent." });
        }

        // qBittorrent already has the torrent, so the row that tracks it is saved even if the caller has gone away
        // (a client abort): cancelling here would leave a running download Javbuddy never hears about.
        var row = new TorrentDownload
        {
            MovieId = movie.Id,
            MovieCode = movie.Code,
            ReleaseTitle = release.Title,
            Indexer = release.Indexer,
            Size = release.Size,
            Status = TorrentDownloadStatus.Queued
        };
        await using (var db = await dbFactory.CreateDbContextAsync(CancellationToken.None))
        {
            db.TorrentDownloads.Add(row);
            await db.SaveChangesAsync(CancellationToken.None);
        }

        changeNotifier.NotifyChanged();
        return RecordOutcome(new TorrentGrabbed(row.Id));
    }

    private OperationResult RecordOutcome(OperationResult result)
    {
        metrics.RecordTorrentGrab(result.Success ? MetricOutcome.Succeeded : MetricOutcome.Failed);
        return result;
    }

    /// <summary>What a download URL led to: a magnet link or a .torrent file's name and bytes, or why neither.</summary>
    private sealed record ResolvedDownload(OperationResult? Failure, string? MagnetUrl = null, string? FileName = null, byte[]? Bytes = null)
    {
        /// <summary>Something is wrong with this release, so trying it again won't help.</summary>
        public static ResolvedDownload Refused(string message) => new(new OperationResult(false, message));

        public static ResolvedDownload IndexerFailed(string message) => new(OperationResult.IntegrationFailure(message));
    }

    /// <summary>Fetches a release's download URL, following redirects itself. Some indexers
    /// (nyaa/sukebei-based ones via Prowlarr, notably) don't host a .torrent file at all — their
    /// "download" link just 301s straight to a magnet URI. The default HttpClient can't be used
    /// for this: given AllowAutoRedirect (its default), it tries to auto-follow *any* redirect,
    /// including to a non-http(s) target, and throws deep inside SocketsHttpHandler when it
    /// can't parse "magnet:...” as a host rather than just returning the 3xx response — so this
    /// uses a dedicated named client with AllowAutoRedirect disabled and follows normal http(s)
    /// hops manually, stopping as soon as a hop redirects to a magnet: URI.</summary>
    private async Task<ResolvedDownload> ResolveDownloadUrlAsync(string url, string? releaseTitle, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(DownloadTimeout);
        // Not traced, as the client isn't logged: a trace keeps the URL's path, which can hold a tracker's passkey.
        using var untraced = SuppressInstrumentationScope.Begin();

        try
        {
            var client = httpClientFactory.CreateClient(NoRedirectClientName);
            var currentUrl = url;

            for (var hop = 0; hop < MaxRedirects; hop++)
            {
                // Headers only, so the body is streamed through the size cap instead of buffered whole first.
                using var response = await client.GetAsync(currentUrl, HttpCompletionOption.ResponseHeadersRead, cts.Token);

                if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } location)
                {
                    var resolved = location.IsAbsoluteUri ? location : new Uri(new Uri(currentUrl), location);
                    if (resolved.Scheme.Equals("magnet", StringComparison.OrdinalIgnoreCase))
                    {
                        return new ResolvedDownload(null, MagnetUrl: resolved.OriginalString);
                    }
                    currentUrl = resolved.AbsoluteUri;
                    continue;
                }

                if (!response.IsSuccessStatusCode)
                {
                    var message = $"Could not download the .torrent file — indexer returned {(int)response.StatusCode}.";
                    return response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone
                        ? ResolvedDownload.Refused(message)
                        : ResolvedDownload.IndexerFailed(message);
                }

                await using var body = await response.Content.ReadAsStreamAsync(cts.Token);
                if (await BoundedHttpContent.ReadStreamAsync(body, MaxTorrentFileBytes, cts.Token) is not { } bytes)
                {
                    return ResolvedDownload.Refused($"The .torrent file is over the {MaxTorrentFileBytes / (1024 * 1024)} MB limit.");
                }
                var fileName = response.Content.Headers.ContentDisposition?.FileNameStar
                    ?? response.Content.Headers.ContentDisposition?.FileName?.Trim('"')
                    ?? SanitizeFileName(releaseTitle) + ".torrent";

                return new ResolvedDownload(null, FileName: fileName, Bytes: bytes);
            }

            return ResolvedDownload.IndexerFailed("Too many redirects while resolving the download URL.");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return ResolvedDownload.IndexerFailed("Timed out downloading the .torrent file from the indexer.");
        }
        // Neither exception's message is passed on, since it can name the host and port; the log has it.
        catch (HttpRequestException ex)
        {
            logger.LogWarning(ex, "Could not reach the indexer to download a .torrent file");
            return ResolvedDownload.IndexerFailed("Could not reach the indexer.");
        }
        catch (IOException ex)
        {
            // While the body is read, HttpClient doesn't wrap it.
            logger.LogWarning(ex, "Lost the connection to the indexer while downloading a .torrent file");
            return ResolvedDownload.IndexerFailed("The connection to the indexer was lost while downloading the .torrent file.");
        }
        // A malformed link, one of another scheme (ftp:) and a relative one, of the release or of a redirect.
        catch (Exception ex) when (ex is UriFormatException or NotSupportedException or InvalidOperationException)
        {
            return ResolvedDownload.Refused(UnusableLinkMessage);
        }
    }

    private static string SanitizeFileName(string? title)
    {
        var name = string.IsNullOrWhiteSpace(title) ? "release" : title;
        foreach (var c in Path.GetInvalidFileNameChars())
        {
            name = name.Replace(c, '_');
        }
        return name.Length > 100 ? name[..100] : name;
    }
}

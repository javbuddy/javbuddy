using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.LocalLibrary;
using Javbuddy.Services.Prowlarr;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Settings;

public interface IConnectionSettingsSaveService
{
    Task<JavinizerSettings> GetJavinizerAsync(CancellationToken ct = default);
    Task<ProwlarrSettings> GetProwlarrAsync(CancellationToken ct = default);
    Task<JellyfinSettings> GetJellyfinAsync(CancellationToken ct = default);
    Task<LocalLibrarySettings> GetLocalLibraryAsync(CancellationToken ct = default);
    Task<QBittorrentSettings> GetQBittorrentAsync(CancellationToken ct = default);
    Task<FlareSolverrSettings> GetFlareSolverrAsync(CancellationToken ct = default);

    Task SaveJavinizerAsync(JavinizerSettings settings, CancellationToken ct = default);
    Task SaveProwlarrAsync(ProwlarrSettings settings, CancellationToken ct = default);
    Task SaveJellyfinConnectionAsync(JellyfinSettings settings, CancellationToken ct = default);
    Task SaveLocalLibraryAsync(LocalLibrarySettings settings, CancellationToken ct = default);
    Task SaveQBittorrentAsync(QBittorrentSettings settings, CancellationToken ct = default);
    Task SaveFlareSolverrAsync(FlareSolverrSettings settings, CancellationToken ct = default);
}

/// <summary>Backs the Settings &gt; Connections page's 6 per-integration "Save" buttons, each a
/// single-row upsert onto its own settings table (see <see cref="SingleRowSettingsRepository{TSettings}"/>).
/// Also serves each section's current row (or unsaved defaults) and Jellyfin's separate
/// library-selection save, which only touches that one field.</summary>
public sealed class ConnectionSettingsSaveService(IDbContextFactory<AppDbContext> dbFactory, LocalLibraryRootPathsCache rootPathsCache, LibraryFolderIndexCache folderIndexes, WantedReleaseOptionsCache wantedReleaseOptions, WantedReleaseNotifier wantedReleaseNotifier) : IConnectionSettingsSaveService
{
    private readonly SingleRowSettingsRepository<JavinizerSettings> javinizer = new SingleRowSettingsRepository<JavinizerSettings>(dbFactory,
            (existing, form) =>
            {
                existing.BaseUrl = form.BaseUrl;
                existing.ExternalUrl = form.ExternalUrl;
                existing.ApiToken = form.ApiToken;
            });
    private readonly SingleRowSettingsRepository<ProwlarrSettings> prowlarr = new SingleRowSettingsRepository<ProwlarrSettings>(dbFactory,
            (existing, form) =>
            {
                existing.SearchWantedMovies = form.SearchWantedMovies;
                existing.SearchIntervalHours = form.SearchIntervalHours;
                existing.SearchesPerRun = form.SearchesPerRun;
                existing.MinimumSeeders = form.MinimumSeeders;
                existing.SearchIndexers = form.SearchIndexers;
                existing.SearchAgain = form.SearchAgain;
                existing.BaseUrl = form.BaseUrl;
                existing.ExternalUrl = form.ExternalUrl;
                existing.ApiKey = form.ApiKey;
            });
    private readonly SingleRowSettingsRepository<JellyfinSettings> jellyfin = new SingleRowSettingsRepository<JellyfinSettings>(dbFactory,
            (existing, form) =>
            {
                existing.Enabled = form.Enabled;
                existing.BaseUrl = form.BaseUrl;
                existing.ExternalUrl = form.ExternalUrl;
                existing.ApiKey = form.ApiKey;
            });
    private readonly SingleRowSettingsRepository<LocalLibrarySettings> localLibrary = new SingleRowSettingsRepository<LocalLibrarySettings>(dbFactory,
            (existing, form) => existing.RootPaths = form.RootPaths);
    private readonly SingleRowSettingsRepository<QBittorrentSettings> qbittorrent = new SingleRowSettingsRepository<QBittorrentSettings>(dbFactory,
            (existing, form) =>
            {
                existing.BaseUrl = form.BaseUrl;
                existing.ExternalUrl = form.ExternalUrl;
                existing.ApiKey = form.ApiKey;
                existing.Category = form.Category;
            });

    private readonly SingleRowSettingsRepository<FlareSolverrSettings> flareSolverr = new SingleRowSettingsRepository<FlareSolverrSettings>(dbFactory,
            (existing, form) =>
            {
                existing.BaseUrl = form.BaseUrl;
                existing.MaxTimeoutMs = form.MaxTimeoutMs;
            });

    public Task SaveJavinizerAsync(JavinizerSettings settings, CancellationToken ct = default) => javinizer.SaveAsync(settings, ct);
    public async Task SaveProwlarrAsync(ProwlarrSettings settings, CancellationToken ct = default)
    {
        try
        {
            await prowlarr.SaveAsync(settings, ct);
        }
        finally
        {
            // Also when it throws, as for the local library below.
            wantedReleaseOptions.Invalidate();
            wantedReleaseNotifier.NotifyChanged();
        }
        // The scheduler only looks at what was read last.
        await wantedReleaseOptions.GetAsync(ct);
    }
    public Task SaveJellyfinConnectionAsync(JellyfinSettings settings, CancellationToken ct = default) => jellyfin.SaveAsync(settings, ct);
    public async Task SaveLocalLibraryAsync(LocalLibrarySettings settings, CancellationToken ct = default)
    {
        try
        {
            await localLibrary.SaveAsync(settings, ct);
        }
        finally
        {
            // Also when it throws: a save cancelled or cut off late may have been committed.
            rootPathsCache.Invalidate();
            // Saving is also how a root that was empty or not mounted yet is asked to be looked at again.
            folderIndexes.Invalidate();
        }
    }
    public Task SaveQBittorrentAsync(QBittorrentSettings settings, CancellationToken ct = default) => qbittorrent.SaveAsync(settings, ct);
    public Task SaveFlareSolverrAsync(FlareSolverrSettings settings, CancellationToken ct = default) => flareSolverr.SaveAsync(settings, ct);

    public Task<JavinizerSettings> GetJavinizerAsync(CancellationToken ct = default) => javinizer.GetAsync(() => new JavinizerSettings(), ct);
    public Task<ProwlarrSettings> GetProwlarrAsync(CancellationToken ct = default) => prowlarr.GetAsync(() => new ProwlarrSettings(), ct);
    public Task<JellyfinSettings> GetJellyfinAsync(CancellationToken ct = default) => jellyfin.GetAsync(() => new JellyfinSettings(), ct);
    public Task<LocalLibrarySettings> GetLocalLibraryAsync(CancellationToken ct = default) => localLibrary.GetAsync(() => new LocalLibrarySettings(), ct);
    public Task<QBittorrentSettings> GetQBittorrentAsync(CancellationToken ct = default) => qbittorrent.GetAsync(() => new QBittorrentSettings(), ct);
    public Task<FlareSolverrSettings> GetFlareSolverrAsync(CancellationToken ct = default) => flareSolverr.GetAsync(() => new FlareSolverrSettings(), ct);
}

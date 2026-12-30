using Javbuddy.Data;
using Javbuddy.E2ETests.Fixtures;
using Javbuddy.E2ETests.Fixtures.FakeServices;
using Javbuddy.Models;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Prowlarr;
using Javbuddy.Services.QBittorrent;
using Javbuddy.Services.Settings;
using Javbuddy.Services.Torrents.SortQueue;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Javbuddy.Screenshots;

/// <summary>Stand-ins for the services Javbuddy talks to, with one release search and a few downloads in every state.</summary>
internal sealed class DemoServices(string workFolder) : IAsyncDisposable
{
    public const string PrivateTracker = "tracker.example";
    public const string Destination = "/media/jav";

    private readonly FakeJavinizerServer javinizer = new();
    private readonly FakeProwlarrServer prowlarr = new();
    private readonly FakeJellyfinServer jellyfin = new();
    private readonly FakeQBittorrentServer qbittorrent = new();

    /// <summary>The download whose sort page is shown.</summary>
    public int SortedDownloadId { get; private set; }

    /// <summary>The wanted movie whose releases are searched for.</summary>
    public static DemoMovie Searched => DemoData.Wanted[7];

    public Task StartAsync() => Task.WhenAll(javinizer.StartAsync(), prowlarr.StartAsync(), jellyfin.StartAsync(), qbittorrent.StartAsync());

    public async Task SaveConnectionsAsync(IConnectionSettingsSaveService settings)
    {
        await settings.SaveJavinizerAsync(new JavinizerSettings { BaseUrl = javinizer.Address, ApiToken = FakeJavinizerServer.ApiToken });
        await settings.SaveProwlarrAsync(new ProwlarrSettings { BaseUrl = prowlarr.Address, ApiKey = FakeProwlarrServer.ApiKey, SearchWantedMovies = true });
        await settings.SaveJellyfinConnectionAsync(new JellyfinSettings { BaseUrl = jellyfin.Address, ApiKey = FakeJellyfinServer.ApiKey });
        await settings.SaveQBittorrentAsync(new QBittorrentSettings { BaseUrl = qbittorrent.Address, ApiKey = FakeQBittorrentServer.ApiKey });
    }

    public static async Task SaveNeutralConnectionsAsync(IConnectionSettingsSaveService settings)
    {
        await settings.SaveJavinizerAsync(new JavinizerSettings { BaseUrl = "http://javinizer:8765", ApiToken = "demo" });
        await settings.SaveProwlarrAsync(new ProwlarrSettings { BaseUrl = "http://prowlarr:9696", ApiKey = "demo", SearchWantedMovies = true });
        await settings.SaveJellyfinConnectionAsync(new JellyfinSettings { BaseUrl = "http://jellyfin:8096", ApiKey = "demo" });
        await settings.SaveQBittorrentAsync(new QBittorrentSettings { BaseUrl = "http://qbittorrent:8080", ApiKey = "demo" });
    }

    public async Task SeedDownloadsAsync(JavbuddyAppFactory app, IReadOnlyDictionary<string, int> movieIds)
    {
        ReleaseResourceDto Release(string title, string indexer, double gigabytes, int seeders, int leechers, int days) => new()
        {
            Guid = title,
            Title = $"{Searched.Code} {title}",
            Indexer = indexer,
            IndexerId = 1,
            Size = (long)(gigabytes * 1_000_000_000),
            Seeders = seeders,
            Leechers = leechers,
            Protocol = "torrent",
            PublishDate = DateTime.UtcNow.AddDays(-days),
            MagnetUrl = "magnet:?xt=urn:btih:0000000000000000000000000000000000000000",
        };
        prowlarr.Releases =
        [
            Release($"{Searched.Title} 2160p WEB HEVC", "Indexer A", 14.6, 84, 12, 14),
            Release($"{Searched.Title} 1080p WEB H264", "Indexer A", 6.1, 61, 9, 14),
            Release("1080p WEB HEVC", "Indexer B", 4.2, 27, 4, 13),
            Release($"{Searched.Title} 720p WEB H264", "Indexer B", 2.8, 18, 2, 14),
            Release("1080p x264", "Indexer B", 6.8, 3, 1, 11),
            Release($"{Searched.Title} 480p", "Indexer A", 1.2, 0, 1, 9),
        ];

        await using var db = await app.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync();

        async Task<TorrentDownload> Download(DemoMovie movie, string release, string indexer, double gigabytes, double hoursAgo, Action<QBittorrentTorrentDto>? change = null)
        {
            var folder = Directory.CreateDirectory(Path.Combine(workFolder, "downloads", movie.Code)).FullName;
            var torrent = new QBittorrentTorrentDto
            {
                Hash = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(movie.Code))).ToLowerInvariant(),
                Name = $"{movie.Code} {release}",
                Size = (long)(gigabytes * 1_000_000_000),
                Progress = 1,
                State = "stoppedUP",
                Tags = movie.Code,
                SavePath = Path.GetDirectoryName(folder),
                ContentPath = folder,
                Tracker = "https://open.example/announce",
                AddedOn = DateTimeOffset.UtcNow.AddHours(-hoursAgo - 2).ToUnixTimeSeconds(),
                CompletionOn = DateTimeOffset.UtcNow.AddHours(-hoursAgo).ToUnixTimeSeconds(),
            };
            change?.Invoke(torrent);
            qbittorrent.Torrents.Add(torrent);
            var download = new TorrentDownload
            {
                MovieId = movieIds[movie.Code],
                MovieCode = movie.Code,
                ReleaseTitle = torrent.Name,
                Indexer = indexer,
                Size = torrent.Size,
                Hash = torrent.Hash,
                SavePath = torrent.SavePath,
                ContentPath = torrent.ContentPath,
                Status = torrent.Progress < 1 ? TorrentDownloadStatus.Downloading : TorrentDownloadStatus.Completed,
                Progress = torrent.Progress,
                TrackerHost = new Uri(torrent.Tracker!).Host,
                GrabbedAt = DateTime.UtcNow.AddHours(-hoursAgo - 2),
                CompletedAt = torrent.Progress < 1 ? null : DateTime.UtcNow.AddHours(-hoursAgo),
            };
            db.TorrentDownloads.Add(download);
            await db.SaveChangesAsync();
            return download;
        }

        // Looked up by javinizer-go, which leaves only the question of a cast member's name for one of them.
        async Task LookUp(DemoMovie movie, TorrentDownload download, params string[]? cast)
        {
            var file = $"{download.ContentPath}/{movie.Code}.mp4";
            var jobId = "job-" + movie.Code;
            javinizer.BatchResponses[jobId] = new BatchJobResponseDto
            {
                Id = jobId,
                Status = JavinizerJobStatus.Completed,
                TotalFiles = 1,
                Completed = 1,
                Destination = Destination,
                Results = new()
                {
                    [file] = new()
                    {
                        ResultId = movie.Code,
                        FilePath = file,
                        MovieId = movie.Code,
                        Status = JavinizerJobStatus.Completed,
                        Movie = new MovieViewDto
                        {
                            Id = movie.Code,
                            Code = movie.Code.ToLowerInvariant().Replace("-", ""),
                            DisplayTitle = $"[{movie.Code}] {movie.Title}",
                            Title = movie.Title,
                            Description = "A made-up movie for Javbuddy's documentation.",
                            ReleaseDate = movie.Released,
                            ReleaseYear = movie.Released.Year,
                            Runtime = movie.Minutes,
                            Maker = movie.Studio.Name,
                            Label = movie.Studio.Name + " Classics",
                            PosterUrl = DemoSeeder.CoverUrl(movie),
                            CoverUrl = DemoSeeder.CoverUrl(movie).Replace(".jpg", "-wide.jpg"),
                            ScreenshotUrls = [.. Enumerable.Range(1, 6).Select(i => DemoSeeder.CoverUrl(movie).Replace(".jpg", $"-still-{i}.jpg"))],
                            Actresses = [.. (cast is { Length: > 0 } ? cast : [.. movie.Cast.Select(a => a.Name)]).Select(n => new ActressViewDto { FirstName = n.Split(' ')[0], LastName = n.Split(' ')[1] })],
                            Genres = [.. movie.Genres.Select(g => new GenreViewDto { Name = g })],
                        },
                    },
                },
            };
            var folder = $"{movie.Code} [{movie.Studio.Name}] - {movie.Title} ({movie.Released.Year})";
            javinizer.Previews[movie.Code] = new OrganizePreviewResponseDto
            {
                FolderName = folder,
                FileName = movie.Code,
                FullPath = $"{Destination}/{folder}/{movie.Code}.mp4",
                VideoFiles = [$"{Destination}/{folder}/{movie.Code}.mp4"],
                NfoPath = $"{Destination}/{folder}/{movie.Code}.nfo",
                PosterPath = $"{Destination}/{folder}/poster.jpg",
                FanartPath = $"{Destination}/{folder}/fanart.jpg",
                ExtraFanartPath = $"{Destination}/{folder}/extrafanart",
                Screenshots = [.. Enumerable.Range(1, 6).Select(i => $"fanart{i}.jpg")],
                SourcePath = file,
            };
            download.JavinizerBatchJobId = jobId;
            await db.SaveChangesAsync();
        }

        var wanted = DemoData.Wanted.Where(m => m.Released < DemoData.Today && m != Searched).ToList();
        var ready = wanted[2];
        var readyDownload = await Download(ready, $"{ready.Title} 1080p WEB H264", "Indexer A", 5.8, 1);
        await LookUp(ready, readyDownload);
        SortedDownloadId = readyDownload.Id;
        await LookUp(wanted[4], await Download(wanted[4], $"{wanted[4].Title} 1080p WEB H264", "Indexer A", 5.4, 3));

        var conflict = await Download(wanted[5], $"{wanted[5].Title} 1080p WEB H264", "Indexer A", 6.1, 5);
        await LookUp(wanted[5], conflict, "Hana Mizuno");
        javinizer.ActressConflicts[wanted[5].Code.ToLowerInvariant().Replace("-", "")] =
        [
            new() { Id = 1, Field = JavinizerConflictField.Name, ReportedValue = "Hanako Mizuno", CanonicalValue = "Hana Mizuno", AllowedResolutions = [JavinizerConflictResolution.AddAlias, JavinizerConflictResolution.KeepKnown] },
        ];

        await Download(wanted[0], $"{wanted[0].Title} 2160p WEB HEVC", "Indexer B", 14.2, 0, t => (t.Progress, t.State, t.DlSpeed, t.Eta, t.CompletionOn) = (0.91, "downloading", 18_400_000, 74, 0));
        await Download(wanted[1], $"{wanted[1].Title} 720p WEB H264", "Indexer B", 2.7, 0, t => (t.Progress, t.State, t.DlSpeed, t.Eta, t.CompletionOn) = (0.12, "downloading", 4_600_000, 554, 0));

        // Sorted, but it has to keep seeding.
        var owned = DemoData.Owned[1];
        var seeding = await Download(owned, $"{owned.Title} 2160p WEB HEVC", "Private Tracker", 11.9, 24 * 12, t =>
            (t.State, t.Ratio, t.SeedingTime, t.Tracker) = ("stalledUP", 1.24, 12 * 86400, $"https://{PrivateTracker}/announce"));
        (seeding.SortedAt, seeding.SeedRatio, seeding.SeedDays, seeding.DeleteWhenSeeded, seeding.Ratio, seeding.SeedingSeconds) = (DateTime.UtcNow.AddDays(-12), 5, 30, true, 1.24, 12 * 86400);
        seeding.Status = TorrentDownloadStatus.Seeding;

        // Older grabs, for the statistics.
        foreach (var (movie, index) in DemoData.Owned.Select((m, i) => (m, i)).Where(m => m.i % 3 == 0))
        {
            db.TorrentDownloads.Add(new TorrentDownload
            {
                MovieId = movieIds[movie.Code],
                MovieCode = movie.Code,
                ReleaseTitle = $"{movie.Code} {movie.Title}",
                Indexer = (index % 7) switch { 0 => "Private Tracker", 1 or 3 or 4 => "Indexer B", _ => "Indexer A" },
                Size = movie.Size,
                Hash = $"{index:x40}",
                Status = TorrentDownloadStatus.Removed,
                Progress = 1,
                GrabbedAt = movie.Added.AddHours(-6),
                CompletedAt = movie.Added.AddHours(-3),
                SortedAt = movie.Added,
                RemovedFromClientAt = movie.Added.AddDays(1),
            });
        }
        await db.SaveChangesAsync();

        using var scope = app.Services.CreateScope();
        var readiness = scope.ServiceProvider.GetRequiredService<ISortReadinessService>();
        foreach (var id in await db.TorrentDownloads.Where(d => d.JavinizerBatchJobId != null).Select(d => d.Id).ToListAsync())
        {
            var state = await readiness.CheckAsync(id);
            Console.WriteLine($"  Download {id}: {state.State} {string.Join(" ", state.Questions)}");
        }
    }

    public async ValueTask DisposeAsync()
    {
        await javinizer.DisposeAsync();
        await prowlarr.DisposeAsync();
        await jellyfin.DisposeAsync();
        await qbittorrent.DisposeAsync();
    }
}

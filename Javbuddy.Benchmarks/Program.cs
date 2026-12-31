using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Javbuddy.Benchmarks;
using Javbuddy.Components.Shared;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Backups;
using Javbuddy.Services.DeoVr;
using Javbuddy.Services.LocalLibrary;
using Javbuddy.Services.MovieDiscovery;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Scenes;
using Javbuddy.Services.Statistics;
using Javbuddy.Services.Tags;
using Javbuddy.Services.Torrents;
using Javbuddy.Services.Trickplay;
using Javbuddy.Startup;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

// Times Javbuddy's real queries against one database. Usage (Release build):
//   dotnet run -c Release --project Javbuddy.Benchmarks -- --provider sqlite   --connection "Data Source=$HOME/bench/bench.db" --seed
//   dotnet run -c Release --project Javbuddy.Benchmarks -- --provider postgres --connection "Host=...;Database=jb_bench;..." --seed
//   dotnet run -c Release --project Javbuddy.Benchmarks -- --provider postgres --connection "<via pgbouncer>" --label pgbouncer
// --seed migrates and fills an empty database first (--scale 1 = 30k movies, --profile typical or clip-heavy); without it
// the database is reused.
// --restore-from <SQLite backup file> (Postgres only) also times restoring that backup into the database, replacing it.
// Results print as a Markdown table and are appended to --output (default benchmark-results.md).
var options = Options.Parse(args);
var provider = JavbuddyDatabase.ParseProvider(options.Provider);
var signal = new ClipActorRefreshSignal();

var counter = new CommandCounter();

// Built once, as the app's context factory does.
Func<AppDbContext> createContext;
if (provider == DatabaseProvider.Postgres)
{
    var postgres = new DbContextOptionsBuilder<PostgresAppDbContext>();
    JavbuddyDatabase.Configure(postgres, provider, options.Connection);
    postgres.AddInterceptors(new ClipActorStaleInterceptor(signal), counter);
    createContext = () => new PostgresAppDbContext(postgres.Options);
}
else
{
    var sqlite = new DbContextOptionsBuilder<AppDbContext>();
    JavbuddyDatabase.Configure(sqlite, provider, options.Connection);
    // As in the app: WAL, synchronous=NORMAL, busy timeout, cache size.
    sqlite.AddInterceptors(new SqlitePragmaInterceptor(), new ClipActorStaleInterceptor(signal), counter);
    createContext = () => new AppDbContext(sqlite.Options);
}
AppDbContext CreateContext() => createContext();

var factory = new Factory(CreateContext);
var label = options.Label ?? options.Provider;
var report = new StringBuilder();
void Log(string line)
{
    Console.WriteLine(line);
    report.AppendLine(line);
}

Log($"## {label} — {DateTime.UtcNow:yyyy-MM-dd HH:mm} UTC");
Log("");

// Before the first write: a wrong --connection must not touch a real library.
if (await DatabaseGuard.FindProblemAsync(CreateContext, options.Seed) is { } problem)
{
    Console.Error.WriteLine(problem);
    return 1;
}

if (options.Seed)
{
    var migrate = Stopwatch.StartNew();
    await using (var db = CreateContext())
    {
        await db.Database.MigrateAsync();
        if (db.Database.IsSqlite()) SqlitePragmaInterceptor.EnableWal(db.Database, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
    }
    Log($"Migrate empty database: {migrate.Elapsed.TotalMilliseconds:F0} ms");
    var seed = Stopwatch.StartNew();
    var rows = await BenchmarkSeeder.SeedAsync(CreateContext, BenchmarkSeeder.Scale.FromFactor(options.Scale), BenchmarkSeeder.Profile.Parse(options.Profile), Console.WriteLine);
    Log($"Seed {rows:N0} rows: {seed.Elapsed.TotalSeconds:F1} s ({rows / seed.Elapsed.TotalSeconds:N0} rows/s)");
}

// Every run starts from a tidy database: the dead rows an earlier run's writes left on Postgres, until autovacuum gets to
// them, made some reads of the next run several times slower.
await using (var db = CreateContext())
{
    if (db.Database.IsSqlite()) await SqliteMaintenance.OptimizeAsync(db.Database, default);
    else await PostgresMaintenance.VacuumAnalyzeAsync(db.Database, default);
}

int movieCount, maxMovieId;
string sampleCode, sampleActorRoute;
int sampleActorId, clipMovieId, busyActorId, photoActorId, twinActorId, aliasActorId, topTagId;
string topTagName, topStudio;
List<int> bulkTagIds;
List<int> pageOfMovies;
List<int> batchOfMovies;
await using (var db = CreateContext())
{
    movieCount = await db.Movies.CountAsync();
    maxMovieId = await db.Movies.MaxAsync(m => m.Id);
    sampleCode = (await db.Movies.OrderBy(m => m.Id).Skip(movieCount / 2).Select(m => m.Code).FirstAsync())!;
    var actor = await db.Actors.OrderBy(a => a.Id).Skip(100).FirstAsync();
    sampleActorId = actor.Id;
    sampleActorRoute = $"{actor.LastName} {actor.FirstName}";
    // The movie with the most highlights, the actor with the most movies, and a scene wall page's worth of movies with clips.
    clipMovieId = await db.MovieHighlights.GroupBy(h => h.MovieId).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).Select(g => g.Key).FirstAsync();
    busyActorId = await db.MovieActors.GroupBy(ma => ma.ActorId).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).Select(g => g.Key).FirstAsync();
    pageOfMovies = await db.MovieHighlights.Select(h => h.MovieId).Distinct().OrderBy(id => id).Take(60).ToListAsync();
    // As many as the trickplay backfill looks at in one go.
    batchOfMovies = await db.MovieHighlights.Select(h => h.MovieId).Distinct().OrderBy(id => id).Take(500).ToListAsync();
    // The seeder's extremes: the largest photo gallery, an actor entered twice, the actor with the most aliases, and the
    // tag and studio on the most movies.
    photoActorId = await db.ActorPhotos.GroupBy(p => p.ActorId).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).Select(g => g.Key).FirstAsync();
    twinActorId = await db.Actors.Where(a => a.FirstName.StartsWith("Twin")).OrderBy(a => a.Id).Select(a => a.Id).FirstAsync();
    aliasActorId = await db.ActorAliases.GroupBy(a => a.ActorId).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).Select(g => g.Key).FirstAsync();
    topTagId = await db.MovieTags.GroupBy(t => t.TagId).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).Select(g => g.Key).FirstAsync();
    topTagName = await db.Tags.Where(t => t.Id == topTagId).Select(t => t.Name).FirstAsync();
    // On none of those movies, so taking them off again leaves the library as it was.
    bulkTagIds = await db.Tags.Where(t => !t.IsActorTag && !t.MovieTags.Any(mt => batchOfMovies.Contains(mt.MovieId))).OrderBy(t => t.Id).Select(t => t.Id).Take(5).ToListAsync();
    topStudio = (await db.Movies.Where(m => m.MetaStudio != null).GroupBy(m => m.MetaStudio).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).Select(g => g.Key).FirstAsync())!;
}
Log($"Library: {movieCount:N0} movies. Iterations per scenario: {options.Iterations} (after {options.Warmup} warm-up).");
Log("");

// The app's own services (never started) over the contexts above, with an empty folder for the files they look for.
var contentRoot = Directory.CreateTempSubdirectory("javbuddy-bench-app-");
var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = contentRoot.FullName });
builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
{
    ["Database:Provider"] = provider.ToString(),
    ["ConnectionStrings:Default"] = options.Connection,
    ["Data:Path"] = contentRoot.FullName,
    ["ImageCache:Path"] = Path.Combine(contentRoot.FullName, "image-cache"),
    ["ObjectStore:Path"] = Path.Combine(contentRoot.FullName, "objects"),
});
builder.Logging.ClearProviders();
builder.AddJavbuddyServices();
builder.Services.AddSingleton<IDbContextFactory<AppDbContext>>(factory);
await using var app = builder.Build();
await using var scope = app.Services.CreateAsyncScope();
T Service<T>() where T : notnull => scope.ServiceProvider.GetRequiredService<T>();

var grid = Service<IMovieGridQueryService>();
var gridOptions = Service<MovieLibraryOptionsCache>();
var wallOptions = Service<SceneWallOptionsCache>();
var search = Service<ISearchService>();
var detail = Service<IMovieDetailQueryService>();
var actors = Service<IActorService>();
var tags = Service<ITagService>();
var bulkEdits = Service<IMovieBulkEditService>();
var scenes = Service<ISceneWallQueryService>();
var clips = Service<IMovieClipService>();
var movieScenes = Service<IMovieSceneService>();
var movieHighlights = Service<IMovieHighlightService>();
var highlightTrickplay = Service<IHighlightTrickplayService>();
var filmography = Service<IActorDetailQueryService>();
var cleanup = Service<IMovieCleanupService>();
var folders = Service<ILibraryFolderResolver>();
var photos = Service<IActorPhotoService>();
var merges = Service<IActorMergeService>();
var discovery = Service<IMovieDiscoveryService>();
var torrents = Service<ITorrentQueueService>();
var deoVr = Service<IDeoVrService>();
LibraryStatisticsService Statistics() => new(factory, folders, movieScenes, movieHighlights, Service<IMovieApexService>(), new LibraryStatisticsCache(TimeProvider.System), TimeProvider.System);
var clipMovie = (await detail.GetByIdAsync(clipMovieId))!;
var byAdded = new MovieGridSort("added", true, 0);
var thisYear = TimeProvider.System.GetLocalNow().Year;

// What pressing "Play all" costs: every clip's id, and the first block of clips.
async Task StartPlaylistAsync(ClipKind kind)
{
    var ids = await scenes.GetPlaylistIdsAsync(kind, new SceneWallFilter(), SceneWallSort.ReleaseDate, 0);
    await scenes.GetPlaylistClipsAsync(kind, ids[..Math.Min(ids.Length, ClipPlaylist.BlockSize)]);
}

var scenarios = new List<(string Name, Func<Task> Run)>
{
    ("Grid: first page, newest added", () => grid.GetRangeAsync(new MovieGridFilter(), byAdded, 0, 60)),
    ("Grid: page 100, newest added", () => grid.GetRangeAsync(new MovieGridFilter(), byAdded, 6_000, 60)),
    ("Grid: count + status counts", async () => { await grid.CountAsync(new MovieGridFilter()); await grid.GetStatusCountsAsync(new MovieGridFilter()); }),
    ("Grid: sort by code", () => grid.GetRangeAsync(new MovieGridFilter(), new MovieGridSort("code", false, 0), 0, 60)),
    ("Grid: sort by release (nullable)", () => grid.GetRangeAsync(new MovieGridFilter(), new MovieGridSort("release", false, 0), 0, 60)),
    ("Grid: text search \"summer\"", () => grid.GetRangeAsync(new MovieGridFilter(Text: "summer"), byAdded, 0, 60)),
    ("Grid: code prefix \"SSIS\"", () => grid.GetRangeAsync(new MovieGridFilter(CodePrefix: "SSIS"), byAdded, 0, 60)),
    ("Grid: actor filter", () => grid.GetRangeAsync(new MovieGridFilter(ActorIds: [sampleActorId]), byAdded, 0, 60)),
    ("Grid: most used tag", () => grid.GetRangeAsync(new MovieGridFilter(Genres: [topTagName]), byAdded, 0, 60)),
    ("Grid: largest studio", () => grid.GetRangeAsync(new MovieGridFilter(Studios: [topStudio]), byAdded, 0, 60)),
    ("Grid: uncensored only", () => grid.GetRangeAsync(new MovieGridFilter(ContentTypes: [MovieContentType.Uncensored]), byAdded, 0, 60)),
    ("Grid: text search, Japanese", () => grid.GetRangeAsync(new MovieGridFilter(Text: "ひみつ"), byAdded, 0, 60)),
    ("Grid: sort by plays", () => grid.GetRangeAsync(new MovieGridFilter(), new MovieGridSort("plays", true, 0), 0, 60)),
    ("Grid: sort by watch time", () => grid.GetRangeAsync(new MovieGridFilter(), new MovieGridSort("watchtime", true, 0), 0, 60)),
    ("Grid: sort by scenes", () => grid.GetRangeAsync(new MovieGridFilter(), new MovieGridSort("scenes", true, 0), 0, 60)),
    ("Missing page: first window", () => grid.GetMissingPageAsync(true, 0, 60)),
    ("Grid: library options (facets)", () => { gridOptions.Invalidate(); return grid.GetLibraryOptionsAsync(); }),
    ("Grid: library options (facets), cached", () => grid.GetLibraryOptionsAsync()),
    ("Search box \"sum\"", () => search.SearchAsync("sum")),
    ("Search box: code without its hyphen", () => search.SearchAsync("ssis1")),
    ("Movie detail by code (case-insensitive)", () => detail.GetByCodeAsync(sampleCode.ToLowerInvariant())),
    ("Actor by route name (NOCASE)", () => actors.GetByRouteNameAsync(sampleActorRoute.ToUpperInvariant())),
    ("Actor search \"name12\"", () => actors.SearchActorsAsync("name12")),
    ("Actor cards (all actors)", () => actors.GetActorCardsAsync()),
    ("Actors API: first page of 100", () => actors.GetActorCardPageAsync(null, false, 0, 100)),
    ("Actors API: search \"name12\", 100", () => actors.GetActorCardPageAsync("name12", false, 0, 100)),
    ("Actors page: facets + first window of 60", async () => { await actors.GetActorListFacetsAsync(false); await actors.GetActorListPageAsync(new ActorListQuery(), 0, 60); }),
    ("Actors page: window at 2,000, sorted by movies", () => actors.GetActorListPageAsync(new ActorListQuery { SortField = "movie_count", SortDescending = true }, 2_000, 60)),
    ("Actor merge dialog: candidates for a duplicate", () => merges.GetMergeCandidatesAsync(twinActorId)),
    ("Actor Photos page: every photo", () => photos.GetGlobalPhotosAsync(new GlobalPhotoFilter())),
    ("Actor Photos page: the largest gallery", () => photos.GetGlobalPhotosAsync(new GlobalPhotoFilter(ActorId: photoActorId))),
    ("Tags list (with usage)", () => tags.GetTagsAsync()),
    ("Tag tree (API)", () => tags.GetTagTreeAsync()),
    ("Scene wall first page", () => scenes.GetPageAsync(new SceneWallFilter(), SceneWallSort.DateAdded, 0, 0, 60)),
    ("Highlight wall first page", () => scenes.GetHighlightPageAsync(new SceneWallFilter(), SceneWallSort.DateAdded, 0, 0, 60)),
    ("Apex wall first page", () => scenes.GetApexPageAsync(new SceneWallFilter(), SceneWallSort.DateAdded, 0, 0, 60)),
    // Release date is the Scenes page's default sort; the deep window is far into the clip-heavy profile's 80,000 to 136,000 clips.
    ("Scene wall by release date, first page", () => scenes.GetPageAsync(new SceneWallFilter(), SceneWallSort.ReleaseDate, 0, 0, 60)),
    ("Highlight wall by release date, first page", () => scenes.GetHighlightPageAsync(new SceneWallFilter(), SceneWallSort.ReleaseDate, 0, 0, 60)),
    ("Apex wall by release date, first page", () => scenes.GetApexPageAsync(new SceneWallFilter(), SceneWallSort.ReleaseDate, 0, 0, 60)),
    ("Scene wall by release date, deep window", () => scenes.GetPageAsync(new SceneWallFilter(), SceneWallSort.ReleaseDate, 0, 50_000, 60)),
    ("Scenes page: scene filter options", () => { wallOptions.Invalidate(); return scenes.GetOptionsAsync(includeHidden: true); }),
    ("Scenes page: highlight filter options", () => { wallOptions.Invalidate(); return scenes.GetHighlightOptionsAsync(); }),
    ("Scenes page: apex filter options", () => { wallOptions.Invalidate(); return scenes.GetApexOptionsAsync(); }),
    ("Scenes page: scene filter options, cached", () => scenes.GetOptionsAsync(includeHidden: true)),
    ("Play all: every scene", () => StartPlaylistAsync(ClipKind.Scene)),
    ("Play all: every highlight", () => StartPlaylistAsync(ClipKind.Highlight)),
    ("Play all: every apex", () => StartPlaylistAsync(ClipKind.Apex)),
    ("DeoVR: the scene list", () => deoVr.GetScenesAsync("http://localhost")),
    ("Movie: cast", () => detail.GetCastAsync(clipMovie)),
    ("Movie: scenes, highlights, apexes", () => clips.GetClipsAsync(clipMovieId)),
    ("Movie: missing highlight trickplay (40 highlights)", () => highlightTrickplay.EnsureQueuedAsync(clipMovieId)),
    ("Scenes of 60 movies", () => movieScenes.GetScenesForMoviesAsync(pageOfMovies)),
    ("Highlights of 60 movies", () => movieHighlights.GetHighlightsForMoviesAsync(pageOfMovies)),
    ("Actor page: first window of 60", () => filmography.GetWindowAsync(busyActorId, 0, 60)),
    ("Actor page: whole filmography", () => filmography.GetMoviesAsync(busyActorId)),
    ("Cleanup: build the queue", () => cleanup.BuildQueueAsync(CleanupOrder.OldestAdded)),
    ("Discover: every candidate", () => discovery.GetCandidatesAsync()),
    ("Discover API: first page", () => discovery.GetCandidatePageAsync(null, 0, 50)),
    ("Discover: candidates by studio", () => discovery.GetCandidateSectionsAsync()),
    ("Activity: torrents in the client", () => torrents.GetActiveAsync()),
    ("Statistics: overview", () => Statistics().GetOverviewAsync()),
    ("Statistics: library", () => Statistics().GetLibraryAsync()),
    ("Statistics: storage", () => Statistics().GetStorageAsync()),
    ("Statistics: actors", () => Statistics().GetActorsAsync()),
    ("Statistics: scenes", () => Statistics().GetScenesAsync()),
    ("Statistics: watched", () => Statistics().GetWatchedAsync()),
    // Both, as this year's is short in January, and last year's has the history before it only then.
    ("Statistics: recap of this year", () => Statistics().GetWrappedAsync(thisYear)),
    ("Statistics: recap of last year", () => Statistics().GetWrappedAsync(thisYear - 1)),
    ("Statistics: years with a recap", () => Statistics().GetWrappedYearsAsync()),
    ("Task: actor names for matching", async () => { await using var db = CreateContext(); await ActorMatching.LoadActorLookupsAsync(db); }),
    ("Task: every movie's main file (trickplay)", async () => { await using var db = CreateContext(); await TrickplayMainFiles.LoadAllWithLocalVideoAsync(db); }),
    ("Task: missing highlight trickplay, 500 movies", () => highlightTrickplay.EnsureQueuedForMoviesAsync(batchOfMovies)),
};

var writeCounter = 0;
Task ToggleNextFavoriteAsync() => ToggleFavoriteAsync(1 + Interlocked.Increment(ref writeCounter) % maxMovieId);
async Task ToggleFavoriteAsync(int id)
{
    await using var db = CreateContext();
    if (await db.Movies.FirstOrDefaultAsync(m => m.Id == id) is { } movie)
    {
        movie.IsFavorite = !movie.IsFavorite;
        await db.SaveChangesAsync();
    }
}
var writes = new List<(string Name, Func<Task> Run)>
{
    ("Write: image cache pair upsert", async () =>
    {
        var n = Interlocked.Increment(ref writeCounter);
        await using var db = CreateContext();
        await db.UpsertCachedImagePairAsync($"BENCH-{n % 500:D3}", "poster", 0, Guid.NewGuid(), Guid.NewGuid(), DateTime.UtcNow, 1, DateTime.UtcNow);
    }),
    ("Write: toggle favorite (tracked)", ToggleNextFavoriteAsync),
    ("Write: add + delete tag", async () =>
    {
        var n = Interlocked.Increment(ref writeCounter);
        await using var db = CreateContext();
        var tag = new Tag { Name = $"bench {n} {Guid.NewGuid():N}" };
        db.Tags.Add(tag);
        await db.SaveChangesAsync();
        db.Tags.Remove(tag);
        await db.SaveChangesAsync();
    }),
};

// Edits that touch a large part of the library. They take seconds, so they run a few times only, and stay out of the
// mixed load.
var heavyWrites = new List<(string Name, Func<Task> Run)>
{
    ("Heavy write: rename the most used tag, there and back", async () =>
    {
        var there = await tags.RenameAsync(topTagId, topTagName + " renamed");
        var back = await tags.RenameAsync(topTagId, topTagName);
        if (!there.Success || !back.Success) throw new InvalidOperationException(there.ErrorMessage ?? back.ErrorMessage);
    }),
    ("Heavy write: add and remove an alias, actor with the most names", async () =>
    {
        await actors.AddAliasAsync(aliasActorId, "Benchmark Alias");
        int aliasId;
        await using (var db = CreateContext())
        {
            aliasId = await db.ActorAliases.Where(a => a.ActorId == aliasActorId && a.Name == "Benchmark Alias").Select(a => a.Id).FirstAsync();
        }
        await actors.RemoveAliasAsync(aliasActorId, aliasId);
    }),
    ("Heavy write: add 5 tags to 500 movies, take them off again (bulk edit)", async () =>
    {
        var added = await bulkEdits.ApplyAsync(batchOfMovies, new MovieBulkEdit(AddTagIds: bulkTagIds));
        var removed = await bulkEdits.ApplyAsync(batchOfMovies, new MovieBulkEdit(RemoveTagIds: bulkTagIds));
        if (added.Results.Concat(removed.Results).FirstOrDefault(r => !r.Success) is { } failed) throw new InvalidOperationException(failed.ErrorMessage);
    }),
};
const string BlockingScenario = "Blocking: toggle favorites while the most used tag is renamed";
var measureBlocking = options.Only is null || Regex.IsMatch(BlockingScenario, options.Only, RegexOptions.IgnoreCase);

if (options.Only is { } only)
{
    var pattern = new Regex(only, RegexOptions.IgnoreCase);
    scenarios.RemoveAll(s => !pattern.IsMatch(s.Name));
    writes.RemoveAll(s => !pattern.IsMatch(s.Name));
    heavyWrites.RemoveAll(s => !pattern.IsMatch(s.Name));
}

Log("| Scenario | p50 ms | p95 ms | mean ms | round trips |");
Log("|---|---:|---:|---:|---:|");
foreach (var (name, run, heavy) in scenarios.Concat(writes).Select(s => (s.Name, s.Run, false)).Concat(heavyWrites.Select(s => (s.Name, s.Run, true))))
{
    var times = heavy ? await TimeAsync(run, 1, Math.Min(3, options.Iterations)) : await TimeAsync(run, options.Warmup, options.Iterations);
    counter.Sql = options.Sql is null ? null : [];
    var before = counter.RoundTrips;
    await run();
    Log($"| {name} | {Percentile(times, 0.50):F2} | {Percentile(times, 0.95):F2} | {times.Average():F2} | {counter.RoundTrips - before} |");
    if (options.Sql is not null)
    {
        await File.AppendAllTextAsync(options.Sql, $"-- ## {name}\n{string.Join(";\n\n", counter.Sql!)};\n\n");
        counter.Sql = null;
    }
}
Log("");

// What a heavy write costs everyone else: a save every few milliseconds while it runs, and how long each took. Not without a
// pause: each save of a movie the rename is about to write makes it start that chunk again.
if (measureBlocking)
{
    var waits = new List<double>();
    var renames = Stopwatch.StartNew();
    for (var round = 0; round < 3; round++)
    {
        var renaming = Task.Run(async () =>
        {
            await tags.RenameAsync(topTagId, topTagName + " renamed");
            await tags.RenameAsync(topTagId, topTagName);
        });
        while (!renaming.IsCompleted)
        {
            // All over the library, as users edit.
            var id = 1 + (int)(waits.Count * 7919L % maxMovieId);
            waits.AddRange(await TimeAsync(() => ToggleFavoriteAsync(id), 0, 1));
            await Task.Delay(20);
        }
        await renaming;
    }
    Log($"{BlockingScenario}: {waits.Count} saves, p50 {Percentile(waits, 0.5):F1} ms, p95 {Percentile(waits, 0.95):F1} ms, slowest {waits.Max():F0} ms; a rename took {renames.Elapsed.TotalMilliseconds / 6:F0} ms");
    Log("");
}

if (options.ScenariosOnly)
{
    contentRoot.Delete(recursive: true);
    await File.AppendAllTextAsync(options.Output, report.ToString());
    return 0;
}

// Throughput: many circuits browsing at once (a mix of the read scenarios), and many writers at once.
Log($"| Concurrent ({options.Concurrency} workers, {options.Seconds} s) | ops/s | p95 ms | errors |");
Log("|---|---:|---:|---:|");
foreach (var (name, pool) in new[] { ("Mixed reads", scenarios), ("Mixed writes", writes) }.Where(p => p.Item2.Count > 0))
{
    var (opsPerSecond, p95, errors) = await ThroughputAsync(pool, options.Concurrency, TimeSpan.FromSeconds(options.Seconds));
    Log($"| {name} | {opsPerSecond:F0} | {p95:F1} | {errors} |");
}
Log("");

// Backups: the snapshot the Database Backup task takes, and (with --restore-from <SQLite backup file>) restoring one
// into Postgres, which is also how an existing SQLite library moves to Postgres.
if (options.NoBackup)
{
    contentRoot.Delete(recursive: true);
    await File.AppendAllTextAsync(options.Output, report.ToString());
    return 0;
}
var work = Directory.CreateTempSubdirectory("javbuddy-bench-");
try
{
    var location = new BackupLocation(work.FullName, provider == DatabaseProvider.Sqlite
        ? new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder(options.Connection).DataSource : "", options.Connection, provider);
    var snapshotPath = Path.Combine(work.FullName, "snapshot.db");
    var snapshot = Stopwatch.StartNew();
    await BackupDatabase.SnapshotAsync(location, snapshotPath, default);
    Log($"Backup snapshot: {snapshot.Elapsed.TotalSeconds:F1} s ({new FileInfo(snapshotPath).Length / 1048576.0:F0} MB SQLite file)");
    if (options.RestoreFrom is { } restoreFrom && provider == DatabaseProvider.Postgres)
    {
        var copy = Path.Combine(work.FullName, "restore.db");
        File.Copy(restoreFrom, copy);
        var restore = Stopwatch.StartNew();
        await BackupDatabase.CheckRestorableIntoPostgresAsync(copy, options.Connection, default);
        var restored = await BackupDatabase.RestoreIntoPostgresAsync(copy, options.Connection, default);
        Log($"Restore SQLite backup into Postgres: {restore.Elapsed.TotalSeconds:F1} s ({restored:N0} rows, {restored / restore.Elapsed.TotalSeconds:N0} rows/s)");
    }
}
finally
{
    Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    work.Delete(recursive: true);
    contentRoot.Delete(recursive: true);
}
Log("");

await File.AppendAllTextAsync(options.Output, report.ToString());
Console.WriteLine($"Appended to {Path.GetFullPath(options.Output)}");
return 0;

static async Task<List<double>> TimeAsync(Func<Task> run, int warmup, int iterations)
{
    for (var i = 0; i < warmup; i++) await run();
    var times = new List<double>(iterations);
    for (var i = 0; i < iterations; i++)
    {
        var watch = Stopwatch.StartNew();
        await run();
        times.Add(watch.Elapsed.TotalMilliseconds);
    }
    return times;
}

static double Percentile(List<double> values, double p)
{
    var sorted = values.Order().ToList();
    return sorted[(int)Math.Min(sorted.Count - 1, Math.Ceiling(p * sorted.Count) - 1)];
}

static async Task<(double OpsPerSecond, double P95, int Errors)> ThroughputAsync(
    List<(string Name, Func<Task> Run)> pool, int workers, TimeSpan duration)
{
    var stop = Stopwatch.StartNew();
    var latencies = new System.Collections.Concurrent.ConcurrentBag<double>();
    var errors = 0;
    await Task.WhenAll(Enumerable.Range(0, workers).Select(worker => Task.Run(async () =>
    {
        var next = worker;
        while (stop.Elapsed < duration)
        {
            var watch = Stopwatch.StartNew();
            try
            {
                await pool[next++ % pool.Count].Run();
                latencies.Add(watch.Elapsed.TotalMilliseconds);
            }
            catch (Exception)
            {
                Interlocked.Increment(ref errors);
            }
        }
    })));
    var all = latencies.ToList();
    return (all.Count / stop.Elapsed.TotalSeconds, all.Count == 0 ? 0 : Percentile(all, 0.95), errors);
}

internal sealed class Factory(Func<AppDbContext> create) : IDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext() => create();
}

internal sealed record Options(string Provider, string Connection, bool Seed, double Scale, int Iterations, int Warmup,
    int Concurrency, int Seconds, string? Label, string Output, string? RestoreFrom, string? Only, string? Sql, bool ScenariosOnly, bool NoBackup,
    string Profile)
{
    public static Options Parse(string[] args)
    {
        string? Value(string name) => args.SkipWhile(a => a != name).Skip(1).FirstOrDefault();
        return new Options(
            Value("--provider") ?? "sqlite",
            Value("--connection") ?? throw new ArgumentException("--connection is required."),
            args.Contains("--seed"),
            double.Parse(Value("--scale") ?? "1", CultureInfo.InvariantCulture),
            int.Parse(Value("--iterations") ?? "30", CultureInfo.InvariantCulture),
            int.Parse(Value("--warmup") ?? "3", CultureInfo.InvariantCulture),
            int.Parse(Value("--concurrency") ?? "16", CultureInfo.InvariantCulture),
            int.Parse(Value("--seconds") ?? "15", CultureInfo.InvariantCulture),
            Value("--label"),
            Value("--output") ?? "benchmark-results.md",
            Value("--restore-from"),
            Value("--only"),
            Value("--sql"),
            args.Contains("--scenarios-only"),
            args.Contains("--no-backup"),
            Value("--profile") ?? "typical");
    }
}

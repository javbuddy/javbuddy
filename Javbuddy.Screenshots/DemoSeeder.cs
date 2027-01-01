using System.IO.Compression;
using System.Text.Json;
using System.Xml.Linq;
using Javbuddy.Data;
using Javbuddy.E2ETests.Fixtures;
using Javbuddy.E2ETests.Support;
using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Backups;
using Javbuddy.Services.Images;
using Javbuddy.Services.MovieDiscovery;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Nfo;
using Javbuddy.Services.SceneMedia;
using Javbuddy.Services.Scenes;
using Javbuddy.Services.Settings;
using Javbuddy.Services.Statistics;
using Javbuddy.Services.Tags;
using Javbuddy.Services.Tasks;
using Javbuddy.Services.Trickplay;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Javbuddy.Screenshots;

/// <summary>Fills the running app: its own library scan imports the folders, its own services add the clips and generate their
/// pictures, and what takes years to come together (dates, watch history, savings) is written to the database.</summary>
internal sealed class DemoSeeder(JavbuddyAppFactory app, DemoLibrary library, DemoServices services)
{
    /// <summary>No such host exists; <see cref="ScreenshotBrowser"/> answers for it.</summary>
    public static string CoverUrl(DemoMovie movie) => $"https://covers.example/{movie.Code}.jpg";

    private const int HistoryDays = 400;

    private static readonly DateTime RecapStart = new(DemoData.RecapYear, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>Those the recap's year discovers.</summary>
    private static readonly IReadOnlyList<DemoActor> NewActors = [.. DemoData.Actors.Where((_, i) => i is 4 or 5 or 7 or 9)];

    private readonly Random random = new(42);
    private Dictionary<string, int> movieIds = [];
    private Dictionary<string, int> actorIds = [];
    private Dictionary<string, int> tagIds = [];

    public async Task SeedAsync()
    {
        await SaveSettingsAsync();
        // The scan links the cast only to actors that are there already.
        await SaveActorsAsync();
        await ScanLibraryAsync();
        await SaveOwnedMoviesAsync();
        await SaveWantedMoviesAsync();
        Console.WriteLine("Adding scenes, highlights and apexes");
        await AddClipsAsync();
        await SaveWatchHistoryAsync();
        await SaveRecapHistoryAsync();
        await SaveSpaceSavingsAsync();
        await SaveDiscoveriesAsync();
        await MakeNfoConflictAsync();
        await services.SeedDownloadsAsync(app, movieIds);
        await SaveTaskHistoryAsync();
        await SaveBackupsAsync();
        Console.WriteLine("Generating previews and trickplay");
        await GenerateMediaAsync();
    }

    private Task<AppDbContext> OpenAsync() => app.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync();

    private async Task WithAsync<T>(Func<T, Task> act) where T : notnull
    {
        using var scope = app.Services.CreateScope();
        await act(scope.ServiceProvider.GetRequiredService<T>());
    }

    private async Task SaveSettingsAsync()
    {
        await using (var db = await OpenAsync())
        {
            // The library brings its own pictures, and only a few movies need trickplay.
            db.NewMovieArtworkSettings.Add(new NewMovieArtworkSettings { GenerateExtraFanart = false, GeneratePosterAndFanart = false });
            db.TrickplaySettings.Add(new TrickplaySettings { GenerateForNewFiles = false });
            db.AutomaticSortSettings.Add(new AutomaticSortSettings { PrepareFinished = false, SeedRules = [new SeedRule { Tracker = DemoServices.PrivateTracker, Ratio = 5, Days = 30 }] });
            db.R18DevSettings.Add(new R18DevSettings { Enabled = true, LastImportedAt = DateTime.UtcNow.AddDays(-1) });
            await db.SaveChangesAsync();
        }
        await WithAsync<IConnectionSettingsSaveService>(async settings =>
        {
            await settings.SaveLocalLibraryAsync(new LocalLibrarySettings { RootPaths = $"{library.MoviesRoot}\n{library.VrRoot}" });
            await services.SaveConnectionsAsync(settings);
        });

        R18DevDumpSeeding.Write(app.Services, DemoData.Owned.Concat(DemoData.Wanted).Concat(DemoData.Untracked).Select(m =>
            new R18DevDumpSeeding.Release(m.Code, m.Studio.Name, m.Released.ToString("yyyy-MM-dd"), m.Title, CoverUrl(m), [.. m.Cast.Select(a => a.Name)])));
    }

    private Task ScanLibraryAsync() => WithAsync<IEnumerable<IScheduledTask>>(async tasks =>
    {
        Console.WriteLine("Scanning the library: " + await tasks.Single(t => t.Slug == "library-rescan").RunAsync(CancellationToken.None, new Progress<TaskProgress>()));
        await using var db = await OpenAsync();
        movieIds = await db.Movies.ToDictionaryAsync(m => m.Code, m => m.Id);
        tagIds = await db.Tags.ToDictionaryAsync(t => t.Name, t => t.Id);
        if (movieIds.Count != DemoData.Owned.Count) throw new InvalidOperationException($"The scan found {movieIds.Count} movies instead of {DemoData.Owned.Count}.");
    });

    private async Task SaveActorsAsync()
    {
        await using (var db = await OpenAsync())
        {
            var actors = DemoData.Actors.Select(a => (Demo: a, Actor: new Actor { FirstName = a.FirstName, LastName = a.LastName })).ToList();
            foreach (var ((demo, actor), index) in actors.Select((a, i) => (a, i)))
            {
                actor.CreatedAt = DemoData.Today.AddYears(-3);
                actor.IsFavorite = demo.IsFavorite;
                actor.FavoritedAt = demo.IsFavorite ? DemoData.Today.AddYears(-1) : null;
                actor.IsRetired = demo.IsRetired;
                if (!demo.HasMetadata) continue;
                (actor.JapaneseNameKanji, actor.JapaneseNameKana) = (demo.Kanji, demo.Kana);
                (actor.HeightCm, actor.CupSize, actor.Bust, actor.Waist, actor.Hips) = (demo.HeightCm, demo.Cup, demo.Bust, demo.Waist, demo.Hips);
                // No birthday around today, which would put a cake next to the name.
                actor.BirthDate = new DateTime(demo.BirthYear, 1, 1).AddDays((DemoData.Today.DayOfYear + 90 + 17 * index) % 360);
            }
            db.Actors.AddRange(actors.Select(a => a.Actor));
            await db.SaveChangesAsync();
            actorIds = actors.ToDictionary(a => a.Demo.Name, a => a.Actor.Id);
        }

        await WithAsync<IActorImageCacheService>(async images =>
        {
            foreach (var (demo, index) in DemoData.Actors.Select((a, i) => (a, i)))
            {
                await images.SaveCustomImageAsync(actorIds[demo.Name], DemoArt.Portrait(200 + 36 * index));
            }
        });
        await WithAsync<IActorPhotoService>(async photos =>
        {
            (int Width, int Height)[] shapes = [(800, 1000), (900, 1000), (1400, 1000), (900, 1000), (800, 1000), (1300, 1000), (900, 1000), (800, 1000)];
            foreach (var (demo, hue) in new[] { (DemoData.Hana, 330f), (DemoData.Sora, 210f) })
            {
                var album = (await photos.CreateAlbumAsync(actorIds[demo.Name], "Portraits")).Album!;
                var items = shapes.Select((s, i) => (ActorPhotoUploadItem)DemoArt.Photo($"{demo.FirstName} {i + 1}", (hue + 40 * i) % 360, s.Width, s.Height)).ToList();
                await photos.UploadAsync(actorIds[demo.Name], items[..5], null);
                await photos.UploadAsync(actorIds[demo.Name], items[5..], album.Id);
            }
        });
    }

    private async Task SaveOwnedMoviesAsync()
    {
        await using var db = await OpenAsync();
        var movies = await db.Movies.Include(m => m.MovieFiles).AsSplitQuery().ToDictionaryAsync(m => m.Code);
        foreach (var (demo, index) in DemoData.Owned.Select((m, i) => (m, i)))
        {
            var movie = movies[demo.Code];
            var file = movie.MovieFiles.Single();
            movie.CreatedAt = demo.Added;
            movie.FileAddedAt = file.FileAddedAt = demo.Added;
            movie.IsFavorite = index % 13 == 0;
            movie.FavoritedAt = movie.IsFavorite ? demo.Added.AddDays(2) : null;
            movie.LastReviewedAt = index % 5 == 4 ? demo.Added.AddDays(3) : null;
            // The videos are small and all of one codec, so that they are made and played quickly.
            var kbps = (int)(demo.Size * 8 / 1000 / demo.Seconds);
            (movie.MediaWidth, movie.MediaHeight, movie.MediaVideoCodec, movie.MediaScanType) = (demo.Width, demo.Height, demo.Codec, "Progressive");
            (file.Width, file.Height, file.VideoCodec, file.ScanType) = (demo.Width, demo.Height, demo.Codec, "Progressive");
            movie.MediaContainerFormat = file.ContainerFormat = "MPEG-4";
            movie.MediaOverallBitRateKbps = file.OverallBitRateKbps = kbps;
            movie.MediaVideoBitRateKbps = file.VideoBitRateKbps = kbps - 190;
            movie.VrType = file.VrType = demo.IsVr ? "VR180 SBS" : null;
        }

        foreach (var tag in await db.Tags.ToListAsync())
        {
            tag.NeedsReview = DemoData.GenresToReview.Contains(tag.Name);
            tag.CreatedAt = DemoData.Today.AddDays(tag.NeedsReview ? -9 : -300 - 9 * tag.Id);
        }
        await db.SaveChangesAsync();
    }

    private async Task SaveWantedMoviesAsync()
    {
        await using var db = await OpenAsync();
        foreach (var demo in DemoData.Wanted)
        {
            var movie = new Movie
            {
                Code = demo.Code,
                Status = MovieStatus.Missing,
                CreatedAt = demo.Added,
                MetaTitle = demo.Title,
                MetaDescription = "A made-up movie for Javbuddy's documentation.",
                MetaStudio = demo.Studio.Name,
                MetaLabel = demo.Studio.Name,
                MetaReleaseDate = demo.Released,
                MetaRuntimeMinutes = demo.Minutes,
                MetaActresses = string.Join(", ", demo.Cast.Select(a => a.Name)),
                MetaGenres = string.Join(", ", demo.Genres),
                MetaCoverUrl = CoverUrl(demo),
                MetaSourceName = "r18dev",
                MetaFetchedAt = demo.Added,
            };
            foreach (var genre in demo.Genres) movie.MovieTags.Add(new MovieTag { TagId = tagIds[genre] });
            db.Movies.Add(movie);
            await db.SaveChangesAsync();
            await MovieActorAssociation.SynchronizeAsync(db, movie);
            await db.SaveChangesAsync();
            movieIds[demo.Code] = movie.Id;
        }

        // What the hourly search for wanted movies has found so far.
        foreach (var (demo, index) in DemoData.Wanted.Select((m, i) => (m, i)))
        {
            var isOut = demo.Released <= DemoData.Today;
            var found = isOut && index % 3 != 0;
            db.MovieReleaseChecks.Add(new MovieReleaseCheck
            {
                MovieId = movieIds[demo.Code],
                LastSearchedAt = DateTime.UtcNow.AddMinutes(-20 - 35 * index),
                LastTriedAt = DateTime.UtcNow.AddMinutes(-20 - 35 * index),
                ReleaseCount = found ? 1 + index % 5 : 0,
                BestSeeders = found ? 7 + 13 * index % 60 : 0,
                FirstFoundAt = found ? DateTime.UtcNow.AddDays(-index) : null,
                NothingFoundSince = found ? null : demo.Added,
                IsNew = found,
            });
        }
        await db.SaveChangesAsync();
    }

    /// <summary>Undoes that opening a wanted movie takes its releases off the sidebar's count.</summary>
    public async Task MarkReleasesNewAsync()
    {
        await using var db = await OpenAsync();
        await db.MovieReleaseChecks.Where(c => c.ReleaseCount > 0).ExecuteUpdateAsync(u => u.SetProperty(c => c.IsNew, true));
    }

    // Few of Sora's, whose page shows all of the actor's clips.
    private static bool HasScenes(DemoMovie movie, int index) =>
        movie.Code is DemoData.Featured or DemoData.SceneRemoval || (!movie.Cast.Contains(DemoData.Sora) && (index % 3 != 2 || index < 15));

    private async Task AddClipsAsync()
    {
        foreach (var (movie, index) in DemoData.Owned.Select((m, i) => (m, i)).Where(m => HasScenes(m.m, m.i)))
        {
            using var scope = app.Services.CreateScope();
            var scenes = scope.ServiceProvider.GetRequiredService<IMovieSceneService>();
            var highlights = scope.ServiceProvider.GetRequiredService<IMovieHighlightService>();
            var apexes = scope.ServiceProvider.GetRequiredService<IMovieApexService>();
            var id = movieIds[movie.Code];

            async Task Scene(double start, double end, string title, IEnumerable<DemoActor> cast, bool favorite, params string[] tags)
            {
                var added = await scenes.AddSceneAsync(id, start, end, title);
                if (added.SceneId is not { } sceneId) throw new InvalidOperationException($"{movie.Code}: {added.ErrorMessage}");
                await scenes.SetSceneActorsAsync(sceneId, [.. cast.Select(a => actorIds[a.Name])]);
                foreach (var tag in tags) await scenes.AddSceneTagAsync(sceneId, tagIds[tag]);
                if (favorite) await scenes.ToggleFavoriteAsync(sceneId);
            }

            async Task Highlight(double start, double end, string title, bool favorite, params string[] tags)
            {
                var added = await highlights.AddHighlightAsync(id, start, end, title, [.. tags.Select(t => tagIds[t])]);
                if (added.HighlightId is not { } highlightId) throw new InvalidOperationException($"{movie.Code}: {added.ErrorMessage}");
                if (favorite) await highlights.ToggleFavoriteAsync(highlightId);
            }

            async Task Apex(double at, bool favorite, params string[] tags)
            {
                var added = await apexes.AddApexAsync(id, at, [.. tags.Select(t => tagIds[t])]);
                if (!added.Success) throw new InvalidOperationException($"{movie.Code}: {added.ErrorMessage}");
                if (!favorite) return;
                await using var db = await OpenAsync();
                await apexes.ToggleFavoriteAsync(await db.MovieApexes.Where(a => a.MovieId == id && a.Seconds == at).Select(a => a.Id).SingleAsync());
            }

            static double At(int hours, int minutes, int seconds = 0) => hours * 3600 + minutes * 60 + seconds;

            switch (movie.Code)
            {
                case DemoData.Featured:
                    await Scene(0, At(0, 24), "Opening", [DemoData.Sora], false, "Office");
                    await Scene(At(0, 24), At(1, 22), "Main story", [DemoData.Hana, DemoData.Sora], true, "Drama", "Mystery");
                    await Scene(At(1, 22), At(1, 58), "Finale", [DemoData.Hana], false, "Drama");
                    // The first highlight and apex are the ones Shots points at.
                    await Highlight(At(0, 29), At(0, 33), "Best moment", true, "Drama");
                    await Highlight(At(1, 2), At(1, 5), "Plot twist", false, "Mystery");
                    await Highlight(At(1, 44), At(1, 47), "Closing scene", false, "Drama");
                    await Apex(At(0, 31, 10), true, "Drama");
                    await Apex(At(1, 3, 40), false, "Mystery");
                    await Apex(At(1, 45, 30), false, "Drama");
                    break;
                case DemoData.SceneRemoval:
                    await Scene(At(0, 2, 30), At(0, 18, 50), "Opening", [DemoData.Hana], false);
                    await Scene(At(0, 18, 50), At(0, 36), "Interview", [], false);
                    await Scene(At(0, 36), At(1, 10), "Main story", [DemoData.Sora, DemoData.Hana], true);
                    await Scene(At(1, 10), At(1, 24), "Interlude", [DemoData.Sora], false);
                    await Scene(At(1, 24), At(1, 53), "Finale", [DemoData.Hana, DemoData.Riko], false);
                    await Highlight(At(0, 45), At(0, 48), "Best moment", true);
                    await Highlight(At(1, 41), At(1, 43), "Closing scene", false);
                    await Apex(At(1, 42), false);
                    break;
                default:
                    var first = Math.Round(movie.Seconds * (0.22 + random.NextDouble() * 0.12));
                    var second = Math.Round(movie.Seconds * (0.62 + random.NextDouble() * 0.14));
                    await Scene(0, first, "Opening", movie.Cast.Take(1), index % 7 == 3, movie.Genres[0]);
                    await Scene(first, second, "Main story", movie.Cast, index % 4 == 1, movie.Genres[1]);
                    await Scene(second, movie.Seconds, "Finale", movie.Cast.TakeLast(1), index % 9 == 5, movie.Genres[^1]);
                    if (index % 5 != 3) await Highlight(first + 300, first + 420, "Best moment", index % 3 == 0, movie.Genres[1]);
                    if (index % 4 == 0) await Highlight(second + 200, second + 290, "Closing scene", false, movie.Genres[0]);
                    if (index % 4 != 1) await Apex(first + 370, index % 6 == 0, movie.Genres[1]);
                    if (index % 3 == 0) await Apex(second + 240, false, movie.Genres[0]);
                    break;
            }
        }

        await WithAsync<IActorTagService>(async actorTags =>
        {
            foreach (var (actor, name) in new[] { (DemoData.Sora, "Glasses"), (DemoData.Hana, "Long hair") })
            {
                var created = await actorTags.CreateActorTagAsync(name);
                if (created.Tag is not { } tag) throw new InvalidOperationException($"{name}: {created.ErrorMessage}");
                var added = await actorTags.SetAsync(ActorTagLevel.Movie, movieIds[DemoData.Featured], actorIds[actor.Name], [tag.Id]);
                if (!added.Success) throw new InvalidOperationException($"{name}: {added.ErrorMessage}");
            }
        });

        await using var context = await OpenAsync();
        foreach (var (movie, index) in DemoData.Owned.Select((m, i) => (m, i)))
        {
            var id = movieIds[movie.Code];
            var made = movie.Added.AddDays(1);
            await context.Scenes.Where(s => s.MovieId == id).ExecuteUpdateAsync(u => u.SetProperty(s => s.CreatedAt, made));
            await context.MovieHighlights.Where(s => s.MovieId == id).ExecuteUpdateAsync(u => u.SetProperty(s => s.CreatedAt, made));
            await context.MovieApexes.Where(s => s.MovieId == id).ExecuteUpdateAsync(u => u.SetProperty(s => s.CreatedAt, made));
        }
    }

    /// <summary>Not before it was added, and one with a new actor not before the recap's year. In January, the days of
    /// <see cref="HistoryDays"/> begin before that.</summary>
    private static bool CanBeWatched(DemoMovie movie, DateTime date) => movie.Added < date && (date >= RecapStart || !movie.Cast.Any(NewActors.Contains));

    private async Task SaveWatchHistoryAsync()
    {
        await using var db = await OpenAsync();
        var scenes = (await db.Scenes.AsNoTracking().ToListAsync()).ToLookup(s => s.MovieId);
        for (var day = HistoryDays; day > 0; day--)
        {
            // More on weekends, and more lately.
            var date = DemoData.Today.AddDays(-day);
            var chance = (date.DayOfWeek is DayOfWeek.Friday or DayOfWeek.Saturday or DayOfWeek.Sunday ? 0.6 : 0.25) * (1.2 - day / 700.0);
            if (random.NextDouble() > chance) continue;
            for (var i = random.Next(1, 4); i > 0; i--)
            {
                var watchable = DemoData.Owned.Where(m => CanBeWatched(m, date)).ToList();
                // Some movies are watched again and again.
                var movie = watchable[(int)(watchable.Count * Math.Pow(random.NextDouble(), 2.2))];
                var id = movieIds[movie.Code];
                var ofMovie = scenes[id].ToList();
                var scene = ofMovie.Count > 0 && random.Next(2) == 0 ? ofMovie[random.Next(ofMovie.Count)] : null;
                var playback = PlaybackOf(movie, date.AddHours(17 + random.NextDouble() * 6), scene is null ? PlaybackKind.Movie : PlaybackKind.Scene, scene?.EndSeconds!.Value - scene?.StartSeconds);
                playback.SceneId = scene?.Id;
                playback.SecondsPlayed = Math.Round((playback.ClipSeconds ?? movie.Seconds) * (0.25 + 0.75 * random.NextDouble()));
                db.MoviePlaybacks.Add(playback);
            }
        }
        await db.SaveChangesAsync();
    }

    /// <summary>What the recap of last year has to tell beyond that: the rest of the year, highlights and apexes, a birthday, and
    /// a history before it, in which some of the actors don't appear yet.</summary>
    private async Task SaveRecapHistoryAsync()
    {
        // Its own, so that the other pages stay the same.
        var random = new Random(586);
        var start = RecapStart;
        await using var db = await OpenAsync();
        var scenes = (await db.Scenes.AsNoTracking().ToListAsync()).ToLookup(s => s.MovieId);
        var highlights = (await db.MovieHighlights.AsNoTracking().ToListAsync()).ToLookup(h => h.MovieId);
        var apexes = (await db.MovieApexes.AsNoTracking().ToListAsync()).ToLookup(a => a.MovieId);

        // The older a movie, the less often; the first few get most of it.
        DemoMovie? Pick(DateTime date, double favorites, Func<DemoMovie, bool>? with = null)
        {
            var choice = DemoData.Owned.Where(m => CanBeWatched(m, date) && with?.Invoke(m) != false).ToList();
            return choice.Count == 0 ? null : choice[(int)(choice.Count * Math.Pow(random.NextDouble(), favorites))];
        }

        for (var date = start.AddYears(-1); date < DemoData.Today.AddDays(-HistoryDays); date = date.AddDays(1))
        {
            var weekend = date.DayOfWeek is DayOfWeek.Friday or DayOfWeek.Saturday or DayOfWeek.Sunday;
            if (random.NextDouble() > (weekend ? 0.7 : 0.3) * (date < start ? 0.4 : 1)) continue;
            for (var i = random.Next(1, 4); i > 0; i--)
            {
                if (Pick(date, 2) is not { } movie) continue;
                var ofMovie = scenes[movieIds[movie.Code]].ToList();
                var scene = ofMovie.Count > 0 && random.Next(3) == 0 ? ofMovie[random.Next(ofMovie.Count)] : null;
                var hour = weekend && random.Next(5) == 0 ? 9 + random.NextDouble() * 3 : 18 + random.NextDouble() * 5;
                var playback = PlaybackOf(movie, date.AddHours(hour), scene is null ? PlaybackKind.Movie : PlaybackKind.Scene, scene?.EndSeconds!.Value - scene?.StartSeconds);
                playback.SceneId = scene?.Id;
                playback.SecondsPlayed = Math.Round((playback.ClipSeconds ?? movie.Seconds) * (0.4 + 0.6 * random.NextDouble()));
                db.MoviePlaybacks.Add(playback);
            }
        }

        for (var date = start; date < start.AddYears(1); date = date.AddDays(1))
        {
            if (random.NextDouble() > 0.25) continue;
            var at = date.AddHours(20 + random.NextDouble() * 3);
            if (random.Next(2) == 0)
            {
                if (Pick(date, 4, m => highlights[movieIds[m.Code]].Any()) is not { } movie) continue;
                var highlight = highlights[movieIds[movie.Code]].First();
                var playback = PlaybackOf(movie, at, PlaybackKind.Highlight, highlight.EndSeconds - highlight.StartSeconds);
                playback.HighlightId = highlight.Id;
                db.MoviePlaybacks.Add(playback);
            }
            else
            {
                if (Pick(date, 4, m => apexes[movieIds[m.Code]].Any()) is not { } movie) continue;
                var playback = PlaybackOf(movie, at, PlaybackKind.Apex, 15);
                playback.Apexes.Add(new MoviePlaybackApex { ApexId = apexes[movieIds[movie.Code]].First().Id });
                db.MoviePlaybacks.Add(playback);
            }
        }

        var born = (await db.Actors.AsNoTracking().SingleAsync(a => a.Id == actorIds[DemoData.Hana.Name])).BirthDate!.Value;
        var birthday = born.AddYears(DemoData.RecapYear - born.Year);
        foreach (var (movie, i) in DemoData.Owned.Where(m => m.Added < birthday && m.Cast.Contains(DemoData.Hana)).Take(3).Select((m, i) => (m, i)))
        {
            db.MoviePlaybacks.Add(PlaybackOf(movie, birthday.AddHours(15 + 2.75 * i), PlaybackKind.Movie, null));
        }
        await db.SaveChangesAsync();
    }

    /// <summary>One from beginning to end.</summary>
    private MoviePlayback PlaybackOf(DemoMovie movie, DateTime at, PlaybackKind kind, double? clipSeconds) => new()
    {
        MovieId = movieIds[movie.Code],
        MovieCode = movie.Code,
        MovieTitle = movie.Title,
        MovieSeconds = movie.Seconds,
        Source = PlaybackSource.Browser,
        Kind = kind,
        ClipSeconds = clipSeconds,
        StartedAt = at,
        SecondsPlayed = clipSeconds ?? movie.Seconds,
    };

    private async Task SaveSpaceSavingsAsync()
    {
        await using var db = await OpenAsync();
        foreach (var movie in DemoData.Owned.Where((_, i) => i % 9 == 6))
        {
            var share = 0.12 + random.NextDouble() * 0.3;
            var original = movie.Seconds / (1 - share);
            db.CompletedSceneRemovals.Add(new CompletedSceneRemoval
            {
                MovieId = movieIds[movie.Code],
                OriginalBytes = (long)(movie.Size / (1 - share)),
                NewBytes = movie.Size,
                OriginalDurationSeconds = original,
                NewDurationSeconds = movie.Seconds,
                RemovedSceneSeconds = original - movie.Seconds,
                RemovedScenes = random.Next(1, 4),
                RemovedAt = DemoData.Today.AddDays(-random.Next(5, 330)),
            });
        }
        for (var i = 0; i < 9; i++)
        {
            var code = $"{DemoData.Studios[i % 5].Prefix}-{31 + 7 * i}";
            db.MovieFileDeletions.Add(new MovieFileDeletion { Code = code, FreedBytes = random.NextInt64(3_000_000_000, 14_000_000_000), DeletedAt = DemoData.Today.AddDays(-20 - 36 * i) });
        }
        await db.SaveChangesAsync();
    }

    private async Task SaveDiscoveriesAsync()
    {
        await using var db = await OpenAsync();
        db.DiscoveredMovieCandidates.AddRange(DemoData.Discovered.Select(m => new DiscoveredMovieCandidate
        {
            Code = m.Code,
            Title = m.Title,
            Studio = m.Studio.Name,
            SourceName = m.Studio.Name,
            CoverImageUrl = CoverUrl(m),
            GalleryImageUrls = [.. Enumerable.Range(1, 10).Select(i => CoverUrl(m).Replace(".jpg", $"-still-{i}.jpg"))],
            ActressNames = [.. m.Cast.Select(a => a.Name)],
            ReleaseDate = m.Released,
            IsUpcoming = m.Released > DemoData.Today,
            FirstSeenAt = DateTime.UtcNow.AddDays(-2),
            LastSeenAt = DateTime.UtcNow.AddDays(-2),
        }));
        await db.SaveChangesAsync();
    }

    /// <summary>Changes the title and the description on both sides, and gives Javbuddy a director the file doesn't have.</summary>
    private async Task MakeNfoConflictAsync()
    {
        var movie = DemoData.Movie(DemoData.NfoConflict);
        var id = movieIds[movie.Code];
        await using (var db = await OpenAsync())
        {
            await db.Movies.Where(m => m.Id == id).ExecuteUpdateAsync(u => u
                .SetProperty(m => m.MetaTitle, movie.Title + " (Extended)")
                .SetProperty(m => m.MetaDescription, "A made-up movie, reworded in Javbuddy's metadata editor.")
                .SetProperty(m => m.MetaDirector, "Demo Director"));
        }
        var nfo = XDocument.Load(library.NfoOf(movie));
        nfo.Root!.Element("title")!.Value = movie.Title + ": Folded Letters";
        nfo.Root.Element("plot")!.Value = "A made-up movie, reworded in the .nfo by another program.";
        nfo.Save(library.NfoOf(movie));
        await WithAsync<INfoSyncService>(async nfos => await nfos.CheckMovieNfoConflictAsync(id));
    }

    private async Task SaveBackupsAsync()
    {
        var folder = app.Services.GetRequiredService<IConfiguration>()["Backup:Path"]!;
        (BackupKind Kind, double HoursAgo, int MoviesLess)[] backups =
        [
            (BackupKind.Auto, 8.2, 0), (BackupKind.Auto, 32.2, 0), (BackupKind.Auto, 56.2, 1), (BackupKind.Manual, 77.4, 1), (BackupKind.PreUpgrade, 175.6, 2),
        ];
        foreach (var (kind, hoursAgo, less) in backups)
        {
            BackupEntry backup = null!;
            await WithAsync<IBackupService>(async service => backup = await service.CreateAsync(kind));
            var created = DateTime.UtcNow.AddHours(-hoursAgo);
            var manifest = backup.Manifest with { CreatedUtc = created, Movies = backup.Manifest.Movies - less, Scenes = backup.Manifest.Scenes - 3 * less };
            var path = Path.Combine(folder, backup.FileName);
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Update))
            {
                zip.GetEntry(BackupArchive.ManifestEntryName)!.Delete();
                await using var entry = zip.CreateEntry(BackupArchive.ManifestEntryName).Open();
                await JsonSerializer.SerializeAsync(entry, manifest);
            }
            File.Move(path, Path.Combine(folder, BackupArchive.FileName(kind, created)));
        }
    }

    private async Task SaveTaskHistoryAsync()
    {
        using var scope = app.Services.CreateScope();
        await using var db = await OpenAsync();
        await db.ScheduledTaskRuns.ExecuteDeleteAsync();
        (string Slug, double HoursAgo, double Seconds, string Summary)[] runs =
        [
            ("jellyfin-link-sync", 3.1, 1, "checked 120, linked 118"),
            ("image-cache", 5.2, 37, "checked 1,284 images, converted 6"),
            ("r18dev-dump-import", 26, 411, "imported the r18.dev dump"),
            ("library-rescan", 2.1, 11, $"{DemoData.Owned.Count} folders scanned, 0 new movie(s) imported"),
            ("movie-discovery-scan", 50, 74, $"found {DemoData.Discovered.Count} new releases"),
            ("wanted-release-search", 0.4, 9, "searched for 6 wanted movies"),
            ("trickplay-backfill", 6.3, 2, "queued 0 movies, 120 already had trickplay"),
            ("library-maintenance", 9.4, 6, "nothing to clean up"),
            ("database-maintenance", 52, 2, "optimized the database"),
            ("database-backup", 8.2, 1, "backup created"),
        ];
        var known = scope.ServiceProvider.GetServices<IScheduledTask>().Where(t => t.RecordRunHistory).ToList();
        foreach (var task in known)
        {
            var (_, hoursAgo, seconds, summary) = runs.FirstOrDefault(r => r.Slug == task.Slug, (task.Slug, 4, 3, "done"));
            var started = DateTime.UtcNow.AddHours(-hoursAgo);
            var isRescan = task.Slug == "library-rescan";
            db.ScheduledTaskRuns.Add(new ScheduledTaskRun
            {
                TaskName = task.Name,
                QueuedAt = started,
                StartedAt = started,
                EndedAt = started.AddSeconds(seconds),
                Success = true,
                Outcome = ScheduledTaskOutcome.Succeeded,
                ResultSummary = summary,
                ProgressCurrent = isRescan ? DemoData.Owned.Count : null,
                ProgressTotal = isRescan ? DemoData.Owned.Count : null,
            });
        }
        await db.SaveChangesAsync();

        // Else Discover says that discovery is off. Only now, since the scan's recent run above keeps it from starting.
        await WithAsync<IDiscoverySettingsService>(async settings => await settings.SaveAsync(new Dictionary<string, bool> { [(await settings.GetSourcesAsync())[0].SourceName] = true }));
    }

    /// <summary>For the movies whose clips are in a picture: the latest, and those of the actor whose page is shown.</summary>
    private async Task GenerateMediaAsync()
    {
        var shown = DemoData.Owned.Where((m, i) => i < 15 || m.Cast.Contains(DemoData.Sora)).Select(m => movieIds[m.Code]).ToList();
        await using var db = await OpenAsync();
        var scenes = await db.Scenes.Where(c => shown.Contains(c.MovieId)).Select(c => c.Id).ToListAsync();
        var highlights = await db.MovieHighlights.Where(c => shown.Contains(c.MovieId)).Select(c => c.Id).ToListAsync();
        var apexes = await db.MovieApexes.Where(c => shown.Contains(c.MovieId)).Select(c => c.Id).ToListAsync();
        // The clips on the recap's card.
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var recap = await scope.ServiceProvider.GetRequiredService<ILibraryStatisticsService>().GetWrappedAsync(DemoData.RecapYear);
            var top = recap!.Clips!.Parts.SelectMany(p => p.Top).ToLookup(c => c.Kind, c => c.Id);
            scenes = [.. scenes.Union(top[PlaybackKind.Scene])];
            highlights = [.. highlights.Union(top[PlaybackKind.Highlight])];
            apexes = [.. apexes.Union(top[PlaybackKind.Apex])];
        }
        var jobs = scenes.Select(id => (Func<Task>)(() => WithAsync<ISceneMediaService>(media => media.GenerateAsync(id))))
            .Concat(highlights.Select(id => (Func<Task>)(() => WithAsync<IHighlightMediaService>(media => media.GenerateAsync(id)))))
            .Concat(apexes.Select(id => (Func<Task>)(() => WithAsync<IApexMediaService>(media => media.GenerateAsync(id)))))
            .Concat(new[] { DemoData.Featured, DemoData.SceneRemoval }.Select(code => (Func<Task>)(() => WithAsync<ITrickplayGenerator>(trickplay => trickplay.GenerateAsync(movieIds[code])))));
        await Parallel.ForEachAsync(jobs, new ParallelOptions { MaxDegreeOfParallelism = 4 }, async (job, _) => await job());
        var featured = movieIds[DemoData.Featured];
        foreach (var id in await db.MovieHighlights.Where(h => h.MovieId == featured).Select(h => h.Id).ToListAsync())
        {
            await WithAsync<IHighlightTrickplayService>(async trickplay => await trickplay.GenerateAsync(id));
        }
        // The recap read above knows of no pictures.
        await app.Services.GetRequiredService<LibraryStatisticsCache>().ResetWatchedAsync(CancellationToken.None);
    }

    /// <summary>Puts names a reader would use in place of this run's temporary folders and local ports. The app can't reach its
    /// services and library after this, so it comes last.</summary>
    public async Task UseNeutralAddressesAsync()
    {
        await WithAsync<IConnectionSettingsSaveService>(async settings =>
        {
            await settings.SaveLocalLibraryAsync(new LocalLibrarySettings { RootPaths = "/media/jav\n/media/vr" });
            await DemoServices.SaveNeutralConnectionsAsync(settings);
        });
        await using var db = await OpenAsync();
        await db.Movies.Where(m => m.LocalRootPath == library.MoviesRoot).ExecuteUpdateAsync(u => u.SetProperty(m => m.LocalRootPath, "/media/jav"));
        await db.Movies.Where(m => m.LocalRootPath == library.VrRoot).ExecuteUpdateAsync(u => u.SetProperty(m => m.LocalRootPath, "/media/vr"));
    }

    /// <summary>A second entry for one of the actors, under a misspelled name.</summary>
    public async Task<string> AddDuplicateActorAsync()
    {
        await using var db = await OpenAsync();
        var actor = new Actor { FirstName = "Sorah", LastName = DemoData.Sora.LastName, JapaneseNameKanji = "如月 空" };
        foreach (var movie in DemoData.Owned.Where(m => !m.Cast.Contains(DemoData.Sora)).Take(2)) actor.MovieActors.Add(new MovieActor { MovieId = movieIds[movie.Code] });
        db.Actors.Add(actor);
        await db.SaveChangesAsync();
        return actor.DisplayName;
    }

    public async Task<string> DisplayNameAsync(DemoActor actor)
    {
        await using var db = await OpenAsync();
        return (await db.Actors.AsNoTracking().SingleAsync(a => a.Id == actorIds[actor.Name])).DisplayName;
    }
}

using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Scenes;
using Javbuddy.Services.Trickplay;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Javbuddy.Benchmarks;

/// <summary>Fills an empty, migrated database with a deterministic library of the given size: movies with files, cast,
/// tags and scenes, clips with their own cast and tags, trickplay sets, actors with aliases and portraits, a tag tree, and
/// the image cache rows a browsed library has. The same seed gives the same rows on every provider, so timings compare
/// like with like.</summary>
public static class BenchmarkSeeder
{
    private static readonly string[] Studios = ["S1", "Moodyz", "Prestige", "IdeaPocket", "Madonna", "Attackers", "Premium", "SOD", "Kawaii", "Faleno"];
    private static readonly string[] Prefixes = ["SSIS", "MIDV", "ABP", "IPX", "JUL", "ADN", "PRED", "STARS", "CAWD", "FSDSS", "SONE", "MIDE"];
    private static readonly string[] Words = ["summer", "story", "night", "secret", "office", "love", "rain", "hotel", "first", "last", "dream", "city"];

    // One movie in this many has a lot of highlights, for the pages that do work per clip.
    private const int HighlightHeavyEvery = 1_000;
    private const int HeavyHighlights = 40;
    private const int ActorTagCount = 40;

    public sealed record Scale(int Movies, int Actors, int Tags)
    {
        public static Scale FromFactor(double factor) =>
            new((int)(30_000 * factor), (int)(8_000 * factor), Math.Max(50, (int)(2_000 * factor)));
    }

    public static async Task<int> SeedAsync(Func<AppDbContext> createContext, Scale scale, Action<string> log, CancellationToken ct = default)
    {
        var random = new Random(42);
        var now = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var rows = 0;

        // Tags: a tenth are parents of the rest.
        var tagIds = new List<int>();
        await using (var db = createContext())
        {
            var parents = Enumerable.Range(0, scale.Tags / 10).Select(i => new Tag { Name = $"Group {i}", CreatedAt = now }).ToList();
            db.Tags.AddRange(parents);
            await db.SaveChangesAsync(ct);
            var children = Enumerable.Range(0, scale.Tags - parents.Count)
                .Select(i => new Tag { Name = $"{Words[i % Words.Length]} tag {i}", ParentTagId = parents[i % parents.Count].Id, CreatedAt = now })
                .ToList();
            db.Tags.AddRange(children);
            await db.SaveChangesAsync(ct);
            tagIds.AddRange(parents.Select(t => t.Id).Concat(children.Select(t => t.Id)));
            rows += parents.Count + children.Count;
        }
        log($"  tags: {tagIds.Count}");

        var actorTagIds = new List<int>();
        await using (var db = createContext())
        {
            var actorTags = Enumerable.Range(0, ActorTagCount).Select(i => new Tag { Name = $"Actor tag {i}", IsActorTag = true, CreatedAt = now }).ToList();
            db.Tags.AddRange(actorTags);
            await db.SaveChangesAsync(ct);
            actorTagIds.AddRange(actorTags.Select(t => t.Id));
            rows += actorTags.Count;
        }

        var actorIds = new List<int>();
        var actorNames = new Dictionary<int, string>();
        for (var start = 0; start < scale.Actors; start += 2_000)
        {
            await using var db = createContext();
            var batch = Enumerable.Range(start, Math.Min(2_000, scale.Actors - start)).Select(i => new Actor
            {
                FirstName = $"Name{i}",
                LastName = $"Family{i % 977}",
                JapaneseNameKanji = $"名前{i}",
                JapaneseNameKana = $"なまえ{i}",
                HeightCm = 145 + random.Next(30),
                CupSize = ((char)('A' + random.Next(8))).ToString(),
                BirthDate = now.AddYears(-20 - random.Next(20)).AddDays(-random.Next(365)),
                IsFavorite = random.Next(20) == 0,
                CreatedAt = now.AddDays(-random.Next(1_000)),
            }).ToList();
            db.Actors.AddRange(batch);
            await db.SaveChangesAsync(ct);
            db.ActorAliases.AddRange(batch.Where((_, i) => i % 3 == 0).Select(a => new ActorAlias { ActorId = a.Id, Name = a.FirstName + " Alias" }));
            var pictured = batch.Where((_, i) => i % 5 != 0).ToList();
            db.ActorImages.AddRange(pictured.SelectMany(a => new[] { "thumb", "full" }, (a, variant) => new ActorImage
            {
                ActorId = a.Id,
                Variant = variant,
                StorageId = Guid.NewGuid(),
                SourceLength = 100_000,
                SourceLastWriteUtc = a.CreatedAt,
                UpdatedAt = a.CreatedAt,
            }));
            await db.SaveChangesAsync(ct);
            actorIds.AddRange(batch.Select(a => a.Id));
            foreach (var actor in batch) actorNames[actor.Id] = ActorDisplayName.Format(actor.FirstName, actor.LastName);
            rows += batch.Count + (batch.Count + 2) / 3 + pictured.Count * 2;
        }
        log($"  actors: {actorIds.Count}");

        var movieCount = 0;
        for (var start = 0; start < scale.Movies; start += 1_000)
        {
            await using var db = createContext();
            db.ChangeTracker.AutoDetectChangesEnabled = false;
            var batch = new List<Movie>();
            var casts = new List<List<int>>();
            for (var i = start; i < Math.Min(start + 1_000, scale.Movies); i++)
            {
                var got = random.Next(10) < 7;
                var code = $"{Prefixes[i % Prefixes.Length]}-{i / Prefixes.Length + 1:D3}";
                var added = now.AddDays(-random.Next(2_000)).AddSeconds(random.Next(86_400));
                var cast = Pick(random, actorIds, 1 + random.Next(4)).ToList();
                var runtime = 90 + random.Next(150);
                casts.Add(cast);
                batch.Add(new Movie
                {
                    Code = code,
                    Title = $"{Words[random.Next(Words.Length)]} {Words[random.Next(Words.Length)]} {i}",
                    MetaTitle = $"{Words[random.Next(Words.Length)]} {i}",
                    Status = got ? MovieStatus.Got : MovieStatus.Missing,
                    MetaStudio = Studios[random.Next(Studios.Length)],
                    MetaReleaseDate = random.Next(20) == 0 ? null : now.AddDays(-random.Next(4_000)).Date,
                    MetaRuntimeMinutes = runtime,
                    MetaActresses = string.Join(", ", cast.Select(id => actorNames[id])),
                    CreatedAt = added,
                    FileAddedAt = got ? added.AddHours(1) : null,
                    LocalRootPath = got ? "/media" : null,
                    LocalFileSizeBytes = got ? 2_000_000_000L + random.Next(1_000_000_000) : null,
                    MediaWidth = got ? 1920 : null,
                    MediaHeight = got ? 1080 : null,
                    MediaVideoCodec = got ? (random.Next(3) == 0 ? "hevc" : "h264") : null,
                    MediaDurationSeconds = got ? runtime * 60 : null,
                    MediaVideoFileLastWriteUtc = got ? added : null,
                    IsFavorite = random.Next(25) == 0,
                    ClipActorsStale = false,
                });
            }
            db.Movies.AddRange(batch);
            await db.SaveChangesAsync(ct);

            foreach (var (movie, cast) in batch.Zip(casts))
            {
                foreach (var actorId in cast)
                {
                    db.MovieActors.Add(new MovieActor { MovieId = movie.Id, ActorId = actorId });
                    rows++;
                }
                foreach (var tagId in Pick(random, tagIds, 4 + random.Next(8)))
                {
                    db.MovieTags.Add(new MovieTag { MovieId = movie.Id, TagId = tagId });
                    rows++;
                }
                if (movie.Status == MovieStatus.Got)
                {
                    db.MovieFiles.Add(new MovieFile
                    {
                        MovieId = movie.Id,
                        FileName = movie.Code + ".mp4",
                        FileSizeBytes = movie.LocalFileSizeBytes ?? 0,
                        IsPrimary = true,
                        LastWriteUtc = movie.MediaVideoFileLastWriteUtc,
                        FileAddedAt = movie.FileAddedAt,
                        DurationSeconds = movie.MediaDurationSeconds,
                        Width = movie.MediaWidth,
                        Height = movie.MediaHeight,
                        VideoCodec = movie.MediaVideoCodec,
                    });
                    rows++;
                    // Poster and fanart, thumb and full, as a browsed library has cached.
                    foreach (var role in new[] { "poster", "fanart" })
                    {
                        foreach (var variant in new[] { "thumb", "full" })
                        {
                            db.CachedImages.Add(new CachedImage
                            {
                                Code = movie.Code,
                                Role = role,
                                Variant = variant,
                                StorageId = Guid.NewGuid(),
                                SourceLength = 300_000,
                                SourceLastWriteUtc = movie.CreatedAt,
                                UpdatedAt = movie.CreatedAt,
                            });
                            rows++;
                        }
                    }
                    rows += AddClips(db, random, movie, cast, tagIds, actorTagIds, heavy: movie.Id % HighlightHeavyEvery == 0);
                }
            }
            db.ChangeTracker.DetectChanges();
            await db.SaveChangesAsync(ct);
            movieCount += batch.Count;
            rows += batch.Count;
            if (movieCount % 10_000 == 0) log($"  movies: {movieCount}");
        }
        log($"  movies: {movieCount}");

        // What the app's own worker does in the background: the cast and tags clips inherit, stored for the scene wall.
        await using (var db = createContext())
        {
            db.Database.SetCommandTimeout(TimeSpan.FromMinutes(5));
            log($"  clip casts refreshed: {await ClipActorSync.RefreshStaleAsync(db, NullLogger.Instance, ct: ct)} movies");
        }
        rows += await AddPlaybacksAsync(createContext, random, now, ct);
        return rows;
    }

    /// <summary>Two years of watch history: ten playbacks per local movie on average, some movies far more, some of them of clips.</summary>
    private static async Task<int> AddPlaybacksAsync(Func<AppDbContext> createContext, Random random, DateTime now, CancellationToken ct)
    {
        await using var read = createContext();
        var movies = await read.Movies.Where(m => m.LocalFileSizeBytes != null).OrderBy(m => m.Id).Select(m => new { m.Id, m.Code, m.MediaDurationSeconds }).ToListAsync(ct);
        var scenes = (await read.Scenes.Select(s => new { s.Id, s.MovieId }).ToListAsync(ct)).ToLookup(s => s.MovieId, s => s.Id);
        var highlights = (await read.MovieHighlights.Select(h => new { h.Id, h.MovieId }).ToListAsync(ct)).ToLookup(h => h.MovieId, h => h.Id);
        var apexes = (await read.MovieApexes.Select(a => new { a.Id, a.MovieId }).ToListAsync(ct)).ToLookup(a => a.MovieId, a => a.Id);
        var rows = 0;
        foreach (var batch in Enumerable.Range(0, movies.Count * 10).Chunk(5_000))
        {
            await using var db = createContext();
            foreach (var _ in batch)
            {
                var movie = movies[(int)(Math.Pow(random.NextDouble(), 2) * movies.Count)];
                var playback = new MoviePlayback
                {
                    MovieId = movie.Id,
                    MovieCode = movie.Code,
                    MovieSeconds = movie.MediaDurationSeconds,
                    StartedAt = now.AddMinutes(-random.Next(2 * 365 * 24 * 60)),
                    SecondsPlayed = random.Next(10, 3_000),
                };
                var (kind, clips) = random.Next(9) switch
                {
                    0 => (PlaybackKind.Scene, scenes[movie.Id].ToList()),
                    1 => (PlaybackKind.Highlight, highlights[movie.Id].ToList()),
                    2 => (PlaybackKind.Apex, apexes[movie.Id].ToList()),
                    _ => (PlaybackKind.Movie, []),
                };
                if (clips.Count > 0)
                {
                    var clip = clips[random.Next(clips.Count)];
                    (playback.Kind, playback.ClipSeconds, playback.SecondsPlayed) = (kind, 60, random.Next(5, 120));
                    if (kind == PlaybackKind.Scene) playback.SceneId = clip;
                    else if (kind == PlaybackKind.Highlight) playback.HighlightId = clip;
                    else playback.Apexes.Add(new MoviePlaybackApex { ApexId = clip });
                }
                db.MoviePlaybacks.Add(playback);
                rows++;
            }
            await db.SaveChangesAsync(ct);
        }
        return rows;
    }

    /// <summary>A local movie's scenes, highlights and apexes, some with a cast and tags of their own, and its trickplay sets.</summary>
    private static int AddClips(AppDbContext db, Random random, Movie movie, List<int> cast, List<int> tagIds, List<int> actorTagIds, bool heavy)
    {
        var rows = 0;
        void Add(object row)
        {
            db.Add(row);
            rows++;
        }

        foreach (var actorId in cast.Where(_ => random.Next(5) == 0))
        {
            Add(new MovieActorTag { MovieId = movie.Id, ActorId = actorId, TagId = actorTagIds[random.Next(actorTagIds.Count)] });
        }

        if (heavy || random.Next(2) == 0)
        {
            for (var s = 0; s < 1 + random.Next(4); s++)
            {
                var scene = new Scene { MovieId = movie.Id, StartSeconds = s * 600, Title = $"Scene {s + 1}", CreatedAt = movie.CreatedAt };
                foreach (var tagId in Pick(random, tagIds, random.Next(3))) scene.SceneTags.Add(new SceneTag { TagId = tagId });
                if (random.Next(2) == 0) scene.SceneActors.Add(new SceneActor { MovieId = movie.Id, ActorId = cast[random.Next(cast.Count)] });
                rows += scene.SceneTags.Count + scene.SceneActors.Count;
                Add(scene);
            }
        }

        var identity = TrickplayIdentity.For(movie.Code + ".mp4", movie.MediaDurationSeconds, movie.MediaWidth, movie.MediaHeight)!;
        Add(NewTrickplaySet(movie, identity, null, 0));

        var highlights = heavy ? HeavyHighlights : random.Next(6) == 0 ? 1 + random.Next(8) : 0;
        for (var h = 0; h < highlights; h++)
        {
            var start = 60 + h * 120.0;
            var highlight = new MovieHighlight { MovieId = movie.Id, StartSeconds = start, EndSeconds = start + 30 + random.Next(60), CreatedAt = movie.CreatedAt };
            foreach (var tagId in Pick(random, tagIds, random.Next(3))) highlight.HighlightTags.Add(new HighlightTag { TagId = tagId });
            if (random.Next(2) == 0) highlight.HighlightActors.Add(new HighlightActor { MovieId = movie.Id, ActorId = cast[random.Next(cast.Count)] });
            rows += highlight.HighlightTags.Count + highlight.HighlightActors.Count;
            Add(highlight);
            Add(NewTrickplaySet(movie, HighlightTrickplay.Identity(identity, highlight.StartSeconds, highlight.EndSeconds)!, identity, start));
            if (h % 3 == 0) Add(new MovieApex { MovieId = movie.Id, Seconds = start + 10, CreatedAt = movie.CreatedAt });
        }
        return rows;
    }

    private static TrickplaySet NewTrickplaySet(Movie movie, string identity, string? sourceIdentity, double start) => new()
    {
        CodeFolder = TrickplayStore.CodeFolder(movie.Code),
        Identity = identity,
        SourceIdentity = sourceIdentity,
        StartSeconds = start,
        FileName = movie.Code + ".mp4",
        Width = 320,
        Height = 180,
        TileWidth = 10,
        TileHeight = 10,
        ThumbnailCount = 100,
        IntervalMs = sourceIdentity is null ? 10_000 : 1_000,
        DurationSeconds = movie.MediaDurationSeconds ?? 0,
        GeneratedAt = movie.CreatedAt,
    };

    private static IEnumerable<int> Pick(Random random, List<int> ids, int count)
    {
        var picked = new HashSet<int>();
        while (picked.Count < Math.Min(count, ids.Count))
        {
            picked.Add(ids[random.Next(ids.Count)]);
        }
        return picked;
    }
}

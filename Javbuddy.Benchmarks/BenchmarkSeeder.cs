using Javbuddy.Data;
using Javbuddy.Models;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Benchmarks;

/// <summary>Fills an empty, migrated database with a deterministic library of the given size: movies with files, cast,
/// tags and scenes, actors with aliases, a tag tree, and the image cache rows a browsed library has. The same seed gives
/// the same rows on every provider, so timings compare like with like.</summary>
public static class BenchmarkSeeder
{
    private static readonly string[] Studios = ["S1", "Moodyz", "Prestige", "IdeaPocket", "Madonna", "Attackers", "Premium", "SOD", "Kawaii", "Faleno"];
    private static readonly string[] Prefixes = ["SSIS", "MIDV", "ABP", "IPX", "JUL", "ADN", "PRED", "STARS", "CAWD", "FSDSS", "SONE", "MIDE"];
    private static readonly string[] Words = ["summer", "story", "night", "secret", "office", "love", "rain", "hotel", "first", "last", "dream", "city"];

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

        var actorIds = new List<int>();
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
            await db.SaveChangesAsync(ct);
            actorIds.AddRange(batch.Select(a => a.Id));
            rows += batch.Count + (batch.Count + 2) / 3;
        }
        log($"  actors: {actorIds.Count}");

        var movieCount = 0;
        for (var start = 0; start < scale.Movies; start += 1_000)
        {
            await using var db = createContext();
            db.ChangeTracker.AutoDetectChangesEnabled = false;
            var batch = new List<Movie>();
            for (var i = start; i < Math.Min(start + 1_000, scale.Movies); i++)
            {
                var got = random.Next(10) < 7;
                var code = $"{Prefixes[i % Prefixes.Length]}-{i / Prefixes.Length + 1:D3}";
                var added = now.AddDays(-random.Next(2_000)).AddSeconds(random.Next(86_400));
                batch.Add(new Movie
                {
                    Code = code,
                    Title = $"{Words[random.Next(Words.Length)]} {Words[random.Next(Words.Length)]} {i}",
                    MetaTitle = $"{Words[random.Next(Words.Length)]} {i}",
                    Status = got ? MovieStatus.Got : MovieStatus.Missing,
                    MetaStudio = Studios[random.Next(Studios.Length)],
                    MetaReleaseDate = random.Next(20) == 0 ? null : now.AddDays(-random.Next(4_000)).Date,
                    MetaRuntimeMinutes = 90 + random.Next(150),
                    CreatedAt = added,
                    FileAddedAt = got ? added.AddHours(1) : null,
                    LocalRootPath = got ? "/media" : null,
                    LocalFileSizeBytes = got ? 2_000_000_000L + random.Next(1_000_000_000) : null,
                    MediaWidth = got ? 1920 : null,
                    MediaHeight = got ? 1080 : null,
                    MediaVideoCodec = got ? (random.Next(3) == 0 ? "hevc" : "h264") : null,
                    MediaVideoFileLastWriteUtc = got ? added : null,
                    IsFavorite = random.Next(25) == 0,
                    ClipActorsStale = false,
                });
            }
            db.Movies.AddRange(batch);
            await db.SaveChangesAsync(ct);

            foreach (var movie in batch)
            {
                foreach (var actorId in Pick(random, actorIds, 1 + random.Next(4)))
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
                    });
                    rows++;
                    // Poster and fanart, thumb and full, as a browsed library has cached.
                    foreach (var role in new[] { "poster", "fanart" })
                    {
                        foreach (var variant in new[] { "thumb", "full" })
                        {
                            db.CachedImages.Add(new CachedImage
                            {
                                Code = movie.Code!,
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
                    if (random.Next(2) == 0)
                    {
                        for (var s = 0; s < 1 + random.Next(4); s++)
                        {
                            db.Scenes.Add(new Scene { MovieId = movie.Id, StartSeconds = s * 600, Title = $"Scene {s + 1}", CreatedAt = movie.CreatedAt });
                            rows++;
                        }
                    }
                }
            }
            db.ChangeTracker.DetectChanges();
            await db.SaveChangesAsync(ct);
            movieCount += batch.Count;
            rows += batch.Count;
            if (movieCount % 10_000 == 0) log($"  movies: {movieCount}");
        }
        log($"  movies: {movieCount}");
        return rows;
    }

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

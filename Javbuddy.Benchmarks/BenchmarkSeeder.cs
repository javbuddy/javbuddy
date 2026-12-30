using System.Globalization;
using Javbuddy.Services.Movies;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Scenes;
using Javbuddy.Services.Trickplay;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Javbuddy.Benchmarks;

/// <summary>Fills an empty, migrated database with a deterministic, made-up library of the given size. It is shaped like a
/// library that grew over time, not like an even spread: a few actors, tags, studios and code prefixes hold a large share
/// of the movies and most hold one or two; movie rows carry the long text a scraped and scanned movie has; a few actors
/// have thousands of photos; and the tables a used install fills (image cache, torrent history, discovery candidates,
/// watch history) have rows. The same seed gives the same rows on every provider, so timings compare like with like.
/// Every name, code and text in it is generated: nothing comes from a real library.</summary>
public static class BenchmarkSeeder
{
    // The first twelve prefixes are fixed, so a scenario can ask for one by name; the rest are generated.
    private static readonly string[] FixedPrefixes = ["SSIS", "MIDV", "ABP", "IPX", "JUL", "ADN", "PRED", "STARS", "CAWD", "FSDSS", "SONE", "MIDE"];

    private static readonly string[] Vocabulary =
    [
        "summer", "story", "night", "secret", "office", "love", "rain", "hotel", "first", "last", "dream", "city",
        "winter", "letter", "morning", "window", "garden", "train", "river", "island", "teacher", "neighbor", "visit", "holiday",
        "promise", "memory", "shadow", "silence", "weekend", "stranger", "return", "afternoon", "station", "apartment", "festival", "beach",
        "mirror", "mountain", "library", "kitchen", "journey", "reunion", "lesson", "diary", "moon", "street", "season", "door",
        "voice", "bridge", "evening", "house", "room", "sister", "friend", "trip", "spring", "autumn", "storm", "light",
    ];

    private static readonly string[] JapaneseWords =
        ["なつ", "よる", "ひみつ", "あめ", "ゆめ", "まち", "はじめて", "さいご", "こい", "ものがたり", "ホテル", "オフィス", "思い出", "約束", "週末", "旅行"];

    // The share of movies that carry each of the most used tags; every other tag comes from a long tail.
    private static readonly double[] HeadTagShares = [0.50, 0.35, 0.20, 0.15, 0.15, 0.10, 0.10, 0.10];

    private static readonly string[] Roots = ["/media/main", "/media/second", "/media/archive"];
    private static readonly string[] Indexers = ["Indexer A", "Indexer B", "Indexer C", "Indexer D", "Indexer E", "Indexer F"];

    private const string EncodingSettings =
        "cabac=1 / ref=4 / deblock=1:0:0 / analyse=0x3:0x113 / me=umh / subme=8 / psy=1 / psy_rd=1.00:0.00 / mixed_ref=1 / me_range=16 / "
        + "chroma_me=1 / trellis=1 / 8x8dct=1 / cqm=0 / deadzone=21,11 / fast_pskip=1 / chroma_qp_offset=-2 / threads=24 / lookahead_threads=4 / "
        + "sliced_threads=0 / nr=0 / decimate=1 / interlaced=0 / bluray_compat=0 / constrained_intra=0 / bframes=3 / b_pyramid=2 / b_adapt=2 / "
        + "b_bias=0 / direct=3 / weightb=1 / open_gop=0 / weightp=2 / keyint=250 / keyint_min=25 / scenecut=40 / intra_refresh=0 / rc_lookahead=50 / "
        + "rc=crf / mbtree=1 / crf=20.0 / qcomp=0.60 / qpmin=0 / qpmax=69 / qpstep=4 / vbv_maxrate=20000 / vbv_bufsize=25000 / crf_max=0.0 / "
        + "nal_hrd=none / filler=0 / ip_ratio=1.40 / aq=1:1.00";

    // One movie in this many has a lot of highlights and apexes, for the pages that do work per clip.
    private const int ClipHeavyEvery = 1_000;
    private const int HeavyHighlights = 40;
    private const int HeavyExtraApexes = 60;
    private const int ActorTagCount = 40;
    // One actor in this many has a photo gallery, and those galleries are large.
    private const int PhotoActorEvery = 80;

    public sealed record Scale(int Movies, int Actors, int Tags)
    {
        public static Scale FromFactor(double factor) =>
            new((int)(30_000 * factor), (int)(8_000 * factor), Math.Max(50, (int)(2_000 * factor)));
    }

    /// <summary>How much of the library has clips. Everything else is the same in every profile.</summary>
    public sealed record Profile(string Name, double SceneShare, double HighlightShare, double ApexPerHighlight)
    {
        /// <summary>A library where clips are still the exception: a quarter of the local movies have scenes.</summary>
        public static readonly Profile Typical = new("typical", 0.25, 0.10, 0.4);

        /// <summary>A library whose owner has gone through most of it: nearly every local movie has scenes, half have highlights.</summary>
        public static readonly Profile ClipHeavy = new("clip-heavy", 0.85, 0.50, 0.6);

        public static Profile Parse(string name) => name.ToLowerInvariant() switch
        {
            "typical" => Typical,
            "clip-heavy" => ClipHeavy,
            _ => throw new ArgumentException($"Unknown --profile '{name}'. Use typical or clip-heavy."),
        };
    }

    private sealed record SeededMovie(int Id, string Code, bool Got);

    public static async Task<int> SeedAsync(Func<AppDbContext> createContext, Scale scale, Profile profile, Action<string> log, CancellationToken ct = default)
    {
        var random = new Random(42);
        var now = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var rows = 0;

        // Tags: a tenth are parents of the rest. Movies get the children; the first few children are the head tags.
        var tagIds = new List<int>();
        var tagNames = new Dictionary<int, string>();
        await using (var db = createContext())
        {
            var parents = Enumerable.Range(0, scale.Tags / 10).Select(i => new Tag { Name = $"Group {i}", CreatedAt = now }).ToList();
            db.Tags.AddRange(parents);
            await db.SaveChangesAsync(ct);
            var children = Enumerable.Range(0, scale.Tags - parents.Count)
                .Select(i => new Tag { Name = $"{Vocabulary[i % 12]} tag {i}", ParentTagId = parents[i % parents.Count].Id, CreatedAt = now })
                .ToList();
            db.Tags.AddRange(children);
            await db.SaveChangesAsync(ct);
            tagIds.AddRange(children.Select(t => t.Id));
            foreach (var tag in children) tagNames[tag.Id] = tag.Name;
            rows += parents.Count + children.Count;
        }
        log($"  tags: {rows}");

        var actorTagIds = new List<int>();
        await using (var db = createContext())
        {
            var actorTags = Enumerable.Range(0, ActorTagCount).Select(i => new Tag { Name = $"Actor tag {i}", IsActorTag = true, CreatedAt = now }).ToList();
            db.Tags.AddRange(actorTags);
            await db.SaveChangesAsync(ct);
            actorTagIds.AddRange(actorTags.Select(t => t.Id));
            rows += actorTags.Count;
        }

        // Actors, in the order of how many movies they will get: the first are in hundreds, the last in one or none.
        var actorIds = new List<int>();
        var actorNames = new Dictionary<int, string>();
        var photoActorIds = new List<int>();
        string? previousName = null;
        for (var start = 0; start < scale.Actors; start += 2_000)
        {
            await using var db = createContext();
            var batch = Enumerable.Range(start, Math.Min(2_000, scale.Actors - start)).Select(i => new Actor
            {
                FirstName = $"Name{i}",
                LastName = $"Family{i % 977}",
                JapaneseNameKanji = random.Next(12) == 0 ? null : $"名前{i}",
                JapaneseNameKana = $"なまえ{i}",
                HeightCm = 145 + random.Next(30),
                CupSize = ((char)('A' + random.Next(8))).ToString(),
                BirthDate = random.Next(8) == 0 ? null : now.AddYears(-20 - random.Next(20)).AddDays(-random.Next(365)),
                IsFavorite = random.Next(20) == 0,
                CreatedAt = now.AddDays(-random.Next(400)),
            }).ToList();
            db.Actors.AddRange(batch);
            await db.SaveChangesAsync(ct);

            for (var index = 0; index < batch.Count; index++)
            {
                var actor = batch[index];
                var i = start + index;
                var name = ActorDisplayName.Format(actor.FirstName, actor.LastName);
                // Nearly half have no alias, most of the rest one or two, a few a dozen. Some alias names are stage names
                // several actors share, and now and then an alias is another actor's own name.
                var aliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (random.Next(100) >= 45)
                {
                    aliases.Add(actor.FirstName + " Alias");
                    for (var extra = Skewed(random, 12, 3); extra > 0; extra--)
                    {
                        aliases.Add(random.Next(100) < 15 ? $"Stage Name {Skewed(random, 200, 2)}" : $"{actor.FirstName} Aka {extra}");
                    }
                }
                if (i % 400 == 7 && previousName is not null) aliases.Add(previousName);
                db.ActorAliases.AddRange(aliases.Select(alias => new ActorAlias { ActorId = actor.Id, Name = alias }));
                rows += aliases.Count;

                if (i % 5 != 0)
                {
                    db.ActorImages.AddRange(new[] { "thumb", "full" }.Select(variant => new ActorImage
                    {
                        ActorId = actor.Id,
                        Variant = variant,
                        StorageId = Guid.NewGuid(),
                        SourceLength = 100_000,
                        SourceLastWriteUtc = actor.CreatedAt,
                        UpdatedAt = actor.CreatedAt,
                    }));
                    rows += 2;
                }
                if (i % PhotoActorEvery == 0) photoActorIds.Add(actor.Id);
                actorIds.Add(actor.Id);
                actorNames[actor.Id] = name;
                previousName = name;
            }
            await db.SaveChangesAsync(ct);
            rows += batch.Count;
        }

        // The same person entered twice under another romanization: what the merge dialog is there to find. They come last,
        // so they are in few movies.
        await using (var db = createContext())
        {
            var twins = Enumerable.Range(0, Math.Max(1, scale.Actors / 500)).Select(k => new Actor
            {
                FirstName = $"Twin{k}",
                LastName = $"Family{k * 500 % 977}",
                JapaneseNameKanji = $"名前{k * 500}",
                JapaneseNameKana = $"なまえ{k * 500}",
                CreatedAt = now.AddDays(-random.Next(400)),
            }).ToList();
            db.Actors.AddRange(twins);
            await db.SaveChangesAsync(ct);
            foreach (var twin in twins)
            {
                actorIds.Add(twin.Id);
                actorNames[twin.Id] = ActorDisplayName.Format(twin.FirstName, twin.LastName);
            }
            rows += twins.Count;
        }
        log($"  actors: {actorIds.Count}");

        rows += await AddPhotosAsync(createContext, random, now, photoActorIds, ct);
        log($"  photo galleries: {photoActorIds.Count}");

        var prefixes = FixedPrefixes.Concat(Enumerable.Range(0, Math.Max(0, scale.Movies / 70 - FixedPrefixes.Length)).Select(GeneratedPrefix)).ToList();
        var prefixCounters = new int[prefixes.Count];
        var studios = Enumerable.Range(0, Math.Max(10, scale.Movies / 100)).Select(i => $"Studio {i}").ToList();
        var series = Enumerable.Range(0, Math.Max(10, scale.Movies / 50)).Select(i => $"Series {i}").ToList();
        var firstImport = now.AddDays(-400);
        var seeded = new List<SeededMovie>(scale.Movies);
        var oddCodes = 0;

        for (var start = 0; start < scale.Movies; start += 1_000)
        {
            await using var db = createContext();
            db.ChangeTracker.AutoDetectChangesEnabled = false;
            var batch = new List<Movie>();
            var casts = new List<List<int>>();
            var tags = new List<List<int>>();
            for (var i = start; i < Math.Min(start + 1_000, scale.Movies); i++)
            {
                var got = random.Next(100) < 85;
                var prefix = Skewed(random, prefixes.Count, 2);
                var (code, contentType) = NextCode(random, prefixes[prefix], ++prefixCounters[prefix], ref oddCodes);
                // Most of the library arrived in one first import; the rest trickled in afterwards.
                var added = random.Next(100) < 70
                    ? firstImport.AddSeconds(random.Next(3 * 86_400))
                    : now.AddDays(-random.Next(397)).AddSeconds(random.Next(86_400));
                var cast = PickCast(random, actorIds);
                var movieTags = PickTags(random, tagIds);
                var runtime = random.Next(100) < 3 ? (int?)null : 60 + Skewed(random, 240, 1.5);
                var media = got ? PickMedia(random) : null;
                var studio = studios[Skewed(random, studios.Count, 3)];
                casts.Add(cast);
                tags.Add(movieTags);
                batch.Add(new Movie
                {
                    Code = code,
                    ContentType = contentType,
                    Title = $"{Word(random)} {Word(random)} {i}",
                    MetaTitle = random.Next(4) == 0 ? $"{Japanese(random, 6 + random.Next(10))} {i}" : $"{Sentence(random, 8 + random.Next(16))} {i}",
                    MetaOriginalTitle = random.Next(3) == 0 ? null : Japanese(random, 8 + random.Next(14)),
                    MetaDescription = random.Next(5) < 2 ? null : Sentence(random, 60 + random.Next(120)),
                    Status = got ? MovieStatus.Got : MovieStatus.Missing,
                    MetaStudio = random.Next(25) == 0 ? null : studio,
                    MetaLabel = random.Next(2) == 0 ? null : studio + " Label",
                    MetaSeries = random.Next(4) == 0 ? series[Skewed(random, series.Count, 2)] : null,
                    MetaDirector = random.Next(3) == 0 ? $"Director {Skewed(random, 300, 2)}" : null,
                    MetaGenres = movieTags.Count == 0 ? null : string.Join(", ", movieTags.Select(id => tagNames[id])),
                    MetaCoverUrl = $"https://images.example.invalid/covers/{code.ToLowerInvariant()}/cover-large.jpg",
                    MetaReleaseDate = random.Next(30) == 0 ? null : now.AddDays(-random.Next(4_000)).Date,
                    MetaRuntimeMinutes = runtime,
                    MetaActresses = cast.Count == 0 ? null : string.Join(", ", cast.Select(id => actorNames[id])),
                    CreatedAt = added,
                    FileAddedAt = got ? added.AddHours(1) : null,
                    LocalRootPath = got ? Roots[random.Next(100) switch { < 65 => 0, < 90 => 1, _ => 2 }] : null,
                    LocalFileSizeBytes = media?.SizeBytes,
                    MediaWidth = media?.Width,
                    MediaHeight = media?.Height,
                    MediaVideoCodec = media?.Codec,
                    MediaVideoFileName = media is null ? null : code + media.Extension,
                    MediaEncodingSettings = media is { Codec: "AVC" } && random.Next(5) != 0 ? EncodingSettings : null,
                    VrType = media?.VrType,
                    MediaDurationSeconds = got ? (runtime ?? 120) * 60 : null,
                    MediaVideoFileLastWriteUtc = got ? added : null,
                    MediaHasSubtitleFile = got && random.Next(50) == 0,
                    NfoDriftKind = !got ? NfoDriftKind.None : random.Next(100) switch
                    {
                        < 60 => NfoDriftKind.None,
                        < 85 => NfoDriftKind.JavbuddyChanged,
                        < 98 => NfoDriftKind.ExternalEdit,
                        _ => NfoDriftKind.BothChanged,
                    },
                    // The size a real baseline has (about 3 KB of JSON); its content reads as "never compared".
                    NfoBaselineJson = got ? $"{{\"Fields\":{{}},\"LastDisk\":null,\"Padding\":\"{Sentence(random, 380)}\"}}" : null,
                    FileCount = !got ? 0 : random.Next(50) == 0 ? 2 : 1,
                    IsFavorite = random.Next(100) == 0,
                    ClipActorsStale = false,
                });
            }
            db.Movies.AddRange(batch);
            await db.SaveChangesAsync(ct);

            for (var index = 0; index < batch.Count; index++)
            {
                var movie = batch[index];
                var cast = casts[index];
                foreach (var actorId in cast)
                {
                    db.MovieActors.Add(new MovieActor { MovieId = movie.Id, ActorId = actorId });
                    rows++;
                }
                foreach (var tagId in tags[index])
                {
                    db.MovieTags.Add(new MovieTag { MovieId = movie.Id, TagId = tagId });
                    rows++;
                }
                seeded.Add(new SeededMovie(movie.Id, movie.Code, movie.Status == MovieStatus.Got));
                if (movie.Status != MovieStatus.Got) continue;

                rows += AddFiles(db, movie);
                rows += AddImages(db, random, movie);
                rows += AddClips(db, random, profile, movie, cast, tagIds, actorTagIds, heavy: movie.Id % ClipHeavyEvery == 0);
            }
            db.ChangeTracker.DetectChanges();
            await db.SaveChangesAsync(ct);
            rows += batch.Count;
            if (seeded.Count % 10_000 == 0) log($"  movies: {seeded.Count}");
        }
        log($"  movies: {seeded.Count}");

        // What the app's own worker does in the background: the cast and tags clips inherit, stored for the scene wall.
        await using (var db = createContext())
        {
            db.Database.SetCommandTimeout(TimeSpan.FromMinutes(5));
            log($"  clip casts refreshed: {await ClipActorSync.RefreshStaleAsync(db, NullLogger.Instance, ct: ct)} movies");
        }
        rows += await AddPlaybacksAsync(createContext, random, now, ct);
        rows += await AddTorrentsAsync(createContext, random, now, seeded, ct);
        rows += await AddCandidatesAsync(createContext, random, now, scale, studios, actorNames.Values.ToList(), ct);
        return rows;
    }

    /// <summary>An index into a list of <paramref name="count"/> where the first entries come up far more often than the
    /// last: the higher the power, the steeper. With power 2, the first entry gets about 1/sqrt(count) of all picks.</summary>
    private static int Skewed(Random random, int count, double power) =>
        Math.Min(count - 1, (int)(Math.Pow(random.NextDouble(), power) * count));

    private static string Word(Random random) => Vocabulary[random.Next(Vocabulary.Length)];

    private static string Sentence(Random random, int words) =>
        string.Join(' ', Enumerable.Range(0, words).Select(_ => Word(random)));

    private static string Japanese(Random random, int words) =>
        string.Join('の', Enumerable.Range(0, Math.Max(2, words / 3)).Select(_ => JapaneseWords[random.Next(JapaneseWords.Length)]));

    /// <summary>A five-letter label starting with Q, different for every index and from the fixed prefixes.</summary>
    private static string GeneratedPrefix(int index)
    {
        var letters = new char[5];
        letters[0] = 'Q';
        for (var i = 4; i > 0; i--)
        {
            letters[i] = (char)('A' + index % 26);
            index /= 26;
        }
        return new string(letters);
    }

    /// <summary>Nine codes in ten are a label and a number. The rest have the other shapes real codes come in (a date, an
    /// underscore, leading digits, a site name), each still unique after normalization.</summary>
    private static (string Code, MovieContentType ContentType) NextCode(Random random, string prefix, int number, ref int oddCodes)
    {
        if (random.Next(10) != 0) return ($"{prefix}-{number:D3}", MovieContentType.Censored);
        var serial = ++oddCodes;
        var date = new DateTime(2012, 1, 1).AddDays(serial).ToString("MMddyy", CultureInfo.InvariantCulture);
        return (serial % 5) switch
        {
            0 => ($"CARIB-{date}-{serial % 900 + 100}", MovieContentType.Uncensored),
            1 => ($"1PONDO-{date}_{serial % 900 + 100}", MovieContentType.Uncensored),
            2 => ($"TOKYO-HOT-N{10_000 + serial}", MovieContentType.Uncensored),
            3 => ($"HEYDOUGA-{4_000 + serial / 900}-{serial % 900 + 100}", MovieContentType.Uncensored),
            _ => ($"{300 + serial % 90}{prefix}-{number:D3}", MovieContentType.Censored),
        };
    }

    /// <summary>A few movies have nobody credited, most have one actor, some two, a few a whole compilation's worth.</summary>
    private static List<int> PickCast(Random random, List<int> actorIds)
    {
        var size = random.Next(100) switch
        {
            < 3 => 0,
            < 73 => 1,
            < 92 => 2,
            _ => 3 + Skewed(random, 10, 2),
        };
        var picked = new HashSet<int>();
        while (picked.Count < Math.Min(size, actorIds.Count))
        {
            picked.Add(actorIds[Skewed(random, actorIds.Count, 2)]);
        }
        return [.. picked];
    }

    private static List<int> PickTags(Random random, List<int> tagIds)
    {
        var picked = new HashSet<int>();
        for (var i = 0; i < Math.Min(HeadTagShares.Length, tagIds.Count); i++)
        {
            if (random.NextDouble() < HeadTagShares[i]) picked.Add(tagIds[i]);
        }
        if (random.Next(100) < 5) return [.. picked];
        var head = Math.Min(HeadTagShares.Length, tagIds.Count - 1);
        var tail = picked.Count + 2 + random.Next(5);
        while (picked.Count < Math.Min(tail, tagIds.Count - head))
        {
            picked.Add(tagIds[head + Skewed(random, tagIds.Count - head, 2)]);
        }
        return [.. picked];
    }

    private sealed record Media(int Width, int Height, string Codec, string Extension, string? VrType, long SizeBytes);

    private static Media PickMedia(Random random)
    {
        long Gigabytes(int from, int to) => (long)((from + random.NextDouble() * (to - from)) * 1_000_000_000);
        return random.Next(100) switch
        {
            < 58 => new(1920, 1080, "AVC", ".mp4", null, Gigabytes(2, 8)),
            < 70 => new(3840, 2160, "HEVC", ".mkv", null, Gigabytes(10, 40)),
            < 82 => new(4096, 2048, "AVC", ".mp4", "VR180 SBS", Gigabytes(8, 25)),
            < 90 => new(8192, 4096, "HEVC", ".mp4", "VR180 SBS", Gigabytes(20, 80)),
            < 95 => new(1280, 720, "AVC", ".mp4", null, Gigabytes(1, 3)),
            < 98 => new(1920, 1080, "VP9", ".webm", null, Gigabytes(2, 6)),
            _ => new(1920, 1080, "HEVC", ".mkv", null, Gigabytes(2, 6)),
        };
    }

    /// <summary>The movie's video file, and for a few a second version of it.</summary>
    private static int AddFiles(AppDbContext db, Movie movie)
    {
        for (var version = 0; version < movie.FileCount; version++)
        {
            db.MovieFiles.Add(new MovieFile
            {
                MovieId = movie.Id,
                FileName = version == 0 ? movie.MediaVideoFileName! : $"{movie.Code} - Remux.mkv",
                VersionTag = version == 0 ? "Original" : "Remux",
                FileSizeBytes = movie.LocalFileSizeBytes ?? 0,
                IsPrimary = version == 0,
                LastWriteUtc = movie.MediaVideoFileLastWriteUtc,
                FileAddedAt = movie.FileAddedAt,
                DurationSeconds = movie.MediaDurationSeconds,
                Width = movie.MediaWidth,
                Height = movie.MediaHeight,
                VideoCodec = movie.MediaVideoCodec,
                EncodingSettings = movie.MediaEncodingSettings,
                VrType = movie.VrType,
                ContentType = movie.ContentType,
            });
        }
        return movie.FileCount;
    }

    /// <summary>The image cache rows a browsed library has: poster and fanart, and the stills, which are most of the table.</summary>
    private static int AddImages(AppDbContext db, Random random, Movie movie)
    {
        var rows = 0;
        void Add(string role, int index, string variant)
        {
            db.CachedImages.Add(new CachedImage
            {
                Code = movie.Code,
                Role = role,
                Index = index,
                Variant = variant,
                StorageId = Guid.NewGuid(),
                SourceLength = 300_000,
                SourceLastWriteUtc = movie.CreatedAt,
                UpdatedAt = movie.CreatedAt,
            });
            rows++;
        }

        foreach (var role in new[] { "poster", "fanart" })
        {
            Add(role, 0, "thumb");
            Add(role, 0, "full");
        }
        var stills = random.Next(300) == 0 ? 150 : random.Next(10) == 0 ? 0 : 4 + Skewed(random, 28, 2);
        for (var still = 1; still <= stills; still++)
        {
            Add("extrafanart", still, "thumb");
            Add("extrafanart", still, "full");
        }
        return rows;
    }

    /// <summary>Photo galleries: few actors have one, and those who do have hundreds or thousands of photos, most in albums.</summary>
    private static async Task<int> AddPhotosAsync(Func<AppDbContext> createContext, Random random, DateTime now, List<int> actorIds, CancellationToken ct)
    {
        var rows = 0;
        foreach (var actorId in actorIds)
        {
            await using var db = createContext();
            db.ChangeTracker.AutoDetectChangesEnabled = false;
            var albums = Enumerable.Range(0, 1 + random.Next(15)).Select(i => new ActorAlbum { ActorId = actorId, Name = $"Album {i}", CreatedAt = now.AddDays(-random.Next(400)) }).ToList();
            db.ActorAlbums.AddRange(albums);
            await db.SaveChangesAsync(ct);
            var count = 20 + Skewed(random, 2_000, 3);
            for (var photo = 0; photo < count; photo++)
            {
                db.ActorPhotos.Add(new ActorPhoto
                {
                    ActorId = actorId,
                    AlbumId = random.Next(5) == 0 ? null : albums[Skewed(random, albums.Count, 2)].Id,
                    ThumbStorageId = Guid.NewGuid(),
                    FullStorageId = Guid.NewGuid(),
                    UploadedAt = now.AddMinutes(-random.Next(400 * 24 * 60)),
                    AspectRatio = random.Next(4) == 0 ? 1.5 : 0.667,
                });
            }
            await db.SaveChangesAsync(ct);
            rows += albums.Count + count;
        }
        return rows;
    }

    /// <summary>Two years of watch history: ten playbacks per local movie on average, some movies far more, some of them of
    /// clips, and a few of movies that have since left the library.</summary>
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
                var gone = random.Next(50) == 0;
                var playback = new MoviePlayback
                {
                    MovieId = gone ? null : movie.Id,
                    MovieCode = gone ? $"GONE-{100 + random.Next(300)}" : movie.Code,
                    MovieSeconds = movie.MediaDurationSeconds,
                    StartedAt = now.AddMinutes(-random.Next(2 * 365 * 24 * 60)),
                    SecondsPlayed = random.Next(10, 3_000),
                };
                var (kind, clips) = (gone ? 8 : random.Next(9)) switch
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

    /// <summary>Torrent history: one download per dozen movies, nearly all long gone from the client, a few still seeding or
    /// downloading, and some of them packs of several movies.</summary>
    private static async Task<int> AddTorrentsAsync(Func<AppDbContext> createContext, Random random, DateTime now, List<SeededMovie> movies, CancellationToken ct)
    {
        var owned = movies.Where(m => m.Got).ToList();
        if (owned.Count == 0) return 0;
        var rows = 0;
        foreach (var batch in Enumerable.Range(0, movies.Count / 12).Chunk(1_000))
        {
            await using var db = createContext();
            var downloads = new List<(TorrentDownload Download, int Pack)>();
            foreach (var _ in batch)
            {
                var movie = owned[random.Next(owned.Count)];
                var grabbed = now.AddMinutes(-random.Next(400 * 24 * 60));
                var state = random.Next(100);
                var hash = new byte[20];
                random.NextBytes(hash);
                var download = new TorrentDownload
                {
                    MovieId = movie.Id,
                    MovieCode = movie.Code,
                    ReleaseTitle = $"{movie.Code} {Sentence(random, 4)} 1080p",
                    Indexer = Indexers[random.Next(Indexers.Length)],
                    Size = 2_000_000_000L + random.Next(1_000_000_000),
                    Hash = Convert.ToHexStringLower(hash),
                    SavePath = "/downloads",
                    ContentPath = $"/downloads/{movie.Code}",
                    GrabbedAt = grabbed,
                    Status = state switch
                    {
                        < 66 => TorrentDownloadStatus.Removed,
                        < 88 => TorrentDownloadStatus.Completed,
                        < 95 => TorrentDownloadStatus.Seeding,
                        < 97 => TorrentDownloadStatus.Completed,
                        < 99 => TorrentDownloadStatus.Downloading,
                        _ => TorrentDownloadStatus.Error,
                    },
                    Progress = state is >= 97 and < 99 ? random.NextDouble() : 1,
                    CompletedAt = state is >= 97 and < 99 ? null : grabbed.AddHours(2),
                    SortedAt = state < 88 ? grabbed.AddHours(3) : null,
                    RemovedFromClientAt = state is < 88 or >= 99 ? grabbed.AddDays(14) : null,
                    ErrorMessage = state >= 99 ? "The tracker did not answer." : null,
                };
                downloads.Add((download, random.Next(20) == 0 ? 2 + random.Next(5) : 0));
            }
            db.TorrentDownloads.AddRange(downloads.Select(d => d.Download));
            await db.SaveChangesAsync(ct);
            foreach (var (download, pack) in downloads.Where(d => d.Pack > 0))
            {
                foreach (var movie in Enumerable.Range(0, pack).Select(_ => owned[random.Next(owned.Count)]).DistinctBy(m => m.Id))
                {
                    db.TorrentDownloadMovies.Add(new TorrentDownloadMovie
                    {
                        TorrentDownloadId = download.Id,
                        MovieId = movie.Id,
                        MovieCode = movie.Code,
                        Files = [$"{movie.Code}.mp4"],
                        SortedAt = download.SortedAt,
                    });
                    rows++;
                }
            }
            await db.SaveChangesAsync(ct);
            rows += downloads.Count;
        }
        return rows;
    }

    /// <summary>What discovery has found and nobody has gone through yet: one candidate per three movies, most of them new.</summary>
    private static async Task<int> AddCandidatesAsync(
        Func<AppDbContext> createContext, Random random, DateTime now, Scale scale, List<string> studios, List<string> actorNames, CancellationToken ct)
    {
        var rows = 0;
        foreach (var batch in Enumerable.Range(0, scale.Movies / 3).Chunk(2_000))
        {
            await using var db = createContext();
            foreach (var i in batch)
            {
                var code = $"NEW{i / 900}-{i % 900 + 100}";
                var seen = now.AddDays(-random.Next(120));
                db.DiscoveredMovieCandidates.Add(new DiscoveredMovieCandidate
                {
                    Code = code,
                    Title = $"{Sentence(random, 6 + random.Next(10))} {i}",
                    Studio = studios[Skewed(random, studios.Count, 3)],
                    SourceName = $"source-{i % 4}",
                    CoverImageUrl = $"https://images.example.invalid/covers/{code.ToLowerInvariant()}.jpg",
                    GalleryImageUrls = [.. Enumerable.Range(1, random.Next(7)).Select(n => $"https://images.example.invalid/gallery/{code.ToLowerInvariant()}-{n}.jpg")],
                    ActressNames = [.. Enumerable.Range(0, 1 + random.Next(2)).Select(_ => actorNames[Skewed(random, actorNames.Count, 2)]).Distinct()],
                    ReleaseDate = seen.AddDays(random.Next(-20, 40)).Date,
                    IsUpcoming = random.Next(5) == 0,
                    FirstSeenAt = seen,
                    LastSeenAt = seen.AddDays(random.Next(5)),
                    Status = random.Next(100) switch
                    {
                        < 85 => DiscoveredMovieStatus.New,
                        < 93 => DiscoveredMovieStatus.Dismissed,
                        _ => DiscoveredMovieStatus.Added,
                    },
                });
            }
            await db.SaveChangesAsync(ct);
            rows += batch.Length;
        }
        return rows;
    }

    /// <summary>A local movie's scenes, highlights and apexes, some with a cast and tags of their own, and its trickplay sets.
    /// How many movies get any is the profile's; a movie that has clips has several.</summary>
    private static int AddClips(AppDbContext db, Random random, Profile profile, Movie movie, List<int> cast, List<int> tagIds, List<int> actorTagIds, bool heavy)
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

        if (heavy || random.NextDouble() < profile.SceneShare)
        {
            var scenes = 1 + Skewed(random, 12, 1.5);
            for (var s = 0; s < scenes; s++)
            {
                var scene = new Scene { MovieId = movie.Id, StartSeconds = s * 600, Title = $"Scene {s + 1}", CreatedAt = movie.CreatedAt };
                foreach (var tagId in Pick(random, tagIds, random.Next(4))) scene.SceneTags.Add(new SceneTag { TagId = tagId });
                if (cast.Count > 0 && random.Next(2) == 0) scene.SceneActors.Add(new SceneActor { MovieId = movie.Id, ActorId = cast[random.Next(cast.Count)] });
                rows += scene.SceneTags.Count + scene.SceneActors.Count;
                Add(scene);
            }
        }

        var identity = TrickplayIdentity.For(movie.MediaVideoFileName!, movie.MediaDurationSeconds, movie.MediaWidth, movie.MediaHeight,
            EyeCrops.For(movie.VrType, false, movie.MediaWidth, movie.MediaHeight))!;
        Add(NewTrickplaySet(movie, identity, null, 0));

        void AddApex(double seconds)
        {
            var apex = new MovieApex { MovieId = movie.Id, Seconds = seconds, CreatedAt = movie.CreatedAt };
            foreach (var tagId in Pick(random, tagIds, random.Next(3))) apex.ApexTags.Add(new ApexTag { TagId = tagId });
            if (cast.Count > 0 && random.Next(3) == 0) apex.ApexActors.Add(new ApexActor { MovieId = movie.Id, ActorId = cast[random.Next(cast.Count)] });
            rows += apex.ApexTags.Count + apex.ApexActors.Count;
            Add(apex);
        }

        var highlights = heavy ? HeavyHighlights : random.NextDouble() < profile.HighlightShare ? 1 + Skewed(random, 25, 1.5) : 0;
        for (var h = 0; h < highlights; h++)
        {
            var start = 60 + h * 120.0;
            var highlight = new MovieHighlight { MovieId = movie.Id, StartSeconds = start, EndSeconds = start + 30 + random.Next(60), CreatedAt = movie.CreatedAt };
            foreach (var tagId in Pick(random, tagIds, random.Next(3))) highlight.HighlightTags.Add(new HighlightTag { TagId = tagId });
            if (cast.Count > 0 && random.Next(2) == 0) highlight.HighlightActors.Add(new HighlightActor { MovieId = movie.Id, ActorId = cast[random.Next(cast.Count)] });
            rows += highlight.HighlightTags.Count + highlight.HighlightActors.Count;
            Add(highlight);
            Add(NewTrickplaySet(movie, HighlightTrickplay.Identity(identity, highlight.StartSeconds, highlight.EndSeconds)!, identity, start));
            if (random.NextDouble() < profile.ApexPerHighlight) AddApex(start + 10);
        }
        // Apexes do not need a highlight: a movie someone has gone through closely has many more of them.
        for (var extra = 0; heavy && extra < HeavyExtraApexes; extra++) AddApex(30 + extra * 45.0);
        return rows;
    }

    private static TrickplaySet NewTrickplaySet(Movie movie, string identity, string? sourceIdentity, double start) => new()
    {
        CodeFolder = TrickplayStore.CodeFolder(movie.Code),
        Identity = identity,
        SourceIdentity = sourceIdentity,
        StartSeconds = start,
        FileName = movie.MediaVideoFileName!,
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

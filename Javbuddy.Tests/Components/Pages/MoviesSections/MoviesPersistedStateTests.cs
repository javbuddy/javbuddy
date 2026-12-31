using System.Text.Json;
using Javbuddy.Components.Pages.MoviesSections;
using Javbuddy.Models;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Playback;
using Javbuddy.Services.R18Dev;
using Microsoft.AspNetCore.DataProtection;

namespace Javbuddy.Tests.Components.Pages.MoviesSections;

public class MoviesPersistedStateTests
{
    // HubOptions.MaximumReceiveMessageSize in Startup/ServiceRegistration.cs: the browser hands the persisted state back in one message,
    // and one over this kills the circuit before any component code runs (issue #275).
    private const int HubMessageLimit = 128 * 1024;

    [Fact]
    public void LargeLibraryWithJapaneseText_StaysWellUnderTheHubMessageLimit()
    {
        // The worst realistic first window: long Japanese titles and casts (Blazor's own JSON encoder would escape
        // each character as \uXXXX), random so they don't compress better than real ones, and a generous share of the
        // small lists the state does carry.
        var random = new Random(275);
        var visible = Enumerable.Range(1, MovieGridWindow.InitialSize).Select(i => new MoviesPersistedState.PersistedMovie(
            Id: 100_000 + i, Code: $"ABCDE-{i:000}", Status: MovieStatus.Got, MetaSourceName: "r18dev",
            MetaTitle: Japanese(random, 80), Title: Japanese(random, 40), LocalFileSizeBytes: 12_345_678_901 + i,
            MediaWidth: 3840, MediaHeight: 2160, MediaScanType: "Progressive", FileCount: 2,
            MetaActresses: string.Join(", ", Enumerable.Range(0, 5).Select(_ => Japanese(random, 5))),
            MetaFetchedAt: new DateTime(2026, 12, 21, 12, 0, 0, DateTimeKind.Utc).AddMinutes(i),
            HasUnmatchedActors: true, UnmatchedActorNames: string.Join(", ", Enumerable.Range(0, 2).Select(_ => Japanese(random, 5))),
            IsFavorite: true, VrType: "sbs", PosterVersion: random.NextInt64().ToString("x16"),
            PosterBlurHash: new string([.. Enumerable.Range(0, 28).Select(_ => (char)random.Next('0', 'z' + 1))]),
            HasPlaceholderActors: true)).ToList();
        var state = new MoviesPersistedState(
            visible, WindowStart: 29_940, FilteredCount: 30_000, TotalCount: 30_000, MissingCount: 10_000, GotCount: 20_000, DownloadingCount: 200,
            FilesCount: 25_000, TotalFileSizeBytes: 300_000_000_000_000,
            LibraryNames: Enumerable.Range(1, 20).Select(i => $"/mnt/media/ライブラリ{i}").ToList(),
            DownloadingCodes: Enumerable.Range(1, 200).Select(i => $"ABCDE-{i:000}").ToList(),
            AvailableCodecs: ["h264", "hevc", "av1", "vp9", "mpeg4", "wmv3"],
            AvailableVrFormats: [.. VrFormat.All],
            ActorAttributeOptions.None, MovieCountOptions.None,
            new MoviesViewState(TextFilter: "三上悠亜", StudioFilter: ["エスワン ナンバーワンスタイル"], GenreFilter: ["単体作品", "美少女"]),
            RandomSortSeed: 123_456, MovieRangeOptions.None, WatchedOptions.None);

        var size = CircuitStartStateSize(state);

        Assert.True(size < HubMessageLimit / 2, $"Persisted state encodes to {size:N0} bytes, over half the {HubMessageLimit:N0}-byte hub limit.");
    }

    // Every collection the persisted state carries, with why it stays small. A list that grows with the library
    // (studios, genres, actors) belongs in the post-connect load instead: the size test above can't see one, since it
    // builds the state itself. Adding a member here means deciding its bound.
    private static readonly Dictionary<string, string> BoundedCollections = new()
    {
        [nameof(MoviesPersistedState.Visible)] = "the prerendered first window, MovieGridWindow.InitialSize movies",
        [nameof(MoviesPersistedState.LibraryNames)] = "one per library root folder",
        [nameof(MoviesPersistedState.DownloadingCodes)] = "the active torrent queue",
        [nameof(MoviesPersistedState.AvailableCodecs)] = "a handful of video codecs",
        [nameof(MoviesPersistedState.AvailableVrFormats)] = "at most VrFormat.All",
    };

    [Fact]
    public void CollectionMembers_AreOnlyTheKnownBoundedOnes()
    {
        static IEnumerable<string> Collections(Type type) => type.GetProperties()
            .Where(p => p.PropertyType != typeof(string) && typeof(System.Collections.IEnumerable).IsAssignableFrom(p.PropertyType))
            .Select(p => p.Name);

        Assert.Equal(BoundedCollections.Keys.Order(), Collections(typeof(MoviesPersistedState)).Order());
        Assert.Empty(Collections(typeof(MoviesPersistedState.PersistedMovie)));
    }

    [Fact]
    public void Bytes_RoundTripTheState()
    {
        var movie = new MoviesPersistedState.PersistedMovie(7, "ABC-001", MovieStatus.Got, "dmm", "美少女の休日", "Holiday", 42, 1920, 1080, "Progressive",
            FileCount: 2, MetaActresses: "三上悠亜", MetaFetchedAt: new DateTime(2026, 12, 21, 1, 2, 3, DateTimeKind.Utc), HasUnmatchedActors: true,
            UnmatchedActorNames: "河北彩花", IsFavorite: true, VrType: "sbs", PosterVersion: "abc", PosterBlurHash: "LEHV6n", HasPlaceholderActors: true);
        var state = new MoviesPersistedState([movie], 120, 900, 1000, 300, 700, 12, 650, 1L << 40, ["/mnt/ライブラリ"], ["ABC-001"], ["hevc"], ["VR180 SBS"],
            new ActorAttributeOptions { CupSizes = ["C", "E"], Height = new RangeBounds(140, 180), Age = new RangeBounds(18, 45), Transgender = true },
            MovieCountOptions.FromMaximums(5, 3, 0),
            new MoviesViewState(
                Filter: MovieStatus.Got, LibrariesFilter: ["/mnt/ライブラリ"], ExcludedLibraryFilter: ["/mnt/b"], VrFormatFilter: ["VR180 SBS"], CodecFilter: ["hevc"], StudioFilter: ["エスワン"], GenreFilter: ["単体作品"],
                TextFilter: "三上", SortField: "release", SortDescending: false, ActorFilter: [3, 4], ActorTagFilter: [9], MatchAllGenres: true,
                ActorAttributes: new ActorAttributeSelection { CupSizes = ["E"], Height = new IntRange(150, null), Transgender = TransgenderFilter.Exclude },
                Counts: new MovieCountSelection { Scenes = new IntRange(1, 3) },
                Ranges: new MovieRangeSelection { ReleaseYear = new IntRange(2020, 2024) },
                ExcludedStudioFilter: ["Moodyz"], ExcludedGenreFilter: ["VR"], ContentTypeFilter: [MovieContentType.Decensored],
                Watched: new WatchedSelection { Plays = new IntRange(2), Last = LastWatchedFilter.PastYear },
                CatalogFilter: new R18DevCatalogFilter { CodePrefix = "SSIS", Studios = ["S1"], YearFrom = 2021 }),
            RandomSortSeed: 5,
            MovieRangeOptions.FromExtremes((2001, 2026), (60, 240), (2_000, 30_000), (1L << 30, 20L << 30), 8),
            new WatchedOptions(new RangeBounds(0, 9), new RangeBounds(0, 4)),
            FromCircuit: true);

        var restored = MoviesPersistedState.FromBytes(state.ToBytes())!;

        // The records hold lists, so compare their JSON rather than rely on record equality.
        Assert.Equal(JsonSerializer.Serialize(state, JsonSerializerOptions.Web), JsonSerializer.Serialize(restored, JsonSerializerOptions.Web));
        Assert.Equal(movie, Assert.Single(restored.Visible));
    }

    // Hiragana, katakana and CJK ideographs.
    private static string Japanese(Random random, int length) => new([.. Enumerable.Range(0, length).Select(_ => random.Next(3) switch
    {
        0 => (char)random.Next(0x3041, 0x3097),
        1 => (char)random.Next(0x30A1, 0x30FB),
        _ => (char)random.Next(0x4E00, 0x9FB0),
    })]);

    // What the prerendered page embeds and the browser sends back when the circuit starts, as Movies.razor persists
    // it: PersistAsJson serializes the value with Blazor's web JSON defaults (a byte[] as a base64 string), Blazor
    // Server keeps each key's bytes in a dictionary it serializes as JSON (bytes as base64 again), protects that, and
    // base64-encodes the result.
    private static int CircuitStartStateSize(MoviesPersistedState state)
    {
        var value = JsonSerializer.SerializeToUtf8Bytes(state.ToBytes(), JsonSerializerOptions.Web);
        var store = JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, byte[]> { [MoviesPersistedState.Key] = value });
        var protector = new EphemeralDataProtectionProvider().CreateProtector("Microsoft.AspNetCore.Components.Server.State");
        return Convert.ToBase64String(protector.Protect(store)).Length;
    }
}

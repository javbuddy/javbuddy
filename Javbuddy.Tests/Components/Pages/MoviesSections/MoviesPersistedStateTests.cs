using System.Text.Json;
using Javbuddy.Components.Pages.MoviesSections;
using Javbuddy.Models;
using Javbuddy.Services.Movies;
using Microsoft.AspNetCore.DataProtection;

namespace Javbuddy.Tests.Components.Pages.MoviesSections;

public class MoviesPersistedStateTests
{
    // Program.cs's HubOptions.MaximumReceiveMessageSize: the browser hands the persisted state back in one message,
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
            visible, WindowStart: 29_940, FilteredCount: 30_000, TotalCount: 30_000, MissingCount: 10_000, GotCount: 20_000,
            FilesCount: 25_000, TotalFileSizeBytes: 300_000_000_000_000,
            LibraryNames: Enumerable.Range(1, 20).Select(i => $"/mnt/media/ライブラリ{i}").ToList(),
            DownloadingCodes: Enumerable.Range(1, 200).Select(i => $"ABCDE-{i:000}").ToList(),
            AvailableCodecs: ["h264", "hevc", "av1", "vp9", "mpeg4", "wmv3"],
            ActorAttributeOptions.None, MovieCountOptions.None,
            new MoviesViewState(TextFilter: "三上悠亜", StudioFilter: ["エスワン ナンバーワンスタイル"], GenreFilter: ["単体作品", "美少女"]),
            RandomSortSeed: 123_456, MovieRangeOptions.None);

        var size = CircuitStartStateSize(state);

        Assert.True(size < HubMessageLimit / 2, $"Persisted state encodes to {size:N0} bytes, over half the {HubMessageLimit:N0}-byte hub limit.");
    }

    [Fact]
    public void Bytes_RoundTripTheState()
    {
        var movie = new MoviesPersistedState.PersistedMovie(7, "ABC-001", MovieStatus.Got, "dmm", "美少女の休日", null, 42, 1920, 1080, "Progressive",
            MetaActresses: "三上悠亜");
        var state = new MoviesPersistedState([movie], 0, 1, 1, 0, 1, 1, 42, ["/mnt/ライブラリ"], ["ABC-001"], ["hevc"],
            ActorAttributeOptions.None, MovieCountOptions.None, new MoviesViewState(StudioFilter: ["エスワン"]), 5, MovieRangeOptions.None);

        var restored = MoviesPersistedState.FromBytes(state.ToBytes())!;

        Assert.Equal(movie, Assert.Single(restored.Visible));
        Assert.Equal(["/mnt/ライブラリ"], restored.LibraryNames);
        Assert.Equal(["エスワン"], restored.Filters.StudioFilter);
        Assert.Equal(5, restored.RandomSortSeed);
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

using System.IO.Compression;
using System.Text.Encodings.Web;
using System.Text.Json;
using Javbuddy.Models;
using Javbuddy.Services.Movies;

namespace Javbuddy.Components.Pages.MoviesSections;

/// <summary>Bridges prerendering's already-fetched first window into the interactive circuit that
/// reconnects right after it, so that reconnect doesn't have to re-query the DB (and briefly show
/// a loading placeholder again, flashing over the grid the user can already see) before it can render
/// anything. Only ever travels from the prerendered response to that circuit, so its shape can
/// change freely.
///
/// Only data that stays small belongs here: the browser hands the persisted state back in a single
/// SignalR message capped at MaximumReceiveMessageSize (Program.cs), and a message over it kills
/// the circuit before any component code runs, leaving the prerendered page dead with no visible
/// error. So the filter options that grow with the library (studios, genres, actors, actor tags)
/// are left out and loaded once the circuit starts: a few thousand actors pushed it over first,
/// then a few thousand genres and studios (issue #275). MoviesPersistedStateTests guards the size
/// and fails on any new list member, so each one's bound gets thought about.</summary>
public sealed record MoviesPersistedState(
    List<MoviesPersistedState.PersistedMovie> Visible,
    int WindowStart,
    int FilteredCount,
    int TotalCount,
    int MissingCount,
    int GotCount,
    int FilesCount,
    long TotalFileSizeBytes,
    List<string> LibraryNames,
    List<string> DownloadingCodes,
    List<string> AvailableCodecs,
    ActorAttributeOptions ActorAttributeOptions,
    MovieCountOptions CountOptions,
    MoviesViewState Filters,
    int RandomSortSeed,
    MovieRangeOptions RangeOptions)
{
    public const string Key = "movies-initial-state";

    // Persisted as compressed bytes rather than through PersistAsJson's own serializer: that escapes every non-ASCII
    // character as \uXXXX (six bytes for one Japanese character, against three as UTF-8) and repeats every property
    // name per movie, and a first window of long Japanese titles and casts came to ~160KB, over the hub's 128KB, that way.
    // Relaxed escaping is safe here: the JSON is only ever compressed, base64-encoded and data-protected into the
    // page, never embedded in HTML or script as it is.
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>The bytes to persist (PersistentComponentState.PersistAsJson of a byte[]).</summary>
    public byte[] ToBytes()
    {
        using var output = new MemoryStream();
        using (var brotli = new BrotliStream(output, CompressionLevel.Optimal))
        {
            JsonSerializer.Serialize(brotli, this, SerializerOptions);
        }
        return output.ToArray();
    }

    /// <summary>The state <see cref="ToBytes"/> wrote.</summary>
    public static MoviesPersistedState? FromBytes(byte[] bytes)
    {
        using var brotli = new BrotliStream(new MemoryStream(bytes), CompressionMode.Decompress);
        return JsonSerializer.Deserialize<MoviesPersistedState>(brotli, SerializerOptions);
    }

    // A trimmed-down projection of just the fields the grid actually renders (see PosterCard's
    // usage in Movies.razor, MoviePosterOptions.MetaSubLines and MoviePosterText) — NOT the full
    // Movie entity. A page of 60 full Movie rows serializes to ~45KB, comfortably over SignalR's
    // default 32KB message-size limit, which silently kills the circuit the instant it tries to
    // reconnect with that much persisted state attached. The trimmed shape stays well under that
    // even for real (non-null) production data.
    public sealed record PersistedMovie(
        int Id,
        string? Code,
        MovieStatus Status,
        string? MetaSourceName,
        string? MetaTitle,
        string? Title,
        long? LocalFileSizeBytes,
        int? MediaWidth,
        int? MediaHeight,
        string? MediaScanType,
        int FileCount = 0,
        string? MetaActresses = null,
        DateTime? MetaFetchedAt = null,
        bool HasUnmatchedActors = false,
        string? UnmatchedActorNames = null,
        bool IsFavorite = false,
        string? VrType = null,
        string? PosterVersion = null,
        string? PosterBlurHash = null,
        bool HasPlaceholderActors = false)
    {
        public Movie ToMovie() => new()
        {
            Id = Id,
            Code = Code,
            Status = Status,
            MetaSourceName = MetaSourceName,
            MetaTitle = MetaTitle,
            Title = Title,
            LocalFileSizeBytes = LocalFileSizeBytes,
            MediaWidth = MediaWidth,
            MediaHeight = MediaHeight,
            MediaScanType = MediaScanType,
            FileCount = FileCount,
            MetaActresses = MetaActresses,
            MetaFetchedAt = MetaFetchedAt,
            HasUnmatchedActors = HasUnmatchedActors,
            UnmatchedActorNames = UnmatchedActorNames,
            HasPlaceholderActors = HasPlaceholderActors,
            IsFavorite = IsFavorite,
            VrType = VrType,
            PosterVersion = PosterVersion,
            PosterBlurHash = PosterBlurHash,
        };

        public static PersistedMovie FromMovie(Movie m) =>
            new(m.Id, m.Code, m.Status, m.MetaSourceName, m.MetaTitle, m.Title, m.LocalFileSizeBytes, m.MediaWidth, m.MediaHeight, m.MediaScanType, m.FileCount,
                m.MetaActresses, m.MetaFetchedAt, m.HasUnmatchedActors, m.UnmatchedActorNames, m.IsFavorite, m.VrType, m.PosterVersion, m.PosterBlurHash, m.HasPlaceholderActors);
    }
}

using Javbuddy.Models;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Playback;

namespace Javbuddy.Components.Pages.MoviesSections;

/// <summary>Bridges prerendering's already-fetched first window into the interactive circuit that
/// reconnects right after it, so that reconnect doesn't have to re-query the DB (and briefly show
/// a loading placeholder again, flashing over the grid the user can already see) before it can render
/// anything. A circuit's own snapshot, taken when it is paused or evicted, carries it too, marked
/// <paramref name="FromCircuit"/>: the resumed page takes the view from it and loads the data again.
/// <paramref name="AddressText"/> is the address's <c>?q=</c> then, which the page had already applied.
/// Neither is stored anywhere that outlives the app's process for long, so its shape can change freely.
///
/// Only data that stays small belongs here: the browser hands the persisted state back in a single
/// SignalR message capped at MaximumReceiveMessageSize (128 KB, Startup/ServiceRegistration.cs), and a message over it kills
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
    int DownloadingCount,
    int FilesCount,
    long TotalFileSizeBytes,
    List<string> LibraryNames,
    List<string> DownloadingCodes,
    List<string> AvailableCodecs,
    List<string> AvailableVrFormats,
    ActorAttributeOptions ActorAttributeOptions,
    MovieCountOptions CountOptions,
    MoviesViewState Filters,
    int RandomSortSeed,
    MovieRangeOptions RangeOptions,
    WatchedOptions WatchedOptions,
    bool FromCircuit = false,
    string? AddressText = null)
{
    public const string Key = "movies-initial-state";

    /// <summary>The bytes to persist (PersistentComponentState.PersistAsJson of a byte[]).</summary>
    public byte[] ToBytes() => CompressedJson.ToBytes(this);

    /// <summary>The state <see cref="ToBytes"/> wrote.</summary>
    public static MoviesPersistedState? FromBytes(byte[] bytes) => CompressedJson.FromBytes<MoviesPersistedState>(bytes);

    // A trimmed-down projection of just the fields the grid actually renders (see PosterCard's
    // usage in Movies.razor, MoviePosterOptions.MetaSubLines and MoviePosterText) — NOT the full
    // Movie entity. A page of 60 full Movie rows serializes to ~45KB of raw JSON, a large part of the
    // 128KB message-size limit (see above), and a message over that silently kills the circuit the
    // instant it tries to reconnect. The trimmed shape stays well under the limit even for real
    // (non-null) production data.
    public sealed record PersistedMovie(
        int Id,
        string Code,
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

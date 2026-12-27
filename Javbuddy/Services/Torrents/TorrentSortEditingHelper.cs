using System.Text.Json;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Common;
using Javbuddy.Services.Javinizer;

namespace Javbuddy.Services.Torrents;

/// <summary>Pure helpers for TorrentSort.razor's metadata editor: cloning a batch-scrape result
/// into an editable buffer, and comparing/formatting its structured actresses.
/// Deliberately separate from MovieMetadataMapper, which flattens a scrape result onto a Movie
/// entity's Meta* fields for display — a different shape (this produces the structured
/// MovieViewDto javinizer-go's UpdateResultAsync expects) for a different purpose. The two
/// FormatActressName-style helpers also format names differently by design: this one shows
/// "First Last (Japanese)" for the Review card; MovieMetadataMapper's collapses to a single
/// "Last First" (or Japanese-only) name for the Movie.MetaActresses summary field. They are not
/// meant to be unified.</summary>
public static class TorrentSortEditingHelper
{
    /// <summary>Compare the selected source with the scrape's original image. The backend crop
    /// flag alone cannot identify a user replacement: it may be false for the default too.</summary>
    public static bool HasCustomPoster(MovieViewDto movie)
    {
        var original = !string.IsNullOrWhiteSpace(movie.OriginalPosterUrl)
            ? movie.OriginalPosterUrl
            : movie.OriginalCoverUrl;
        return !string.IsNullOrWhiteSpace(movie.PosterUrl)
            && !string.IsNullOrWhiteSpace(original)
            && !string.Equals(movie.PosterUrl, original, StringComparison.Ordinal);
    }

    /// <summary>Deep-enough clone for an edit buffer — new list instances for Actresses/Genres/
    /// ScreenshotUrls so edits don't mutate the original job-data result until saved. Every
    /// field javinizer-go sent is carried over, including the ones the editor never shows
    /// (SourceName/SourceUrl and the undeclared members in Extra): its PATCH rebuilds the whole
    /// movie from the payload, so anything left out of the clone is blanked on save.</summary>
    public static MovieViewDto Clone(MovieViewDto movie) => new()
    {
        Id = movie.Id,
        Code = movie.Code,
        DisplayTitle = movie.DisplayTitle,
        Title = movie.Title,
        OriginalTitle = movie.OriginalTitle,
        Description = movie.Description,
        ReleaseDate = movie.ReleaseDate,
        ReleaseYear = movie.ReleaseYear,
        Director = movie.Director,
        Maker = movie.Maker,
        Label = movie.Label,
        Series = movie.Series,
        Runtime = movie.Runtime,
        RatingScore = movie.RatingScore,
        RatingVotes = movie.RatingVotes,
        PosterUrl = movie.PosterUrl,
        CoverUrl = movie.CoverUrl,
        CroppedPosterUrl = movie.CroppedPosterUrl,
        ShouldCropPoster = movie.ShouldCropPoster,
        OriginalShouldCropPoster = movie.OriginalShouldCropPoster,
        PosterCropBounds = movie.PosterCropBounds,
        PosterCropSourceFull = movie.PosterCropSourceFull,
        OriginalPosterUrl = movie.OriginalPosterUrl,
        OriginalCoverUrl = movie.OriginalCoverUrl,
        TrailerUrl = movie.TrailerUrl,
        SourceName = movie.SourceName,
        SourceUrl = movie.SourceUrl,
        ScreenshotUrls = movie.ScreenshotUrls != null ? new List<string>(movie.ScreenshotUrls) : new List<string>(),
        CastVersion = movie.CastVersion,
        Actresses = movie.Actresses != null ? new List<ActressViewDto>(movie.Actresses) : new List<ActressViewDto>(),
        Genres = movie.Genres != null ? new List<GenreViewDto>(movie.Genres) : new List<GenreViewDto>(),
        Extra = movie.Extra != null ? new Dictionary<string, JsonElement>(movie.Extra) : null
    };

    /// <summary>Copies the image fields (poster, crop, cover, screenshots) from the live result
    /// onto the edit buffer before a save. The editor's Media actions change these in
    /// javinizer-go directly, so the buffer cloned at open is stale for them; PATCHing it would
    /// revert a crop or poster pick (an explicit null poster_crop_bounds clears the crop). The
    /// undeclared members (Extra, e.g. original_cropped_poster_url) come from the live result
    /// too: the editor never changes them, so the live copy is the freshest.</summary>
    public static void CopyMediaFields(MovieViewDto from, MovieViewDto to)
    {
        to.PosterUrl = from.PosterUrl;
        to.CoverUrl = from.CoverUrl;
        to.CroppedPosterUrl = from.CroppedPosterUrl;
        to.ShouldCropPoster = from.ShouldCropPoster;
        to.OriginalShouldCropPoster = from.OriginalShouldCropPoster;
        to.PosterCropBounds = from.PosterCropBounds;
        to.PosterCropSourceFull = from.PosterCropSourceFull;
        to.OriginalPosterUrl = from.OriginalPosterUrl;
        to.OriginalCoverUrl = from.OriginalCoverUrl;
        to.ScreenshotUrls = from.ScreenshotUrls != null ? new List<string>(from.ScreenshotUrls) : new List<string>();
        to.Extra = from.Extra != null ? new Dictionary<string, JsonElement>(from.Extra) : null;
    }

    /// <summary>Whether two copies of a movie have the same metadata, apart from what
    /// <see cref="CopyMediaFields"/> takes from the live result. Ignores what javinizer-go changes by
    /// itself when it saves: the rendered display title, database ids, the order of cast and genres,
    /// and empty values coming back as null, "" or 0. It can also update the cast itself; pass
    /// <paramref name="ignoreCast"/> where that doesn't matter.</summary>
    public static bool HasSameMetadata(MovieViewDto a, MovieViewDto b, bool ignoreCast = false)
    {
        return SameText(a.Id, b.Id)
            && SameText(a.Title, b.Title)
            && SameText(a.OriginalTitle, b.OriginalTitle)
            && SameText(a.Description, b.Description)
            && SameText(a.Director, b.Director)
            && SameText(a.Maker, b.Maker)
            && SameText(a.Label, b.Label)
            && SameText(a.Series, b.Series)
            && SameText(a.TrailerUrl, b.TrailerUrl)
            && a.ReleaseDate?.Date == b.ReleaseDate?.Date
            && (a.ReleaseYear ?? 0) == (b.ReleaseYear ?? 0)
            && (a.Runtime ?? 0) == (b.Runtime ?? 0)
            && (a.RatingScore ?? 0) == (b.RatingScore ?? 0)
            && (a.RatingVotes ?? 0) == (b.RatingVotes ?? 0)
            && (ignoreCast || CastNames(a).SequenceEqual(CastNames(b)))
            && GenreNames(a).SequenceEqual(GenreNames(b));

        static bool SameText(string? x, string? y) => (x ?? "") == (y ?? "");
        static IEnumerable<(string, string, string)> CastNames(MovieViewDto m) =>
            (m.Actresses ?? []).Select(x => (x.FirstName ?? "", x.LastName ?? "", x.JapaneseName ?? "")).Order();
        static IEnumerable<string> GenreNames(MovieViewDto m) =>
            (m.Genres ?? []).Select(g => g.Name ?? "").Order(StringComparer.Ordinal);
    }

    /// <summary>Whether both have the same cast entries in the same order, as when neither was edited.</summary>
    public static bool HasSameCast(MovieViewDto a, MovieViewDto b)
    {
        return Entries(a).SequenceEqual(Entries(b));

        static IEnumerable<(int?, int?, string?, string?, string?, string?)> Entries(MovieViewDto m) =>
            (m.Actresses ?? []).Select(x => (x.Id, x.DmmId, x.FirstName, x.LastName, x.JapaneseName, x.ThumbUrl));
    }

    /// <summary>The revisions a save of <paramref name="result"/> must be based on: those of every part
    /// of its movie in <paramref name="job"/>, by result id. javinizer-go counts every
    /// result whose <c>movie_id</c> (from the file name) or scraped id is this result's <c>movie_id</c>,
    /// ignoring case, excluded and failed ones too. Null when the server sent no revision.</summary>
    public static IReadOnlyDictionary<string, ulong>? MovieRevisions(BatchJobResponseDto? job, BatchFileResultDto? result)
    {
        if (result?.Revision is not { } own) return null;
        var revisions = new Dictionary<string, ulong> { [result.ResultId] = own };
        if (string.IsNullOrWhiteSpace(result.MovieId)) return revisions;
        foreach (var part in job?.Results?.Values ?? Enumerable.Empty<BatchFileResultDto>())
        {
            if (part.Revision is { } revision
                && (string.Equals(part.MovieId, result.MovieId, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(part.Movie?.Id, result.MovieId, StringComparison.OrdinalIgnoreCase)))
            {
                revisions[part.ResultId] = revision;
            }
        }

        return revisions;
    }

    public static string FormatActressName(ActressViewDto a)
    {
        var fullName = ActorDisplayName.WesternOrder(a.FirstName, a.LastName);
        if (!string.IsNullOrWhiteSpace(fullName) && !string.IsNullOrWhiteSpace(a.JapaneseName) && fullName != a.JapaneseName)
        {
            return $"{fullName} ({a.JapaneseName})";
        }
        return !string.IsNullOrWhiteSpace(fullName) ? fullName : (a.JapaneseName ?? "");
    }

    /// <summary>Same person, for the editor's duplicate check: same javinizer id
    /// when both have one, else same Japanese name (spaces ignored), else same first + last name,
    /// case-insensitively.</summary>
    public static bool IsSameActress(ActressViewDto a, ActressViewDto b)
    {
        if (a.Id is > 0 && b.Id is > 0) return a.Id == b.Id;
        if (CompactJapanese(a.JapaneseName) is { } ja && CompactJapanese(b.JapaneseName) is { } jb) return ja == jb;
        var nameA = ActorDisplayName.WesternOrder(a.FirstName, a.LastName);
        return nameA.Length > 0 && string.Equals(nameA, ActorDisplayName.WesternOrder(b.FirstName, b.LastName), StringComparison.OrdinalIgnoreCase);
    }

    private static string? CompactJapanese(string? name) =>
        string.IsNullOrWhiteSpace(name) ? null : name.CompactName();
}

/// <summary>Chip labels for the sort editor's cast: romaji "First Last" first and
/// the Japanese name second; a Japanese-only actress shows her Japanese name as the main label.</summary>
public static class SortEditorFormat
{
    public static string ActressPrimaryName(ActressViewDto a)
    {
        var full = ActorDisplayName.WesternOrder(a.FirstName, a.LastName);
        return full.Length > 0 ? full : a.JapaneseName ?? "";
    }

    public static string? ActressSecondaryName(ActressViewDto a) =>
        !string.IsNullOrWhiteSpace(a.JapaneseName) && ActressPrimaryName(a) != a.JapaneseName ? a.JapaneseName : null;
}

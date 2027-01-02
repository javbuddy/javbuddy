using System.Text.RegularExpressions;
using Javbuddy.Models;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Nfo;
using Javbuddy.Services.Tags;

namespace Javbuddy.Services.Api;

// Movie, code-status, parse and lookup mapping (ApiMovieContracts.cs). None of these hands out a server path: file
// names only, and error text has any absolute path in it replaced (RedactPaths).
public static partial class ApiMappers
{
    public static CodeLibraryStatus ToCodeLibraryStatus(LibraryCodeState state) => state switch
    {
        LibraryCodeState.Wanted => CodeLibraryStatus.Wanted,
        LibraryCodeState.Downloading => CodeLibraryStatus.Downloading,
        LibraryCodeState.Got => CodeLibraryStatus.Got,
        LibraryCodeState.Deleted => CodeLibraryStatus.Deleted,
        _ => CodeLibraryStatus.Untracked,
    };

    // The app's own enums never reach the wire: each maps to its API-owned enum here, so renaming a domain member can't
    // change the contract.
    public static ApiMovieStatus ToApiMovieStatus(MovieStatus status) => status switch
    {
        MovieStatus.Got => ApiMovieStatus.Got,
        _ => ApiMovieStatus.Wanted,
    };

    public static MovieStatus ToMovieStatus(ApiMovieStatus status) => status switch
    {
        ApiMovieStatus.Got => MovieStatus.Got,
        ApiMovieStatus.Wanted => MovieStatus.Missing,
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, null),
    };

    public static ApiContentType ToApiContentType(MovieContentType contentType) => contentType switch
    {
        MovieContentType.Uncensored => ApiContentType.Uncensored,
        MovieContentType.Decensored => ApiContentType.Decensored,
        _ => ApiContentType.Censored,
    };

    public static MovieContentType ToMovieContentType(ApiContentType contentType) => contentType switch
    {
        ApiContentType.Censored => MovieContentType.Censored,
        ApiContentType.Uncensored => MovieContentType.Uncensored,
        ApiContentType.Decensored => MovieContentType.Decensored,
        _ => throw new ArgumentOutOfRangeException(nameof(contentType), contentType, null),
    };

    public static ApiNfoDrift ToApiNfoDrift(NfoDriftKind drift) => drift switch
    {
        NfoDriftKind.JavbuddyChanged => ApiNfoDrift.JavbuddyChanged,
        NfoDriftKind.ExternalEdit => ApiNfoDrift.ExternalEdit,
        NfoDriftKind.BothChanged => ApiNfoDrift.BothChanged,
        NfoDriftKind.Unreadable => ApiNfoDrift.Unreadable,
        _ => ApiNfoDrift.None,
    };

    /// <summary>A tracked code links to its movie's page, any other code to the page that previews it.</summary>
    public static CodeStatus ToCodeStatus(LibraryCodeStatus status)
    {
        var tracked = status.MovieId is not null && status.MatchedCode is not null;
        var pageCode = tracked ? status.MatchedCode : status.Code.Trim();
        return new CodeStatus(
            status.Code,
            status.MatchedCode,
            ToCodeLibraryStatus(status.State),
            status.MovieId,
            status.Title,
            string.IsNullOrEmpty(pageCode) ? null : MovieWebUrl(pageCode),
            status.JellyfinUrl,
            status.PrimaryFile is { } file
                ? new CodeStatusVersion(file.FileName, Resolution(file.Width, file.Height), file.Width, file.Height, file.VideoCodec, file.OverallBitRateKbps, file.FileSizeBytes, file.VrType)
                : null,
            status.VersionCount);
    }

    /// <summary><paramref name="status"/> is null when the title held no code.</summary>
    public static ParseResult ToParseResult(string? code, LibraryCodeStatus? status) => code is null || status is null
        ? new ParseResult(null, null, null, CodeLibraryStatus.Untracked, null)
        : new ParseResult(code, CodeNormalization.Normalize(code), status.MatchedCode, ToCodeLibraryStatus(status.State), status.MovieId);

    /// <summary>From the Movies grid's projection (<see cref="IMovieGridQueryService.GetRangeAsync"/>).
    /// <paramref name="downloading"/> is what <see cref="LibraryCodeStates.GetDownloadingCodesAsync"/> read for the page.</summary>
    public static MovieSummary ToMovieSummary(Movie movie, IReadOnlySet<string> downloading) => new(
        movie.Id,
        movie.Code,
        TitleOf(movie),
        movie.MetaStudio,
        DateOf(movie.MetaReleaseDate),
        ToApiMovieStatus(movie.Status),
        movie.IsFavorite,
        movie.IsVr,
        ToApiContentType(movie.ContentType),
        movie.FileCount,
        movie.LocalFileSizeBytes,
        movie.MetaRuntimeMinutes,
        ToApiNfoDrift(movie.NfoDriftKind),
        LibraryCodeStates.Of(TrackedMovieRef.From(movie), deleted: false, downloading) == LibraryCodeState.Downloading,
        PosterUrlOf(movie),
        MovieWebUrl(movie.Code));

    /// <summary>From <see cref="IMovieGridQueryService.GetMissingPageAsync"/>'s projection.</summary>
    public static MissingMovie ToMissingMovie(Movie movie) => new(
        movie.Id,
        movie.Code,
        TitleOf(movie),
        movie.MetaStudio,
        DateOf(movie.MetaReleaseDate),
        MovieWebUrl(movie.Code));

    /// <summary>From <see cref="IMovieCleanupService.GetQueuePageAsync"/>'s projection.</summary>
    public static CleanupQueueMovie ToCleanupQueueMovie(CleanupQueueRow row) => new(
        row.Movie.Id,
        row.Movie.Code,
        TitleOf(row.Movie),
        row.Movie.IsFavorite,
        [.. row.CastNames.Take(ApiMovieOperations.MaxCleanupCastNames)],
        row.CastNames.Count,
        row.Movie.LocalFileSizeBytes,
        Utc(row.Movie.FileAddedAt ?? row.Movie.CreatedAt),
        Utc(row.Movie.LastReviewedAt),
        row.CumulativeSizeBytes);

    /// <summary>A movie read with its files and tags (<see cref="IMovieDetailQueryService.GetByIdAsync"/>).</summary>
    public static MovieDetail ToMovieDetail(Movie movie, IEnumerable<MovieCastEntry> cast, string? jellyfinUrl, string? matchedCode) => new(
        movie.Id,
        movie.Code,
        TitleOf(movie),
        movie.MetaOriginalTitle,
        movie.MetaDescription,
        movie.MetaDirector,
        movie.MetaStudio,
        movie.MetaLabel,
        movie.MetaSeries,
        DateOf(movie.MetaReleaseDate),
        movie.MetaRuntimeMinutes,
        movie.MetaRatingScore,
        movie.MetaRatingVotes,
        ToApiMovieStatus(movie.Status),
        movie.IsFavorite,
        movie.IsVr,
        ToApiContentType(movie.ContentType),
        ToMovieReviewState(movie),
        Utc(movie.FileAddedAt ?? movie.CreatedAt),
        [.. movie.MovieTags
            .OrderBy(t => TagLabel.Format(t.Tag.ParentTag?.Name, t.Tag.Name), StringComparer.OrdinalIgnoreCase)
            .Select(ToMovieTagItem)],
        GenresOf(movie.MovieTags),
        [.. GenresOf(movie.MovieTags).Select(ToGenreItem)],
        [.. cast.Select(c => ToCastMember(c))],
        ToMovieVersions(movie.MovieFiles),
        ToApiNfoDrift(movie.NfoDriftKind),
        PosterUrlOf(movie),
        MovieWebUrl(movie.Code),
        jellyfinUrl,
        movie.HasLocalVideo ? MovieStreamUrl(movie.Id) : null,
        matchedCode);

    public static MovieReviewState ToMovieReviewState(Movie movie) =>
        new(movie.CleanupBlacklisted, Utc(movie.CleanupSnoozedUntil), Utc(movie.LastReviewedAt));

    /// <summary>The movie's plain (not actor) tags as genre filter values: the name, or "Parent##Name" for a subtag, the
    /// form <c>/movies?genre=</c> and <c>/movies/options</c> use.</summary>
    public static IReadOnlyList<string> GenresOf(IEnumerable<MovieTag> links) =>
        [.. links
            .Where(l => !l.Tag.IsActorTag)
            .Select(l => l.Tag.ParentTag is { } parent ? $"{parent.Name}{Tag.HierarchyDelimiter}{l.Tag.Name}" : l.Tag.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)];

    /// <summary>A genre filter value ("Name", or "Parent##Name" for a subtag) as its parts.</summary>
    public static GenreItem ToGenreItem(string value)
    {
        var split = value.IndexOf(Tag.HierarchyDelimiter, StringComparison.Ordinal);
        return split < 0
            ? new GenreItem(value, null, value)
            : new GenreItem(value[(split + Tag.HierarchyDelimiter.Length)..], value[..split], value);
    }

    public static MovieTagItem ToMovieTagItem(MovieTag link) => new(
        link.TagId,
        link.Tag.Name,
        TagLabel.Format(link.Tag.ParentTag?.Name, link.Tag.Name),
        link.Tag.ParentTagId,
        link.Tag.IsActorTag,
        link.IsExplicit,
        link.FromClips);

    public static CastMember ToCastMember(MovieCastEntry entry) => new(
        entry.Name,
        entry.ActorId,
        entry is { HasImage: true, ActorId: { } actorId } ? ActorThumbUrl(actorId) : null,
        entry.Age,
        entry.IsPlaceholder);

    /// <summary>The primary version first, then by file name.</summary>
    public static IReadOnlyList<MovieVersion> ToMovieVersions(IEnumerable<MovieFile> files) =>
        [.. files.MainFirst().Select(ToMovieVersion)];

    public static MovieVersion ToMovieVersion(MovieFile file) => new(
        file.Id,
        Path.GetFileName(file.FileName),
        file.VersionTag,
        file.IsPrimary,
        file.FileSizeBytes,
        Resolution(file.Width, file.Height),
        file.Width,
        file.Height,
        file.VideoCodec,
        file.OverallBitRateKbps,
        file.DurationSeconds,
        file.VrType,
        ToApiContentType(file.ContentType));

    public static NfoStatus ToNfoStatus(MovieNfoDrift drift, string? proposedNfo) => new(
        drift.MovieId,
        drift.Code,
        drift.HasConflict,
        ToApiNfoDrift(drift.Kind),
        RedactPaths(drift.Details),
        proposedNfo);

    public static DeletePreview ToDeletePreview(MovieFolderDeletePreview preview)
    {
        var folderName = preview.FolderPath is { } folder ? Path.GetFileName(Path.TrimEndingDirectorySeparator(folder)) : null;
        var error = preview.ErrorMessage;
        if (error is not null && preview.FolderPath is not null)
        {
            error = error.Replace(preview.FolderPath, folderName, StringComparison.Ordinal);
        }
        return new DeletePreview(
            folderName,
            [.. preview.Files.Select(f => new DeletePreviewFile(f.RelativePath, f.SizeBytes))],
            preview.TotalBytes,
            RedactPaths(error));
    }

    public static MovieLookup ToMovieLookup(MovieLookupResult result) => new(
        result.Code,
        result.Source == MovieLookupSource.Javinizer ? LookupSource.Javinizer : LookupSource.R18Dev,
        result.Title,
        result.OriginalTitle,
        result.Description,
        result.ReleaseDate,
        result.RuntimeMinutes,
        result.Studio,
        result.Label,
        result.Series,
        result.Director,
        result.Actresses,
        result.Genres,
        result.CoverUrl,
        result.TrailerUrl,
        result.Tracked,
        ToCodeLibraryStatus(result.State),
        result.MovieId,
        result.MatchedCode,
        MovieWebUrl(result.MatchedCode ?? result.Code));

    /// <summary>Everything but the library-root names, which are server paths.</summary>
    public static MovieOptions ToMovieOptions(MovieLibraryOptions options) => new(
        options.FilesCount,
        options.TotalFileSizeBytes,
        options.Codecs,
        options.Studios,
        options.Genres,
        [.. options.Genres.Select(ToGenreItem)],
        [.. options.Actors.Select(a => new NamedOption(a.Id, a.Name))],
        [.. options.ActorTags.Select(a => new NamedOption(a.Id, a.Name))],
        new ActorAttributeBounds(
            options.ActorAttributes.CupSizes,
            ToBounds(options.ActorAttributes.Height),
            ToBounds(options.ActorAttributes.Bust),
            ToBounds(options.ActorAttributes.Waist),
            ToBounds(options.ActorAttributes.Hips),
            ToBounds(options.ActorAttributes.Age),
            options.ActorAttributes.Transgender),
        new MovieCountBounds(ToBounds(options.Counts.Scenes), ToBounds(options.Counts.Highlights), ToBounds(options.Counts.Apexes)),
        new MovieRangeBounds(
            ToBounds(options.Ranges.ReleaseYear),
            ToBounds(options.Ranges.RuntimeMinutes),
            ToBounds(options.Ranges.BitrateMbps),
            ToBounds(options.Ranges.FileSizeGb),
            ToBounds(options.Ranges.CastSize)));

    private static Bounds? ToBounds(RangeBounds? bounds) => bounds is null ? null : new Bounds(bounds.Min, bounds.Max);

    /// <summary>The API query filter as the Movies grid's own. Left-out lists stay null (no filter).</summary>
    public static MovieGridFilter ToGridFilter(MovieQueryFilter? filter)
    {
        if (filter is null) return new MovieGridFilter();
        return new MovieGridFilter(
            Status: filter.Status switch
            {
                StatusFilter.Got => MovieStatus.Got,
                StatusFilter.Wanted => MovieStatus.Missing,
                _ => null,
            },
            Resolutions: filter.Resolutions?.Select(ToResolutionOption).ToList(),
            ScanTypes: filter.ScanTypes?.Select(s => s == ScanTypeFilter.Interlaced ? MovieScanTypeFilterOption.Interlaced : MovieScanTypeFilterOption.Progressive).ToList(),
            Codecs: filter.Codecs,
            Studios: filter.Studios,
            Genres: filter.Genres,
            Features: filter.Features?.Select(ToFeatureOption).ToList(),
            Text: filter.Q,
            CodePrefix: filter.CodePrefix,
            NfoDriftKinds: filter.NfoDrift?.Select(ToNfoDriftKind).ToList(),
            ActorAttributes: filter.ActorAttributes is { } attributes ? ToActorAttributeSelection(attributes) : null,
            ActorIds: filter.ActorIds,
            ActorTagIds: filter.ActorTagIds,
            MatchAllGenres: filter.MatchAllGenres,
            MatchAllActorTags: filter.MatchAllActorTags,
            Counts: filter.Counts is { } counts
                ? new MovieCountSelection { Scenes = ToIntRange(counts.Scenes), Highlights = ToIntRange(counts.Highlights), Apexes = ToIntRange(counts.Apexes) }
                : null,
            Ranges: filter.Ranges is { } ranges
                ? new MovieRangeSelection
                {
                    ReleaseYear = ToIntRange(ranges.ReleaseYear),
                    RuntimeMinutes = ToIntRange(ranges.RuntimeMinutes),
                    BitrateMbps = ToIntRange(ranges.BitrateMbps),
                    FileSizeGb = ToIntRange(ranges.FileSizeGib),
                    CastSize = ToIntRange(ranges.CastSize),
                }
                : null,
            ExcludedStudios: filter.ExcludedStudios,
            ExcludedGenres: filter.ExcludedGenres,
            ExcludedActorIds: filter.ExcludedActorIds,
            ExcludedActorTagIds: filter.ExcludedActorTagIds,
            ContentTypes: filter.ContentTypes?.Select(ToContentType).ToList(),
            ExcludedContentTypes: filter.ExcludedContentTypes?.Select(ToContentType).ToList(),
            ReleasedFrom: ApiMovieOperations.ParseDate(filter.ReleasedFrom),
            ReleasedTo: ApiMovieOperations.ParseDate(filter.ReleasedTo));
    }

    private static MovieResolutionFilterOption ToResolutionOption(ResolutionFilter resolution) => resolution switch
    {
        ResolutionFilter.Hd => MovieResolutionFilterOption.Hd,
        ResolutionFilter.FourK => MovieResolutionFilterOption.FourK,
        ResolutionFilter.EightK => MovieResolutionFilterOption.EightK,
        _ => MovieResolutionFilterOption.Sd,
    };

    private static MovieFeatureFilterOption ToFeatureOption(FeatureFilter feature) => feature switch
    {
        FeatureFilter.HasSubtitles => MovieFeatureFilterOption.HasSubtitles,
        FeatureFilter.HasTrailers => MovieFeatureFilterOption.HasTrailers,
        FeatureFilter.MultipleVersions => MovieFeatureFilterOption.MultipleVersions,
        FeatureFilter.UnmatchedActors => MovieFeatureFilterOption.UnmatchedActors,
        FeatureFilter.MissingCast => MovieFeatureFilterOption.MissingCast,
        FeatureFilter.Favorites => MovieFeatureFilterOption.Favorites,
        FeatureFilter.HasFavoriteScene => MovieFeatureFilterOption.HasFavoriteScene,
        FeatureFilter.Vr => MovieFeatureFilterOption.Vr,
        FeatureFilter.HasFavoriteActor => MovieFeatureFilterOption.HasFavoriteActor,
        FeatureFilter.HasRetiredActor => MovieFeatureFilterOption.HasRetiredActor,
        FeatureFilter.MetadataIncomplete => MovieFeatureFilterOption.MetadataIncomplete,
        FeatureFilter.HasUnidentifiedActor => MovieFeatureFilterOption.HasUnidentifiedActor,
        FeatureFilter.HasTrickplay => MovieFeatureFilterOption.HasTrickplay,
        FeatureFilter.UnplayableInBrowser => MovieFeatureFilterOption.UnplayableInBrowser,
        FeatureFilter.BlacklistedFromCleanup => MovieFeatureFilterOption.BlacklistedFromCleanup,
        FeatureFilter.SnoozedInCleanup => MovieFeatureFilterOption.SnoozedInCleanup,
        _ => throw new ArgumentOutOfRangeException(nameof(feature), feature, null),
    };

    private static MovieContentType ToContentType(ContentTypeFilter contentType) => contentType switch
    {
        ContentTypeFilter.Uncensored => MovieContentType.Uncensored,
        ContentTypeFilter.Decensored => MovieContentType.Decensored,
        _ => MovieContentType.Censored,
    };

    /// <summary>The other way round from <see cref="ToApiNfoDrift"/>.</summary>
    public static NfoDriftKind ToNfoDriftKind(ApiNfoDrift drift) => drift switch
    {
        ApiNfoDrift.None => NfoDriftKind.None,
        ApiNfoDrift.JavbuddyChanged => NfoDriftKind.JavbuddyChanged,
        ApiNfoDrift.ExternalEdit => NfoDriftKind.ExternalEdit,
        ApiNfoDrift.BothChanged => NfoDriftKind.BothChanged,
        ApiNfoDrift.Unreadable => NfoDriftKind.Unreadable,
        _ => throw new ArgumentOutOfRangeException(nameof(drift), drift, null),
    };

    private static NfoDriftKind ToNfoDriftKind(NfoDriftFilter drift) => drift switch
    {
        NfoDriftFilter.JavbuddyChanged => NfoDriftKind.JavbuddyChanged,
        NfoDriftFilter.ExternalEdit => NfoDriftKind.ExternalEdit,
        NfoDriftFilter.BothChanged => NfoDriftKind.BothChanged,
        _ => NfoDriftKind.Unreadable,
    };

    private static ActorAttributeSelection ToActorAttributeSelection(ActorAttributesFilter filter) => new()
    {
        CupSizes = filter.CupSizes ?? [],
        Height = ToIntRange(filter.HeightCm),
        Bust = ToIntRange(filter.BustCm),
        Waist = ToIntRange(filter.WaistCm),
        Hips = ToIntRange(filter.HipsCm),
        Age = ToIntRange(filter.Age),
        Transgender = filter.Transgender switch
        {
            TransgenderChoice.Only => TransgenderFilter.Only,
            TransgenderChoice.Exclude => TransgenderFilter.Exclude,
            _ => TransgenderFilter.Any,
        },
    };

    private static IntRange ToIntRange(NumberRange? range) => range is null ? IntRange.None : new IntRange(range.Min, range.Max);

    /// <summary>"1920x1080", or null unless both are known.</summary>
    public static string? Resolution(int? width, int? height) => width is { } w && height is { } h ? $"{w}x{h}" : null;

    /// <summary>Replaces every absolute path in a message (an IO error's text, say) with "…", so error text never shows
    /// where the server keeps its files. A quoted path is replaced up to its closing quote, spaces and all.</summary>
    public static string? RedactPaths(string? message) => message is null
        ? null
        : UnquotedAbsolutePathRegex().Replace(QuotedAbsolutePathRegex().Replace(message, "$1…$1"), "…");

    /// <summary>The same for a message that may name one of these folders without quotes. Their spaces then don't end the path,
    /// only one after them does. Never leaves more than <see cref="RedactPaths(string?)"/>.</summary>
    /// <param name="folders">The longest first, without a separator at the end.</param>
    private static string RedactPaths(string message, IReadOnlyList<string> folders)
    {
        // A quoted path ends at its quote, whatever folder it starts with.
        message = QuotedAbsolutePathRegex().Replace(message, "$1…$1");
        // Only the folder itself or something in it: "/data" isn't the start of "/data-vr".
        message = folders.Aggregate(message, (text, folder) =>
            Regex.Replace(text, $@"(?<![\w.~:/\\…]){Regex.Escape(folder)}(?:[\\/][^\s""'“”]*|[.,:;!?)\]]*(?=[\s""'“”]|$))", "…"));
        return RedactPaths(message)!;
    }

    // A Unix path ("/media/x") or a Windows one ("D:\x", "\\server\share") inside quotes.
    [GeneratedRegex(@"(['""“”])(?:[A-Za-z]:[\\/]|\\\\|/)[^'""“”\r\n]*\1")]
    private static partial Regex QuotedAbsolutePathRegex();

    // The same, unquoted: up to the next quote or whitespace. The lookbehind keeps "N/A", "and/or" and URLs
    // ("https://…") whole, and a path needs something after its first separator, so a lone " / " stays too.
    [GeneratedRegex(@"(?<![\w.~:/\\…])(?:[A-Za-z]:[\\/]|\\\\|/)[^\s""'“”]+")]
    private static partial Regex UnquotedAbsolutePathRegex();

    private static string? TitleOf(Movie movie) =>
        !string.IsNullOrWhiteSpace(movie.MetaTitle) ? movie.MetaTitle : !string.IsNullOrWhiteSpace(movie.Title) ? movie.Title : null;

    private static DateOnly? DateOf(DateTime? value) => value is { } date ? DateOnly.FromDateTime(date) : null;

    // Same rule as the header search and the Movies grid: a movie has a poster once metadata named its source.
    private static string? PosterUrlOf(Movie movie) =>
        string.IsNullOrWhiteSpace(movie.MetaSourceName) || string.IsNullOrWhiteSpace(movie.Code)
            ? null
            : PosterThumbUrl(movie.Code, movie.PosterVersion);
}

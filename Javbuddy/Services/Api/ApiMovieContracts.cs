using System.ComponentModel;
using System.Text.Json.Serialization;

namespace Javbuddy.Services.Api;

// The /api/v1 movie, code-status, parse and lookup contracts (see ApiContracts.cs for the conventions, enums included).
// Release dates are calendar dates ("2024-05-01"), not instants.

/// <summary>A tracked movie's status: <c>wanted</c> (not in the library yet) or <c>got</c>. A wanted movie stays
/// <c>wanted</c> here while its torrent downloads; /movies/status and /catalog call it <c>downloading</c>.</summary>
[JsonConverter(typeof(ApiEnumConverter<ApiMovieStatus>))]
public enum ApiMovieStatus
{
    [JsonStringEnumMemberName("wanted")] Wanted,
    [JsonStringEnumMemberName("got")] Got,
}

/// <summary>A movie's or version's content type. <c>decensored</c>: a censored release whose mosaic was removed by a
/// model.</summary>
[JsonConverter(typeof(ApiEnumConverter<ApiContentType>))]
public enum ApiContentType
{
    [JsonStringEnumMemberName("censored")] Censored,
    [JsonStringEnumMemberName("uncensored")] Uncensored,
    [JsonStringEnumMemberName("decensored")] Decensored,
}

/// <summary>How a movie's .nfo differs from Javbuddy's metadata: <c>none</c>, <c>javbuddyChanged</c> (Javbuddy's side
/// changed), <c>externalEdit</c> (the .nfo was edited outside Javbuddy), <c>bothChanged</c>, or <c>unreadable</c>.</summary>
[JsonConverter(typeof(ApiEnumConverter<ApiNfoDrift>))]
public enum ApiNfoDrift
{
    [JsonStringEnumMemberName("none")] None,
    [JsonStringEnumMemberName("javbuddyChanged")] JavbuddyChanged,
    [JsonStringEnumMemberName("externalEdit")] ExternalEdit,
    [JsonStringEnumMemberName("bothChanged")] BothChanged,
    [JsonStringEnumMemberName("unreadable")] Unreadable,
}

/// <summary>Where a code stands in the library, in /movies/status, /movies/lookup, /parse and /catalog. <c>downloading</c> is a wanted
/// movie with an active torrent (queued, downloading, seeding or completed, and neither sorted nor removed from the
/// queue); <c>got</c> beats both; <c>deleted</c> is a code that isn't tracked now but is in the delete history.</summary>
[JsonConverter(typeof(ApiEnumConverter<CodeLibraryStatus>))]
public enum CodeLibraryStatus
{
    [JsonStringEnumMemberName("untracked")] Untracked,
    [JsonStringEnumMemberName("wanted")] Wanted,
    [JsonStringEnumMemberName("downloading")] Downloading,
    [JsonStringEnumMemberName("got")] Got,
    [JsonStringEnumMemberName("deleted")] Deleted,
}

/// <summary>POST /movies/status: up to 500 codes, as found on a page (any case, with or without a hyphen, zero-padded or
/// with a distributor prefix).</summary>
public sealed record CodeStatusRequest([ApiNotNull, ApiLimits(Min = 1, Max = ApiMovieOperations.MaxStatusCodes)] IReadOnlyList<string>? Codes);

/// <summary>One entry per requested code, in request order.</summary>
public sealed record CodeStatusResponse(IReadOnlyList<CodeStatus> Items);

/// <summary>One code's library status. <c>matchedCode</c> is the library code it resolved to (for <c>deleted</c>, the
/// deleted movie's code), null when nothing matched. <c>webUrl</c> is the movie's Javbuddy page, or for a code the
/// library doesn't track, the page that previews it; null only for a blank code. <c>primary</c> is the main version
/// and <c>versionCount</c> how many there are, for a <c>got</c> movie only: any other status has null and 0.</summary>
public sealed record CodeStatus(
    string Code,
    string? MatchedCode,
    CodeLibraryStatus Status,
    int? MovieId,
    string? Title,
    string? WebUrl,
    string? JellyfinUrl,
    [property: Description("The main version, for a got movie only.")] CodeStatusVersion? Primary,
    int VersionCount);

/// <summary>The main version's file name (never a path) and media details. <c>resolution</c> is "1920x1080", and
/// <c>width</c> and <c>height</c> the same in pixels; all three are null when the video wasn't probed.</summary>
public sealed record CodeStatusVersion(string FileName, string? Resolution, int? Width, int? Height, string? VideoCodec, int? BitrateKbps, long SizeBytes, string? VrType);

/// <summary>GET /parse: the code found in a release or file name (null when there is none), its normalized form (upper
/// case, no hyphen), and its library status as in /movies/status.</summary>
public sealed record ParseResult(string? Code, string? NormalizedCode, string? MatchedCode, CodeLibraryStatus Status, int? MovieId);

/// <summary>A movie in a list. <c>versionCount</c> is how many versions (video files) it has and <c>sizeBytes</c> their size
/// together, null without a file; <c>runtimeMinutes</c> is the metadata's. <c>sort=size</c> and <c>sort=runtime</c> go by
/// these two. <c>nfoDrift</c> is the .nfo drift last recorded, as in /movies/{id}. <c>isDownloading</c> is a wanted movie
/// that /movies/status calls <c>downloading</c>; its <c>status</c> stays <c>wanted</c>. <c>posterUrl</c> is its poster
/// thumbnail, or null when it has no metadata.</summary>
public sealed record MovieSummary(
    int Id,
    string Code,
    string? Title,
    string? Studio,
    DateOnly? ReleaseDate,
    ApiMovieStatus Status,
    bool IsFavorite,
    bool IsVr,
    ApiContentType ContentType,
    int VersionCount,
    [property: Description("All versions together.")] long? SizeBytes,
    int? RuntimeMinutes,
    [property: Description("Which side changed, as last recorded.")] ApiNfoDrift NfoDrift,
    [property: Description("Wanted, with an active torrent.")] bool IsDownloading,
    string? PosterUrl,
    string WebUrl);

/// <summary>GET /movies/missing: a wanted movie, by release date.</summary>
public sealed record MissingMovie(int Id, string Code, string? Title, string? Studio, DateOnly? ReleaseDate, string WebUrl);

/// <summary>GET /movies/cleanup-queue: a page of the movies the Cleanup page would go through, in the same order.
/// <c>totalSizeBytes</c> is the size of all of them, not only of this page.</summary>
public sealed record CleanupQueue(
    IReadOnlyList<CleanupQueueMovie> Items,
    int Total,
    int Skip,
    int Take,
    [property: Description("Of the whole queue.")] long TotalSizeBytes);

/// <summary>A movie in the Cleanup queue. <c>isFavorite</c> is the movie's own mark: the queue leaves out a favorite actor's
/// movies, but not favorite movies. <c>castNames</c> are the first <see cref="ApiMovieOperations.MaxCleanupCastNames"/>
/// names of its cast, as on the Cleanup page, and <c>castCount</c> how many there are. /movies/{id} doesn't cut its cast, but
/// leaves out an identified actor linked to the movie whom its cast text doesn't name. <c>sizeBytes</c> is the size of its
/// versions (video files) together, null when it isn't known; it then counts as 0. <c>addedAt</c> is the date <c>order=oldest</c>
/// goes by, and <c>lastReviewedAt</c> is null for a movie never reviewed. <c>cumulativeSizeBytes</c> is the size of the queue from
/// its start up to and including this movie, also on a later page.</summary>
public sealed record CleanupQueueMovie(
    int Id,
    string Code,
    string? Title,
    bool IsFavorite,
    [property: Description("The first 10 of castCount.")] IReadOnlyList<string> CastNames,
    int CastCount,
    [property: Description("All versions together. null: unknown, counts as 0.")] long? SizeBytes,
    DateTime AddedAt,
    DateTime? LastReviewedAt,
    [property: Description("From the start of the queue up to and including this movie.")] long CumulativeSizeBytes);

/// <summary>GET /movies/{id} and /movies/by-code/{code}. <c>genres</c> are its plain tags as genre filter values (the name,
/// or "Parent##Name" for a subtag); <c>genreItems</c> are the same genres split into name and parent, each with that
/// filter value. <c>matchedCode</c> is the library code a by-code lookup resolved to (null from
/// /movies/{id}). <c>streamUrl</c> plays the main version, null when the movie has no local video;
/// <c>jellyfinUrl</c> is null when it has no linked Jellyfin item. <c>nfoDrift</c> is the .nfo drift last recorded (see
/// /movies/{id}/nfo for a fresh check). <c>review</c> is where it stands in the Cleanup review. Only the answer to adding a
/// movie has the last four: <c>metadataFound</c>, whether the add found metadata for it; <c>metadataSource</c>, where;
/// <c>metadataError</c>, why it found none; and <c>deletedAt</c>, when the movie had been deleted from the library before.
/// Each is left out when there's nothing to say.</summary>
public sealed record MovieDetail(
    int Id,
    string Code,
    string? Title,
    string? OriginalTitle,
    string? Description,
    string? Director,
    string? Studio,
    string? Label,
    string? Series,
    DateOnly? ReleaseDate,
    int? RuntimeMinutes,
    double? RatingScore,
    int? RatingVotes,
    ApiMovieStatus Status,
    bool IsFavorite,
    bool IsVr,
    ApiContentType ContentType,
    MovieReviewState Review,
    DateTime AddedAt,
    IReadOnlyList<MovieTagItem> Tags,
    IReadOnlyList<string> Genres,
    IReadOnlyList<GenreItem> GenreItems,
    IReadOnlyList<CastMember> Cast,
    IReadOnlyList<MovieVersion> Versions,
    [property: Description("Which side changed.")] ApiNfoDrift NfoDrift,
    string? PosterUrl,
    string WebUrl,
    string? JellyfinUrl,
    string? StreamUrl,
    string? MatchedCode,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? MetadataFound = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] AddedMetadataSource? MetadataSource = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? MetadataError = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull), Description("Only in the answer to adding a movie that had been deleted from the library before: when.")] DateTime? DeletedAt = null);

/// <summary>Where an added movie's metadata came from: <c>library</c>, the .nfo in its library folder, or
/// <c>javinizer</c>.</summary>
[JsonConverter(typeof(ApiEnumConverter<AddedMetadataSource>))]
public enum AddedMetadataSource
{
    [JsonStringEnumMemberName("library")] Library,
    [JsonStringEnumMemberName("javinizer")] Javinizer,
}

/// <summary>A genre (a plain tag) as its parts: <c>name</c>, <c>parentName</c> (the parent tag's name for a subtag, else
/// null), and <c>value</c>, the form the <c>genre</c> filter of GET /movies and <c>filter.genres</c> of POST
/// /movies/query take ("Parent##Name" for a subtag), to send as it is rather than build.</summary>
public sealed record GenreItem(string Name, string? ParentName, string Value);

/// <summary>The movie's Cleanup review state, as the review actions (/movies/{id}/review/…) and the web UI set it. <c>blacklisted</c>:
/// left out of the Cleanup queue for good. <c>snoozedUntil</c>: left out until then; a past time is a snooze that has
/// lapsed, and null means it was never snoozed or the snooze was ended. <c>lastReviewedAt</c>: when it was last stamped reviewed, null when
/// never.</summary>
public sealed record MovieReviewState(bool Blacklisted, DateTime? SnoozedUntil, DateTime? LastReviewedAt);

/// <summary>One of the movie's tags. <c>label</c> is "Parent › Name" for a subtag. <c>isExplicit</c>: set on the movie
/// itself (metadata or by hand); <c>fromClips</c>: carried by one of its scenes, highlights or apexes. Either or both.</summary>
public sealed record MovieTagItem(
    int Id,
    string Name,
    string Label,
    int? ParentTagId,
    bool IsActorTag,
    [property: Description("The movie has the tag itself.")] bool IsExplicit,
    [property: Description("A scene, highlight or apex has it.")] bool FromClips);

/// <summary>One name from the movie's cast, with the tracked actor it matched (null when none). <c>ageAtRelease</c> is
/// that actor's age on the release date (today's when the movie has none), null when the birth date isn't known. An
/// unidentified performer has <c>isPlaceholder</c>.</summary>
public sealed record CastMember(
    string Name,
    int? ActorId,
    string? ImageUrl,
    int? AgeAtRelease,
    [property: Description("Unidentified performer.")] bool IsPlaceholder);

/// <summary>One version (video file) of a movie. <c>fileName</c> is the name only, never a path; <c>resolution</c> is
/// "1920x1080", and <c>width</c> and <c>height</c> the same in pixels (null when the video wasn't probed);
/// <c>bitrateKbps</c> is the whole file's.</summary>
public sealed record MovieVersion(
    int FileId,
    string FileName,
    string VersionTag,
    bool IsPrimary,
    long SizeBytes,
    string? Resolution,
    int? Width,
    int? Height,
    string? VideoCodec,
    int? BitrateKbps,
    double? DurationSeconds,
    string? VrType,
    ApiContentType ContentType);

/// <summary>GET /movies/{id}/nfo and POST /movies/{id}/nfo/check: the movie's .nfo checked against Javbuddy's metadata
/// just now (only the POST records the result on the movie); for a movie that isn't got, the drift recorded last.
/// <c>nfoDrift</c> says which side changed, or that the .nfo can't be read; <c>proposedNfo</c> is the .nfo as Javbuddy
/// would write it, null when the movie has no readable .nfo. Nothing is written to the .nfo.</summary>
public sealed record NfoStatus(
    int MovieId,
    string Code,
    bool HasConflict,
    [property: Description("Which side changed.")] ApiNfoDrift NfoDrift,
    string? ConflictDetails,
    string? ProposedNfo);

/// <summary>GET /movies/{id}/delete-preview: what deleting the movie's files would remove. <c>folderName</c> is the
/// movie folder's name (null when it has none on disk or it can't be deleted); each file's <c>path</c> is relative to
/// it. <c>error</c> says why the files can't be deleted, when they can't.</summary>
public sealed record DeletePreview(string? FolderName, IReadOnlyList<DeletePreviewFile> Files, long TotalBytes, string? Error);

public sealed record DeletePreviewFile(string Path, long SizeBytes);

[JsonConverter(typeof(ApiEnumConverter<LookupSource>))]
public enum LookupSource
{
    [JsonStringEnumMemberName("r18dev")] R18Dev,
    [JsonStringEnumMemberName("javinizer")] Javinizer,
}

/// <summary>GET /movies/lookup: a release's metadata from r18.dev or javinizer-go, whether or not it's in the library.
/// <c>tracked</c>, <c>movieId</c> and <c>matchedCode</c> say whether the library has it, and <c>status</c> is the code's
/// status as in /movies/status, so a movie deleted from the library is <c>deleted</c> and not tracked. <c>coverUrl</c> is
/// the source's own image address.</summary>
public sealed record MovieLookup(
    string Code,
    LookupSource Source,
    string? Title,
    string? OriginalTitle,
    string? Description,
    DateOnly? ReleaseDate,
    int? RuntimeMinutes,
    string? Studio,
    string? Label,
    string? Series,
    string? Director,
    IReadOnlyList<string> Actresses,
    IReadOnlyList<string> Genres,
    string? CoverUrl,
    string? TrailerUrl,
    bool Tracked,
    CodeLibraryStatus Status,
    int? MovieId,
    string? MatchedCode,
    string WebUrl);

/// <summary>GET /movies/options: library totals and the values each filter offers, whatever is filtered. A
/// <c>genres</c> entry for a subtag is "Parent##Name"; <c>genreItems</c> lists the same genres split into name and
/// parent, with that value. A bounds value is null when nothing has that value and, under <c>ranges</c>, also when
/// every movie has the same one.</summary>
public sealed record MovieOptions(
    int FileCount,
    long TotalFileSizeBytes,
    IReadOnlyList<string> Codecs,
    IReadOnlyList<string> Studios,
    IReadOnlyList<string> Genres,
    IReadOnlyList<GenreItem> GenreItems,
    IReadOnlyList<NamedOption> Actors,
    IReadOnlyList<NamedOption> ActorTags,
    ActorAttributeBounds ActorAttributes,
    MovieCountBounds Counts,
    MovieRangeBounds Ranges);

public sealed record NamedOption(int Id, string Name);

public sealed record Bounds(int Min, int Max);

public sealed record ActorAttributeBounds(IReadOnlyList<string> CupSizes, Bounds? HeightCm, Bounds? BustCm, Bounds? WaistCm, Bounds? HipsCm, Bounds? Age, bool Transgender);

public sealed record MovieCountBounds(Bounds? Scenes, Bounds? Highlights, Bounds? Apexes);

public sealed record MovieRangeBounds(Bounds? ReleaseYear, Bounds? RuntimeMinutes, Bounds? BitrateMbps, Bounds? FileSizeGib, Bounds? CastSize);

/// <summary>What list_filter_options lists (an MCP tool; no route answers it).</summary>
[JsonConverter(typeof(ApiEnumConverter<FilterOptionKind>))]
public enum FilterOptionKind
{
    [JsonStringEnumMemberName("studio")] Studio,
    [JsonStringEnumMemberName("genre")] Genre,
    [JsonStringEnumMemberName("codec")] Codec,
}

/// <summary>A value a movie filter takes, as <c>studios</c>, <c>genres</c> and <c>codecs</c> of /movies/options have it, and
/// how many movies it finds when nothing else is filtered.</summary>
public sealed record FilterOption(string Value, int MovieCount);

// ---- POST /movies/query ----

[JsonConverter(typeof(ApiEnumConverter<ResolutionFilter>))]
public enum ResolutionFilter
{
    [JsonStringEnumMemberName("sd")] Sd,
    [JsonStringEnumMemberName("hd")] Hd,
    [JsonStringEnumMemberName("fourK")] FourK,
    [JsonStringEnumMemberName("eightK")] EightK,
}

[JsonConverter(typeof(ApiEnumConverter<ScanTypeFilter>))]
public enum ScanTypeFilter
{
    [JsonStringEnumMemberName("progressive")] Progressive,
    [JsonStringEnumMemberName("interlaced")] Interlaced,
}

/// <summary>The Movies grid's Features filter; every one picked must hold.</summary>
[JsonConverter(typeof(ApiEnumConverter<FeatureFilter>))]
public enum FeatureFilter
{
    [JsonStringEnumMemberName("hasSubtitles")] HasSubtitles,
    [JsonStringEnumMemberName("hasTrailers")] HasTrailers,
    [JsonStringEnumMemberName("multipleVersions")] MultipleVersions,
    [JsonStringEnumMemberName("unmatchedActors")] UnmatchedActors,
    [JsonStringEnumMemberName("missingCast")] MissingCast,
    [JsonStringEnumMemberName("favorites")] Favorites,
    [JsonStringEnumMemberName("hasFavoriteScene")] HasFavoriteScene,
    [JsonStringEnumMemberName("vr")] Vr,
    [JsonStringEnumMemberName("hasFavoriteActor")] HasFavoriteActor,
    [JsonStringEnumMemberName("hasRetiredActor")] HasRetiredActor,
    [JsonStringEnumMemberName("metadataIncomplete")] MetadataIncomplete,
    [JsonStringEnumMemberName("hasUnidentifiedActor")] HasUnidentifiedActor,
    [JsonStringEnumMemberName("hasTrickplay")] HasTrickplay,
    [JsonStringEnumMemberName("unplayableInBrowser")] UnplayableInBrowser,
    [JsonStringEnumMemberName("blacklistedFromCleanup")] BlacklistedFromCleanup,
    [JsonStringEnumMemberName("snoozedInCleanup")] SnoozedInCleanup,
}

[JsonConverter(typeof(ApiEnumConverter<ContentTypeFilter>))]
public enum ContentTypeFilter
{
    [JsonStringEnumMemberName("censored")] Censored,
    [JsonStringEnumMemberName("uncensored")] Uncensored,
    [JsonStringEnumMemberName("decensored")] Decensored,
}

[JsonConverter(typeof(ApiEnumConverter<NfoDriftFilter>))]
public enum NfoDriftFilter
{
    [JsonStringEnumMemberName("javbuddyChanged")] JavbuddyChanged,
    [JsonStringEnumMemberName("externalEdit")] ExternalEdit,
    [JsonStringEnumMemberName("bothChanged")] BothChanged,
    [JsonStringEnumMemberName("unreadable")] Unreadable,
}

[JsonConverter(typeof(ApiEnumConverter<StatusFilter>))]
public enum StatusFilter
{
    [JsonStringEnumMemberName("wanted")] Wanted,
    [JsonStringEnumMemberName("got")] Got,
}

[JsonConverter(typeof(ApiEnumConverter<TransgenderChoice>))]
public enum TransgenderChoice
{
    [JsonStringEnumMemberName("any")] Any,
    [JsonStringEnumMemberName("only")] Only,
    [JsonStringEnumMemberName("exclude")] Exclude,
}

/// <summary>POST /movies/query. <c>sort</c> is one of added, code, size, bitrate, status, release, runtime,
/// favorites, scenes, highlights, apexes, cast (default added). Left out, <c>desc</c> is false for code and
/// status and true for every other sort, whether <c>sort</c> is sent or left out (so the default is newest first).</summary>
public sealed record MovieQueryRequest(
    MovieQueryFilter? Filter = null,
    [ApiValues(typeof(ApiMovieOperations), nameof(ApiMovieOperations.SortFields)), ApiDefault(ApiMovieOperations.DefaultSort)] string? Sort = null,
    bool? Desc = null,
    [ApiLimits(Min = 0), ApiDefault(ApiPaging.DefaultSkip)] int? Skip = null,
    [ApiLimits(Min = 1, Max = ApiPaging.MaxTake), ApiDefault(ApiPaging.DefaultTake)] int? Take = null);

/// <summary>The Movies grid's filters, except library, label, series, director and watched; all of them apply together,
/// and a left-out one doesn't filter. Studios, genres, actors and actor tags include a movie with any one picked,
/// unless <c>matchAllGenres</c> or <c>matchAllActorTags</c> asks for all of them (studios and actors have no such
/// flag); a studio is its whole name, ignoring case; <c>excluded…</c> lists remove movies having any of them (with <c>actorIds</c>, an excluded actor tag only
/// counts on those actors). A genre is a tag name, or "Parent##Name" for a subtag (see /movies/options); a parent genre
/// also matches its subtags. <c>q</c> matches code (hyphens and spaces ignored) or title, <c>codePrefix</c> the start
/// of the code. <c>releasedFrom</c> and <c>releasedTo</c> are dates ("2024-05-01"), both included, and never match a movie
/// without a release date; leave one out or send null for no limit, as a blank one is refused. <c>nfoDrift</c> goes by the drift last recorded.</summary>
public sealed record MovieQueryFilter(
    StatusFilter? Status = null,
    string? Q = null,
    string? CodePrefix = null,
    IReadOnlyList<string>? Studios = null,
    IReadOnlyList<string>? ExcludedStudios = null,
    IReadOnlyList<string>? Genres = null,
    IReadOnlyList<string>? ExcludedGenres = null,
    bool MatchAllGenres = false,
    IReadOnlyList<int>? ActorIds = null,
    IReadOnlyList<int>? ExcludedActorIds = null,
    IReadOnlyList<int>? ActorTagIds = null,
    IReadOnlyList<int>? ExcludedActorTagIds = null,
    bool MatchAllActorTags = false,
    IReadOnlyList<string>? Codecs = null,
    IReadOnlyList<ResolutionFilter>? Resolutions = null,
    IReadOnlyList<ScanTypeFilter>? ScanTypes = null,
    IReadOnlyList<FeatureFilter>? Features = null,
    IReadOnlyList<ContentTypeFilter>? ContentTypes = null,
    IReadOnlyList<ContentTypeFilter>? ExcludedContentTypes = null,
    IReadOnlyList<NfoDriftFilter>? NfoDrift = null,
    CountsFilter? Counts = null,
    RangesFilter? Ranges = null,
    ActorAttributesFilter? ActorAttributes = null,
    [ApiDate] string? ReleasedFrom = null,
    [ApiDate] string? ReleasedTo = null);

/// <summary>An inclusive range; either end may be left out. Neither may be negative, nor <c>min</c> above
/// <c>max</c>.</summary>
public sealed record NumberRange([ApiLimits(Min = 0)] int? Min = null, [ApiLimits(Min = 0)] int? Max = null);

/// <summary>How many scenes, highlights and apexes a movie has.</summary>
public sealed record CountsFilter(NumberRange? Scenes = null, NumberRange? Highlights = null, NumberRange? Apexes = null);

/// <summary>Bitrate is in whole Mbps and file size in whole GiB, each value covering its whole unit; cast size counts
/// linked actors. A release year is 1–9999.</summary>
public sealed record RangesFilter(
    NumberRange? ReleaseYear = null,
    NumberRange? RuntimeMinutes = null,
    NumberRange? BitrateMbps = null,
    NumberRange? FileSizeGib = null,
    NumberRange? CastSize = null);

/// <summary>One linked actress must meet every criterion set; age is hers on the release date (today's for a movie
/// without one). <c>transgender</c>: <c>only</c> needs one transgender actress, <c>exclude</c> none in the
/// cast.</summary>
public sealed record ActorAttributesFilter(
    IReadOnlyList<string>? CupSizes = null,
    NumberRange? HeightCm = null,
    NumberRange? BustCm = null,
    NumberRange? WaistCm = null,
    NumberRange? HipsCm = null,
    NumberRange? Age = null,
    TransgenderChoice Transgender = TransgenderChoice.Any);

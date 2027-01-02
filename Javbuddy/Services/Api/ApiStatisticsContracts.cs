using System.ComponentModel;
using System.Text.Json.Serialization;

namespace Javbuddy.Services.Api;

// The library's statistics (GET /statistics/{area} and get_library_statistics): records of their own, because the
// Statistics page's may change with the page. They have the figures the page shows, without what only draws it: image
// addresses, links, and the series behind its charts (by month, by release year, by position in a movie). A percentage,
// or an average of two figures that are both here, is left to the client; an average that can't be worked out from the
// others is given. The labels of the fixed groups (ages, heights, resolutions and so on) are part of the contract too:
// ApiStatisticsOperationsTests pins them.

/// <summary>A part of the statistics, as the tabs of System › Statistics have them.</summary>
[JsonConverter(typeof(ApiEnumConverter<StatisticsArea>))]
public enum StatisticsArea
{
    [JsonStringEnumMemberName("overview")] Overview,
    [JsonStringEnumMemberName("storage")] Storage,
    [JsonStringEnumMemberName("library")] Library,
    [JsonStringEnumMemberName("actors")] Actors,
    [JsonStringEnumMemberName("scenes")] Scenes,
}

/// <summary>GET /statistics/{area}: the figures of one area, in the field named after it. The other areas' fields are left
/// out. They are computed at <c>computedAt</c> and given again for up to 5 minutes. A list has at most 10 entries.</summary>
public sealed record LibraryStatistics(
    StatisticsArea Area,
    DateTime ComputedAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] StatisticsOverview? Overview = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] StatisticsStorage? Storage = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] StatisticsLibrary? Library = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] StatisticsActors? Actors = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] StatisticsScenes? Scenes = null);

// ---- entries of the lists ----

/// <summary>How many there are of one thing, such as a studio's movies.</summary>
public sealed record StatisticsCount(string Label, int Count);

/// <summary>A movie and a number of bytes. <c>id</c> is always null in the list of deleted movies, and never in another.</summary>
public sealed record StatisticsMovieBytes(int? Id, string Code, long Bytes);

public sealed record StatisticsMovieCount(int Id, string Code, int Count);

public sealed record StatisticsMovieRate(int Id, string Code, double PerHour);

public sealed record StatisticsActorCount(int Id, string Name, int Count);

public sealed record StatisticsActorRuntime(int Id, string Name, double RuntimeHours);

public sealed record StatisticsActorBytes(int Id, string Name, long Bytes);

// ---- overview ----

/// <summary>What the library has. <c>sizeBytes</c> and <c>runtimeHours</c> are of the movies with a file, and so are the four
/// counts from <c>moviesWithScenes</c> to <c>moviesWithoutClips</c> (no scene, highlight or apex). <c>moviesVr</c> and <c>moviesFavorite</c> count wanted movies
/// too.</summary>
public sealed record StatisticsOverview(
    int MovieCount,
    int MoviesGot,
    int MoviesWanted,
    int MoviesVr,
    int MoviesFavorite,
    int MoviesWithFile,
    [property: Description("Of the movies with a file, as the next three.")] int MoviesWithScenes,
    int MoviesWithHighlights,
    int MoviesWithApexes,
    int MoviesWithoutClips,
    long SizeBytes,
    double RuntimeHours,
    int ActorCount,
    int ActorsFavorite,
    int SceneCount,
    int HighlightCount,
    int ApexCount,
    [property: Description("Actor tags included, which the list of tags leaves out.")] int TagCount,
    int TagsNeedingReview);

// ---- storage ----

/// <summary>What takes the space, and what was freed. <c>sizeBytes</c> is all movies together. All versions of a movie count
/// together in <c>largestMovies</c> and in <c>largestPerHour</c>, its bytes per hour of runtime, which leaves out movies
/// shorter than 5 minutes or of unknown length. <c>filesByResolution</c> and <c>filesByCodec</c> are averages over the video
/// files. <c>grabsByIndexer</c> counts every grab, except those of movies deleted since.</summary>
public sealed record StatisticsStorage(
    long SizeBytes,
    IReadOnlyList<StatisticsLibraryRoot> Libraries,
    IReadOnlyList<StatisticsMovieBytes> LargestMovies,
    [property: Description("In bytes per hour of runtime.")] IReadOnlyList<StatisticsMovieBytes> LargestPerHour,
    StatisticsSceneRemovals SceneRemovals,
    StatisticsDeletions Deletions,
    IReadOnlyList<StatisticsFileAverage> FilesByResolution,
    IReadOnlyList<StatisticsFileAverage> FilesByCodec,
    IReadOnlyList<StatisticsCount> GrabsByIndexer);

/// <summary>A library root, by the name /system/diskspace gives it, never the server path. <c>Other</c> is the movies that
/// are in none of the configured roots, or whose root isn't known.</summary>
public sealed record StatisticsLibraryRoot(
    [property: Description("Other: in no configured root.")] string Label,
    int MovieCount,
    long SizeBytes);

/// <summary>What removing scenes from videos saves in the library as it is now: how many movies were shortened, by how many
/// scenes and hours, and the bytes freed. <c>originalBytes</c> is the size of those movies before.</summary>
public sealed record StatisticsSceneRemovals(
    int MovieCount,
    int SceneCount,
    double RemovedHours,
    long FreedBytes,
    [property: Description("Those movies' size before.")] long OriginalBytes,
    IReadOnlyList<StatisticsMovieBytes> TopMovies);

/// <summary>What deleting movies freed, without the ones downloaded again. The <c>id</c> of its movies is
/// always null.</summary>
public sealed record StatisticsDeletions(int MovieCount, long FreedBytes, IReadOnlyList<StatisticsMovieBytes> TopMovies);

/// <summary>The average video file of a resolution or codec. <c>averageMbps</c> is null when no bitrate is known.</summary>
public sealed record StatisticsFileAverage(string Label, long AverageBytes, double? AverageMbps);

// ---- library ----

/// <summary>What the library is made of. The top lists and the oldest and newest release count wanted movies too; the rest is
/// about the movies with a file. A movie can have both kinds of subtitles. <c>extraVersionBytes</c> is what all versions but
/// the main ones take.</summary>
public sealed record StatisticsLibrary(
    int MoviesWithFile,
    IReadOnlyList<StatisticsCount> TopStudios,
    IReadOnlyList<StatisticsCount> TopLabels,
    IReadOnlyList<StatisticsCount> TopSeries,
    IReadOnlyList<StatisticsCount> TopDirectors,
    IReadOnlyList<StatisticsCount> ByResolution,
    IReadOnlyList<StatisticsCount> ByCodec,
    int MoviesWithSubtitleFile,
    int MoviesWithEmbeddedSubtitles,
    int MoviesWithoutSubtitles,
    int MoviesWithSeveralVersions,
    long ExtraVersionBytes,
    [property: Description("May be a wanted movie.")] StatisticsRelease? OldestRelease,
    [property: Description("May be a wanted movie.")] StatisticsRelease? NewestRelease);

public sealed record StatisticsRelease(int Id, string Code, DateOnly ReleaseDate);

// ---- actors ----

/// <summary>The actors with the most of each. A movie counts in full for each of its actors, a highlight or apex only for those
/// it is about. <c>topByMovies</c>, <c>ageAtRelease</c> and <c>byMovieCount</c> count wanted movies too. <c>ageAtRelease</c>
/// counts a movie once for each of its actors. <c>byHeightCm</c> and <c>byCupSize</c> are about the actors whose height or cup
/// size is known, <c>byMovieCount</c> about those with a movie. Unidentified performers are left out.</summary>
public sealed record StatisticsActors(
    IReadOnlyList<StatisticsActorCount> TopByMovies,
    IReadOnlyList<StatisticsActorRuntime> TopByRuntime,
    IReadOnlyList<StatisticsActorBytes> TopBySize,
    IReadOnlyList<StatisticsActorCount> TopByApexes,
    IReadOnlyList<StatisticsActorCount> TopByHighlights,
    [property: Description("Counts a movie once per actor.")] IReadOnlyList<StatisticsCount> AgeAtRelease,
    IReadOnlyList<StatisticsCount> ByHeightCm,
    IReadOnlyList<StatisticsCount> ByCupSize,
    [property: Description("How many actors have that many movies.")] IReadOnlyList<StatisticsCount> ByMovieCount);

// ---- scenes ----

/// <summary>Scenes, highlights, apexes and tags. An average is null when there is nothing to average. <c>scenesPerMovie</c> is
/// over the movies with scenes, <c>apexesPerHour</c> over those with apexes. Everything per hour leaves out movies shorter than
/// 5 minutes or of unknown length. The tags of a scene or highlight include those passed down to it and those of the clips
/// inside it; a subtag doesn't count for its parent. <c>topTagPairs</c> are the tags that most often appear together on a
/// movie. They and the tags of movies count wanted ones too.</summary>
public sealed record StatisticsScenes(
    double? AverageSceneSeconds,
    double? AverageHighlightSeconds,
    [property: Description("Of movies with scenes.")] double? ScenesPerMovie,
    [property: Description("Of movies with apexes.")] double? ApexesPerHour,
    IReadOnlyList<StatisticsMovieCount> TopMoviesByApexes,
    IReadOnlyList<StatisticsMovieRate> TopMoviesByApexesPerHour,
    IReadOnlyList<StatisticsCount> TopMovieTags,
    IReadOnlyList<StatisticsCount> TopSceneTags,
    IReadOnlyList<StatisticsCount> TopHighlightTags,
    IReadOnlyList<StatisticsCount> TopTagPairs);

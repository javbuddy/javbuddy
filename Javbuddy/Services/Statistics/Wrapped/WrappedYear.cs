using Javbuddy.Services.Playback;

namespace Javbuddy.Services.Statistics.Wrapped;

/// <summary>The recap of one year of watching. A card without enough data is null and is left out; <see cref="WrappedLimits"/>
/// says how much each one needs.</summary>
/// <param name="Until">The last day it covers when the year isn't over yet; null for a finished one.</param>
/// <param name="Since">When the watch history began, if that was in this year.</param>
/// <param name="Covers">The movies watched most, for the opening's wall.</param>
public sealed record WrappedYear(
    int Year,
    DateTime? Until,
    DateTime? Since,
    IReadOnlyList<WrappedMovie> Covers,
    WrappedTime Time,
    WrappedCalendar? Calendar,
    WrappedClock? Clock,
    IReadOnlyList<WrappedMonth>? Months,
    WrappedMovies? Movies,
    WrappedActors? Actors,
    WrappedBirthdays? Birthdays,
    WrappedClips? Clips,
    WrappedTaste? Taste,
    WrappedDiscoveries? Discoveries,
    WrappedLibrary? Library,
    IReadOnlyList<WrappedRecord>? Records,
    WrappedViewer? Viewer);

/// <param name="Deleted">The movie isn't in the library any more, so it has neither a page nor a cover.</param>
/// <param name="Plays">In this year.</param>
public sealed record WrappedMovie(string Code, bool Deleted, int Plays = 0);

/// <summary>A number with what it says, such as "10 days" and "longest break".</summary>
/// <param name="Days">Those it is about, which the calendar lights up.</param>
/// <param name="Together">The movies it is about, which the Actors and Taste cards show.</param>
/// <param name="Label">What stands above the value, in the recipe on the Taste card.</param>
/// <param name="Meaning">What the label says in plain words, which takes its place once the fact is pointed at.</param>
/// <param name="Added">The ids of the added movies it is about, which the Library card lights up.</param>
public sealed record WrappedFact(string Value, string Text, WrappedDays? Days = null, WrappedTogether? Together = null, string? Label = null, string? Meaning = null, IReadOnlySet<int>? Added = null);

/// <summary>Days of the year, the last one included.</summary>
/// <param name="Watched">Only those with something watched.</param>
public sealed record WrappedDays(DateTime From, DateTime To, bool Watched = false);

/// <summary>A fact that shows only when it is worth telling.</summary>
/// <param name="Score">How far it is above the least it needs: below 1 it is left out, and the highest ones show.</param>
public sealed record WrappedExtra(string Value, string Text, double Score, WrappedDays? Days = null, WrappedTogether? Together = null, string? Label = null, string? Meaning = null, IReadOnlySet<int>? Added = null);

/// <param name="ChangePercent">Against the same days of the year before; null when the history doesn't cover those.</param>
public sealed record WrappedTime(
    double Seconds, double ClipSeconds, int Plays, int ClipPlays, double LongestSessionSeconds, int? ChangePercent, IReadOnlyList<WrappedFact> Extras);

/// <param name="Days">The seconds watched on each day of the year.</param>
/// <param name="BestMonth">From 1 to 12.</param>
public sealed record WrappedCalendar(
    IReadOnlyList<double> Days, int ActiveDays, int ActiveMonths, int BestMonth, double BestMonthSeconds, DateTime BusiestDay, double BusiestDaySeconds,
    int StreakDays, DateTime StreakStart, IReadOnlyList<WrappedFact> Extras);

/// <param name="Hours">The seconds watched in each hour of the day.</param>
/// <param name="Weekdays">The same by <see cref="DayOfWeek"/>.</param>
/// <param name="NightShare">From 22:00 to 04:00.</param>
public sealed record WrappedClock(IReadOnlyList<double> Hours, IReadOnlyList<double> Weekdays, double NightShare, IReadOnlyList<WrappedFact> Extras);

/// <summary>A month with the movie and the actor watched longest in it, both null when nothing was.</summary>
/// <param name="Actor">With the seconds watched as its value.</param>
public sealed record WrappedMonth(int Month, double Seconds, WrappedMovie? Movie, double MovieSeconds, ActorStat? Actor);

/// <param name="Top">By plays.</param>
public sealed record WrappedMovies(IReadOnlyList<WrappedTopMovie> Top, IReadOnlyList<WrappedFact> Extras);

/// <param name="Seconds">Its clips included.</param>
/// <param name="PlayedOn">The days with a play of it, in order.</param>
public sealed record WrappedTopMovie(WrappedMovie Movie, double Seconds, IReadOnlyList<DateTime> PlayedOn);

/// <param name="Top">By the seconds watched.</param>
public sealed record WrappedActors(IReadOnlyList<WrappedTopActor> Top, IReadOnlyList<WrappedFact> Extras);

/// <param name="Actor">With the seconds watched as its value.</param>
public sealed record WrappedTopActor(ActorStat Actor, WrappedTogether Together);

/// <summary>What was watched with one or more actors in it, or with something else in common.</summary>
/// <param name="MostSeconds">Of the movie watched longest.</param>
/// <param name="Movies">The ones watched longest, the first of <paramref name="MovieCount"/>.</param>
public sealed record WrappedTogether(string Who, int MovieCount, double MostSeconds, IReadOnlyList<WrappedMovie> Movies);

/// <param name="Watched">Up to four, the actor watched longest in the year first.</param>
public sealed record WrappedBirthdays(IReadOnlyList<WrappedBirthday> Watched)
{
    /// <summary>The birthday in a year; that of 29 February is a day earlier when there is none.</summary>
    public static DateTime In(int year, DateTime born) => new(year, born.Month, Math.Min(born.Day, DateTime.DaysInMonth(year, born.Month)));
}

/// <summary>An actor watched on their birthday.</summary>
/// <param name="Age">The one they turned; null when their date of birth can't be right.</param>
/// <param name="Movies">Up to four of the <paramref name="MovieCount"/> watched with them that day, in the order they were started in.</param>
public sealed record WrappedBirthday(ActorStat Actor, DateTime Day, int? Age, double Seconds, int MovieCount, IReadOnlyList<WrappedBirthdayMovie> Movies);

public sealed record WrappedBirthdayMovie(WrappedMovie Movie, DateTime StartedAt);

/// <param name="Parts">Scenes, highlights and apexes, without a kind none was played of.</param>
public sealed record WrappedClips(IReadOnlyList<WrappedClipPart> Parts, IReadOnlyList<WrappedFact> Extras);

/// <param name="Plays">Of all clips of the kind.</param>
/// <param name="Top">By plays; at least one.</param>
public sealed record WrappedClipPart(Models.PlaybackKind Kind, int Plays, IReadOnlyList<WrappedClip> Top);

/// <param name="StartSeconds">Where it starts to play; for an apex, its lead-in before it.</param>
/// <param name="EndSeconds">Null when it runs to the end of the movie.</param>
/// <param name="ThumbVersion">For the address of its screenshot, or null when there is none.</param>
/// <param name="PreviewVersion">The same for its preview video.</param>
/// <param name="HasLocalVideo">Its movie has a video in the library, to make those from.</param>
public sealed record WrappedClip(
    Models.PlaybackKind Kind, int Id, int MovieId, string Code, string Title, double StartSeconds, double? EndSeconds, long? ThumbVersion, long? PreviewVersion, int Plays,
    bool HasLocalVideo, string? JellyfinItemId, string? JellyfinServerId, double? MovieSeconds);

/// <param name="Tags">Those watched longest first.</param>
/// <param name="Facts">The director, studio and series watched longest, and the share of VR.</param>
public sealed record WrappedTaste(IReadOnlyList<WrappedShare> Tags, IReadOnlyList<WrappedFact> Facts, IReadOnlyList<WrappedFact> Extras);

/// <param name="Share">Of the time watched, from 0 to 1. A movie counts for each of its tags, so they can add up to more than 1.</param>
public sealed record WrappedShare(string Name, double Share, WrappedTogether Together);

/// <param name="Count">Of all actors never watched before.</param>
/// <param name="Top">The ones of them watched longest, the longest first.</param>
/// <param name="Movies">Up to three movies with a story: one returned to, the one that waited longest, the fastest to be played.</param>
public sealed record WrappedDiscoveries(int Count, IReadOnlyList<WrappedNewActor> Top, IReadOnlyList<WrappedStory> Movies);

/// <param name="Actor">With the seconds watched as its value.</param>
public sealed record WrappedNewActor(ActorStat Actor, DateTime FirstWatched, WrappedTogether Together);

/// <summary>A movie on the cover of the magazine.</summary>
public sealed record WrappedStory(WrappedMovie Movie, string Title, string Text);

/// <param name="Added">Those still in the library, in the order they arrived in.</param>
/// <param name="Growth">How many movies it held before and after, when that is known and it grew by enough to tell.</param>
/// <param name="Facts">The new favorites, what isn't watched yet and the freed space.</param>
/// <param name="WatchedKnown"><see cref="WrappedInput.CoversYear"/>: without it, nothing is said about what was watched.</param>
public sealed record WrappedLibrary(
    IReadOnlyList<WrappedAdded> Added, (int Before, int After)? Growth, IReadOnlyList<WrappedFact> Facts, IReadOnlyList<WrappedFact> Extras, bool WatchedKnown = true);

/// <param name="FirstWatched">By the end of the year, or null.</param>
public sealed record WrappedAdded(int Id, string Code, DateTime AddedAt, DateTime? FirstWatched);

/// <param name="Story">When it was, and what of.</param>
/// <param name="Movies">Those watched longest, <see cref="WrappedLimits.RecordMovies"/> at most. The first one is shown large.</param>
/// <param name="MovieCount">How many there were.</param>
/// <param name="Before">The same of the year before; null when that wasn't recorded or had none.</param>
public sealed record WrappedRecord(string Value, string Text, string Story, IReadOnlyList<WrappedMovie> Movies, int MovieCount, WrappedRecordBefore? Before);

/// <param name="Compared">Above 0 when this year beats it, below when it doesn't, and 0 for the same again.</param>
public sealed record WrappedRecordBefore(string Value, int Compared);

/// <param name="Movies">Those that made it this type most.</param>
/// <param name="Others">The types that came closest, closest first.</param>
/// <param name="Before">The type of the year before; null when that wasn't recorded or had too few plays.</param>
public sealed record WrappedViewer(WrappedViewerType Main, IReadOnlyList<WrappedViewerMovie> Movies, IReadOnlyList<WrappedViewerType> Others, ViewerType? Before);

/// <param name="Share">What makes it this type: a share from 0 to 1, or for <see cref="ViewerType.Marathoner"/> the seconds of
/// an average session.</param>
/// <param name="Actor">The one a <see cref="ViewerType.LoyalFan"/> is a fan of.</param>
public sealed record WrappedViewerType(ViewerType Type, double Share, string? Actor = null);

/// <param name="Text">What it did for the type, such as its plays.</param>
public sealed record WrappedViewerMovie(WrappedMovie Movie, string Text);

public enum ViewerType
{
    AllRounder,
    NightOwl,
    Weekender,
    Rewatcher,
    Explorer,
    ClipLooper,
    LoyalFan,
    Marathoner,
}

/// <summary>How much a card needs to show.</summary>
public static class WrappedLimits
{
    public const int ExtrasPerCard = 4;
    public const int DaysWatched = 7;
    public const int MonthsWatched = 4;
    public const int MoviesPlayed = 5;
    public const int ClipPlays = 10;
    public const int NewActors = 3;
    public const int MoviesAdded = 10;
    public const int Records = 2;

    // The large one, and those next to it.
    public const int RecordMovies = 6;
    public const int PlaysForType = 20;

    /// <summary>The history before a year that it takes to call something in it new.</summary>
    public static readonly TimeSpan History = TimeSpan.FromDays(90);
}

/// <summary>One playback with who and what was in it, in the server's time zone.</summary>
/// <param name="Clip">Null for the movie itself, and for a clip that was deleted.</param>
/// <param name="Actors">Those it counts for: a movie's cast, or the actors of the clip.</param>
/// <param name="IsPlay">Of the movie itself (<see cref="PlaybackRules.IsPlay"/>).</param>
/// <param name="IsClipPlay"><see cref="PlaybackRules.IsClipPlay"/>.</param>
public sealed record WrappedPlayback(
    int Id,
    int? MovieId,
    string Code,
    Models.PlaybackKind Kind,
    ClipReference? Clip,
    DateTime StartedAt,
    double Seconds,
    double? MovieSeconds,
    bool IsPlay,
    bool IsClipPlay,
    string? Studio,
    string? Series,
    string? Director,
    int? ReleaseYear,
    bool? IsVr,
    IReadOnlySet<int> Actors,
    IReadOnlySet<int> Tags)
{
    public bool IsClip => Kind != Models.PlaybackKind.Movie;

    /// <summary>How far the server's clock was ahead of UTC when it started and when it ended. The two differ when the clocks
    /// were changed in between.</summary>
    public (TimeSpan Start, TimeSpan End) Offset { get; init; }

    /// <summary>For how long something lasted, which the server's clock can't tell across a change of the clocks.</summary>
    public DateTime StartedUtc => StartedAt - Offset.Start;

    /// <summary>When it ended if it ran without a pause; the pauses aren't recorded.</summary>
    public DateTime EndedUtc => StartedUtc.AddSeconds(Seconds);

    public DateTime EndedAt => EndedUtc + Offset.End;
}

/// <param name="Id">Of grouped apexes, the first one's.</param>
public sealed record ClipReference(Models.PlaybackKind Kind, int Id);

using Javbuddy.Services.Statistics.Wrapped;

namespace Javbuddy.Components.Pages.WrappedSections;

/// <summary>The cards of the recap, in their order.</summary>
/// <param name="Name">In the address, the saved image's name and the card's colors (<c>wr-theme-…</c>).</param>
/// <param name="Shows">Whether the year has enough for it.</param>
internal sealed record WrappedCardInfo(string Name, string Title, Type Content, Func<WrappedYear, bool> Shows)
{
    private static readonly IReadOnlyList<WrappedCardInfo> All =
    [
        new("opening", "Opening", typeof(OpeningCard), _ => true),
        new("time", "Time", typeof(TimeCard), _ => true),
        new("calendar", "Calendar", typeof(CalendarCard), y => y.Calendar is not null),
        new("clock", "Clock", typeof(ClockCard), y => y.Clock is not null),
        new("months", "Month by month", typeof(MonthsCard), y => y.Months is not null),
        new("movies", "Movies", typeof(MoviesCard), y => y.Movies is not null),
        new("actors", "Actors", typeof(ActorsCard), y => y.Actors is not null),
        new("birthday", "Birthday", typeof(BirthdayCard), y => y.Birthdays is not null),
        new("clips", "Clips", typeof(ClipsCard), y => y.Clips is { Parts.Count: > 0 }),
        new("taste", "Taste", typeof(TasteCard), y => y.Taste is not null),
        new("discoveries", "Discoveries", typeof(DiscoveriesCard), y => y.Discoveries is not null),
        new("library", "Library", typeof(LibraryCard), y => y.Library is not null),
        new("records", "Records", typeof(RecordsCard), y => y.Records is not null),
        new("viewer", "Viewer type", typeof(ViewerCard), y => y.Viewer is not null),
        new("summary", "Summary", typeof(SummaryCard), _ => true),
    ];

    public static bool IsName(string? name) => All.Any(c => c.Name == name);

    public static string TitleOf(string name) => All.First(c => c.Name == name).Title;

    public static IReadOnlyList<WrappedCardInfo> For(WrappedYear year) => [.. All.Where(c => c.Shows(year))];
}

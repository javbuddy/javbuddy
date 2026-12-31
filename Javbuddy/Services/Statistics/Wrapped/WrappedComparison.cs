namespace Javbuddy.Services.Statistics.Wrapped;

/// <summary>What else the time watched would have been enough for.</summary>
public enum WrappedComparison
{
    Shinkansen,
    Titanic,
    Sleep,
    Fuji,
    SpaceStation,
    EiffelTower,
    Moon,
    Egg,
}

public static class WrappedComparisons
{
    /// <summary>Those the time is enough for at least twice, with how often.</summary>
    public static IReadOnlyList<(WrappedComparison What, int Times)> For(double seconds) =>
        [.. Enum.GetValues<WrappedComparison>().Select(what => (what, (int)(seconds / 60 / Minutes(what)))).Where(c => c.Item2 >= 2)];

    /// <summary>As it goes on after "You could have".</summary>
    public static string Text(WrappedComparison what) => what switch
    {
        WrappedComparison.Shinkansen => "taken the Shinkansen from Tokyo to Osaka",
        WrappedComparison.Titanic => "watched Titanic from start to finish",
        WrappedComparison.Sleep => "slept a full night",
        WrappedComparison.Fuji => "climbed Mount Fuji and come back down",
        WrappedComparison.SpaceStation => "circled the Earth on the space station",
        WrappedComparison.EiffelTower => "climbed the Eiffel Tower",
        WrappedComparison.Moon => "flown to the Moon",
        WrappedComparison.Egg => "boiled an egg, one after the other,",
        _ => throw new ArgumentOutOfRangeException(nameof(what)),
    };

    // Rounded: it's for fun.
    private static double Minutes(WrappedComparison what) => what switch
    {
        WrappedComparison.Shinkansen => 150,
        WrappedComparison.Titanic => 195,
        WrappedComparison.Sleep => 8 * 60,
        WrappedComparison.Fuji => 10 * 60,
        WrappedComparison.SpaceStation => 92,
        // The stairs, which go up to the second floor.
        WrappedComparison.EiffelTower => 45,
        // As long as Apollo 11 took to get there.
        WrappedComparison.Moon => 76 * 60,
        WrappedComparison.Egg => 10,
        _ => throw new ArgumentOutOfRangeException(nameof(what)),
    };
}

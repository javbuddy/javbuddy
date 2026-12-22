namespace Javbuddy.Components.Shared;

/// <summary>The slice of an in-memory list a page keeps in the DOM, with its VirtualizedGrid reserving the
/// height of the rows on either side of it. For a page that already holds every item, so moving the
/// window is only a re-render, never a query (Discover's studio sections, Actor Detail's filmography, Actor
/// Missing).</summary>
public readonly record struct GridWindow(int Start, int Count)
{
    /// <summary>What a page whose grid is its main content starts with, before the browser has reported real layout.</summary>
    public const int InitialSize = 60;

    /// <summary>A backstop against a bogus or absurdly tall request, not a normal window size.</summary>
    public const int MaxItems = 500;

    public static GridWindow Initial(int total, int size = InitialSize) => new(0, Math.Min(size, Math.Max(0, total)));

    /// <summary>Fits a requested range (or an old window after the list shrank) to a list of
    /// <paramref name="total"/> items laid out in <paramref name="columns"/> columns. The result
    /// always starts on a row boundary, because the leading spacer reserves whole rows, and always
    /// keeps at least one row: VirtualizedGrid measures the row height from a rendered card, so a
    /// grid scrolled far away still shows its last (or first) row rather than nothing at all.</summary>
    public static GridWindow Clamp(int start, int count, int columns, int total)
    {
        if (total <= 0) return new(0, 0);

        columns = Math.Max(1, columns);
        var lastRowStart = (total - 1) / columns * columns;
        start = Math.Clamp(start, 0, lastRowStart);
        start -= start % columns;
        count = Math.Clamp(count, columns, MaxItems);
        return new(start, Math.Min(count, total - start));
    }
}

using System.Globalization;

namespace Javbuddy.Services.Actors;

/// <summary>The order one batch of actor photos is uploaded in, and so the page order of an album: by file name, with
/// runs of digits compared as numbers ("2" before "10") and case and extension ignored. Names that compare equal
/// ("img1", "img001") are ordered ordinally. Digits only compare as numbers with ICU; in invariant globalization mode
/// .NET silently ignores <see cref="CompareOptions.NumericOrdering"/>. The orders of extrafanart (LocalLibraryClient) and of VR parts
/// (VrPartDetector) differ from it on purpose, so the three aren't shared.</summary>
public static class PhotoFileNameOrder
{
    private static readonly StringComparer Natural =
        StringComparer.Create(CultureInfo.InvariantCulture, CompareOptions.NumericOrdering | CompareOptions.IgnoreCase);

    /// <summary>Items without a name keep the order they came in.</summary>
    public static IReadOnlyList<T> Sort<T>(IEnumerable<T> items, Func<T, string> fileName) =>
        [.. items
            .OrderBy(item => Path.GetFileNameWithoutExtension(fileName(item)), Natural)
            .ThenBy(fileName, StringComparer.Ordinal)];
}

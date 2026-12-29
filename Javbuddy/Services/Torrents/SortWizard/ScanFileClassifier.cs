using Javbuddy.Services.Common;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Movies;

namespace Javbuddy.Services.Torrents.SortWizard;

/// <summary>What a scanned file is taken for.</summary>
public enum ScanFileKind
{
    /// <summary>Not matched to a movie, or not a video.</summary>
    Unmatched,

    /// <summary>The movie, or a part of it. Selected.</summary>
    Movie,

    /// <summary>Could be the movie or an extra, so the user decides. Not selected.</summary>
    Unclear,

    /// <summary>Much smaller than the movie, and a sample or without its code. Often an ad, but nothing proves it. Not selected.</summary>
    Small,
}

/// <param name="Reason">Why, for a file that needs the user's decision or was left out, or a warning about one that is selected.</param>
public sealed record ScanFileVerdict(ScanFileKind Kind, string? Reason = null);

/// <summary>Decides which scanned files are the movie. javinizer-go matches a file whose name has no code by its folder's
/// name, so an ad next to the movie counts as matched too; its size and its own name tell the two apart.</summary>
public static class ScanFileClassifier
{
    /// <summary>A verdict for every file that has a path, by that path.</summary>
    public static Dictionary<string, ScanFileVerdict> Classify(IEnumerable<FileInfoDto> files)
    {
        var all = files.Where(f => !f.IsDir && f.Path is not null).ToList();
        var videos = all.Where(IsVideo).ToList();
        var largest = videos.Count == 0 ? 0 : videos.Max(f => f.Size);
        var smallParts = ReleaseFileRules.FindSmallParts([.. videos.Select(f => (f.Path!, f.Size))], largest);
        var anyMatched = videos.Any(f => f.Matched);
        var onlyOneLarge = videos.Count(f => !ReleaseFileRules.IsSmall(f.Size, largest)) == 1;

        var verdicts = new Dictionary<string, ScanFileVerdict>();
        foreach (var file in all)
        {
            verdicts[file.Path!] = IsVideo(file) ? ClassifyVideo(file, largest, onlyOneLarge, anyMatched, smallParts.Contains(file.Path!)) : new ScanFileVerdict(ScanFileKind.Unmatched);
        }

        return verdicts;
    }

    private static ScanFileVerdict ClassifyVideo(FileInfoDto file, long largest, bool onlyOneLarge, bool anyMatched, bool isNumbered)
    {
        var hasOwnCode = ReleaseFileRules.HasOwnCode(file.Name, file.MovieId);
        if (ReleaseFileRules.IsSmall(file.Size, largest))
        {
            if (ReleaseFileRules.IsSampleName(file.Name)) return new(ScanFileKind.Small, "Named as a sample and much smaller than the largest video.");
            if (isNumbered) return new(ScanFileKind.Unclear, "Numbered like a part of the movie, but much smaller than the largest video.");
            return hasOwnCode
                ? new(ScanFileKind.Unclear, "Has a movie code in its name but is much smaller than the largest video.")
                : new(ScanFileKind.Small, "Much smaller than the largest video and without the movie's code in its name.");
        }

        var warning = LibraryWarning(file.Name);
        if (!file.Matched) return new(ScanFileKind.Unmatched, warning ?? (anyMatched ? "Large enough to be a movie, but has no movie code in its name." : null));
        return hasOwnCode || onlyOneLarge
            ? new(ScanFileKind.Movie, warning)
            : new(ScanFileKind.Unclear, "Matched only by the folder's name, and there is more than one large video.");
    }

    /// <summary>What to tell the user about a video of a type the library doesn't take for one; null for the others.</summary>
    public static string? LibraryWarning(string? name) =>
        Path.GetExtension(name) is { Length: > 0 } extension && !MovieVersionParser.VideoExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase)
            ? $"Javbuddy doesn't recognize {extension.ToLowerInvariant()} files in the library, so the movie would have no video there."
            : null;

    // javinizer-go only matches videos, and knows a few more formats than MediaFileTypes does.
    private static bool IsVideo(FileInfoDto file) => file.Matched || MediaFileTypes.IsReleaseVideo(file.Name);
}

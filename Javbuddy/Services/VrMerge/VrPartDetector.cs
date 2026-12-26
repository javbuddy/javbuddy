using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Javbuddy.Services.Common;

namespace Javbuddy.Services.VrMerge;

/// <summary>One file found in the scanned download folder.</summary>
public sealed record VrFileEntry(string Path, string Name, long SizeBytes);

/// <summary>Pure, dependency-free helpers for detecting a VR release's multi-part video files and
/// building the ffmpeg concat list / FFMETADATA chapter file for merging them. Kept free of any I/O
/// so the detection and formatting logic can be unit tested directly against the real devr-041
/// filename set without touching disk or ffmpeg.</summary>
public static partial class VrPartDetector
{
    /// <summary>Detects which files in a scanned folder are parts of the same multi-part release.
    /// Rejects everything else (spam files, ad shortcuts) by construction:
    /// 1. Only video extensions are considered.
    /// 2. Only the extension of the largest candidate file is kept (concat + -c copy needs one
    ///    container) — this alone rejects a differently-named/typed spam file in most cases.
    /// 3. Files with different movie codes in their names belong to different movies. In a pack, the parts are
    ///    those of the movie with the largest file that has any. A group of nothing but small files
    ///    (<see cref="ReleaseFileRules.IsSmall"/>) is ads next to the movie.
    /// 4. Files smaller than 25% of their movie's median size are dropped — this is what rejects a
    ///    same-extension spam file sitting alongside much larger real parts. The median and not the largest
    ///    file, because the last part is often short and a merge without it would be incomplete.
    /// 5. The survivors must share a non-empty longest-common filename prefix, or they're treated
    ///    as unrelated files rather than parts of one release.
    /// Returns the parts in merge order (natural-sorted on the first differing numeric token, e.g.
    /// "..._1_8k.mp4" &lt; "..._2_8k.mp4" &lt; "..._3_8k.mp4"), or an empty list if fewer than 2
    /// parts survive.</summary>
    public static IReadOnlyList<VrFileEntry> DetectParts(IReadOnlyList<VrFileEntry> files)
    {
        var videoFiles = files.Where(f => IsVideoFile(f.Name)).ToList();
        if (videoFiles.Count < 2) return [];

        var dominantExtension = Path.GetExtension(videoFiles.OrderByDescending(f => f.SizeBytes).First().Name);
        var sameExtension = videoFiles
            .Where(f => string.Equals(Path.GetExtension(f.Name), dominantExtension, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (sameExtension.Count < 2) return [];

        var largest = sameExtension.Max(f => f.SizeBytes);
        var parts = sameExtension
            .GroupBy(f => ReleaseFileRules.GetMovieKey(f.Name))
            .Where(movie => !ReleaseFileRules.IsSmall(movie.Max(f => f.SizeBytes), largest))
            .OrderByDescending(movie => movie.Max(f => f.SizeBytes))
            .Select(movie => WithoutSmallFiles([.. movie]))
            .FirstOrDefault(movie => movie.Count > 1 && LongestCommonPrefixLength(movie.Select(f => f.Name).ToList()) > 0);

        return parts is null ? [] : parts.OrderBy(f => f.Name, NaturalFilenameComparer).ToList();
    }

    /// <summary>A-Z for the first 26 parts, then the 1-based part number beyond that.</summary>
    public static string ChapterTitle(string codeBase, int index) =>
        index < 26 ? $"{codeBase}-{(char)('A' + index)}" : $"{codeBase}-{index + 1}";

    /// <summary>Builds an FFMETADATA1 chapter file, one [CHAPTER] block per part with cumulative
    /// microsecond START/END boundaries, escaping '=', ';', '#', '\' and newlines in titles per the
    /// FFMETADATA spec.</summary>
    public static string BuildFfMetadata(IReadOnlyList<(string Title, long DurationMicroseconds)> parts)
    {
        var sb = new StringBuilder();
        sb.Append(";FFMETADATA1\n");

        var cumulative = 0L;
        foreach (var (title, durationMicroseconds) in parts)
        {
            var start = cumulative;
            var end = cumulative + durationMicroseconds;
            sb.Append("[CHAPTER]\n");
            sb.Append("TIMEBASE=1/1000000\n");
            sb.Append($"START={start}\n");
            sb.Append($"END={end}\n");
            sb.Append($"title={EscapeFfMetadataValue(title)}\n");
            cumulative = end;
        }

        return sb.ToString();
    }

    /// <summary>Builds an ffmpeg concat-demuxer list, one "file '...'" line per part, escaping
    /// single quotes the way the concat demuxer requires (' -> '\''). Throws for a path
    /// <see cref="HasControlCharacter"/> refuses, since the format has no way to escape a line break.</summary>
    public static string BuildConcatList(IReadOnlyList<string> absolutePaths)
    {
        var sb = new StringBuilder();
        foreach (var path in absolutePaths)
        {
            if (HasControlCharacter(path))
            {
                throw new ArgumentException("A part's path contains a control character.", nameof(absolutePaths));
            }
            sb.Append($"file '{path.Replace("'", "'\\''")}'\n");
        }

        return sb.ToString();
    }

    /// <summary>Whether a path contains a control character. File names come from torrents and Linux allows a line break
    /// in one, which would end its line in the concat list and let the rest of the name add directives of its own.</summary>
    public static bool HasControlCharacter(string path) => path.Any(char.IsControl);

    public static bool IsVideoFile(string name) => MediaFileTypes.IsReleaseVideo(name);

    private static List<VrFileEntry> WithoutSmallFiles(List<VrFileEntry> files)
    {
        var threshold = MedianSize(files) * 0.25;
        return files.Where(f => f.SizeBytes >= threshold).ToList();
    }

    private static long MedianSize(IReadOnlyList<VrFileEntry> files)
    {
        var sizes = files.Select(f => f.SizeBytes).OrderBy(s => s).ToList();
        var mid = sizes.Count / 2;
        return sizes.Count % 2 == 1 ? sizes[mid] : (sizes[mid - 1] + sizes[mid]) / 2;
    }

    private static int LongestCommonPrefixLength(IReadOnlyList<string> names)
    {
        if (names.Count == 0) return 0;

        var prefixLength = names[0].Length;
        foreach (var name in names.Skip(1))
        {
            var max = Math.Min(prefixLength, name.Length);
            var i = 0;
            while (i < max && name[i] == names[0][i]) i++;
            prefixLength = i;
            if (prefixLength == 0) break;
        }

        return prefixLength;
    }

    public static string EscapeFfMetadataValue(string value)
    {
        var sb = new StringBuilder();
        foreach (var c in value)
        {
            if (c is '=' or ';' or '#' or '\\' or '\n') sb.Append('\\');
            sb.Append(c);
        }

        return sb.ToString();
    }

    private static readonly IComparer<string> NaturalFilenameComparer = Comparer<string>.Create(CompareNatural);

    /// <summary>Splits both names into digit/non-digit runs and compares the first run where they
    /// differ — numerically for digit runs, ordinally otherwise — falling back to a full ordinal
    /// comparison if every run matches (should only happen for identical names).</summary>
    private static int CompareNatural(string? a, string? b)
    {
        var tokensA = TokenPattern().Matches(a ?? "").Select(m => m.Value).ToList();
        var tokensB = TokenPattern().Matches(b ?? "").Select(m => m.Value).ToList();

        for (var i = 0; i < Math.Min(tokensA.Count, tokensB.Count); i++)
        {
            var bothNumbers = char.IsDigit(tokensA[i][0]) && char.IsDigit(tokensB[i][0]);
            var (ta, tb) = (ToAsciiDigits(tokensA[i]), ToAsciiDigits(tokensB[i]));
            var cmp = bothNumbers ? CompareNumbers(ta, tb) : string.CompareOrdinal(ta, tb);
            if (cmp != 0) return cmp;
        }

        return tokensA.Count != tokensB.Count
            ? tokensA.Count.CompareTo(tokensB.Count)
            : string.CompareOrdinal(a, b);
    }

    /// <summary>A digit run in ASCII digits: \d also matches the full-width digits common in Japanese names (０-９).
    /// Any other run is returned as it is.</summary>
    private static string ToAsciiDigits(string token) =>
        char.IsDigit(token[0]) ? string.Concat(token.Select(c => (char)('0' + CharUnicodeInfo.GetDecimalDigitValue(c)))) : token;

    /// <summary>Compares two ASCII digit runs by value without parsing them, so a run of any length works: ignoring
    /// leading zeros, the longer one is larger, and equally long ones compare digit by digit.</summary>
    private static int CompareNumbers(string a, string b)
    {
        var (digitsA, digitsB) = (a.TrimStart('0'), b.TrimStart('0'));
        return digitsA.Length != digitsB.Length
            ? digitsA.Length.CompareTo(digitsB.Length)
            : string.CompareOrdinal(digitsA, digitsB);
    }

    [GeneratedRegex(@"\d+|\D+")]
    private static partial Regex TokenPattern();
}

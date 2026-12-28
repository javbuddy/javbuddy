using System.Globalization;
using System.Text.RegularExpressions;
using Javbuddy.Services.Movies;

namespace Javbuddy.Services.Common;

/// <summary>What a downloaded release's file names and sizes say about its files, shared by the torrent sorter, the VR-merge
/// detector and the cleanup check so they agree on which files are the movie.</summary>
public static partial class ReleaseFileRules
{
    /// <summary>A file smaller than this fraction of the download's largest one is an extra (ad, sample, cover, .nfo).</summary>
    private const int SignificantFileDivisor = 4;

    public static bool IsSmall(long size, long largestSize) => size < largestSize / SignificantFileDivisor;

    /// <summary>True when the name calls the file a sample ("ABCD-123-sample.mp4").</summary>
    public static bool IsSampleName(string? name) => name is not null && SampleRegex().IsMatch(name);

    /// <summary>The movie code in a file name as a key for telling movies apart: letters and number, without zero padding,
    /// site prefix or part number ("site.com@h_1711abcd00041_2_8k.mp4" and "ABCD-041B.mp4" are both "ABCD-41"). Null when
    /// the name has none. Unlike <see cref="CodeNormalization.ExtractMovieCode"/> it never takes a part number for a code
    /// ("part-01", "abcd00041-02"), which would split one movie's parts.</summary>
    public static string? GetMovieKey(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;

        // Date-coded studio codes need all their numbers: "carib-010120-001" and "carib-010120-002" are two movies.
        if (CodeNormalization.ExtractMovieCode(name) is { } code && CodeNormalization.IsUncensoredStudioCode(code))
        {
            return code.Replace('_', '-').ToUpperInvariant();
        }

        var match = MovieKeyRegex().Match(name);
        return match.Success ? $"{match.Groups[1].Value.ToUpperInvariant()}-{match.Groups[2].Value.TrimStart('0')}" : null;
    }

    /// <summary>True when the file's own name has the movie's code. javinizer-go also reports a movie it only took from the
    /// folder's name, so its <paramref name="movieId"/> has to show up in the name.</summary>
    public static bool HasOwnCode(string? name, string? movieId)
    {
        var key = GetMovieKey(name);
        if (key is not null && GetMovieKey(movieId) is { } movieKey) return key == movieKey;
        return key is not null || CodeNormalization.ExtractMovieCode(name) is not null;
    }

    /// <summary>The small ones among these videos that are numbered along with a large one, like a short last part ("CD1.mp4",
    /// "CD2.mp4", also as "CD1/movie.avi", "CD2/movie.avi"): the paths differ in one number or letter only, which counts up from
    /// 1 (or 0) or A without a gap.</summary>
    public static IReadOnlySet<string> FindSmallParts(IReadOnlyCollection<(string Path, long Size)> videos, long largestSize)
    {
        var numbered = videos.SelectMany(v => PartTokenRegex().Matches(v.Path).Select(m =>
            (Video: v, Name: $"{v.Path[..m.Index]}\0{(char.IsAsciiDigit(m.Value[0]) ? '1' : 'A')}{v.Path[(m.Index + m.Length)..]}", Number: PartNumber(m.Value))));
        return numbered.GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .Where(set => set.Any(p => !IsSmall(p.Video.Size, largestSize)))
            .Where(set => set.Select(p => p.Number).Order().ToList() is [0 or 1, _, ..] numbers && numbers.Index().All(n => n.Item == numbers[0] + n.Index))
            .SelectMany(set => set.Where(p => IsSmall(p.Video.Size, largestSize)).Select(p => p.Video.Path))
            .ToHashSet(StringComparer.Ordinal);
    }

    private static int PartNumber(string token) =>
        char.IsAsciiDigit(token[0]) ? int.Parse(token, CultureInfo.InvariantCulture) : char.ToUpperInvariant(token[0]) - 'A' + 1;

    /// <summary>A number of up to three digits, or a letter on its own or right after a number ("123A").</summary>
    [GeneratedRegex(@"(?<![0-9])[0-9]{1,3}(?![0-9])|(?<![a-z])[a-z](?![a-z0-9])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PartTokenRegex();

    [GeneratedRegex("(?<![a-z])samples?(?![a-z])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SampleRegex();

    /// <summary>A number of at least three digits, since "part-01" or "CD02" isn't a code. As in
    /// <see cref="CodeNormalization"/>, a site's name in front of the code ("hhd800.com@") isn't taken for one.</summary>
    [GeneratedRegex(@"(?<![a-z])([a-z]{2,10})[-_]?([0-9]{3,7})(?![0-9])(?!\.(?:com|net|org|me|la|cc|xyz|tv|info|club|top|vip)\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MovieKeyRegex();
}

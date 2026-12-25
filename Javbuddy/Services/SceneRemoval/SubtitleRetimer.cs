using System.Globalization;
using System.Text.RegularExpressions;
using Javbuddy.Services.Movies;

namespace Javbuddy.Services.SceneRemoval;

/// <summary>Moves the cues of a text subtitle (.srt, .vtt, .ass, .ssa) to where they belong in a shortened video, and
/// drops the ones whose footage is gone. Everything else in the file is kept as it is.</summary>
public static partial class SubtitleRetimer
{
    private static readonly string[] TextExtensions = [".srt", ".vtt", ".ass", ".ssa"];

    // Image-based or paired formats, whose times can't be edited as text.
    private static readonly string[] OtherExtensions = [".sub", ".idx", ".sup", ".smi"];

    /// <summary>The subtitle files named after the video: the ones that can be moved along with a cut, and the ones that can't.</summary>
    public static (IReadOnlyList<string> Text, IReadOnlyList<string> Other) FindBeside(string videoPath)
    {
        var folder = Path.GetDirectoryName(videoPath);
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return ([], []);
        var baseName = Path.GetFileNameWithoutExtension(videoPath);
        var files = Directory.EnumerateFiles(folder)
            .Where(f => Path.GetFileNameWithoutExtension(f) is var name
                && (name.Equals(baseName, StringComparison.OrdinalIgnoreCase) || name.StartsWith(baseName + ".", StringComparison.OrdinalIgnoreCase)))
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();
        return ([.. files.Where(f => Has(TextExtensions, f))], [.. files.Where(f => Has(OtherExtensions, f))]);
    }

    private static bool Has(string[] extensions, string path) => extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>The file's text with its cues moved. The result is to be saved as UTF-8.</summary>
    public static string Retime(string path, IReadOnlyList<SceneCut> cuts)
    {
        var text = SubtitleFiles.Decode(File.ReadAllBytes(path));
        return Path.GetExtension(path).ToLowerInvariant() is ".ass" or ".ssa" ? RetimeAss(text, cuts) : RetimeCues(text, cuts);
    }

    /// <summary>SRT and WebVTT: blocks separated by blank lines, a cue being the ones with a "start --> end" line.</summary>
    public static string RetimeCues(string text, IReadOnlyList<SceneCut> cuts)
    {
        var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var blocks = BlankLines().Split(text.Replace("\r\n", "\n").Replace('\r', '\n').TrimEnd('\n'));
        var kept = new List<string>();
        var number = 0;
        foreach (var block in blocks)
        {
            var lines = block.Split('\n');
            var timing = Array.FindIndex(lines, l => CueTiming().IsMatch(l));
            if (timing < 0)
            {
                kept.Add(block);
                continue;
            }

            var match = CueTiming().Match(lines[timing]);
            if (Move(cuts, ParseTime(match.Groups["start"].Value), ParseTime(match.Groups["end"].Value)) is not { } moved) continue;
            number++;
            var separator = match.Groups["start"].Value.Contains(',') ? ',' : '.';
            lines[timing] = $"{lines[timing][..match.Index]}{FormatTime(moved.Start, separator)} --> {FormatTime(moved.End, separator)}{lines[timing][(match.Index + match.Length)..]}";
            // SRT numbers its cues; a named or absent WebVTT cue id is left alone.
            if (timing > 0 && separator == ',' && int.TryParse(lines[timing - 1].Trim('\uFEFF', ' '), NumberStyles.None, CultureInfo.InvariantCulture, out _))
            {
                lines[timing - 1] = (lines[timing - 1].StartsWith('\uFEFF') ? "\uFEFF" : "") + number.ToString(CultureInfo.InvariantCulture);
            }
            kept.Add(string.Join('\n', lines));
        }
        return (string.Join("\n\n", kept) + "\n").Replace("\n", newline);
    }

    /// <summary>ASS / SSA: one event per line, its Start and End columns named by the section's Format line.</summary>
    public static string RetimeAss(string text, IReadOnlyList<SceneCut> cuts)
    {
        var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var (startColumn, endColumn) = (1, 2);
        var inEvents = false;
        var kept = new List<string>();
        foreach (var line in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            if (line.StartsWith('[')) inEvents = line.StartsWith("[Events]", StringComparison.OrdinalIgnoreCase);
            if (!inEvents)
            {
                kept.Add(line);
                continue;
            }
            if (line.StartsWith("Format:", StringComparison.OrdinalIgnoreCase))
            {
                var columns = line[7..].Split(',').Select(c => c.Trim()).ToList();
                var (start, end) = (columns.FindIndex(c => c.Equals("Start", StringComparison.OrdinalIgnoreCase)), columns.FindIndex(c => c.Equals("End", StringComparison.OrdinalIgnoreCase)));
                if (start >= 0 && end >= 0) (startColumn, endColumn) = (start, end);
            }
            else if (line.StartsWith("Dialogue:", StringComparison.OrdinalIgnoreCase) || line.StartsWith("Comment:", StringComparison.OrdinalIgnoreCase))
            {
                var colon = line.IndexOf(':');
                var fields = line[(colon + 1)..].Split(',');
                if (fields.Length > Math.Max(startColumn, endColumn) && AssTime().IsMatch(fields[startColumn]) && AssTime().IsMatch(fields[endColumn]))
                {
                    if (Move(cuts, ParseTime(fields[startColumn]), ParseTime(fields[endColumn])) is not { } moved) continue;
                    fields[startColumn] = FormatAssTime(moved.Start);
                    fields[endColumn] = FormatAssTime(moved.End);
                    kept.Add(line[..(colon + 1)] + string.Join(',', fields));
                    continue;
                }
            }
            kept.Add(line);
        }
        return string.Join(newline, kept);
    }

    // By what was really cut, not what was asked for: the seconds left behind keep their subtitles.
    private static (double Start, double End)? Move(IReadOnlyList<SceneCut> cuts, double start, double end)
    {
        var (from, to) = (SceneRemovalPlan.Shift(cuts, start), SceneRemovalPlan.Shift(cuts, end));
        return to - from > 0.05 || (end <= start && !cuts.Any(c => start >= c.CutStartSeconds && start < c.CutEndSeconds)) ? (from, to) : null;
    }

    private static double ParseTime(string value)
    {
        var parts = value.Trim().Replace(',', '.').Split(':');
        return parts.Aggregate(0.0, (total, part) => (total * 60) + double.Parse(part, CultureInfo.InvariantCulture));
    }

    private static string FormatTime(double seconds, char separator)
    {
        var ms = (long)Math.Round(seconds * 1000);
        return string.Create(CultureInfo.InvariantCulture, $"{ms / 3600000:00}:{ms / 60000 % 60:00}:{ms / 1000 % 60:00}{separator}{ms % 1000:000}");
    }

    private static string FormatAssTime(double seconds)
    {
        var cs = (long)Math.Round(seconds * 100);
        return string.Create(CultureInfo.InvariantCulture, $"{cs / 360000}:{cs / 6000 % 60:00}:{cs / 100 % 60:00}.{cs % 100:00}");
    }

    [GeneratedRegex(@"\n[ \t]*\n+")]
    private static partial Regex BlankLines();

    [GeneratedRegex(@"(?<start>(?:\d+:)?\d{1,2}:\d{2}[,.]\d{1,3})[ \t]*-->[ \t]*(?<end>(?:\d+:)?\d{1,2}:\d{2}[,.]\d{1,3})")]
    private static partial Regex CueTiming();

    [GeneratedRegex(@"^\s*\d+:\d{2}:\d{2}(?:\.\d+)?\s*$")]
    private static partial Regex AssTime();
}

using System.Globalization;
using System.Text.RegularExpressions;
using Javbuddy.Services.Common;
using Javbuddy.Services.Movies;

namespace Javbuddy.Services.Prowlarr;

/// <summary>What a release's title says: which movie's it is, and its resolution. People write titles more freely than file
/// names, and they are often wrong, so this only informs.</summary>
public static partial class ReleaseTitle
{
    /// <summary>More of a title isn't read, as it comes from an indexer and some patterns take the square of its length.</summary>
    private const int MaxLength = 500;

    /// <summary>Longer than any code: a movie's has up to 50 characters.</summary>
    private const int MaxCodeLength = 60;

    /// <summary>The code in the title, and whether it is that of the movie <paramref name="movieCode"/> (which is then the code
    /// given). Of several codes the first one counts, as for the search for wanted movies (<see cref="WantedReleaseMatcher"/>),
    /// but a code with a studio or a date is compared whole. Both null when the title has none that is sure to be one.</summary>
    public static (string? Code, bool? IsMovie) ReadCode(string? title, string movieCode)
    {
        if (string.IsNullOrWhiteSpace(title)) return (null, null);
        title = Cap(title);
        // IsFor cuts those with a studio in front short: "MUSUME-10120" for every movie of that day.
        if ((!CodeNormalization.KeepsItsShape(movieCode) || StartsWithDateRegex().IsMatch(movieCode)) && IsFor(title, movieCode)) return (movieCode, true);
        if (FindCode(title, movieCode) is not { } code) return (null, null);
        if (IsSameMovie(code, movieCode)) return (movieCode, true);
        // "Heydouga 4017 PPV123" gives only a part of a code that counts whole, which doesn't say whose the release is.
        return CodeNormalization.KeepsItsShape(movieCode) && !CodeNormalization.KeepsItsShape(code)
            && CodeNormalization.Normalize(movieCode).Contains(CodeNormalization.Normalize(code).Replace("PPV", "", StringComparison.Ordinal), StringComparison.Ordinal)
                ? (null, null) : (code, false);
    }

    /// <summary>Whether the title is a release of the movie: by <see cref="GetKey"/>, and for a code without a key ("AB-12") by
    /// the code as written.</summary>
    public static bool IsFor(string? title, string movieCode) =>
        ReleaseFileRules.GetMovieKey(movieCode) is { } key ? GetKey(title) == key : Contains(title, movieCode);

    /// <summary><see cref="ReleaseFileRules.GetMovieKey"/> for a release's title, which people write more freely than a file's
    /// name: "[FHD1080] ABCD-123", "FC2-PPV 1234567", "ABCD 123". A code with a space only counts when there is no other, since
    /// any word and number look like one.</summary>
    public static string? GetKey(string? title)
    {
        if (title is null) return null;
        var clean = Clean(title);
        if (ReleaseFileRules.GetMovieKey(clean) is { } key) return key;
        return SpacedCodeRegex().Match(clean) is { Success: true } spaced
            ? ReleaseFileRules.GetMovieKey(WithHyphen(spaced))
            // Only a tag looked like a code, so it may be one ("VR-180").
            : ReleaseFileRules.GetMovieKey(title);
    }

    /// <summary>Whether the title has the code as written, and not as a part of a longer one ("AB-123" for "AB-12").</summary>
    public static bool Contains(string? title, string code)
    {
        if (title is null) return false;
        for (var at = title.IndexOf(code, StringComparison.OrdinalIgnoreCase); at >= 0; at = title.IndexOf(code, at + 1, StringComparison.OrdinalIgnoreCase))
        {
            var end = at + code.Length;
            if ((at == 0 || !char.IsLetterOrDigit(title[at - 1])) && (end == title.Length || !char.IsLetterOrDigit(title[end]))) return true;
        }
        return false;
    }

    /// <summary>The lines of the picture the title names: 2160 (also for "4K" and "UHD"), 1080 (also for "FHD"), 720 or 480. Null
    /// for everything else, such as "HD", "8K", a number without its p and a label that is part of a code ("FHD-123"). A number
    /// counts before a label: "4K Remaster 1080p" is 1080.</summary>
    public static int? ReadResolution(string? title)
    {
        if (title is null) return null;
        title = Cap(title);
        if (LinesRegex().Match(title) is { Success: true } lines) return int.Parse(lines.Groups[1].ValueSpan, CultureInfo.InvariantCulture);
        // "8K UHD" is more than 4K.
        if (EightKRegex().IsMatch(title)) return null;
        if (ResolutionLabelRegex().Match(title) is not { Success: true } label) return null;
        return label.Value.Equals("FHD", StringComparison.OrdinalIgnoreCase) ? 1080 : 2160;
    }

    /// <summary>The first code of a title that isn't the movie's, in its standard form. Stricter than <see cref="GetKey"/>: what
    /// that takes wrongly for a code matches no movie, but would be shown here.</summary>
    private static string? FindCode(string title, string movieCode)
    {
        if (FindWholeCode(title) is { } whole && (CodeNormalization.KeepsItsShape(movieCode) || !StartsWithDateRegex().IsMatch(whole))) return whole;

        var clean = Clean(title);
        // Not "part-01", nor a pack's "701-800".
        if (CodeNormalization.ExtractMovieCode(clean) is { Length: <= MaxCodeLength } code && CodeNormalization.LooksLikeCode(code)
            && (EndsInThreeDigitsRegex().IsMatch(code) || CodeNormalization.IsUncensoredStudioCode(code)))
        {
            return CodeNormalization.ToStandardForm(code);
        }

        // One with something right behind or in front of it ("ABCD-123_4K", "h_1711abcd00123"), but no label ("HEVC265_") and no
        // resolution ("WEB-1080p").
        if (ReleaseFileRules.GetMovieKey(clean) is { } key)
        {
            var (letters, number) = (key[..key.LastIndexOf('-')], key[(key.LastIndexOf('-') + 1)..]);
            if (CodeNormalization.ExtractMovieCode(key) is not null && !ResolutionNumberRegex().IsMatch(number)) return $"{letters}-{number.PadLeft(3, '0')}";
        }

        // Any word and number look like a code with a space in it or with two digits, so only one of the movie's own series
        // counts.
        return SeriesRegex().Match(ReleaseFileRules.GetMovieKey(movieCode) ?? movieCode) is { Success: true } series
            && LooseCodeRegex().Matches(clean).FirstOrDefault(m => m.Groups[1].Value.Equals(series.Groups[1].Value, StringComparison.OrdinalIgnoreCase)) is { } loose
                ? CodeNormalization.ToStandardForm(WithHyphen(loose))
                : null;
    }

    /// <summary>The title's first code that needs its studio, date or separators (<see cref="CodeNormalization.KeepsItsShape"/>),
    /// without what follows it ("10musume-010120_01-1080p").</summary>
    private static string? FindWholeCode(string title)
    {
        foreach (Match run in HyphenatedRegex().Matches(StudioSpaceRegex().Replace(title, "$1-")))
        {
            // Something can stand in front, as in "uncut-carib-010120-001".
            foreach (var start in Enumerable.Range(0, run.Length).Where(i => i == 0 || run.Value[i - 1] is '-' or '_'))
            {
                var code = run.Value[start..Math.Min(run.Length, start + MaxCodeLength)];
                if (!CodeNormalization.KeepsItsShape(code)) continue;

                // Behind a name it can be a padded number with a disc ("ABCD-010120-01"), and alone "010120-01" is anything.
                if (StartsWithDateRegex().IsMatch(code) && (start > 0 || (DateCodeRegex().Match(code) is { Success: true } date && date.Groups["number"].Length < 3 && ReadStudio(date) is null))) continue;

                var key = CodeNormalization.GetCanonicalKey(code);
                while (code.LastIndexOfAny(['-', '_']) is > 0 and var end && CodeNormalization.GetCanonicalKey(code[..end]) == key) code = code[..end];
                return code;
            }
        }
        return null;
    }

    /// <summary>As codes are matched with the library (<see cref="LibraryCodeIndex"/>). Titles also write a date code without its
    /// studio, with the studio behind it or with another of its names: then the date and number have to be the same, and the
    /// studio where both name one. Without one, the separator tells Caribbeancom ("010120-001") from 1pondo ("010120_001").</summary>
    private static bool IsSameMovie(string code, string movieCode)
    {
        // What follows a name can be a part of it: "1000giri-130101-ABC-uncensored".
        if ($"{CodeNormalization.GetCanonicalKey(code)}-".StartsWith($"{CodeNormalization.GetCanonicalKey(movieCode)}-", StringComparison.Ordinal)) return true;
        if (DateCodeRegex().Match(code) is not { Success: true } a || DateCodeRegex().Match(movieCode) is not { Success: true } b) return false;

        var (studio, movieStudio) = (ReadStudio(a), ReadStudio(b));
        return a.Groups["date"].Value == b.Groups["date"].Value && a.Groups["number"].Value == b.Groups["number"].Value
            && (studio is null || movieStudio is null ? a.Groups["separator"].Value == b.Groups["separator"].Value : studio == movieStudio);
    }

    /// <summary>One name for each studio with date codes, or null.</summary>
    private static string? ReadStudio(Match dateCode)
    {
        var name = dateCode.Groups["studio"].Value.ToUpperInvariant();
        return name.StartsWith("CARIB", StringComparison.Ordinal) ? name.EndsWith("PR", StringComparison.Ordinal) ? "CARIBPR" : "CARIB"
            : name.Length >= 4 ? name[..4] : null;
    }

    private static string Cap(string title) => title.Length <= MaxLength ? title : title[..MaxLength];

    private static string Clean(string title) =>
        PpvSpaceRegex().Replace(Fc2SpaceRegex().Replace(QualityTagRegex().Replace(title, " "), "FC2-"), "PPV-");

    private static string WithHyphen(Match spaced) => $"{spaced.Groups[1].Value}-{spaced.Groups[2].Value}";

    [GeneratedRegex(@"(?<![a-z0-9])(?:FHD|UHD|QHD|HD|SD|VR)[-_ ]?(?:180|360|480|540|720|1080|1440|2160|4320)[pi]?(?![a-z0-9])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex QualityTagRegex();

    [GeneratedRegex(@"(?<![a-z0-9])FC2\s+(?=PPV)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Fc2SpaceRegex();

    [GeneratedRegex(@"(?<![a-z])PPV\s+(?=[0-9])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PpvSpaceRegex();

    [GeneratedRegex(@"(?<![a-z])([a-z]{2,10})\s+([0-9]{3,7})(?![0-9])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SpacedCodeRegex();

    [GeneratedRegex("^([a-z]{2,10})[-_]?[0-9]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SeriesRegex();

    /// <summary>With a space it needs three digits: "Hot 18".</summary>
    [GeneratedRegex(@"(?<![a-z0-9])([a-z]{2,10})(?:\s+(?=[0-9]{3})|[-_]?)([0-9]{2,7})(?![0-9])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LooseCodeRegex();

    private const string DateStudios = "carib(?:bean(?:com)?)?[-_]?pr|carib(?:bean(?:com)?)?|1pon(?:do)?|10mu(?:sume)?|paco(?:pacomama)?|pacopacomama|mura(?:mura)?";

    [GeneratedRegex("^(?:(?<studio>" + DateStudios + ")[-_])?(?<date>[0-9]{6})(?<separator>[-_])(?<number>[0-9]{2,3})(?:[-_](?:(?<studio>" + DateStudios + ")|[a-z0-9]*[a-z][a-z0-9]*))?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DateCodeRegex();

    [GeneratedRegex("^[0-9]{6}[-_]")]
    private static partial Regex StartsWithDateRegex();

    /// <summary>A studio written apart from the rest of its code: "Caribbeancom 010120-001", "[H4610] ori1234".</summary>
    [GeneratedRegex(@"(?<![a-z0-9])(" + DateStudios + @"|mesubuta|1000giri|heydouga|th101|h4610|h0930|c0930)[\s\])-]+(?=[a-z]{0,4}[0-9]{3})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex StudioSpaceRegex();

    [GeneratedRegex("[a-z0-9]+(?:[-_][a-z0-9]+)+|[a-z][0-9]{4}[a-z]+[0-9]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HyphenatedRegex();

    [GeneratedRegex("[0-9]{3}$")]
    private static partial Regex EndsInThreeDigitsRegex();

    [GeneratedRegex("^(?:480|540|720|1080|1440|2160|4320)$")]
    private static partial Regex ResolutionNumberRegex();

    /// <summary>No word may go on behind a resolution, but a codec can: "1080pHEVC", "4Kx265".</summary>
    private const string EndOfWord = "(?:(?![a-z])|(?=hevc|[xh]26))";

    /// <summary>"1080p", also in "BDRip1080p", "1920x1080p" and "1080p60".</summary>
    [GeneratedRegex("(?<![0-9])(2160|1080|720|480)p" + EndOfWord, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LinesRegex();

    [GeneratedRegex("(?<![a-z0-9])8K(?:VR)?" + EndOfWord + "|(?<![0-9])4320p", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EightKRegex();

    /// <summary>On its own, or with its own number ("FHD1080") or a frame rate ("4K-120fps"). With another number it is a code
    /// ("FHD-123").</summary>
    [GeneratedRegex("(?<![a-z0-9])(?:(?:4K|UHD)(?![-_]?(?!2160(?![0-9]))[0-9]{3}(?!fps))|FHD(?![-_]?(?!1080(?![0-9]))[0-9]{3}(?!fps)))" + EndOfWord, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ResolutionLabelRegex();
}

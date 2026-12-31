using System.Text.RegularExpressions;
using Javbuddy.Services.Common;

namespace Javbuddy.Services.Prowlarr;

/// <summary>Finds a wanted movie's releases among many: the ones with the movie's code and enough seeders. A text search
/// also returns other movies. Each title's code is worked out once, however many movies are looked up.</summary>
public sealed partial class WantedReleaseMatcher
{
    private readonly List<ReleaseResourceDto> seeded;
    private readonly ILookup<string?, ReleaseResourceDto> byKey;

    public WantedReleaseMatcher(IEnumerable<ReleaseResourceDto> releases, int minimumSeeders = 1)
    {
        seeded = [.. releases.Where(r => r.Seeders >= minimumSeeders)];
        byKey = seeded.ToLookup(r => TitleKey(r.Title));
    }

    public IReadOnlyList<ReleaseResourceDto> For(string code) =>
        ReleaseFileRules.GetMovieKey(code) is { } key ? [.. byKey[key]] : [.. seeded.Where(r => ContainsCode(r.Title, code))];

    /// <summary><see cref="ReleaseFileRules.GetMovieKey"/> for a release's title, which people write more freely than a file's
    /// name: "[FHD1080] ABCD-123", "FC2-PPV 1234567", "ABCD 123". A code with a space only counts when there is no other, since
    /// any word and number look like one.</summary>
    private static string? TitleKey(string? title)
    {
        if (title is null) return null;
        var clean = PpvSpaceRegex().Replace(QualityTagRegex().Replace(title, " "), "PPV-");
        if (ReleaseFileRules.GetMovieKey(clean) is { } key) return key;
        return SpacedCodeRegex().Match(clean) is { Success: true } spaced
            ? ReleaseFileRules.GetMovieKey($"{spaced.Groups[1].Value}-{spaced.Groups[2].Value}")
            // Only a tag looked like a code, so it may be one ("VR-180").
            : ReleaseFileRules.GetMovieKey(title);
    }

    // For a code without a key ("AB-12"): as written, and not as a part of a longer one ("AB-123").
    private static bool ContainsCode(string? title, string code)
    {
        if (title is null) return false;
        for (var at = title.IndexOf(code, StringComparison.OrdinalIgnoreCase); at >= 0; at = title.IndexOf(code, at + 1, StringComparison.OrdinalIgnoreCase))
        {
            var end = at + code.Length;
            if ((at == 0 || !char.IsLetterOrDigit(title[at - 1])) && (end == title.Length || !char.IsLetterOrDigit(title[end]))) return true;
        }
        return false;
    }

    [GeneratedRegex(@"(?<![a-z0-9])(?:FHD|UHD|QHD|HD|SD|VR)[-_ ]?(?:180|360|480|540|720|1080|1440|2160|4320)[pi]?(?![a-z0-9])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex QualityTagRegex();

    [GeneratedRegex(@"(?<![a-z])PPV\s+(?=[0-9])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PpvSpaceRegex();

    [GeneratedRegex(@"(?<![a-z])([a-z]{2,10})\s+([0-9]{3,7})(?![0-9])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SpacedCodeRegex();
}

using System.Text.RegularExpressions;

namespace Javbuddy.Services.Movies;

/// <summary>Normalizes a release code (e.g. "SIVR-505") for cross-source matching between
/// Movie.Code and r18.dev's dvd_id. Uppercase, strip hyphens/whitespace — the same rule
/// javinizer-go's own r18.dev dump importer uses (normalizeDVDID), and the same rule the r18.dev
/// dump itself indexes on (derived_video_lower_idx: lower(replace(dvd_id, '-', ''))).</summary>
public static partial class CodeNormalization
{
    [GeneratedRegex(@"(?:[-_](?:BOD|DOD|RDOD|VOD|SO|DL|HD|4K|VR|BD|DVD|UC|SP|RE|EX|DX|SD|EC|T-EC|V-EC|TK\d?|BTK|[A-Z])|(?:\d+)(?:BOD|DOD|RDOD|VOD|SO|DL|HD|4K|VR|BD|DVD|UC|SP|RE|EX|DX|SD|EC|TK\d?|BTK|[A-Z]))$", RegexOptions.IgnoreCase)]
    private static partial Regex TrailingDistributorSuffixRegex();

    [GeneratedRegex(@"^(\d+)(.*)$")]
    private static partial Regex TrailingDigitsSplitRegex();

    // TK/PB/RS/KS count as a distributor prefix only when a code's leading letters run to 4 or more (the lookahead wants
    // two more letters after them), as in IsDistributorRelease: "PBD-123" and "RSD-123" are real 3-letter codes, not
    // "D-123".
    [GeneratedRegex(@"^(?:[A-Z]_\d*|[A-Z]\d+|\d+|(?:DVD|VOD)(?:\d+|_)+|(?:TK|PB|RS|KS)(?=[A-Z]{2}))+[-_]?", RegexOptions.IgnoreCase)]
    private static partial Regex LeadingDistributorPrefixRegex();

    [GeneratedRegex(@"^([A-Z]\d{1,2})(\d{3,})$", RegexOptions.IgnoreCase)]
    private static partial Regex AlphanumericMakerCodeRegex();

    [GeneratedRegex(@"^([A-Z]{2,10})(\d+)[A-Z]?$", RegexOptions.IgnoreCase)]
    private static partial Regex UnhyphenatedCodeRegex();

    [GeneratedRegex(@"^[A-Z]+", RegexOptions.IgnoreCase)]
    private static partial Regex LeadingLettersRegex();

    public static string Normalize(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return string.Empty;

        Span<char> buffer = stackalloc char[code.Length];
        var length = 0;
        foreach (var c in code)
        {
            if (char.IsWhiteSpace(c) || c == '-') continue;
            buffer[length++] = char.ToUpperInvariant(c);
        }
        return new string(buffer[..length]);
    }

    [GeneratedRegex(@"^([A-Z]+)0*(\d+)$")]
    private static partial Regex ZeroPaddingToleranceKeyRegex();

    /// <summary>
    /// Narrow counterpart to <see cref="GetCanonicalKey"/> for callers that only want to tolerate
    /// a zero-padding difference (e.g. "SAVR-1195" vs "SAVR-01195") between two codes that are
    /// otherwise known to denote the same release — not the full retailer/distributor-prefix
    /// canonicalization <see cref="GetCanonicalKey"/> does, which is too permissive for matching
    /// two arbitrary, otherwise-unrelated strings (e.g. it collapses "E2E-IMPORT-1" and "E2E-001"
    /// to the same key, since both reduce to a single trailing digit once distributor-style
    /// prefix/suffix stripping runs).
    /// Returns null when <paramref name="code"/> isn't a plain letters-then-digits code, so a
    /// caller comparing two null results never treats them as a match.
    /// </summary>
    public static string? GetZeroPaddingToleranceKey(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return null;

        var match = ZeroPaddingToleranceKeyRegex().Match(Normalize(code));
        if (!match.Success) return null;

        var digits = match.Groups[2].Value.TrimStart('0');
        if (digits.Length == 0) digits = "0";
        return $"{match.Groups[1].Value}-{digits}";
    }

    /// <summary>
    /// Computes a canonical group key for deduplicating retailer/distributor variants of the same movie.
    /// Handles:
    /// - Leading distributor prefixes: "TKMIH-007", "TKWANZ-984", "9OFJE-600", "h_068OFJE-600", "h068OFJE600", "118ABW-001", "104FSMD-041", "4OFJE318", "4ATK318", "4ATI420", "PBAGMX-042"
    /// - Trailing retailer/delivery suffixes: "OFJE-600DOD", "OFJE-600BOD", "OFJE-600_4K", "IESP-049-F", "KA-2114DOD", "AMBI-172TK", "IBW-786Z"
    /// - DMM stream prefix variants that drop 'D' ("ATI" -> "ATID", "DAS" -> "DASD", "DAZ" -> "DAZD", "ATK" -> "ATKD")
    /// - Redundant zero-padding: "ARMD-000710" vs "ARMD-710", "MDS-000280" vs "MDS-280", "ATKD-00318" vs "ATKD-318"
    /// - Alphanumeric maker codes: "T28-585" vs "T28585"
    /// - Unhyphenated codes: "DSTH7014" vs "DSTH-7014", "REBD173" vs "REBD-173", "OFJE600" vs "OFJE-600"
    /// A code that needs more than its first number to name one movie ("carib-010120-001", "heydouga-4017-123") keeps all
    /// its parts, see <see cref="GetWholeCodeKey"/>.
    /// The key is stored in <see cref="Models.DeletedMovie.CanonicalKey"/>; every start brings the stored ones up to date
    /// with this method (<see cref="DeletedMovieHistory.UpdateCanonicalKeysAsync"/>). An imported r18.dev dump stores it
    /// too and isn't brought up to date: a change that affects DMM codes must also raise
    /// <see cref="R18Dev.R18DevCatalogFacets.CurrentVersion"/>, which asks for a new import.
    /// </summary>
    public static string GetCanonicalKey(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return string.Empty;

        var clean = code.Trim().ToUpperInvariant();

        if (NamedDateCodeRegex().IsMatch(clean)) return clean.Replace('_', '-');

        // 1. Strip trailing retailer / delivery / format suffixes (BOD, DOD, VOD, SO, DL, EC, TK, -F, etc.)
        var matchSuffix = TrailingDistributorSuffixRegex().Match(clean);
        if (matchSuffix.Success)
        {
            var matchDigits = TrailingDigitsSplitRegex().Match(matchSuffix.Value);
            if (matchDigits.Success)
            {
                clean = string.Concat(clean.AsSpan(0, matchSuffix.Index), matchDigits.Groups[1].Value);
            }
            else
            {
                clean = clean[..matchSuffix.Index];
            }
        }

        if (GetWholeCodeKey(clean) is { } wholeCode) return wholeCode;

        // 2. Strip leading distributor prefixes (e.g. "h_068", "h_237", "9", "4", "118", "104", "PB", "RS", "TK")
        var stripped = LeadingDistributorPrefixRegex().Replace(clean, "");
        if (stripped.Length >= 2 && stripped.Any(char.IsLetter))
        {
            clean = stripped;
        }

        // 3. Case A: Contains hyphen or underscore (e.g. "OFJE-600", "TKMIH-007", "ATKD-318", "SGLA-001", "AGMX-042")
        if (clean.Contains('-') || clean.Contains('_'))
        {
            var parts = clean.Split(new[] { '-', '_' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2)
            {
                var prefix = parts[0];
                var rest = string.Join('-', parts[1..]);

                // If prefix still starts with distributor prefix like TK/PB/RS (e.g. "TKMIH" -> "MIH", "TKWANZ" -> "WANZ")
                var strippedPrefix = LeadingDistributorPrefixRegex().Replace(prefix, "");
                if (strippedPrefix.Length >= 2 && strippedPrefix.Any(char.IsLetter))
                {
                    prefix = strippedPrefix;
                }

                // Normalize known DMM streaming prefixes that drop the trailing 'D'
                prefix = NormalizeDmmPrefix(prefix);

                // Clean the number part (strip redundant leading zeroes)
                var matchNum = Regex.Match(rest, @"\d+");
                if (matchNum.Success)
                {
                    var numClean = matchNum.Value.TrimStart('0');
                    if (numClean.Length == 0) numClean = "0";
                    return $"{prefix}-{numClean}";
                }

                return $"{prefix}-{rest}";
            }
        }

        // 4. Case B: Alphanumeric maker prefix like T28, T38, H46 (e.g. "T28585" -> "T28-585")
        var matchT = AlphanumericMakerCodeRegex().Match(clean);
        if (matchT.Success)
        {
            var prefix = matchT.Groups[1].Value;
            var num = matchT.Groups[2].Value.TrimStart('0');
            if (num.Length == 0) num = "0";
            return $"{prefix}-{num}";
        }

        // 5. Case C: Unhyphenated pattern (e.g. "OFJE600", "ATK318", "REBD173", "FSMD041", "DSTH7014")
        var match = UnhyphenatedCodeRegex().Match(clean);
        if (match.Success)
        {
            var prefix = NormalizeDmmPrefix(match.Groups[1].Value);
            var num = match.Groups[2].Value.TrimStart('0');
            if (num.Length == 0) num = "0";

            return $"{prefix}-{num}";
        }

        return Normalize(clean);
    }

    /// <summary>The key of an uncensored code whose studio, date and number all count: cutting any of them off gives
    /// different movies the same key. What follows the number ("-1080P", "-CD1", "-2") is no part of it. Null for every
    /// other code.</summary>
    /// <param name="code">Upper case, without a retailer's suffix.</param>
    private static string? GetWholeCodeKey(string code)
    {
        var studio = UncensoredStudioCodeRegex().Match(code);
        if (studio is { Success: true, Index: 0 })
        {
            // "HEYDOUGA-4017-PPV123" is also written "HEYDOUGA-4017-123".
            return HeydougaPpvRegex().Replace(studio.Value.Replace('_', '-'), "$1");
        }

        // Without a studio's name the separator is all that tells two studios apart: Caribbeancom writes "010120-001",
        // 1pondo "010120_001".
        if (BareDateCodeRegex().Match(code) is { Success: true } bare) return bare.Groups[1].Value;

        if (StudioCodeRegex().Match(code) is { Success: true } other) return other.Value.Replace('_', '-');

        var numbered = NumberedStudioCodeRegex().Match(code);
        return numbered.Success ? $"{numbered.Groups[1].Value}-{numbered.Groups[2].Value}{numbered.Groups[3].Value}" : null;
    }

    [GeneratedRegex(@"^(HEYDOUGA-[0-9]{4}-)PPV-?")]
    private static partial Regex HeydougaPpvRegex();

    /// <summary>Only what can't be a studio's name may follow, see <see cref="StudioCodeRegex"/>.</summary>
    [GeneratedRegex(@"^([0-9]{6}[-_][0-9]{2,3})(?:[-_](?:[0-9]{1,4}P?|[FU]HD|(?:CD|PART)[0-9]{1,2}))*$")]
    private static partial Regex BareDateCodeRegex();

    /// <summary>Codes <see cref="UncensoredStudioCodeRegex"/> doesn't list: other names and forms of its studios
    /// ("CARIBBEANCOMPR-010120_001", "10MUSUME-010120_01"), the studio behind the number ("010120-001-CARIB"),
    /// "MESUBUTA-200101_123_01" and "TH101-000-123456". Any other name in front is left alone: "OFJE-010120-01" is a padded
    /// number with a disc.</summary>
    [GeneratedRegex(@"^(?:(?:CARIBBEANCOMPR|CARIB(?:BEAN(?:COM)?)?[-_]PR|1PON|10MU(?:SUME)?)[-_][0-9]{6}[-_][0-9]{2,3}|[0-9]{6}[-_][0-9]{2,3}[-_][A-Z0-9]*[A-Z][A-Z0-9]*|MESUBUTA[-_][0-9]{6}[-_][0-9]{3,4}(?:[-_][0-9]{2})?|TH101[-_][0-9]{3}[-_][0-9]{6})(?![A-Z0-9])")]
    private static partial Regex StudioCodeRegex();

    /// <summary>A date and a name ("1000GIRI-130101-ABC"). The name can look like a retailer's suffix, so this is checked
    /// before one is stripped.</summary>
    [GeneratedRegex(@"^1000GIRI[-_][0-9]{6}[-_][A-Z0-9]")]
    private static partial Regex NamedDateCodeRegex();

    /// <summary>Studios named by a letter and digits, which would pass for a distributor's prefix, with series they share:
    /// "H4610-ORI1234" and "H0930-ORI1234" are two movies.</summary>
    [GeneratedRegex(@"^(H4610|H0930|C0930)[-_]?([A-Z]+)[-_]?([0-9]+)(?![A-Z0-9])")]
    private static partial Regex NumberedStudioCodeRegex();

    [GeneratedRegex(@"^(?:(?:[A-Z]_)?[A-Z0-9]{0,12}[A-Z][-_]?[0-9]{2,}(?:[-_]?[A-Z0-9]{1,4}){0,2}|FC2[-_]?PPV[-_]?[0-9]+|(?=[0-9]*[A-Z])[A-Z0-9]{1,12}[0-9][-_][0-9]{2,}(?:[-_]?[A-Z0-9]{1,4}){0,2})$")]
    private static partial Regex WholeCodeRegex();

    [GeneratedRegex(@"^(?:[A-Z]_)?[A-Z0-9]{0,12}[A-Z][-_]?[0-9]$")]
    private static partial Regex OneDigitCodeRegex();

    /// <summary>Whether <paramref name="text"/> is a code but for its number having one digit ("SIVR-5"), which
    /// <see cref="LooksLikeCode"/> takes for the start of a longer one.</summary>
    public static bool IsOneDigitCode(string? text) => text is not null && OneDigitCodeRegex().IsMatch(text.Trim().ToUpperInvariant());

    /// <summary>Whether <paramref name="text"/> has the shape of one complete code, in any form
    /// <see cref="GetCanonicalKey"/> knows: letters and at least two digits, with a retailer's prefix or suffix, or a
    /// studio's date or number. A name can end in a digit ("KIN8-1234") when a separator follows. False for text with a space in it, a word, and the start of a code ("SIVR-5").</summary>
    public static bool LooksLikeCode(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        var clean = text.Trim().ToUpperInvariant();
        return !clean.Any(char.IsWhiteSpace)
            && (WholeCodeRegex().IsMatch(clean) || NamedDateCodeRegex().IsMatch(clean) || GetWholeCodeKey(clean) is not null);
    }

    /// <summary>Letters and a number, and nothing else. A single letter isn't enough: "n1234" is a whole code.</summary>
    [GeneratedRegex(@"^([A-Z]{2,})(-?)([0-9]+)$")]
    private static partial Regex PlainCodeRegex();

    /// <summary>A number in front, or a letter and a number ("118ABW-001", "h_068OFJE-600"), as in DMM's content ids.</summary>
    [GeneratedRegex(@"^((?:[0-9]+|[A-Z]_[0-9]+)[A-Z]{2,})[-_]?([0-9]+)$")]
    private static partial Regex ContentIdCodeRegex();

    /// <summary>Whether a new movie's code is stored as it was given, in its own letter case: the codes with a date or a
    /// studio's name, where the separators and the number's length count (see <see cref="GetWholeCodeKey"/>).</summary>
    public static bool KeepsItsShape(string code)
    {
        var clean = code.Trim().ToUpperInvariant();
        return IsUncensoredStudioCode(clean) || NamedDateCodeRegex().IsMatch(clean) || GetWholeCodeKey(clean) is not null;
    }

    /// <summary>The form a new movie's code is stored in when the r18.dev dump doesn't know it
    /// (<see cref="R18Dev.IR18DevDumpStore.FindCodeAsync"/>). Plain letters and a number: upper case with one hyphen, and a
    /// number that came without one loses its zero-padding down to three digits ("hrbp00511" is "HRBP-511"). A code that
    /// <see cref="KeepsItsShape"/> is only trimmed. Any other text is trimmed and upper case, with its separators, suffix and
    /// distributor's prefix.</summary>
    public static string ToStandardForm(string code)
    {
        var trimmed = code.Trim();
        if (KeepsItsShape(trimmed)) return trimmed;

        var upper = trimmed.ToUpperInvariant();
        if (PlainCodeRegex().Match(upper) is not { Success: true } plain) return upper;

        var digits = plain.Groups[3].Value;
        if (plain.Groups[2].Length == 0) digits = digits.TrimStart('0').PadLeft(Math.Min(digits.Length, 3), '0');
        return $"{plain.Groups[1].Value}-{digits}";
    }

    /// <summary>The <see cref="Normalize">normalized</see> forms <paramref name="code"/> can have in the r18.dev dump: its own,
    /// and for plain letters and a number also those with other zero-padding.</summary>
    internal static IReadOnlyCollection<string> GetPaddingVariants(string code)
    {
        var variants = new HashSet<string>(StringComparer.Ordinal) { Normalize(code) };
        if (PlainCodeRegex().Match(code.Trim().ToUpperInvariant()) is { Success: true } plain)
        {
            variants.UnionWith(PadTo(plain.Groups[3].Value, 1, 2, 3, 4, 5, 6).Select(digits => plain.Groups[1].Value + digits));
        }
        return variants;
    }

    /// <summary>The DMM content ids <paramref name="code"/> can stand for when it has a distributor's prefix: "118ABW-001" is
    /// "118abw00001" (or "118abw001" on disc). Empty for a code without one.</summary>
    internal static IReadOnlyCollection<string> GetContentIds(string code) =>
        ContentIdCodeRegex().Match(code.Trim().ToUpperInvariant()) is { Success: true } prefixed
            ? [.. PadTo(prefixed.Groups[2].Value, 1, 3, 5).Append(prefixed.Groups[2].Value).Distinct().Select(digits => (prefixed.Groups[1].Value + digits).ToLowerInvariant())]
            : [];

    private static IEnumerable<string> PadTo(string digits, params int[] lengths) =>
        lengths.Select(length => digits.TrimStart('0').PadLeft(length, '0'));

    private static string NormalizeDmmPrefix(string prefix) => prefix switch
    {
        "ATI" => "ATID",
        "DAS" => "DASD",
        "DAZ" => "DAZD",
        "ATK" => "ATKD",
        "IPT" => "IPTD",
        "MB" => "MBD",
        "SHK" => "SHKD",
        "STA" => "STAR",
        "FSM" => "FSMD",
        _ => prefix
    };

    /// <summary>
    /// Evaluates how canonical/clean an r18.dev entry is (higher is better).
    /// Used to pick the cleanest DVD ID (e.g. "MIH-007" over "TKMIH-007", "OFJE-600" over "9OFJE-600", "OFJE-600DOD", or "4OFJE600") when deduplicating.
    /// </summary>
    public static int ScoreDvdIdForCanonical(string dvdId, bool hasPoster = false, bool hasTitle = false)
    {
        if (string.IsNullOrWhiteSpace(dvdId)) return 0;
        var clean = dvdId.Trim();
        var score = 0;

        // 1. Heavily penalize distributor delivery/retailer suffixes (DOD, BOD, VOD, SO, DL, EC, TK, etc.)
        if (TrailingDistributorSuffixRegex().IsMatch(clean))
        {
            score -= 2000;
        }

        // 2. Penalize entries starting with distributor prefixes or numbers
        var startsWithDistributor = char.IsDigit(clean[0])
            || clean.StartsWith("h_", StringComparison.OrdinalIgnoreCase)
            || (clean.StartsWith("h", StringComparison.OrdinalIgnoreCase) && clean.Length > 1 && char.IsDigit(clean[1]))
            || clean.StartsWith("t28", StringComparison.OrdinalIgnoreCase)
            || clean.StartsWith("t38", StringComparison.OrdinalIgnoreCase)
            || clean.StartsWith("tk", StringComparison.OrdinalIgnoreCase)
            || clean.StartsWith("pb", StringComparison.OrdinalIgnoreCase)
            || clean.StartsWith("rs", StringComparison.OrdinalIgnoreCase);

        if (!startsWithDistributor)
        {
            score += 1000;
        }
        else
        {
            score -= 500;
        }

        // 3. Strongly prefer standard hyphenated codes (e.g. OFJE-600 over OFJE600)
        if (clean.Contains('-')) score += 500;

        // 4. Penalize excessive zero-padding (e.g. prefer ARMD-710 over ARMD-000710)
        if (Regex.IsMatch(clean, @"-0{3,}\d+"))
        {
            score -= 100;
        }

        // 5. Prefer entries with poster image & title
        if (hasPoster) score += 100;
        if (hasTitle) score += 50;

        // 6. Prefer shorter codes
        score -= clean.Length;

        return score;
    }

    /// <summary>
    /// Checks whether a release code is a distributor/retailer re-release, On-Demand print (BOD/DOD),
    /// or digital web channel SKU (e.g. starts with "9", "4", "118", "104", "TK", "h_", "PB", "RS" or ends with "DOD", "BOD", etc.).
    /// </summary>
    public static bool IsDistributorRelease(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return false;
        var clean = code.Trim().ToUpperInvariant();

        if (TrailingDistributorSuffixRegex().IsMatch(clean)) return true;

        if (char.IsDigit(clean[0])) return true;

        if (clean.StartsWith("H_", StringComparison.OrdinalIgnoreCase) ||
            (clean.StartsWith("H", StringComparison.OrdinalIgnoreCase) && clean.Length > 1 && char.IsDigit(clean[1])))
        {
            return true;
        }

        if (clean.StartsWith("TK", StringComparison.OrdinalIgnoreCase) ||
            clean.StartsWith("PB", StringComparison.OrdinalIgnoreCase) ||
            clean.StartsWith("RS", StringComparison.OrdinalIgnoreCase) ||
            clean.StartsWith("KS", StringComparison.OrdinalIgnoreCase))
        {
            var matchLetters = LeadingLettersRegex().Match(clean);
            if (matchLetters.Success && matchLetters.Value.Length >= 4)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>A release date or a download site's name in front of the code ("2024-01-05 ABCD-123",
    /// "hhd800.com@ABCD-123") isn't taken for one. The endings listed are never a video file's extension.</summary>
    [GeneratedRegex(@"\b(?!(?:19|20)\d{2}-\d{2}-\d{2}\b)(?<!\b(?:19|20)\d{2}-(?=\d{2}-\d{2}\b))(?:FC2[-_]?PPV[-_]?\d+|\d{6}[-_]\d{3}|[A-Za-z0-9]{2,10}[-_]\d{2,6}|[A-Za-z]{2,10}\d{2,6})\b(?!\.(?:com|net|org|me|la|cc|xyz|tv|info|club|top|vip)\b)", RegexOptions.IgnoreCase)]
    private static partial Regex MovieCodeExtractionRegex();

    /// <summary>A resolution or codec that has the shape of a code: "FHD-1080", "HEVC265", and both in one ("x264-1080").
    /// Only these numbers: "HD-123" is a code.</summary>
    [GeneratedRegex(@"^(?:FHD|HD|UHD|SD|HEVC|AVC|H|X)(?:[-_]?(?:264|265|480|540|720|1080|1440|2160)(?![0-9])){1,2}$", RegexOptions.IgnoreCase)]
    private static partial Regex QualityLabelRegex();

    /// <summary>Uncensored studios whose release codes are date-based ("carib-010120-001", "1pondo-010120_001"),
    /// have two numbers ("heydouga-4017-123") or carry a hyphenated studio name ("tokyo-hot-n1234"). The generic
    /// pattern would cut these short ("carib-010120"), so they are tried first.</summary>
    [GeneratedRegex(@"(?<![A-Za-z0-9])(?:(?:carib(?:bean(?:com)?)?|caribpr|1pondo|paco(?:pacomama)?|pacopacomama|10musume|10mu|muramura|mura)[-_]\d{6}[-_]\d{3}|(?:10musume|10mu)-\d{6}-\d{2}|heydouga[-_]\d{4}[-_](?:ppv[-_]?)?\d{2,5}|tokyo[-_]?hot[-_][a-z]{0,3}\d{3,5})(?![A-Za-z0-9])", RegexOptions.IgnoreCase)]
    private static partial Regex UncensoredStudioCodeRegex();

    /// <summary>True when the whole code is a date-coded uncensored studio code ("carib-010120-001", "tokyo-hot-n1234"):
    /// the one case the code alone says a release is uncensored. Anything else, including every normal JAV code, is false.</summary>
    public static bool IsUncensoredStudioCode(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return false;
        var trimmed = code.Trim();
        var match = UncensoredStudioCodeRegex().Match(trimmed);
        return match.Success && match.Length == trimmed.Length;
    }

    /// <summary>
    /// Extracts a likely JAV release code embedded within a directory name or file name (e.g. "SSNI-081 [1080p]" -> "SSNI-081").
    /// Date-coded uncensored studio codes are recognised first so their trailing sequence number is kept. A quality label
    /// ("FHD-1080") isn't taken for a code.
    /// </summary>
    public static string? ExtractMovieCode(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var studio = UncensoredStudioCodeRegex().Match(text);
        if (studio.Success) return studio.Value;
        return MovieCodeExtractionRegex().Matches(text).Select(match => match.Value).FirstOrDefault(code => !QualityLabelRegex().IsMatch(code));
    }

    /// <summary>The code in the name of a folder in the library: as <see cref="ExtractMovieCode"/>, but when the name has
    /// nothing else, what looks like a quality label is the code. Otherwise a movie whose code reads like one ("HD-720")
    /// would lose its folder "HD-720 [Studio] - Title".</summary>
    public static string? ExtractFolderCode(string? folderName) =>
        ExtractMovieCode(folderName) ?? (MovieCodeExtractionRegex().Match(folderName ?? "") is { Success: true } label ? label.Value : null);

    /// <summary>The quality labels <see cref="ExtractFolderCode"/> passed over to get to the code in a folder's name: "HD-720"
    /// in "HD-720 [Studio] - ABCD-123". Each can still be the code of a movie. Empty when the label itself was taken.</summary>
    public static IReadOnlyList<string> GetSkippedLabels(string folderName) =>
        ExtractMovieCode(folderName) is not { } code || IsUncensoredStudioCode(code)
            ? []
            : [.. MovieCodeExtractionRegex().Matches(folderName).Select(match => match.Value).TakeWhile(value => QualityLabelRegex().IsMatch(value))];
}

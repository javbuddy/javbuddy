using Javbuddy.Models;
using Javbuddy.Services.Backups;
using Javbuddy.Services.Images;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Mcp;
using Javbuddy.Services.Nfo;
using Javbuddy.Services.Prowlarr;
using Javbuddy.Services.Scenes;
using Javbuddy.Services.Tasks;

namespace Javbuddy.Startup;

/// <summary>Startup warnings about configuration: a typed setting (switch, number, choice) whose value doesn't parse,
/// so its saved value or default applies instead (one warning per key, naming the environment variable and what it
/// accepts), one that is lowered to its maximum, a <c>PathMapping__*</c> without both its required prefixes, deprecated
/// names still in use (one warning naming each old name and its replacement), a short
/// <c>Api__Key</c> or <c>Mcp__Key</c>, and an <c>Mcp__Key</c> equal to <c>Api__Key</c>.</summary>
public static class ConfigurationDiagnostics
{
    /// <summary>A typed setting: its key, what it accepts (for the warning), and whether the value present is one
    /// its reader takes. Each check calls the reader the app itself uses, so the two can't disagree. A
    /// number above <paramref name="Maximum"/> is used as the maximum by its reader, which gets its own warning.</summary>
    public sealed record TypedSetting(string Key, string Accepted, Func<IConfiguration, bool> IsValid, double? Maximum = null);

    private const string PositiveNumber = "a number above 0, with a '.' as the decimal point (e.g. 1.5)";
    private static readonly double MaxIntervalHours = EnvConfig.MaxInterval.TotalHours;
    private static readonly string IntervalHours =
        FormattableString.Invariant($"a number of hours above 0 and up to {MaxIntervalHours}, with a '.' as the decimal point (e.g. 1.5)");
    private const string PositiveWholeNumber = "a whole number above 0";

    public static readonly IReadOnlyList<TypedSetting> TypedSettings =
    [
        Bool("AutomaticSorting:DeleteAfterSorting"),
        Bool("AutomaticSorting:OnlyMissingMovies"),
        Bool("AutomaticSorting:PrepareFinished"),
        Bool("AutomaticSorting:SortWhenReady"),
        Bool("Backup:Enabled"),
        Bool("ForwardedHeaders:Enabled"),
        Bool("DeoVr:Enabled"),
        Bool("Jellyfin:Enabled"),
        Bool("Mcp:Enabled"),
        Bool("Mcp:AllowDestructive"),
        Bool("Mcp:AllowWatchHistory"),
        Bool("MinnanoAv:UseChallengeSolver"),
        Bool("NewMovieArtwork:GenerateExtraFanart"),
        Bool("NewMovieArtwork:GeneratePosterAndFanart"),
        Bool("Prowlarr:SearchWantedMovies"),
        Bool("R18Dev:Enabled"),
        Bool("Trickplay:GenerateForNewFiles"),
        Bool("Trickplay:KeyframeOnly"),
        Bool("WatchHistory:Enabled"),
        new("Backup:FrequencyDays", $"a whole number of days from 1 to {BackupSettings.MaxDays}",
            c => BackupEnvConfig.GetDays(c, nameof(BackupSettings.FrequencyDays)) is not null, BackupSettings.MaxDays),
        new("Backup:RetentionDays", $"a whole number of days from 1 to {BackupSettings.MaxDays}",
            c => BackupEnvConfig.GetDays(c, nameof(BackupSettings.RetentionDays)) is not null, BackupSettings.MaxDays),
        new(NfoEnvConfig.AutoResolveDriftKey, string.Join(", ", Enum.GetNames<NfoAutoResolveMode>()),
            c => NfoEnvConfig.GetAutoResolveDrift(c) is not null),
        new("ImageCache:Mode", string.Join(", ", Enum.GetNames<ImageCacheMode>()),
            c => EnvConfig.GetEnum<ImageCacheMode>(c, "ImageCache:Mode") is not null),
        new("ImageCache:TtlHours", IntervalHours, c => ImageCacheSettings.GetTtl(c) is not null, MaxIntervalHours),
        new("ImageCache:MaxSizeMb", PositiveNumber, c => ImageCacheSettings.GetMaxSizeBytes(c) is not null),
        new("ImageCache:QualityFull", "a whole number from 1 to 100", c => LocalImageCacheEnvConfig.GetQuality(c, "QualityFull") is not null),
        new("ImageCache:QualityThumb", "a whole number from 1 to 100", c => LocalImageCacheEnvConfig.GetQuality(c, "QualityThumb") is not null),
        new("ImageUpload:MaxSizeMb", PositiveWholeNumber, c => EnvConfig.GetInt(c, "ImageUpload:MaxSizeMb", minimum: 1) is not null),
        new("ImageUpload:MaxBatchFiles", PositiveWholeNumber, c => EnvConfig.GetInt(c, "ImageUpload:MaxBatchFiles", minimum: 1) is not null),
        new("Jellyfin:LinkSyncIntervalHours", IntervalHours, c => JellyfinLinkSyncTask.GetConfiguredInterval(c) is not null, MaxIntervalHours),
        new("ApexPlayback:LeadInSeconds", "a number of seconds the apex window allows, with a '.' as the decimal point",
            c => ApexPlaybackEnvConfig.GetSeconds(c, nameof(ApexPlaybackSettings.LeadInSeconds)) is not null),
        new("ApexPlayback:TailSeconds", "a number of seconds the apex window allows, with a '.' as the decimal point",
            c => ApexPlaybackEnvConfig.GetSeconds(c, nameof(ApexPlaybackSettings.TailSeconds)) is not null),
        new("ChallengeSolver:MaxTimeoutMs", PositiveWholeNumber + " of milliseconds", c => EnvConfig.GetInt(c, "ChallengeSolver:MaxTimeoutMs", minimum: 1) is not null),
        new("FlareSolverr:MaxTimeoutMs", PositiveWholeNumber + " of milliseconds", c => EnvConfig.GetInt(c, "FlareSolverr:MaxTimeoutMs", minimum: 1) is not null),
        new("Prowlarr:SearchAgain", string.Join(", ", Enum.GetNames<WantedSearchAgain>()), c => EnvConfig.GetEnum<WantedSearchAgain>(c, "Prowlarr:SearchAgain") is not null),
        .. ProwlarrEnvConfig.NumberRanges.Select(n =>
            new TypedSetting(n.Key, $"a whole number from {n.Minimum} to {n.Maximum}", c => EnvConfig.GetInt(c, n.Key, n.Minimum, n.Maximum) is not null)),
    ];

    private static TypedSetting Bool(string key) =>
        new(key, EnvConfig.AcceptedBools, c => EnvConfig.GetBool(c, key) is not null);

    /// <summary>One message per typed setting that is set but unusable, or above its maximum.</summary>
    public static IReadOnlyList<string> FindProblems(IConfiguration configuration) =>
        TypedSettings
            .Where(s => EnvConfig.IsPresent(configuration, s.Key))
            .Select(s =>
                !s.IsValid(configuration) ? $"Ignoring {EnvVarName(s.Key)}=\"{configuration[s.Key]}\": expected {s.Accepted}. The saved setting or the default applies instead."
                : EnvConfig.GetDouble(configuration, s.Key) > s.Maximum ? FormattableString.Invariant($"{EnvVarName(s.Key)}=\"{configuration[s.Key]}\" is above the maximum, so {s.Maximum} is used instead.")
                : null)
            .OfType<string>()
            .ToList();

    /// <summary>A message when a <c>PathMapping:*</c> value is set without both required prefixes, naming the missing ones:
    /// the mapping only counts as a whole, so what is set has no effect.</summary>
    public static IReadOnlyList<string> FindPathMappingProblems(IConfiguration configuration)
    {
        string[] required = ["PathMapping:QBittorrentPrefix", "PathMapping:JavinizerPrefix"];
        var set = required.Append("PathMapping:AppPrefix").Where(k => EnvConfig.IsPresent(configuration, k)).Select(EnvVarName).ToList();
        var missing = required.Where(k => !EnvConfig.IsPresent(configuration, k)).Select(EnvVarName).ToList();
        return set.Count == 0 || missing.Count == 0
            ? []
            : [$"Ignoring {string.Join(" and ", set)}: a path mapping also needs {string.Join(" and ", missing)}. The mappings saved in Settings apply instead."];
    }

    /// <summary>Old name → new name of each deprecated key set, e.g. "FlareSolverr__BaseUrl → ChallengeSolver__BaseUrl".</summary>
    public static IReadOnlyList<string> FindDeprecatedNames(IConfiguration configuration) =>
        JavinizerEnvConfig.Fields.DeprecatedKeysInUse(configuration)
            .Concat(ChallengeSolverEnvConfig.Fields.DeprecatedKeysInUse(configuration))
            .Select(k => $"{EnvVarName(k.Deprecated)} → {EnvVarName(k.Replacement)}")
            .ToList();

    public static void LogProblems(IConfiguration configuration, ILogger logger)
    {
        foreach (var problem in FindProblems(configuration).Concat(FindPathMappingProblems(configuration)).Concat(McpEnvConfig.FindKeyProblems(configuration)))
        {
            logger.LogWarning("Configuration: {Problem}", problem);
        }

        if (FindDeprecatedNames(configuration) is { Count: > 0 } renamed)
        {
            logger.LogWarning(
                "Configuration: deprecated setting names in use: {Renames}. They still work for now (the new name wins when both are set), but will be removed in a future release; rename them.",
                string.Join(", ", renamed));
        }
    }

    /// <summary>The environment variable form of a configuration key ("ImageCache:Mode" → "ImageCache__Mode").</summary>
    public static string EnvVarName(string key) => key.Replace(":", "__", StringComparison.Ordinal);
}

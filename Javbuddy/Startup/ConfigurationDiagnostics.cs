using Javbuddy.Models;
using Javbuddy.Services.Backups;
using Javbuddy.Services.Images;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Scenes;

namespace Javbuddy.Startup;

/// <summary>Startup warnings for configuration that would otherwise be ignored without a trace: a typed setting
/// (switch, number, choice) whose value doesn't parse, so its saved value or default applies instead. Logged once
/// per key at startup, naming the environment variable and what it accepts.</summary>
public static class ConfigurationDiagnostics
{
    /// <summary>A typed setting: its key, what it accepts (for the warning), and whether the value present is one
    /// its reader takes. Each check calls the reader the app itself uses, so the two can't disagree.</summary>
    public sealed record TypedSetting(string Key, string Accepted, Func<IConfiguration, bool> IsValid);

    private const string PositiveNumber = "a number above 0, with a '.' as the decimal point (e.g. 1.5)";
    private const string PositiveWholeNumber = "a whole number above 0";

    public static readonly IReadOnlyList<TypedSetting> TypedSettings =
    [
        Bool("Backup:Enabled"),
        Bool("DeoVr:Enabled"),
        Bool("Jellyfin:Enabled"),
        Bool("Mcp:Enabled"),
        Bool("Mcp:AllowDestructive"),
        Bool("MinnanoAv:UseChallengeSolver"),
        Bool("NewMovieArtwork:GenerateExtraFanart"),
        Bool("NewMovieArtwork:GeneratePosterAndFanart"),
        Bool("R18Dev:Enabled"),
        Bool("Trickplay:GenerateForNewFiles"),
        Bool("Trickplay:KeyframeOnly"),
        new("Backup:FrequencyDays", $"a whole number of days from 1 to {BackupSettings.MaxDays}",
            c => BackupEnvConfig.GetDays(c, nameof(BackupSettings.FrequencyDays)) is not null),
        new("Backup:RetentionDays", $"a whole number of days from 1 to {BackupSettings.MaxDays}",
            c => BackupEnvConfig.GetDays(c, nameof(BackupSettings.RetentionDays)) is not null),
        new("ImageCache:Mode", string.Join(", ", Enum.GetNames<ImageCacheMode>()),
            c => EnvConfig.GetEnum<ImageCacheMode>(c, "ImageCache:Mode") is not null),
        new("ImageCache:TtlHours", PositiveNumber, c => ImageCacheSettings.GetTtl(c) is not null),
        new("ImageCache:MaxSizeMb", PositiveNumber, c => ImageCacheSettings.GetMaxSizeBytes(c) is not null),
        new("ImageCache:QualityFull", "a whole number from 1 to 100", c => EnvConfig.GetInt(c, "ImageCache:QualityFull") is not null),
        new("ImageCache:QualityThumb", "a whole number from 1 to 100", c => EnvConfig.GetInt(c, "ImageCache:QualityThumb") is not null),
        new("ImageUpload:MaxSizeMb", PositiveWholeNumber, c => EnvConfig.GetInt(c, "ImageUpload:MaxSizeMb", minimum: 1) is not null),
        new("ImageUpload:MaxBatchFiles", PositiveWholeNumber, c => EnvConfig.GetInt(c, "ImageUpload:MaxBatchFiles", minimum: 1) is not null),
        new("Jellyfin:LinkSyncIntervalHours", PositiveNumber, c => EnvConfig.GetDouble(c, "Jellyfin:LinkSyncIntervalHours", positive: true) is not null),
        new("QBittorrent:SyncIntervalSeconds", PositiveNumber, c => EnvConfig.GetDouble(c, "QBittorrent:SyncIntervalSeconds", positive: true) is not null),
        new("ApexPlayback:LeadInSeconds", "a number of seconds the apex window allows, with a '.' as the decimal point",
            c => ApexPlaybackEnvConfig.GetSeconds(c, nameof(ApexPlaybackSettings.LeadInSeconds)) is not null),
        new("ApexPlayback:TailSeconds", "a number of seconds the apex window allows, with a '.' as the decimal point",
            c => ApexPlaybackEnvConfig.GetSeconds(c, nameof(ApexPlaybackSettings.TailSeconds)) is not null),
        new("FlareSolverr:MaxTimeoutMs", PositiveWholeNumber + " of milliseconds", c => FlareSolverrEnvConfig.GetMaxTimeoutMs(c) is not null),
    ];

    private static TypedSetting Bool(string key) =>
        new(key, EnvConfig.AcceptedBools, c => EnvConfig.GetBool(c, key) is not null);

    /// <summary>One message per typed setting that is set but unusable.</summary>
    public static IReadOnlyList<string> FindProblems(IConfiguration configuration) =>
        TypedSettings
            .Where(s => EnvConfig.IsPresent(configuration, s.Key) && !s.IsValid(configuration))
            .Select(s => $"Ignoring {EnvVarName(s.Key)}=\"{configuration[s.Key]}\": expected {s.Accepted}. The saved setting or the default applies instead.")
            .ToList();

    public static void LogProblems(IConfiguration configuration, ILogger logger)
    {
        foreach (var problem in FindProblems(configuration))
        {
            logger.LogWarning("Configuration: {Problem}", problem);
        }
    }

    /// <summary>The environment variable form of a configuration key ("ImageCache:Mode" → "ImageCache__Mode").</summary>
    public static string EnvVarName(string key) => key.Replace(":", "__", StringComparison.Ordinal);
}

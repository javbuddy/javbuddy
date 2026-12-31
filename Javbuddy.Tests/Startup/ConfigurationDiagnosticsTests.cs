using Javbuddy.Models;
using Javbuddy.Startup;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.Configuration;

namespace Javbuddy.Tests.Startup;

public class ConfigurationDiagnosticsTests
{
    [Fact]
    public void AMalformedValue_GetsOneWarningNamingTheVariableAndWhatItAccepts()
    {
        var problems = ConfigurationDiagnostics.FindProblems(TestConfig.Of(
            ("DeoVr:Enabled", "enabled"),
            ("ImageCache:Mode", "localmovie"),
            ("ImageCache:TtlHours", "1,5")));

        Assert.Equal(3, problems.Count);
        Assert.Contains(problems, p => p.Contains("DeoVr__Enabled=\"enabled\"", StringComparison.Ordinal) && p.Contains("yes/no", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("ImageCache__Mode=\"localmovie\"", StringComparison.Ordinal)
            && p.Contains("Disabled, Thumbnails, LocalMovies, AllMovies", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("ImageCache__TtlHours", StringComparison.Ordinal) && p.Contains("decimal point", StringComparison.Ordinal));
    }

    [Fact]
    public void WellFormedUnsetAndBlankValues_GetNoWarning()
    {
        var problems = ConfigurationDiagnostics.FindProblems(TestConfig.Of(
            ("DeoVr:Enabled", "on"),
            ("Backup:Enabled", "0"),
            ("Backup:RetentionDays", "30"),
            ("ImageCache:Mode", "allmovies"),
            ("ImageCache:TtlHours", "1.5"),
            ("ImageCache:MaxSizeMb", ""),
            // Removed setting (#297): a leftover value is ignored, whatever it holds.
            ("QBittorrent:SyncIntervalSeconds", "often")));

        Assert.Empty(problems);
    }

    [Theory]
    [InlineData("Backup:RetentionDays", "0")]
    [InlineData("ImageUpload:MaxBatchFiles", "-3")]
    [InlineData("ImageCache:QualityFull", "high")]
    [InlineData("ImageCache:QualityFull", "101")]
    [InlineData("ImageCache:QualityThumb", "0")]
    [InlineData("Jellyfin:LinkSyncIntervalHours", "six")]
    [InlineData("ApexPlayback:LeadInSeconds", "abc")]
    [InlineData("Prowlarr:SearchWantedMovies", "maybe")]
    [InlineData("Prowlarr:SearchAgain", "yearly")]
    [InlineData("Prowlarr:SearchIntervalHours", "169")]
    public void AValueItsReaderRejects_IsReported(string key, string value) =>
        Assert.Single(ConfigurationDiagnostics.FindProblems(TestConfig.Of((key, value))));

    [Theory]
    [InlineData("QBittorrentPrefix", "PathMapping__JavinizerPrefix")]
    [InlineData("JavinizerPrefix", "PathMapping__QBittorrentPrefix")]
    [InlineData("AppPrefix", "PathMapping__QBittorrentPrefix and PathMapping__JavinizerPrefix")]
    public void AHalfSetPathMapping_GetsOneWarningNamingWhatIsMissing(string set, string missing)
    {
        var logger = new ListLogger<ConfigurationDiagnosticsTests>();

        ConfigurationDiagnostics.LogProblems(TestConfig.Of(($"PathMapping:{set}", "/downloads")), logger);

        var warning = Assert.Single(logger.Entries).Message;
        Assert.Contains($"Ignoring PathMapping__{set}: a path mapping also needs {missing}.", warning, StringComparison.Ordinal);
    }

    [Fact]
    public void APathMappingWithBothRequiredPrefixes_OrNone_GetsNoWarning()
    {
        Assert.Empty(ConfigurationDiagnostics.FindPathMappingProblems(TestConfig.Empty));
        Assert.Empty(ConfigurationDiagnostics.FindPathMappingProblems(TestConfig.Of(
            ("PathMapping:QBittorrentPrefix", "/downloads"), ("PathMapping:JavinizerPrefix", "/data"))));
    }

    [Theory]
    [InlineData("Backup:FrequencyDays", "36501", "36500")]
    [InlineData("Backup:RetentionDays", "99999999999", "36500")]
    [InlineData("ImageCache:TtlHours", "1e300", "876000")]
    [InlineData("Jellyfin:LinkSyncIntervalHours", "999999", "876000")]
    public void AValueAboveItsMaximum_IsReportedAsLowered_NotAsIgnored(string key, string value, string maximum)
    {
        var problem = Assert.Single(ConfigurationDiagnostics.FindProblems(TestConfig.Of((key, value))));

        Assert.Equal($"{ConfigurationDiagnostics.EnvVarName(key)}=\"{value}\" is above the maximum, so {maximum} is used instead.", problem);
        Assert.Empty(ConfigurationDiagnostics.FindProblems(TestConfig.Of((key, maximum))));
    }

    [Fact]
    public void EveryTypedSetting_IsListedOnce() =>
        Assert.Equal(
            ConfigurationDiagnostics.TypedSettings.Count,
            ConfigurationDiagnostics.TypedSettings.Select(s => s.Key).Distinct(StringComparer.OrdinalIgnoreCase).Count());

    /// <summary>Every switch of <see cref="AutomaticSortSettings"/> has an environment variable, and they decide whether
    /// downloads are moved and deleted unattended, so a mistyped one must not go unnoticed (#644).</summary>
    [Fact]
    public void EveryAutomaticSortingSwitch_WarnsWhenMistyped()
    {
        var keys = typeof(AutomaticSortSettings).GetProperties()
            .Where(p => p.PropertyType == typeof(bool))
            .Select(p => $"AutomaticSorting:{p.Name}")
            .ToList();
        Assert.NotEmpty(keys);

        var problems = ConfigurationDiagnostics.FindProblems(TestConfig.Of([.. keys.Select(k => (k, "flase"))]));

        Assert.Equal(keys.Count, problems.Count);
        Assert.All(keys, key => Assert.Single(problems,
            p => p.Contains($"{ConfigurationDiagnostics.EnvVarName(key)}=\"flase\"", StringComparison.Ordinal)));
    }

    [Fact]
    public void DeprecatedNames_AreListedOldToNew()
    {
        var renamed = ConfigurationDiagnostics.FindDeprecatedNames(TestConfig.Of(
            ("Javinizer:ApiToken", "jvz_old"),
            ("FlareSolverr:BaseUrl", "http://flaresolverr:8191"),
            ("FlareSolverr:MaxTimeoutMs", "")));

        Assert.Equal(["Javinizer__ApiToken → Javinizer__ApiKey", "FlareSolverr__BaseUrl → ChallengeSolver__BaseUrl"], renamed);
    }

    [Fact]
    public void LogProblems_LogsOneDeprecationWarning_ForEveryOldNameTogether()
    {
        var logger = new ListLogger<ConfigurationDiagnosticsTests>();

        ConfigurationDiagnostics.LogProblems(TestConfig.Of(("Javinizer:ApiToken", "jvz_old"), ("FlareSolverr:BaseUrl", "http://flaresolverr:8191")), logger);

        var warning = Assert.Single(logger.Entries).Message;
        Assert.Contains("Javinizer__ApiToken → Javinizer__ApiKey", warning, StringComparison.Ordinal);
        Assert.Contains("FlareSolverr__BaseUrl → ChallengeSolver__BaseUrl", warning, StringComparison.Ordinal);
    }

    [Fact]
    public void LogProblems_IsSilent_WithTheCurrentNames()
    {
        var logger = new ListLogger<ConfigurationDiagnosticsTests>();

        ConfigurationDiagnostics.LogProblems(TestConfig.Of(("Javinizer:ApiKey", "jvz_new"), ("ChallengeSolver:BaseUrl", "http://solver:8191")), logger);

        Assert.Empty(logger.Entries);
    }

    [Fact]
    public void LogProblems_WarnsWhenTheMcpKeyIsTheApiKey()
    {
        var logger = new ListLogger<ConfigurationDiagnosticsTests>();

        ConfigurationDiagnostics.LogProblems(TestConfig.Of(("Api:Key", "shared-long-secret"), ("Mcp:Key", "shared-long-secret")), logger);

        var warning = Assert.Single(logger.Entries).Message;
        Assert.Contains("Mcp__Key is the same as Api__Key", warning, StringComparison.Ordinal);
        Assert.DoesNotContain("shared-long-secret", warning, StringComparison.Ordinal);
    }

    [Fact]
    public void LogProblems_IsSilent_WithDifferentApiAndMcpKeys()
    {
        var logger = new ListLogger<ConfigurationDiagnosticsTests>();

        ConfigurationDiagnostics.LogProblems(TestConfig.Of(("Api:Key", "a-long-api-secret"), ("Mcp:Key", "a-long-mcp-secret")), logger);

        Assert.Empty(logger.Entries);
    }
}

using Javbuddy.Startup;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Javbuddy.Tests.Startup;

public class ConfigurationDiagnosticsTests
{
    private static IConfiguration Config(params (string Key, string? Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value))).Build();

    [Fact]
    public void AMalformedValue_GetsOneWarningNamingTheVariableAndWhatItAccepts()
    {
        var problems = ConfigurationDiagnostics.FindProblems(Config(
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
        var problems = ConfigurationDiagnostics.FindProblems(Config(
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
    [InlineData("Jellyfin:LinkSyncIntervalHours", "six")]
    [InlineData("ApexPlayback:LeadInSeconds", "abc")]
    public void AValueItsReaderRejects_IsReported(string key, string value) =>
        Assert.Single(ConfigurationDiagnostics.FindProblems(Config((key, value))));

    [Fact]
    public void EveryTypedSetting_IsListedOnce() =>
        Assert.Equal(
            ConfigurationDiagnostics.TypedSettings.Count,
            ConfigurationDiagnostics.TypedSettings.Select(s => s.Key).Distinct(StringComparer.OrdinalIgnoreCase).Count());

    [Fact]
    public void DeprecatedNames_AreListedOldToNew()
    {
        var renamed = ConfigurationDiagnostics.FindDeprecatedNames(Config(
            ("Javinizer:ApiToken", "jvz_old"),
            ("FlareSolverr:BaseUrl", "http://flaresolverr:8191"),
            ("FlareSolverr:MaxTimeoutMs", "")));

        Assert.Equal(["Javinizer__ApiToken → Javinizer__ApiKey", "FlareSolverr__BaseUrl → ChallengeSolver__BaseUrl"], renamed);
    }

    [Fact]
    public void LogProblems_LogsOneDeprecationWarning_ForEveryOldNameTogether()
    {
        var logger = new ListLogger();

        ConfigurationDiagnostics.LogProblems(Config(("Javinizer:ApiToken", "jvz_old"), ("FlareSolverr:BaseUrl", "http://flaresolverr:8191")), logger);

        var warning = Assert.Single(logger.Messages);
        Assert.Contains("Javinizer__ApiToken → Javinizer__ApiKey", warning, StringComparison.Ordinal);
        Assert.Contains("FlareSolverr__BaseUrl → ChallengeSolver__BaseUrl", warning, StringComparison.Ordinal);
    }

    [Fact]
    public void LogProblems_IsSilent_WithTheCurrentNames()
    {
        var logger = new ListLogger();

        ConfigurationDiagnostics.LogProblems(Config(("Javinizer:ApiKey", "jvz_new"), ("ChallengeSolver:BaseUrl", "http://solver:8191")), logger);

        Assert.Empty(logger.Messages);
    }

    [Fact]
    public void LogProblems_WarnsWhenTheMcpKeyIsTheApiKey()
    {
        var logger = new ListLogger();

        ConfigurationDiagnostics.LogProblems(Config(("Api:Key", "shared-secret"), ("Mcp:Key", "shared-secret")), logger);

        var warning = Assert.Single(logger.Messages);
        Assert.Contains("Mcp__Key is the same as Api__Key", warning, StringComparison.Ordinal);
        Assert.DoesNotContain("shared-secret", warning, StringComparison.Ordinal);
    }

    [Fact]
    public void LogProblems_IsSilent_WithDifferentApiAndMcpKeys()
    {
        var logger = new ListLogger();

        ConfigurationDiagnostics.LogProblems(Config(("Api:Key", "api-secret"), ("Mcp:Key", "mcp-secret")), logger);

        Assert.Empty(logger.Messages);
    }

    private sealed class ListLogger : ILogger
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Messages.Add(formatter(state, exception));
    }
}

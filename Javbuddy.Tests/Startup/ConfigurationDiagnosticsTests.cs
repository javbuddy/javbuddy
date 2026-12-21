using Javbuddy.Startup;
using Microsoft.Extensions.Configuration;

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
            ("QBittorrent:SyncIntervalSeconds", " ")));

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
}

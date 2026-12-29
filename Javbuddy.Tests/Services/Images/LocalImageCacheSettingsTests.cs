using Javbuddy.Services.Images;
using Javbuddy.Tests.TestSupport;

namespace Javbuddy.Tests.Services.Images;

public class LocalImageCacheSettingsTests
{
    [Fact]
    public void FromConfiguration_Unset_UsesLocalMoviesWithoutExpiryOrSizeLimit()
    {
        var settings = ImageCacheSettings.FromConfiguration(TestConfig.Empty);

        Assert.Equal(ImageCacheMode.LocalMovies, settings.Mode);
        Assert.Null(settings.Ttl);
        Assert.Null(settings.MaxSizeBytes);
    }

    [Fact]
    public void FromConfiguration_ValidValues_ParsesModeTtlAndMaxSize()
    {
        var configuration = TestConfig.Of(
            ("ImageCache:Mode", "Thumbnails"),
            ("ImageCache:TtlHours", "12"),
            ("ImageCache:MaxSizeMb", "256"));

        var settings = ImageCacheSettings.FromConfiguration(configuration);

        Assert.Equal(ImageCacheMode.Thumbnails, settings.Mode);
        Assert.Equal(TimeSpan.FromHours(12), settings.Ttl);
        Assert.Equal(256L * 1024 * 1024, settings.MaxSizeBytes);
    }

    [Fact]
    public void FromConfiguration_InvalidOrNonPositiveLimits_DisablesLimits()
    {
        var configuration = TestConfig.Of(
            ("ImageCache:Mode", "not-a-mode"),
            ("ImageCache:TtlHours", "0"),
            ("ImageCache:MaxSizeMb", "-1"));

        var settings = ImageCacheSettings.FromConfiguration(configuration);

        Assert.Equal(ImageCacheMode.LocalMovies, settings.Mode);
        Assert.Null(settings.Ttl);
        Assert.Null(settings.MaxSizeBytes);
    }

    [Fact]
    public void FromConfiguration_MaxSizeMbOverflowsLongBytes_FallsBackToUnlimited()
    {
        var configuration = TestConfig.Of(("ImageCache:MaxSizeMb", "9999999999999999"));

        var settings = ImageCacheSettings.FromConfiguration(configuration);

        Assert.Null(settings.MaxSizeBytes);
    }

    [Theory]
    [InlineData("876000")]
    [InlineData("20000000")] // more years than have passed since year 1
    [InlineData("1e300")]
    public void AVeryLongTtl_NeverExpiresAnImage_AndNeverThrows(string hours)
    {
        var settings = ImageCacheSettings.FromConfiguration(TestConfig.Of(("ImageCache:TtlHours", hours)));
        var now = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);

        Assert.False(settings.IsExpired(now.AddYears(-20), now));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void LocalImageCacheEnvConfig_GetPath_ReturnsNullWhenUnsetOrWhitespace(string? path)
    {
        var config = TestConfig.Of(("ImageCache:Path", path));

        Assert.Null(LocalImageCacheEnvConfig.GetPath(config));
    }
}

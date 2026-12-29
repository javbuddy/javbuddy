using System.Globalization;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Tests.TestSupport;

namespace Javbuddy.Tests.Services.Infrastructure;

public class EnvConfigTests
{
    [Theory]
    [InlineData("true", true)]
    [InlineData("False", false)]
    [InlineData("1", true)]
    [InlineData("0", false)]
    [InlineData("YES", true)]
    [InlineData("no", false)]
    [InlineData(" On ", true)]
    [InlineData("off", false)]
    [InlineData("enabled", null)]
    [InlineData("2", null)]
    [InlineData("", null)]
    public void GetBool_ParsesOrFallsBackToNull(string raw, bool? expected)
    {
        Assert.Equal(expected, EnvConfig.GetBool(TestConfig.Of(("X:Flag", raw)), "X:Flag"));
    }

    [Fact]
    public void GetBool_IsNullWhenUnset()
    {
        Assert.Null(EnvConfig.GetBool(TestConfig.Empty, "X:Flag"));
    }

    [Fact]
    public void AllSet_NeedsEveryValueNonBlank()
    {
        Assert.True(EnvConfig.AllSet("a", "b"));
        Assert.False(EnvConfig.AllSet("a", " "));
        Assert.False(EnvConfig.AllSet("a", null));
    }

    [Fact]
    public void GetList_PrefersArrayEntries_TrimmedAndNonBlank()
    {
        var config = TestConfig.Of(("X:Names:0", " One "), ("X:Names:1", ""), ("X:Names:2", "Two"));

        Assert.Equal(["One", "Two"], EnvConfig.GetList(config, "X:Names", _ => ["unused"]));
    }

    [Fact]
    public void GetList_FallsBackToTheScalarParser()
    {
        var config = TestConfig.Of(("X:Names", "a,b"));

        Assert.Equal(["a", "b"], EnvConfig.GetList(config, "X:Names", raw => [.. raw.Split(',')]));
    }

    [Fact]
    public void GetList_IsEmptyWhenUnset()
    {
        Assert.Empty(EnvConfig.GetList(TestConfig.Empty, "X:Names", _ => ["unused"]));
    }

    private static readonly TimeSpan Minimum = TimeSpan.FromSeconds(10);

    [Fact]
    public void GetInterval_ConvertsThePositiveValueInTheGivenUnit()
    {
        Assert.Equal(TimeSpan.FromMinutes(2), EnvConfig.GetInterval(TestConfig.Of(("X:Every", "120")), "X:Every", TimeSpan.FromSeconds, Minimum));
        Assert.Equal(TimeSpan.FromHours(2), EnvConfig.GetInterval(TestConfig.Of(("X:Every", "2")), "X:Every", TimeSpan.FromHours, Minimum));
    }

    [Fact]
    public void GetInterval_RaisesAValueBelowTheMinimum()
    {
        Assert.Equal(Minimum, EnvConfig.GetInterval(TestConfig.Of(("X:Every", "1")), "X:Every", TimeSpan.FromSeconds, Minimum));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("0")]
    [InlineData("-5")]
    public void GetInterval_IsNullWhenUnsetMalformedOrNotPositive(string? raw)
    {
        Assert.Null(EnvConfig.GetInterval(TestConfig.Of(("X:Every", raw)), "X:Every", TimeSpan.FromSeconds, Minimum));
    }

    [Theory]
    [InlineData("42", 42)]
    [InlineData(" 7 ", 7)]
    [InlineData("1.5", null)]
    [InlineData("1,000", null)]
    [InlineData("abc", null)]
    [InlineData("0", null)]
    public void GetInt_ReadsAWholeNumberAtOrAboveTheMinimum(string raw, int? expected) =>
        Assert.Equal(expected, EnvConfig.GetInt(TestConfig.Of(("X:N", raw)), "X:N", minimum: 1));

    [Theory]
    [InlineData("100", 100)]
    [InlineData("101", null)]
    public void GetInt_IsNullAboveTheMaximum(string raw, int? expected) =>
        Assert.Equal(expected, EnvConfig.GetInt(TestConfig.Of(("X:N", raw)), "X:N", minimum: 1, maximum: 100));

    [Theory]
    [InlineData("1.5", 1.5)]
    [InlineData("2", 2d)]
    [InlineData("1e3", 1000d)]
    [InlineData("1,5", null)]
    [InlineData("-1", null)]
    [InlineData("NaN", null)]
    [InlineData("Infinity", null)]
    public void GetDouble_ReadsAPositiveNumber(string raw, double? expected) =>
        Assert.Equal(expected, EnvConfig.GetDouble(TestConfig.Of(("X:N", raw)), "X:N", positive: true));

    [Fact]
    public void Numbers_AreReadWithTheInvariantCulture_WhateverTheCurrentOne()
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
        try
        {
            var config = TestConfig.Of(("X:Hours", "1.5"), ("X:Count", "1.000"));

            Assert.Equal(1.5, EnvConfig.GetDouble(config, "X:Hours"));
            Assert.Equal(TimeSpan.FromHours(1.5), EnvConfig.GetInterval(config, "X:Hours", TimeSpan.FromHours, Minimum));
            // German thousands grouping isn't taken for a whole number either.
            Assert.Null(EnvConfig.GetInt(config, "X:Count"));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    public enum Mode { Off, LocalMovies }

    [Theory]
    [InlineData("LocalMovies", Mode.LocalMovies)]
    [InlineData("localmovies", Mode.LocalMovies)]
    [InlineData("1", Mode.LocalMovies)]
    [InlineData("localmovie", null)]
    [InlineData("7", null)]
    [InlineData("", null)]
    public void GetEnum_ReadsADefinedMemberCaseInsensitively(string raw, Mode? expected) =>
        Assert.Equal(expected, EnvConfig.GetEnum<Mode>(TestConfig.Of(("X:Mode", raw)), "X:Mode"));

    [Theory]
    [InlineData("875999", 875999)]
    [InlineData("876001", 876000)] // over 100 years
    [InlineData("99999999", 876000)] // fits in a TimeSpan, but not in a date when added to now
    [InlineData("1e300", 876000)]
    public void GetInterval_LowersAValueAboveTheMaximum(string raw, double expectedHours) =>
        Assert.Equal(TimeSpan.FromHours(expectedHours), EnvConfig.GetInterval(TestConfig.Of(("X:Every", raw)), "X:Every", TimeSpan.FromHours, Minimum));

    [Theory]
    [InlineData("100", 100)]
    [InlineData("101", 100)]
    [InlineData("99999999999", 100)] // more than an int holds
    [InlineData("0", null)]
    [InlineData("-99999999999", null)]
    [InlineData("1.5", null)]
    [InlineData("", null)]
    public void GetCappedInt_LowersAValueAboveTheMaximum_AndIgnoresOneBelowTheMinimum(string raw, int? expected) =>
        Assert.Equal(expected, EnvConfig.GetCappedInt(TestConfig.Of(("X:N", raw)), "X:N", minimum: 1, maximum: 100));
}

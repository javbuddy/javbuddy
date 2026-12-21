using System.Globalization;
using Javbuddy.Services.Infrastructure;
using Microsoft.Extensions.Configuration;

namespace Javbuddy.Tests.Services.Infrastructure;

public class EnvConfigTests
{
    private static IConfiguration Config(params (string Key, string? Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value))).Build();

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
        Assert.Equal(expected, EnvConfig.GetBool(Config(("X:Flag", raw)), "X:Flag"));
    }

    [Fact]
    public void GetBool_IsNullWhenUnset()
    {
        Assert.Null(EnvConfig.GetBool(Config(), "X:Flag"));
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
        var config = Config(("X:Names:0", " One "), ("X:Names:1", ""), ("X:Names:2", "Two"));

        Assert.Equal(["One", "Two"], EnvConfig.GetList(config, "X:Names", _ => ["unused"]));
    }

    [Fact]
    public void GetList_FallsBackToTheScalarParser()
    {
        var config = Config(("X:Names", "a,b"));

        Assert.Equal(["a", "b"], EnvConfig.GetList(config, "X:Names", raw => [.. raw.Split(',')]));
    }

    [Fact]
    public void GetList_IsEmptyWhenUnset()
    {
        Assert.Empty(EnvConfig.GetList(Config(), "X:Names", _ => ["unused"]));
    }

    private static readonly TimeSpan Default = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan Minimum = TimeSpan.FromSeconds(10);

    [Fact]
    public void GetInterval_ConvertsThePositiveValueInTheGivenUnit()
    {
        Assert.Equal(TimeSpan.FromMinutes(2), EnvConfig.GetInterval(Config(("X:Every", "120")), "X:Every", TimeSpan.FromSeconds, Default, Minimum));
        Assert.Equal(TimeSpan.FromHours(2), EnvConfig.GetInterval(Config(("X:Every", "2")), "X:Every", TimeSpan.FromHours, Default, Minimum));
    }

    [Fact]
    public void GetInterval_RaisesAValueBelowTheMinimum()
    {
        Assert.Equal(Minimum, EnvConfig.GetInterval(Config(("X:Every", "1")), "X:Every", TimeSpan.FromSeconds, Default, Minimum));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("0")]
    [InlineData("-5")]
    public void GetInterval_FallsBackToTheDefaultWhenUnsetMalformedOrNotPositive(string? raw)
    {
        Assert.Equal(Default, EnvConfig.GetInterval(Config(("X:Every", raw)), "X:Every", TimeSpan.FromSeconds, Default, Minimum));
    }

    [Theory]
    [InlineData("42", 42)]
    [InlineData(" 7 ", 7)]
    [InlineData("1.5", null)]
    [InlineData("1,000", null)]
    [InlineData("abc", null)]
    [InlineData("0", null)]
    public void GetInt_ReadsAWholeNumberAtOrAboveTheMinimum(string raw, int? expected) =>
        Assert.Equal(expected, EnvConfig.GetInt(Config(("X:N", raw)), "X:N", minimum: 1));

    [Theory]
    [InlineData("1.5", 1.5)]
    [InlineData("2", 2d)]
    [InlineData("1e3", 1000d)]
    [InlineData("1,5", null)]
    [InlineData("-1", null)]
    [InlineData("NaN", null)]
    [InlineData("Infinity", null)]
    public void GetDouble_ReadsAPositiveNumber(string raw, double? expected) =>
        Assert.Equal(expected, EnvConfig.GetDouble(Config(("X:N", raw)), "X:N", positive: true));

    [Fact]
    public void Numbers_AreReadWithTheInvariantCulture_WhateverTheCurrentOne()
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
        try
        {
            var config = Config(("X:Hours", "1.5"), ("X:Count", "1.000"));

            Assert.Equal(1.5, EnvConfig.GetDouble(config, "X:Hours"));
            Assert.Equal(TimeSpan.FromHours(1.5), EnvConfig.GetInterval(config, "X:Hours", TimeSpan.FromHours, Default, Minimum));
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
        Assert.Equal(expected, EnvConfig.GetEnum<Mode>(Config(("X:Mode", raw)), "X:Mode"));

    [Fact]
    public void GetInterval_FallsBackToTheDefaultWhenTheValueOverflows() =>
        Assert.Equal(Default, EnvConfig.GetInterval(Config(("X:Every", "1e300")), "X:Every", TimeSpan.FromHours, Default, Minimum));
}

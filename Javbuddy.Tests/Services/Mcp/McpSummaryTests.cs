using System.Globalization;
using Javbuddy.Services.Mcp;
using Javbuddy.Services.Movies;

namespace Javbuddy.Tests.Services.Mcp;

public sealed class McpSummaryTests
{
    [Theory]
    [InlineData(0, "0 movies")]
    [InlineData(1, "1 movie")]
    [InlineData(2, "2 movies")]
    public void Count_AgreesWithTheNumber(int count, string expected) => Assert.Equal(expected, McpSummary.Count(count, "movie"));

    [Fact]
    public void Count_TakesAnIrregularPlural() =>
        Assert.Equal(["1 apex", "2 apexes"], [McpSummary.Count(1, "apex", "apexes"), McpSummary.Count(2, "apex", "apexes")]);

    [Theory]
    [InlineData(0, "0 bytes")]
    [InlineData(999, "999 bytes")]
    [InlineData(1_000, "1 KB")]
    [InlineData(1_500_000, "1.5 MB")]
    [InlineData(999_960_000, "1 GB")] // not 1000 MB
    [InlineData(4_700_000_000, "4.7 GB")]
    [InlineData(2_000_398_934_016, "2 TB")]
    [InlineData(1_234_000_000_000_000, "1234 TB")]
    public void Size_IsDecimal_InAnyCulture(long bytes, string expected)
    {
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
        try
        {
            Assert.Equal(expected, McpSummary.Size(bytes));
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }

    [Theory]
    [InlineData("Plain name", "Plain name")]
    [InlineData(" two\r\nlines ", "two  lines")]
    [InlineData("a\u2028b\u202Ec\u2067d\u0007e\tf", "a b c d e f")]
    [InlineData("青い鳥の秘密 & <more>", "青い鳥の秘密 & <more>")]
    public void Name_IsOneLine(string name, string expected) => Assert.Equal(expected, McpSummary.Name(name));

    [Fact]
    public void Name_IsCutTo100Characters_NeverThroughASurrogatePair()
    {
        var full = new string('a', 100);

        Assert.Equal(full, McpSummary.Name(full));
        Assert.Equal($"{new string('a', 99)}…", McpSummary.Name($"{full}b"));
        // The emoji is characters 99 and 100, so the cut would leave its first half.
        Assert.Equal($"{new string('a', 98)}…", McpSummary.Name($"{new string('a', 98)}😀 and more"));
        Assert.Equal($"{new string('a', 97)}😀…", McpSummary.Name($"{new string('a', 97)}😀 and more"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    public void Title_SaysWhenThereIsNone(string? title) => Assert.Equal("(no title)", McpSummary.Title(title));

    [Fact]
    public void ARescansMessage_NamesTheTool_NotTheWebUisButton()
    {
        var message = McpErrorWording.ForRescan($"The movie stays Got. {MovieRescanService.UseMarkAsWanted} More.");

        Assert.Equal("The movie stays Got. If you deleted the files, set the movie to wanted with set_movie_status. More.", message);
        Assert.Null(McpErrorWording.ForRescan(null));
    }
}

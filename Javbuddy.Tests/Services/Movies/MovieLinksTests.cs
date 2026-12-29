using System.Globalization;
using Javbuddy.Components.Shared;
using Javbuddy.Services.Api;
using Javbuddy.Services.Movies;

namespace Javbuddy.Tests.Services.Movies;

/// <summary>The API answers these addresses as <c>webUrl</c>.</summary>
public class MovieLinksTests
{
    [Fact]
    public void Links_EscapeTheCode_AndWriteATimeTheSameInEveryCulture()
    {
        var before = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
        try
        {
            Assert.Equal("/movies/A%2FB%201", MovieLinks.Movie("A/B 1"));
            Assert.Equal("/movies/A%2FB%201?scene=3", MovieLinks.Scene("A/B 1", 3));
            Assert.Equal("/movies/A%2FB%201?highlight=4", MovieLinks.Highlight("A/B 1", 4));
            Assert.Equal("/movies/A%2FB%201?t=95.123", MovieLinks.At("A/B 1", 95.1234));
            Assert.Equal("/movies/ABC-123?t=90", MovieLinks.At("ABC-123", 90));
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [Theory]
    [InlineData(ClipType.Scene, PlayerClipKind.Scene, "/movies/ABC-123?scene=7")]
    [InlineData(ClipType.Highlight, PlayerClipKind.Highlight, "/movies/ABC-123?highlight=7")]
    [InlineData(ClipType.Apex, PlayerClipKind.Apex, "/movies/ABC-123?t=95.5")]
    public void TheApiAndThePlayer_LinkAClipAlike(ClipType type, PlayerClipKind kind, string expected)
    {
        Assert.Equal(expected, ApiMappers.ClipWebUrl(type, "ABC-123", 7, 95.5));
        Assert.Equal(expected, PlayerClip.EditUrlFor(kind, 7, "ABC-123", 95.5));
    }
}

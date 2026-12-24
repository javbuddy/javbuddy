using System.Reflection;
using System.Text.RegularExpressions;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.MinnanoAv;
using Javbuddy.Services.MovieDiscovery.Sources;

namespace Javbuddy.Tests.Services.Infrastructure;

public class ScraperRegexTimeoutTests
{
    /// <summary>Every pattern the page parsers run over a site's HTML has a match timeout, including ones added later.</summary>
    [Theory]
    [InlineData(typeof(MinnanoAvHtmlParser))]
    [InlineData(typeof(UpTimelyHtmlParser))]
    [InlineData(typeof(SodHtmlParser))]
    [InlineData(typeof(DeepsHtmlParser))]
    public void EveryPattern_HasAMatchTimeout(Type parser)
    {
        var patterns = parser.GetMethods(BindingFlags.NonPublic | BindingFlags.Static)
            .Where(m => m.ReturnType == typeof(Regex) && m.GetParameters().Length == 0)
            .ToList();

        Assert.NotEmpty(patterns);
        Assert.All(patterns, m => Assert.Equal(
            TimeSpan.FromMilliseconds(ScraperDefaults.RegexTimeoutMilliseconds), ((Regex)m.Invoke(null, null)!).MatchTimeout));
    }
}

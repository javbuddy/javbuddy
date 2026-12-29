using Javbuddy.Services.Common;

namespace Javbuddy.Tests.Services.Common;

public class HtmlTextHelperTests
{
    [Theory]
    [InlineData("<b>Hello</b>  &amp;\n world", "Hello & world")]
    [InlineData("   ", "")]
    [InlineData("", "")]
    public void CleanText_StripsTagsDecodesAndCollapsesWhitespace(string raw, string expected) =>
        Assert.Equal(expected, HtmlTextHelper.CleanText(raw));

    [Theory]
    [InlineData("https://cdn.example/a.jpg", "https://base.example/", "https://cdn.example/a.jpg")]
    [InlineData("HTTP://cdn.example/a.jpg", "https://base.example/", "HTTP://cdn.example/a.jpg")]
    [InlineData("/img/a.jpg", "https://base.example/", "https://base.example/img/a.jpg")]
    [InlineData("img/a.jpg", "https://base.example", "https://base.example/img/a.jpg")]
    public void ResolveUrl_JoinsRelativeAndKeepsAbsolute(string input, string baseUrl, string expected) =>
        Assert.Equal(expected, HtmlTextHelper.ResolveUrl(input, baseUrl));

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    public void ResolveUrl_BlankReturnsNull(string? input) =>
        Assert.Null(HtmlTextHelper.ResolveUrl(input, "https://base.example"));

    [Theory]
    [InlineData("actress1.html", "https://base.example", "https://base.example/actress1.html")]
    [InlineData("actress1.html", "http://192.168.1.5:8080/mirror/", "http://192.168.1.5:8080/mirror/actress1.html")]
    [InlineData("http://192.168.1.5:8080/actress1.html?x=1", "http://192.168.1.5:8080", "http://192.168.1.5:8080/actress1.html?x=1")]
    [InlineData("http://nas:9000/admin", "http://nas:8080", "http://nas:8080/admin")]
    [InlineData("http://BASE.example/actress1.html", "https://base.example", "https://base.example/actress1.html")]
    [InlineData("http://192.168.1.1/reboot", "https://base.example", null)]
    [InlineData("https://base.example@192.168.1.1/x", "https://base.example", null)]
    [InlineData("https://base.example.evil.example/x", "https://base.example", null)]
    [InlineData("//192.168.1.1/x", "https://base.example", "https://base.example/192.168.1.1/x")]
    public void ResolvePageUrl_StaysOnTheConfiguredHost(string link, string baseUrl, string? expected) =>
        Assert.Equal(expected, HtmlTextHelper.ResolvePageUrl(link, baseUrl));
}

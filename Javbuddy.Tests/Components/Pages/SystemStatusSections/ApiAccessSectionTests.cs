using Bunit;
using Javbuddy.Components.Pages.SystemStatusSections;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Javbuddy.Tests.Components.Pages.SystemStatusSections;

public class ApiAccessSectionTests : BunitContext
{
    private const string ApiKey = "secret-api-key-0123456789";
    private const string McpKey = "secret-mcp-key-0123456789";

    private IRenderedComponent<ApiAccessSection> RenderWith(params (string Key, string? Value)[] settings)
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddSingleton<IConfiguration>(TestConfig.Of(settings));
        var cut = Render<ApiAccessSection>();

        // Whatever the case: no key, not even partly.
        Assert.DoesNotContain("secret", cut.Markup);
        Assert.DoesNotContain("0123", cut.Markup);
        return cut;
    }

    private static void AssertApiOn(IRenderedComponent<ApiAccessSection> cut) =>
        Assert.Equal("/api/docs", cut.Find(".api-access-api a").GetAttribute("href"));

    private static void AssertApiOff(IRenderedComponent<ApiAccessSection> cut)
    {
        Assert.Contains("Off. Set Api__Key", cut.Find(".api-access-api").TextContent);
        Assert.DoesNotContain("/api/docs", cut.Markup);
    }

    private static void AssertMcpOn(IRenderedComponent<ApiAccessSection> cut, string keyName)
    {
        var texts = cut.FindAll(".api-access-mcp .copyable-text > code").Select(c => c.TextContent);
        Assert.Equal(
            ["http://localhost/mcp", $"claude mcp add --transport http javbuddy http://localhost/mcp --header \"X-Api-Key: <{keyName} value>\""],
            texts);
    }

    [Fact]
    public void BothOn_WithAKeyEach()
    {
        var cut = RenderWith(("Api:Key", ApiKey), ("Mcp:Key", McpKey));

        AssertApiOn(cut);
        AssertMcpOn(cut, "Mcp__Key");
        Assert.Empty(cut.FindAll(".api-access-shared-key"));
    }

    [Fact]
    public void BothOn_WithOneKey_SaysThatItOpensTheWholeApi()
    {
        var cut = RenderWith(("Api:Key", ApiKey));

        AssertApiOn(cut);
        AssertMcpOn(cut, "Api__Key");
        Assert.NotNull(cut.Find(".api-access-shared-key"));
    }

    [Theory]
    [InlineData(null, "false")]
    [InlineData(McpKey, "off")]
    public void ApiOnly_NamesTheSwitchThatTurnedMcpOff(string? mcpKey, string enabled)
    {
        var cut = RenderWith(("Api:Key", ApiKey), ("Mcp:Key", mcpKey), ("Mcp:Enabled", enabled));

        AssertApiOn(cut);
        Assert.Contains("Off, because Mcp__Enabled turns it off. To turn it on, remove that setting and restart Javbuddy.", cut.Find(".api-access-mcp").TextContent);
        Assert.Empty(cut.FindAll(".copyable-text"));
    }

    [Fact]
    public void BothOff_WithMcpAlsoSwitchedOff_NamesTheSwitchAndTheKey()
    {
        var cut = RenderWith(("Mcp:Enabled", "false"));

        AssertApiOff(cut);
        Assert.Contains("To turn it on, remove that setting, set Mcp__Key and restart Javbuddy.", cut.Find(".api-access-mcp").TextContent);
    }

    [Fact]
    public void McpOnly()
    {
        var cut = RenderWith(("Mcp:Key", McpKey));

        AssertApiOff(cut);
        AssertMcpOn(cut, "Mcp__Key");
        Assert.Empty(cut.FindAll(".api-access-shared-key"));
    }

    [Fact]
    public void BothOff()
    {
        var cut = RenderWith();

        AssertApiOff(cut);
        Assert.Contains("Off. Set Mcp__Key", cut.Find(".api-access-mcp").TextContent);
        Assert.Empty(cut.FindAll(".copyable-text"));
    }

    [Theory]
    [InlineData(null, "Off.")]
    [InlineData("true", "On (Mcp__AllowDestructive).")]
    public void SaysWhetherTheDestructiveToolsAreOn(string? allowDestructive, string expected)
    {
        var cut = RenderWith(("Mcp:Key", McpKey), ("Mcp:AllowDestructive", allowDestructive));

        Assert.StartsWith(expected, TextOf(cut, ".api-access-destructive"));
        Assert.StartsWith("Off.", TextOf(cut, ".api-access-watch-history"));
    }

    [Theory]
    [InlineData(null, "Off. Mcp__AllowWatchHistory=true and a restart let the assistant and its provider see what was watched and when.")]
    [InlineData("true", "On (Mcp__AllowWatchHistory). The assistant and its provider can see what was watched and when.")]
    public void SaysWhetherTheAssistantSeesTheWatchHistory(string? allowWatchHistory, string expected)
    {
        var cut = RenderWith(("Api:Key", ApiKey), ("Mcp:AllowWatchHistory", allowWatchHistory));

        Assert.Equal(expected, TextOf(cut, ".api-access-watch-history"));
        Assert.StartsWith("Off.", TextOf(cut, ".api-access-destructive"));
    }

    private static string TextOf(IRenderedComponent<ApiAccessSection> cut, string selector) =>
        string.Join(' ', cut.Find(selector).TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}

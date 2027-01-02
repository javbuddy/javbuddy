using Javbuddy.Services.Mcp;
using Javbuddy.Tests.TestSupport;

namespace Javbuddy.Tests.Services.Mcp;

public sealed class McpEnvConfigTests
{
    [Theory]
    [InlineData(null, null, false)]
    [InlineData(" ", null, false)]
    [InlineData(null, "true", false)]
    [InlineData("key", null, true)]
    [InlineData("key", "true", true)]
    [InlineData("key", "False", false)]
    [InlineData("key", "nonsense", true)]
    public void IsEnabled_RunsOnTheApiKey_AndDefaultsOn(string? apiKey, string? enabled, bool expected) =>
        Assert.Equal(expected, McpEnvConfig.IsEnabled(TestConfig.Of(("Api:Key", apiKey), ("Mcp:Enabled", enabled))));

    [Theory]
    [InlineData(null, null, null, false)]
    [InlineData(null, "mcp-key", null, true)]
    [InlineData(null, " mcp-key ", "true", true)]
    [InlineData(null, "mcp-key", "false", false)]
    [InlineData("api-key", "mcp-key", null, true)]
    [InlineData(null, " ", null, false)]
    public void IsEnabled_RunsOnTheMcpKeyAlone(string? apiKey, string? mcpKey, string? enabled, bool expected) =>
        Assert.Equal(expected, McpEnvConfig.IsEnabled(TestConfig.Of(("Api:Key", apiKey), ("Mcp:Key", mcpKey), ("Mcp:Enabled", enabled))));

    [Theory]
    [InlineData(null, null, null)]
    [InlineData("api-key", null, "api-key")]
    [InlineData("api-key", " ", "api-key")]
    [InlineData("api-key", " mcp-key ", "mcp-key")]
    [InlineData(null, "mcp-key", "mcp-key")]
    public void GetEffectiveKey_IsTheMcpKey_ElseTheApiKey(string? apiKey, string? mcpKey, string? expected) =>
        Assert.Equal(expected, McpEnvConfig.GetEffectiveKey(TestConfig.Of(("Api:Key", apiKey), ("Mcp:Key", mcpKey))));

    [Theory]
    [InlineData(null, null, false)]
    [InlineData("api-key", null, true)]
    [InlineData("api-key", " api-key ", true)]
    [InlineData("api-key", "mcp-key", false)]
    [InlineData(null, "mcp-key", false)]
    public void OpensJsonApi_UnlessMcpHasAKeyOfItsOwn(string? apiKey, string? mcpKey, bool expected) =>
        Assert.Equal(expected, McpEnvConfig.OpensJsonApi(TestConfig.Of(("Api:Key", apiKey), ("Mcp:Key", mcpKey))));

    [Theory]
    [InlineData("the-same-long-key", "the-same-long-key", true)]
    [InlineData("the-same-long-key", " the-same-long-key ", true)]
    [InlineData("a-long-key-for-the-api", "a-long-key-for-mcp", false)]
    [InlineData(null, "a-long-key-for-mcp", false)]
    [InlineData("a-long-key-for-the-api", null, false)]
    public void FindKeyProblems_WarnsWhenTheMcpKeyIsTheApiKey_WithoutNamingIt(string? apiKey, string? mcpKey, bool warns)
    {
        var problems = McpEnvConfig.FindKeyProblems(TestConfig.Of(("Api:Key", apiKey), ("Mcp:Key", mcpKey)));

        if (warns)
        {
            var problem = Assert.Single(problems);
            Assert.Contains("Mcp__Key is the same as Api__Key", problem, StringComparison.Ordinal);
            Assert.DoesNotContain("the-same-long-key", problem, StringComparison.Ordinal);
        }
        else
        {
            Assert.Empty(problems);
        }
    }

    [Theory]
    [InlineData("fifteen-letters", null, "Api__Key")]
    [InlineData(null, "fifteen-letters", "Mcp__Key")]
    // The spaces around a key aren't part of it.
    [InlineData(null, "  fifteen-letters  ", "Mcp__Key")]
    [InlineData("sixteen-letters!", "another-16-chars", null)]
    [InlineData(null, null, null)]
    [InlineData(" ", "", null)]
    public void FindKeyProblems_WarnsAboutAShortKey_WithoutNamingIt(string? apiKey, string? mcpKey, string? named)
    {
        var problems = McpEnvConfig.FindKeyProblems(TestConfig.Of(("Api:Key", apiKey), ("Mcp:Key", mcpKey)));

        if (named is null)
        {
            Assert.Empty(problems);
            return;
        }
        var problem = Assert.Single(problems);
        Assert.StartsWith(named + " is shorter than 16 characters", problem, StringComparison.Ordinal);
        Assert.DoesNotContain("fifteen-letters", problem, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("true", true)]
    [InlineData("TRUE", true)]
    [InlineData("false", false)]
    [InlineData("yes", true)]
    [InlineData("maybe", false)]
    public void AllowDestructive_DefaultsOff(string? value, bool expected) =>
        Assert.Equal(expected, McpEnvConfig.AllowDestructive(TestConfig.Of(("Mcp:AllowDestructive", value))));

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("false", false)]
    [InlineData("maybe", false)]
    [InlineData("true", true)]
    [InlineData("on", true)]
    public void AllowWatchHistory_DefaultsOff_AndNeitherSettingBringsTheOther(string? value, bool expected)
    {
        Assert.Equal(expected, McpEnvConfig.AllowWatchHistory(TestConfig.Of(("Mcp:AllowWatchHistory", value))));
        Assert.Equal(expected, McpWatchHistory.Refusal(TestConfig.Of(("Mcp:AllowWatchHistory", value))) is null);
        Assert.False(McpEnvConfig.AllowDestructive(TestConfig.Of(("Mcp:AllowWatchHistory", value))));
        Assert.False(McpEnvConfig.AllowWatchHistory(TestConfig.Of(("Mcp:AllowDestructive", "true"))));
    }
}

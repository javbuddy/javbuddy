using Javbuddy.Services.Mcp;
using Microsoft.Extensions.Configuration;

namespace Javbuddy.Tests.Services.Mcp;

public sealed class McpEnvConfigTests
{
    private static IConfiguration Config(params (string Key, string? Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value))).Build();

    [Theory]
    [InlineData(null, null, false)]
    [InlineData(" ", null, false)]
    [InlineData(null, "true", false)]
    [InlineData("key", null, true)]
    [InlineData("key", "true", true)]
    [InlineData("key", "False", false)]
    [InlineData("key", "nonsense", true)]
    public void IsEnabled_RunsOnTheApiKey_AndDefaultsOn(string? apiKey, string? enabled, bool expected) =>
        Assert.Equal(expected, McpEnvConfig.IsEnabled(Config(("Api:Key", apiKey), ("Mcp:Enabled", enabled))));

    [Theory]
    [InlineData(null, null, null, false)]
    [InlineData(null, "mcp-key", null, true)]
    [InlineData(null, " mcp-key ", "true", true)]
    [InlineData(null, "mcp-key", "false", false)]
    [InlineData("api-key", "mcp-key", null, true)]
    [InlineData(null, " ", null, false)]
    public void IsEnabled_RunsOnTheMcpKeyAlone(string? apiKey, string? mcpKey, string? enabled, bool expected) =>
        Assert.Equal(expected, McpEnvConfig.IsEnabled(Config(("Api:Key", apiKey), ("Mcp:Key", mcpKey), ("Mcp:Enabled", enabled))));

    [Theory]
    [InlineData(null, null, null)]
    [InlineData("api-key", null, "api-key")]
    [InlineData("api-key", " ", "api-key")]
    [InlineData("api-key", " mcp-key ", "mcp-key")]
    [InlineData(null, "mcp-key", "mcp-key")]
    public void GetEffectiveKey_IsTheMcpKey_ElseTheApiKey(string? apiKey, string? mcpKey, string? expected) =>
        Assert.Equal(expected, McpEnvConfig.GetEffectiveKey(Config(("Api:Key", apiKey), ("Mcp:Key", mcpKey))));

    [Theory]
    [InlineData("same-key", "same-key", true)]
    [InlineData("same-key", " same-key ", true)]
    [InlineData("api-key", "mcp-key", false)]
    [InlineData(null, "mcp-key", false)]
    [InlineData("api-key", null, false)]
    public void FindKeyProblems_WarnsWhenTheMcpKeyIsTheApiKey_WithoutNamingIt(string? apiKey, string? mcpKey, bool warns)
    {
        var problems = McpEnvConfig.FindKeyProblems(Config(("Api:Key", apiKey), ("Mcp:Key", mcpKey)));

        if (warns)
        {
            var problem = Assert.Single(problems);
            Assert.Contains("Mcp__Key is the same as Api__Key", problem, StringComparison.Ordinal);
            Assert.DoesNotContain("same-key", problem, StringComparison.Ordinal);
        }
        else
        {
            Assert.Empty(problems);
        }
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("true", true)]
    [InlineData("TRUE", true)]
    [InlineData("false", false)]
    [InlineData("yes", true)]
    [InlineData("maybe", false)]
    public void AllowDestructive_DefaultsOff(string? value, bool expected) =>
        Assert.Equal(expected, McpEnvConfig.AllowDestructive(Config(("Mcp:AllowDestructive", value))));
}

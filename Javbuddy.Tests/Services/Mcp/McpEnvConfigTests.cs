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
    public void IsEnabled_NeedsTheApiKey_AndDefaultsOn(string? apiKey, string? enabled, bool expected) =>
        Assert.Equal(expected, McpEnvConfig.IsEnabled(Config(("Api:Key", apiKey), ("Mcp:Enabled", enabled))));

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

using Microsoft.Extensions.Configuration;

namespace Javbuddy.Tests.TestSupport;

/// <summary>Builds the configuration a test hands to the code under test.</summary>
public static class TestConfig
{
    /// <summary>Nothing is configured.</summary>
    public static IConfigurationRoot Empty => new ConfigurationBuilder().Build();

    public static IConfigurationRoot Of(params (string Key, string? Value)[] values) =>
        Of(values.Select(v => KeyValuePair.Create(v.Key, v.Value)));

    public static IConfigurationRoot Of(IEnumerable<KeyValuePair<string, string?>> values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values).Build();
}

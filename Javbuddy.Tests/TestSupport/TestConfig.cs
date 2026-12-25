using Microsoft.Extensions.Configuration;

namespace Javbuddy.Tests.TestSupport;

/// <summary>Builds the configuration a test hands to the code under test.</summary>
public static class TestConfig
{
    /// <summary>Nothing is configured.</summary>
    public static IConfigurationRoot Empty => new ConfigurationBuilder().Build();

    /// <summary>Exactly these keys, as <c>TestConfig.Of(("Jellyfin:Enabled", "true"))</c>. A null value is a key that is present but unset.</summary>
    public static IConfigurationRoot Of(params (string Key, string? Value)[] values) =>
        Of(values.Select(v => KeyValuePair.Create(v.Key, v.Value)));

    /// <summary>The same from pairs a test already has, such as a dictionary.</summary>
    public static IConfigurationRoot Of(IEnumerable<KeyValuePair<string, string?>> values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values).Build();
}

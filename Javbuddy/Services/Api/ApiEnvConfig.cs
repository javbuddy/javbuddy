namespace Javbuddy.Services.Api;

/// <summary>Reads the public API's key from <c>Api:Key</c> (env <c>Api__Key</c>). Environment only: there is no saved
/// setting, so changing it takes a restart. Null (the API is off and its routes answer 404) when unset or blank.</summary>
public static class ApiEnvConfig
{
    /// <summary>A shorter key, for the API or for MCP, gets a warning at startup, since wrong attempts aren't slowed down.
    /// It still works.</summary>
    public const int MinKeyLength = 16;

    public static string? GetKey(IConfiguration configuration)
    {
        var key = configuration["Api:Key"];
        return string.IsNullOrWhiteSpace(key) ? null : key.Trim();
    }
}

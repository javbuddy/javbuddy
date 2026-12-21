using System.Text.Json;
using System.Text.Json.Serialization;

namespace Javbuddy.Services.Api;

/// <summary>The one converter every /api/v1 enum carries on its type: values are camelCase names ("wanted",
/// "javbuddyChanged") and a number is refused rather than read, so only the names are the contract. Each member also
/// spells its name out with <see cref="JsonStringEnumMemberNameAttribute"/>: serializer options that bring their own
/// string-enum converter (the MCP SDK's) outrank a type's converter, and still honor those names.</summary>
public sealed class ApiEnumConverter<T>() : JsonStringEnumConverter<T>(JsonNamingPolicy.CamelCase, allowIntegerValues: false)
    where T : struct, Enum;

/// <summary>An API enum's wire names outside a JSON body (query strings, PATCH bodies read field by field, MCP string
/// arguments and summaries), taken from the type's own converter so they can't drift from it.</summary>
public static class ApiEnum
{
    /// <summary>The value's wire name ("wanted").</summary>
    public static string Name<T>(T value) where T : struct, Enum => JsonSerializer.SerializeToElement(value).GetString()!;

    /// <summary>Every value's wire name, in declaration order.</summary>
    public static IReadOnlyList<string> Names<T>() where T : struct, Enum => [.. Enum.GetValues<T>().Select(Name)];

    /// <summary>Reads a wire name, trimmed and in any case (as the catalog's query parameters are). A number, even as a
    /// string, or a name the enum doesn't have is false.</summary>
    public static bool TryParse<T>(string? text, out T value) where T : struct, Enum
    {
        var trimmed = text?.Trim();
        foreach (var candidate in Enum.GetValues<T>())
        {
            if (string.Equals(Name(candidate), trimmed, StringComparison.OrdinalIgnoreCase))
            {
                value = candidate;
                return true;
            }
        }
        value = default;
        return false;
    }
}

using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Javbuddy.Services.Api;

/// <summary>The one converter every /api/v1 enum carries on its type. A value is written and read as its member's
/// <see cref="JsonStringEnumMemberNameAttribute"/> name, a camelCase name ("wanted", "javbuddyChanged"), and only that
/// exact name is read: a number (even as a string), another casing or comma-joined names ("wanted, got", which
/// <see cref="JsonStringEnumConverter{TEnum}"/> would OR into one value) is a <see cref="JsonException"/>, so only the
/// names are the contract. The member names are spelled out rather than derived because serializer options that bring
/// their own string-enum converter (the MCP SDK's) outrank a type's converter, and still honor those names. The OpenAPI
/// document learns the names from <c>ApiDocsEndpoints</c>' schema transformer, since this isn't a built-in
/// converter.</summary>
public sealed class ApiEnumConverter<T> : JsonConverter<T> where T : struct, Enum
{
    public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType == JsonTokenType.String && ApiEnum.TryParseExact(reader.GetString(), out T value)
            ? value
            : throw Invalid();

    public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) =>
        writer.WriteStringValue(ApiEnum.Name(value));

    public override T ReadAsPropertyName(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        ApiEnum.TryParseExact(reader.GetString(), out T value) ? value : throw Invalid();

    public override void WriteAsPropertyName(Utf8JsonWriter writer, T value, JsonSerializerOptions options) =>
        writer.WritePropertyName(ApiEnum.Name(value));

    private static JsonException Invalid() => new($"The value must be one of {string.Join(", ", ApiEnum.Names<T>())}.");
}

/// <summary>An API enum's wire names, for the converter and outside a JSON body (query strings, MCP string arguments
/// and summaries): each member's <see cref="JsonStringEnumMemberNameAttribute"/> name.</summary>
public static class ApiEnum
{
    private static class Cache<T> where T : struct, Enum
    {
        public static readonly IReadOnlyList<(T Value, string Name)> Members =
        [
            .. typeof(T).GetFields(BindingFlags.Public | BindingFlags.Static).Select(f => (
                (T)f.GetValue(null)!,
                f.GetCustomAttribute<JsonStringEnumMemberNameAttribute>()?.Name ?? JsonNamingPolicy.CamelCase.ConvertName(f.Name))),
        ];
    }

    /// <summary>The value's wire name ("wanted"). A value the enum doesn't define has none.</summary>
    public static string Name<T>(T value) where T : struct, Enum
    {
        foreach (var (candidate, name) in Cache<T>.Members)
        {
            if (EqualityComparer<T>.Default.Equals(candidate, value)) return name;
        }
        throw new JsonException($"{value} is not a {typeof(T).Name} value.");
    }

    /// <summary>Every value's wire name, in declaration order.</summary>
    public static IReadOnlyList<string> Names<T>() where T : struct, Enum => [.. Cache<T>.Members.Select(m => m.Name)];

    /// <summary><see cref="Names{T}()"/> for an enum type known only at run time.</summary>
    public static IReadOnlyList<string> Names(Type enumType) =>
        (IReadOnlyList<string>)typeof(ApiEnum).GetMethod(nameof(Names), 1, [])!.MakeGenericMethod(enumType).Invoke(null, null)!;

    /// <summary>Reads a wire name exactly, as a JSON body gives it.</summary>
    public static bool TryParseExact<T>(string? text, out T value) where T : struct, Enum =>
        TryFind(text, StringComparison.Ordinal, out value);

    /// <summary>Reads a wire name trimmed and in any case, as a query parameter or an MCP argument gives it (as the
    /// catalog's query parameters are read). A number, even as a string, or a name the enum doesn't have is
    /// false.</summary>
    public static bool TryParse<T>(string? text, out T value) where T : struct, Enum =>
        TryFind(text?.Trim(), StringComparison.OrdinalIgnoreCase, out value);

    private static bool TryFind<T>(string? text, StringComparison comparison, out T value) where T : struct, Enum
    {
        foreach (var (candidate, name) in Cache<T>.Members)
        {
            if (string.Equals(name, text, comparison))
            {
                value = candidate;
                return true;
            }
        }
        value = default;
        return false;
    }
}

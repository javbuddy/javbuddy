using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using Javbuddy.Services.Api;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;

namespace Javbuddy.Services.Mcp;

/// <summary>Builds the tools' results: the contract record as structured content (serialized with the options the SDK
/// derives each tool's output schema from, so the two agree) plus two text blocks: a one-line summary first, then the same compact JSON for clients that forward only
/// <c>content</c> to the model (the MCP spec's fallback for structured content); or, for an
/// <see cref="ApiError"/>, a tool error whose text says what went wrong, with no server path in it, and names what the
/// error points at (the id a conflict names, the arguments that were invalid), also given as structured content.</summary>
public static class McpToolResults
{
    public static JsonSerializerOptions SerializerOptions => McpJsonUtilities.DefaultOptions;

    /// <summary><see cref="SerializerOptions"/> without escaping non-ASCII text, so the JSON text block keeps Japanese
    /// titles and names readable (and short) instead of turning every character into a <c>\uXXXX</c> escape. The text
    /// is never embedded in HTML, so the relaxed encoder is safe here.</summary>
    private static readonly JsonSerializerOptions TextOptions = new(McpJsonUtilities.DefaultOptions)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static CallToolResult Ok<T>(T value, string summary)
    {
        var structured = JsonSerializer.SerializeToElement(value, TextOptions);
        return new()
        {
            Content = [new TextContentBlock { Text = summary }, new TextContentBlock { Text = structured.GetRawText() }],
            StructuredContent = structured,
        };
    }

    /// <summary>A tool error: "Kind: message", then what it points at in parentheses: each extension the REST problem
    /// carries ("(albumId 12)") and the invalid arguments' names ("(arguments: take)"). The same comes as
    /// <c>structuredContent</c> (<see cref="McpError"/>), so a client can read the id without parsing the text. The
    /// tool's output schema describes its successful result only; clients don't hold an error result to it.</summary>
    public static CallToolResult Error(ApiError error)
    {
        var message = ApiMappers.RedactPaths(error.Message) ?? "";
        var extensions = error.Extensions?
            .Where(e => e.Value is not null)
            .ToDictionary(e => e.Key, e => e.Value is string text ? (object?)ApiMappers.RedactPaths(text) : e.Value);
        var fields = error.FieldErrors?.Keys.Where(k => !string.IsNullOrEmpty(k)).ToList();
        var details = new List<string>();
        if (extensions is { Count: > 0 })
        {
            details.Add(string.Join(", ", extensions.Select(e => $"{e.Key} {Convert.ToString(e.Value, CultureInfo.InvariantCulture)}")));
        }
        if (fields is { Count: > 0 })
        {
            details.Add($"arguments: {string.Join(", ", fields)}");
        }
        var text = $"{Label(error.Kind)}: {message}{(details.Count > 0 ? $" ({string.Join("; ", details)})" : "")}";
        var structured = new McpError(
            KindName(error.Kind),
            message,
            fields is { Count: > 0 } ? fields : null,
            extensions is { Count: > 0 } ? extensions : null);
        return new()
        {
            IsError = true,
            Content = [new TextContentBlock { Text = text }],
            StructuredContent = JsonSerializer.SerializeToElement(structured, TextOptions),
        };
    }

    /// <summary>The value as <see cref="Ok{T}"/>, or the outcome's error.</summary>
    public static CallToolResult From<T>(ApiOutcome<T> outcome, Func<T, string> summary) =>
        outcome.Error is { } error ? Error(error) : Ok(outcome.Value!, summary(outcome.Value!));

    /// <summary>A page as <see cref="Ok{T}"/>, summarized as "n of total <paramref name="what"/>".</summary>
    public static CallToolResult FromPage<T>(ApiOutcome<Page<T>> outcome, string what) =>
        From(outcome, page => $"{page.Items.Count} of {page.Total} {what} (from {page.Skip}).");

    /// <summary>The <see cref="McpError.Kind"/> of an error of <paramref name="kind"/>.</summary>
    public static string KindName(ApiErrorKind kind) => kind switch
    {
        ApiErrorKind.Invalid => "invalid",
        ApiErrorKind.NotFound => "notFound",
        ApiErrorKind.Conflict => "conflict",
        ApiErrorKind.Gone => "gone",
        ApiErrorKind.Unprocessable => "unprocessable",
        ApiErrorKind.BadGateway => "badGateway",
        ApiErrorKind.Unavailable => "unavailable",
        _ => "error",
    };

    public static string Label(ApiErrorKind kind) => kind switch
    {
        ApiErrorKind.Invalid => "Invalid arguments",
        ApiErrorKind.NotFound => "Not found",
        ApiErrorKind.Conflict => "Conflict",
        ApiErrorKind.Gone => "Expired",
        ApiErrorKind.Unprocessable => "Refused",
        ApiErrorKind.BadGateway => "Upstream failure",
        ApiErrorKind.Unavailable => "Not available",
        _ => "Error",
    };
}

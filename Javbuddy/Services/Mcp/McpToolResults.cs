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
/// <see cref="ApiError"/>, a tool error whose text says what went wrong in the tool's own terms
/// (<see cref="McpErrorWording"/>) and names what the error points at (the id a conflict names, the arguments that were
/// invalid).</summary>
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
    /// carries with a single value ("(albumId 12)") and the invalid arguments' names ("(arguments: take)"), on one line
    /// without control characters. Server paths aren't replaced here but where the <see cref="ApiError"/> is built, so a
    /// name with slashes in it is shown as it is. Text only, with no
    /// <c>structuredContent</c>: the tool's output schema describes its successful result, and the MCP spec asks
    /// structured content to conform to it, which some clients check on an error result too.</summary>
    public static CallToolResult Error(ApiError error)
    {
        var (message, arguments) = McpErrorWording.For(error);
        var extensions = error.Extensions?
            // Lists (a queue removal's ids) are for REST clients; their message names them.
            .Where(e => e.Value is string or IFormattable)
            .ToList();
        var details = new List<string>();
        if (extensions is { Count: > 0 })
        {
            details.Add(string.Join(", ", extensions.Select(e => $"{e.Key} {Convert.ToString(e.Value, CultureInfo.InvariantCulture)}")));
        }
        if (arguments.Count > 0)
        {
            details.Add($"arguments: {string.Join(", ", arguments)}");
        }
        var text = $"{Label(error.Kind)}: {message}{(details.Count > 0 ? $" ({string.Join("; ", details)})" : "")}";
        return new()
        {
            IsError = true,
            Content = [new TextContentBlock { Text = OneLine(text) }],
        };
    }

    /// <summary>The value as <see cref="Ok{T}"/>, or the outcome's error.</summary>
    public static CallToolResult From<T>(ApiOutcome<T> outcome, Func<T, string> summary) =>
        !outcome.IsSuccess ? Error(outcome.Error) : Ok(outcome.Value, summary(outcome.Value));

    /// <summary>A page as <see cref="Ok{T}"/>, summarized as "n of total <paramref name="what"/>".</summary>
    public static CallToolResult FromPage<T>(ApiOutcome<Page<T>> outcome, string what) =>
        From(outcome, page => $"{page.Items.Count} of {page.Total} {what} (from {page.Skip}).");

    /// <summary>The text with each control character, line break and invisible character that changes the reading
    /// direction as a space: names and codes in an error are the caller's or a website's.</summary>
    private static string OneLine(string text) => string.Create(text.Length, text, static (span, source) =>
    {
        for (var i = 0; i < source.Length; i++)
        {
            span[i] = IsUnwanted(source[i]) ? ' ' : source[i];
        }
    });

    private static bool IsUnwanted(char c) =>
        char.IsControl(c) || c is '\u2028' or '\u2029' or '\u061C' or '\u200E' or '\u200F' or (>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069');

    public static string Label(ApiErrorKind kind) => kind switch
    {
        ApiErrorKind.Invalid => "Invalid arguments",
        ApiErrorKind.NotFound => "Not found",
        ApiErrorKind.Conflict => "Conflict",
        ApiErrorKind.Gone => "Expired",
        ApiErrorKind.TooLarge => "Too large",
        ApiErrorKind.Unprocessable => "Refused",
        ApiErrorKind.BadGateway => "Upstream failure",
        ApiErrorKind.Unavailable => "Not available",
        _ => "Error",
    };
}

using System.Text.Encodings.Web;
using System.Text.Json;
using Javbuddy.Services.Api;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;

namespace Javbuddy.Services.Mcp;

/// <summary>Builds the tools' results: the contract record as structured content (serialized with the options the SDK
/// derives each tool's output schema from, so the two agree) plus two text blocks: a one-line summary first, then the same compact JSON for clients that forward only
/// <c>content</c> to the model (the MCP spec's fallback for structured content); or, for an
/// <see cref="ApiError"/>, a tool error whose text says what went wrong, with no server path in it.</summary>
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

    public static CallToolResult Error(ApiError error) => Error($"{Label(error.Kind)}: {ApiMappers.RedactPaths(error.Message)}");

    public static CallToolResult Error(string message) => new()
    {
        IsError = true,
        Content = [new TextContentBlock { Text = message }],
    };

    /// <summary>The value as <see cref="Ok{T}"/>, or the outcome's error.</summary>
    public static CallToolResult From<T>(ApiOutcome<T> outcome, Func<T, string> summary) =>
        outcome.Error is { } error ? Error(error) : Ok(outcome.Value!, summary(outcome.Value!));

    /// <summary>A page as <see cref="Ok{T}"/>, summarized as "n of total <paramref name="what"/>".</summary>
    public static CallToolResult FromPage<T>(ApiOutcome<Page<T>> outcome, string what) =>
        From(outcome, page => $"{page.Items.Count} of {page.Total} {what} (from {page.Skip}).");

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

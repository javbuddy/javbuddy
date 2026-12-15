using System.Text.Json;
using Javbuddy.Services.Api;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;

namespace Javbuddy.Services.Mcp;

/// <summary>Builds the tools' results: the contract record as structured content (serialized with the options the SDK
/// derives each tool's output schema from, so the two agree) plus a one-line text summary; or, for an
/// <see cref="ApiError"/>, a tool error whose text says what went wrong, with no server path in it.</summary>
public static class McpToolResults
{
    public static JsonSerializerOptions SerializerOptions => McpJsonUtilities.DefaultOptions;

    public static CallToolResult Ok<T>(T value, string summary) => new()
    {
        Content = [new TextContentBlock { Text = summary }],
        StructuredContent = JsonSerializer.SerializeToElement(value, SerializerOptions),
    };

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

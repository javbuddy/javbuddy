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

    /// <summary>The value, and <paramref name="summary"/> as one line, whatever names are in it: a title with a line break can't
    /// add a line of its own. The names are also cut, with <see cref="McpSummary.Name"/>, where the summary is built.</summary>
    public static CallToolResult Ok<T>(T value, string summary)
    {
        var structured = JsonSerializer.SerializeToElement(value, TextOptions);
        return new()
        {
            Content = [new TextContentBlock { Text = McpSummary.OneLine(summary) }, new TextContentBlock { Text = structured.GetRawText() }],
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
            Content = [new TextContentBlock { Text = McpSummary.OneLine(text) }],
        };
    }

    /// <summary>The value as <see cref="Ok{T}"/>, or the outcome's error.</summary>
    public static CallToolResult From<T>(ApiOutcome<T> outcome, Func<T, string> summary) =>
        From(outcome, value => value, summary);

    /// <summary>What <paramref name="map"/> makes of the value, for a tool that answers less than the shared operation, or the
    /// outcome's error. The summary is still about the whole value.</summary>
    public static CallToolResult From<T, TResult>(ApiOutcome<T> outcome, Func<T, TResult> map, Func<T, string> summary) =>
        !outcome.IsSuccess ? Error(outcome.Error) : Ok(map(outcome.Value), summary(outcome.Value));

    /// <summary>A page as <see cref="Ok{T}"/>, summarized as "n of total movies"; <paramref name="what"/> is one item
    /// ("movie"). The <paramref name="note"/>, if any, is only in the summary.</summary>
    public static CallToolResult FromPage<T>(ApiOutcome<Page<T>> outcome, string what, string? note = null) =>
        From(outcome, page => McpSummary.WithNote(PageSummary(page, what), note));

    /// <summary>The same as an <see cref="McpPage{T}"/>, with the note about the watch history, if any, in both.</summary>
    public static CallToolResult FromWatchPage<T>(ApiOutcome<Page<T>> outcome, string what, string? watchHistoryNote, string? note = null) =>
        !outcome.IsSuccess
            ? Error(outcome.Error)
            : Ok(
                new McpPage<T>(outcome.Value.Items, outcome.Value.Total, outcome.Value.Skip, outcome.Value.Take, watchHistoryNote),
                McpSummary.WithNote(McpSummary.WithNote(PageSummary(outcome.Value, what), note), watchHistoryNote));

    private static string PageSummary<T>(Page<T> page, string what) => $"{page.Items.Count} of {McpSummary.Count(page.Total, what)} (from {page.Skip}).";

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

using System.Text.Json;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Javbuddy.Services.Mcp;

/// <summary>Names the arguments a call sent that its tool doesn't have, at the end of the result's first text (a
/// success's summary line, or an error), so that a misspelled filter doesn't go unnoticed. The call itself isn't
/// refused, since some clients add arguments of their own to every call, and <c>structuredContent</c> stays as it is.
/// Registered outside the filters that answer errors, so theirs get the note too.</summary>
public static class McpUnknownArgumentFilter
{
    /// <summary>What n8n adds to a tool call by itself; never mentioned. Its AI Agent puts the item it got as input
    /// under the model's arguments and adds <c>toolCallId</c> (<c>mergedJson</c> in
    /// packages/core/src/execution-engine/requests-response.ts). Behind its chat, that item has <c>action</c>,
    /// <c>sessionId</c>, <c>chatInput</c> and optionally <c>metadata</c> (packages/frontend/@n8n/chat/src/api/message.ts),
    /// and <c>files</c> for an upload (packages/@n8n/nodes-langchain/nodes/trigger/ChatTrigger/ChatTrigger.node.ts).
    /// Since January 2026 its MCP Client Tool drops what the input schema doesn't have
    /// (packages/@n8n/nodes-langchain/nodes/mcp/shared/runtime.ts); older versions send all of it. All in
    /// github.com/n8n-io/n8n, read at commit 75c7ff17e2c8.</summary>
    public static readonly IReadOnlySet<string> AddedByN8n =
        new HashSet<string> { "toolCallId", "sessionId", "action", "chatInput", "metadata", "files" };

    private const int MaxNames = 5;
    private const int MaxNameLength = 40;

    public static McpRequestHandler<CallToolRequestParams, CallToolResult> Apply(McpRequestHandler<CallToolRequestParams, CallToolResult> next) =>
        async (context, ct) =>
        {
            // Read before the call: a filter further in replaces the arguments.
            var note = context.MatchedPrimitive is McpServerTool tool && context.Params?.Arguments is { Count: > 0 } arguments
                ? Note(tool.ProtocolTool, arguments)
                : null;
            var result = await next(context, ct);
            if (note is not null)
            {
                Append(result, note);
            }
            return result;
        };

    /// <summary>"Ignored unknown arguments: statuss (did you mean status?)." for the names in
    /// <paramref name="arguments"/> that <paramref name="tool"/> doesn't have, or null when there are none to mention. A name is the caller's text,
    /// so only its ASCII letters, digits, _ and - are shown, cut to 40 characters, and at most 5 names; the others, and
    /// names with nothing left to show or that look like one already shown, are counted. One that then looks like an
    /// argument the tool has is said to have extra characters. An argument that was sent too (other than as null) is never suggested.</summary>
    public static string? Note(Tool tool, IDictionary<string, JsonElement> arguments)
    {
        var known = tool.InputSchema.TryGetProperty("properties", out var properties)
            ? properties.EnumerateObject().Select(p => p.Name).ToHashSet()
            : [];
        var unknown = arguments.Keys.Where(name => !known.Contains(name) && !AddedByN8n.Contains(name)).ToList();
        if (unknown.Count == 0)
        {
            return null;
        }

        var shown = unknown
            .Select(Clean)
            .Where(name => name.Length > 0)
            .Distinct()
            .Take(MaxNames)
            .Select(Show)
            .ToList();
        var rest = unknown.Count - shown.Count;
        if (shown.Count == 0)
        {
            return $"Ignored {rest} unknown argument{(rest == 1 ? "" : "s")}.";
        }
        return $"Ignored unknown arguments: {string.Join(", ", shown)}{(rest > 0 ? $", and {rest} more" : "")}.";

        // "status " is not status: shown as status, it would say that the tool's own argument was ignored.
        string Show(string name) =>
            known.Contains(name) ? $"{name} with extra characters in its name"
            : Suggest(name, known) is { } match && !IsGiven(match) ? $"{name} (did you mean {match}?)"
            : name;

        bool IsGiven(string name) => arguments.TryGetValue(name, out var value) && value.ValueKind != JsonValueKind.Null;
    }

    /// <summary>Puts <paramref name="note"/> at the end of the first text block, or in a text block of its own when the
    /// result has none.</summary>
    public static void Append(CallToolResult result, string note)
    {
        if (result.Content.OfType<TextContentBlock>().FirstOrDefault() is { } text)
        {
            text.Text = text.Text.Length == 0 ? note : $"{text.Text} {note}";
        }
        else
        {
            result.Content = [.. result.Content, new TextContentBlock { Text = note }];
        }
    }

    private static string Clean(string name) =>
        string.Concat(name.Where(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-').Take(MaxNameLength));

    /// <summary>The one argument in <paramref name="known"/> that <paramref name="name"/> is a likely misspelling of,
    /// or null when there is none or more than one. Case, _ and - don't count (movie_id is movieId); beyond that one
    /// letter may differ per three, and never more than two.</summary>
    private static string? Suggest(string name, IEnumerable<string> known)
    {
        var simple = Simplify(name);
        var close = known.Where(k =>
        {
            var other = Simplify(k);
            var allowed = Math.Min(Math.Min(simple.Length, other.Length) / 3, 2);
            return Math.Abs(simple.Length - other.Length) <= allowed && Distance(simple, other) <= allowed;
        }).Take(2).ToList();
        return close.Count == 1 ? close[0] : null;
    }

    private static string Simplify(string name) => name.Replace("_", "").Replace("-", "").ToLowerInvariant();

    // The Levenshtein distance, with two swapped neighbors as one edit.
    private static int Distance(string a, string b)
    {
        var d = new int[a.Length + 1, b.Length + 1];
        for (var i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (var j = 0; j <= b.Length; j++) d[0, j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            for (var j = 1; j <= b.Length; j++)
            {
                d[i, j] = Math.Min(Math.Min(d[i - 1, j], d[i, j - 1]) + 1, d[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1])
                {
                    d[i, j] = Math.Min(d[i, j], d[i - 2, j - 2] + 1);
                }
            }
        }
        return d[a.Length, b.Length];
    }
}

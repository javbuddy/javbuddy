using System.Text.Json;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Javbuddy.Services.Mcp;

/// <summary>Names the arguments a call sent that its tool doesn't have (<see cref="McpUnknownArguments"/>), at the end of the
/// result's first text (a success's summary line, or an error), so that a misspelled filter doesn't go unnoticed. The call
/// itself isn't refused for them, since some clients add arguments of their own to every call, and <c>structuredContent</c>
/// stays as it is. The ones a tool does refuse are in <see cref="McpArgumentFilter"/>'s error instead. Registered outside the
/// filters that answer errors, so theirs get the note too.</summary>
public static class McpUnknownArgumentFilter
{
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
    /// <paramref name="arguments"/> that <paramref name="tool"/> doesn't have and doesn't refuse, or null when there are none to
    /// mention. At most 5 names are shown; the others, and names with nothing left to show or that look like one already shown,
    /// are counted. One that looks like an argument the tool has is said to have extra characters.</summary>
    public static string? Note(Tool tool, IDictionary<string, JsonElement> arguments)
    {
        var unknown = McpUnknownArguments.Find(tool, arguments).Where(a => !a.IsRefused).ToList();
        if (unknown.Count == 0)
        {
            return null;
        }

        var shown = unknown
            .Where(a => a.Name.Length > 0)
            .DistinctBy(a => a.Name)
            .Take(McpUnknownArguments.MaxNames)
            .Select(a => a.LooksKnown || a.Suggestions.Count == 0 ? a.Shown : $"{a.Shown} (did you mean {McpUnknownArguments.Either(a.Suggestions)}?)")
            .ToList();
        var rest = unknown.Count - shown.Count;
        if (shown.Count == 0)
        {
            return $"Ignored {rest} unknown argument{(rest == 1 ? "" : "s")}.";
        }
        return $"Ignored unknown arguments: {string.Join(", ", shown)}{(rest > 0 ? $", and {rest} more" : "")}.";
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
}

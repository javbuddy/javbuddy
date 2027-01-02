using System.Text.Json;
using System.Text.RegularExpressions;
using ModelContextProtocol.Protocol;

namespace Javbuddy.Services.Mcp;

/// <summary>Finds the arguments a call sent that its tool doesn't have, and the tool's own ones they resemble. A tool that
/// changes something refuses a call with such a near miss (<see cref="McpArgumentFilter"/>), since it would apply only half
/// of the request; all others are ignored and named in the answer (<see cref="McpUnknownArgumentFilter"/>).</summary>
public static partial class McpUnknownArguments
{
    /// <summary>What n8n adds to a tool call by itself; never mentioned and never a reason to refuse. Its AI Agent puts the
    /// item it got as input under the model's arguments and adds <c>toolCallId</c> (<c>mergedJson</c> in
    /// packages/core/src/execution-engine/requests-response.ts). Behind its chat, that item has <c>action</c>,
    /// <c>sessionId</c>, <c>chatInput</c> and optionally <c>metadata</c> (packages/frontend/@n8n/chat/src/api/message.ts),
    /// and <c>files</c> for an upload (packages/@n8n/nodes-langchain/nodes/trigger/ChatTrigger/ChatTrigger.node.ts).
    /// Since January 2026 its MCP Client Tool drops what the input schema doesn't have
    /// (packages/@n8n/nodes-langchain/nodes/mcp/shared/runtime.ts); older versions send all of it. All in
    /// github.com/n8n-io/n8n, read at commit 75c7ff17e2c8.</summary>
    public static readonly IReadOnlySet<string> AddedByN8n =
        new HashSet<string> { "toolCallId", "sessionId", "action", "chatInput", "metadata", "files" };

    /// <summary>How many unknown names a text shows at most; the others are counted.</summary>
    public const int MaxNames = 5;

    private const int MaxNameLength = 40;

    /// <summary>The unknown arguments in <paramref name="arguments"/>, in the order they were sent, without what n8n adds.</summary>
    public static IReadOnlyList<McpUnknownArgument> Find(Tool tool, IDictionary<string, JsonElement> arguments)
    {
        var known = Known(tool, arguments);
        var names = known.Select(k => k.Name).ToHashSet();
        var changesSomething = tool.Annotations?.ReadOnlyHint != true;
        return
        [
            .. arguments.Where(a => !names.Contains(a.Key) && !AddedByN8n.Contains(a.Key)).Select(a =>
            {
                var name = Clean(a.Key);
                var suggestions = Suggest(name, a.Value, known);
                // A null asks for nothing, so nothing of the request is lost by ignoring it.
                return new McpUnknownArgument(name, names.Contains(name), suggestions, changesSomething && suggestions.Count > 0 && a.Value.ValueKind != JsonValueKind.Null);
            }),
        ];
    }

    /// <summary>An argument the tool has, with what every unknown name is compared to, worked out once per call.</summary>
    private sealed record KnownArgument(string Name, string Simple, IReadOnlyList<string> Words, bool IsYesNo, bool IsRequired, bool IsSent);

    private static List<KnownArgument> Known(Tool tool, IDictionary<string, JsonElement> arguments)
    {
        if (!tool.InputSchema.TryGetProperty("properties", out var properties))
        {
            return [];
        }
        var required = tool.InputSchema.TryGetProperty("required", out var names) ? names.EnumerateArray().Select(n => n.GetString()!).ToHashSet() : [];
        return
        [
            .. properties.EnumerateObject().Select(p => new KnownArgument(
                p.Name,
                Simplify(p.Name),
                [.. Word().Matches(p.Name).Select(w => w.Value.ToLowerInvariant())],
                McpArgumentTypes.SchemaType(p.Value) == "boolean",
                required.Contains(p.Name),
                arguments.TryGetValue(p.Name, out var value) && value.ValueKind != JsonValueKind.Null)),
        ];
    }

    /// <summary>"a", "a or b", "a, b or c".</summary>
    public static string Either(IReadOnlyList<string> names) =>
        names.Count == 1 ? names[0] : $"{string.Join(", ", names.SkipLast(1))} or {names[^1]}";

    private static string Clean(string name) =>
        string.Concat(name.Where(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-').Take(MaxNameLength));

    /// <summary>The arguments in <paramref name="known"/> that <paramref name="name"/> resembles most and that weren't sent, all of
    /// them when several do equally. None when a required one it resembles as much was sent: <paramref name="name"/> then most
    /// likely repeats that one. A yes/no argument only counts when <paramref name="value"/> can be a yes or no, or
    /// when only case, _ or - differ.</summary>
    private static List<string> Suggest(string name, JsonElement value, List<KnownArgument> known)
    {
        var simple = Simplify(name);
        if (simple.Length == 0)
        {
            return [];
        }
        var closest = known
            .Select(k => (Argument: k, Rank: Rank(simple, k)))
            .Where(k => k.Rank is { } rank && (!k.Argument.IsYesNo || rank.Kind == 0 || CanBeYesNo(value)))
            .GroupBy(k => k.Rank!.Value, k => k.Argument)
            .MinBy(g => g.Key)?
            .ToList() ?? [];
        return closest.Any(k => k.IsSent && k.IsRequired) ? [] : [.. closest.Where(k => !k.IsSent).Select(k => k.Name)];
    }

    // "true" in quotes doesn't bind, but is meant as one; the error for a wrong type says to leave the quotes out.
    private static bool CanBeYesNo(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.True or JsonValueKind.False or JsonValueKind.Null => true,
        JsonValueKind.String => value.ValueEquals("true") || value.ValueEquals("false"),
        _ => false,
    };

    /// <summary>How well <paramref name="simple"/> resembles the argument <paramref name="known"/>, lowest first, or null when it
    /// doesn't. Case, _ and - don't count (movie_id is movieId). Then come a plural s more or less, some of the argument's words
    /// in their order (parentId for parentTagId), the same with plurals (tags for addTagIds), and a misspelling: one letter
    /// per three may differ, never more than two and never the first, since weightCm isn't heightCm.</summary>
    private static (int Kind, int Difference)? Rank(string simple, KnownArgument known)
    {
        var other = known.Simple;
        if (simple == other) return (0, 0);
        if (simple == $"{other}s" || other == $"{simple}s") return (1, 0);

        // A bare id names no thing: it can be movieId, but says nothing about parentTagId.
        if (known.Words.Count == 2 || simple is not ("id" or "ids"))
        {
            if (IsMadeOf(simple, known.Words, plurals: false)) return (2, 0);
            if (IsMadeOf(simple, known.Words, plurals: true)) return (3, 0);
        }

        // The cheap checks first: a call can hold any number of unknown names.
        var allowed = Math.Min(Math.Min(simple.Length, other.Length) / 3, 2);
        if (simple[0] != other[0] || Math.Abs(simple.Length - other.Length) > allowed)
        {
            return null;
        }
        var distance = McpCloseNames.Distance(simple, other);
        return distance <= allowed ? (4, distance) : null;
    }

    /// <summary>Whether <paramref name="text"/> is some of <paramref name="words"/> in their order, one after the other. It needn't
    /// be split itself, so parentid is found as well as parentId.</summary>
    private static bool IsMadeOf(ReadOnlySpan<char> text, IReadOnlyList<string> words, bool plurals, int from = 0)
    {
        if (text.Length == 0)
        {
            return true;
        }
        for (var i = from; i < words.Count; i++)
        {
            var word = plurals && words[i].Length > 2 ? words[i].TrimEnd('s') : words[i];
            if (!text.StartsWith(word, StringComparison.Ordinal))
            {
                continue;
            }
            var rest = text[word.Length..];
            if (IsMadeOf(rest, words, plurals, i + 1) || (plurals && rest.StartsWith("s", StringComparison.Ordinal) && IsMadeOf(rest[1..], words, plurals, i + 1)))
            {
                return true;
            }
        }
        return false;
    }

    private static string Simplify(string name) => name.Replace("_", "").Replace("-", "").ToLowerInvariant();

    [GeneratedRegex("[A-Z]?[a-z0-9]+|[A-Z]+(?![a-z])")]
    private static partial Regex Word();
}

/// <summary>An argument its tool doesn't have. <paramref name="Name"/> is the caller's text, so it holds only its ASCII letters,
/// digits, _ and -, cut to 40 characters, and is empty when it has none. <paramref name="LooksKnown"/>: it then reads as an
/// argument the tool has. <paramref name="Suggestions"/>: the tool's own arguments it resembles most and that weren't sent.
/// <paramref name="IsRefused"/>: the tool refuses the call because of it.</summary>
public sealed record McpUnknownArgument(string Name, bool LooksKnown, IReadOnlyList<string> Suggestions, bool IsRefused)
{
    /// <summary>The name as a text shows it. "status " is not status: shown as status, it would say that the tool's own
    /// argument is unknown.</summary>
    public string Shown => LooksKnown ? $"{Name} with extra characters in its name" : Name;
}

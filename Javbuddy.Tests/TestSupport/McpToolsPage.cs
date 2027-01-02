using System.Reflection;
using System.Text;
using Javbuddy.Services.Mcp;
using Javbuddy.Startup;
using ModelContextProtocol.Server;

namespace Javbuddy.Tests.TestSupport;

/// <summary>The part of docs/mcp-tools.md that is made from the registered tools: a table for each tool class, a row for
/// each tool.</summary>
internal static class McpToolsPage
{
    public const string Start = "<!-- tools:start (made from the code, see \"Contract snapshots\" in CONTRIBUTING.md; don't edit by hand) -->";
    public const string End = "<!-- tools:end -->";

    /// <summary>The heading of each tool class' table. A new class needs one here.</summary>
    private static readonly Dictionary<Type, string> Headings = new()
    {
        [typeof(McpSystemTools)] = "Javbuddy itself",
        [typeof(McpStatisticsTools)] = "Library statistics",
        [typeof(McpMovieTools)] = "Finding movies and scenes",
        [typeof(McpMovieWriteTools)] = "Changing movies",
        [typeof(McpLibraryTools)] = "Actors, tags, the r18.dev catalog and Discover",
        [typeof(McpLibraryWriteTools)] = "Changing actors and tags",
        [typeof(McpActorPhotoTools)] = "Actor photos",
        [typeof(McpDownloadTools)] = "Releases and downloads",
        [typeof(McpDownloadDestructiveTools)] = "Grabbing releases and removing downloads",
        [typeof(McpLibraryDestructiveTools)] = "Deleting, merging and ignoring",
        [typeof(McpActorPhotoDestructiveTools)] = "Deleting actor photos",
        [typeof(McpWatchHistoryTools)] = "Watch history",
    };

    /// <summary>Where a full stop doesn't end the sentence.</summary>
    private static readonly string[] Abbreviations = ["e.g.", "i.e.", "etc.", "incl.", "vs.", "approx.", "no."];

    /// <param name="NeededSetting">The setting the tool is only offered with (<c>Mcp__AllowDestructive</c>); null for none.</param>
    public sealed record Tool(string Name, string Description, bool ReadOnly, string? NeededSetting);

    /// <summary>The tables, in the order the classes are registered and the tools are declared. Fails for a tool of no
    /// registered class and for a class without a heading.</summary>
    public static string Tables(IReadOnlyList<Tool> tools)
    {
        var groups = McpEndpoints.ToolTypes.Concat(McpEndpoints.DestructiveToolTypes).Concat(McpEndpoints.WatchHistoryToolTypes)
            .Select(type => (Type: type, Names: ToolNames(type)))
            .ToList();
        Assert.Equal(groups.SelectMany(g => g.Names).Order(), tools.Select(t => t.Name).Order());

        var page = new StringBuilder();
        foreach (var (type, names) in groups)
        {
            Assert.True(Headings.TryGetValue(type, out var heading), $"Give {type.Name} a heading in {nameof(McpToolsPage)}.{nameof(Headings)}.");
            page.Append($"### {heading}\n\n| Tool | What it does | Access |\n|---|---|---|\n");
            foreach (var name in names)
            {
                page.Append(Row(tools.Single(t => t.Name == name))).Append('\n');
            }
            page.Append('\n');
        }
        return page.ToString().TrimEnd('\n');
    }

    public static string Row(Tool tool)
    {
        var access = tool.NeededSetting is { } setting ? $"needs `{setting}`" : tool.ReadOnly ? "read" : "write";
        return $"| `{tool.Name}` | {Cell(FirstSentence(tool.Description))} | {access} |";
    }

    /// <summary>The text up to the first full stop, question or exclamation mark with a space or nothing after it. One
    /// between brackets or quotes, or in an abbreviation, doesn't count. The next sentence may start in lower case, with
    /// an argument's name.</summary>
    public static string FirstSentence(string text)
    {
        var brackets = 0;
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            switch (text[i])
            {
                case '(' or '[':
                    brackets++;
                    break;
                case ')' or ']':
                    brackets--;
                    break;
                case '"':
                    quoted = !quoted;
                    break;
                case '.' or '?' or '!' when brackets <= 0 && !quoted && (i + 1 == text.Length || char.IsWhiteSpace(text[i + 1])):
                    var word = text[(text.LastIndexOfAny([' ', '\n'], i) + 1)..(i + 1)];
                    if (i + 1 == text.Length || !Abbreviations.Contains(word, StringComparer.OrdinalIgnoreCase)) return text[..(i + 1)];
                    break;
            }
        }
        return text;
    }

    /// <summary>The text as a cell of a Markdown table: on one line, its special characters shown as they are.</summary>
    public static string Cell(string text)
    {
        var cell = new StringBuilder();
        foreach (var c in string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)))
        {
            if (c is '\\' or '|' or '<' or '*' or '`' or '[') cell.Append('\\');
            cell.Append(c);
        }
        return cell.ToString();
    }

    private static List<string> ToolNames(Type type) =>
    [
        .. type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .OrderBy(method => method.MetadataToken)
            .Select(method => method.GetCustomAttribute<McpServerToolAttribute>()?.Name)
            .OfType<string>(),
    ];
}

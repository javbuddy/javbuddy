using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Javbuddy.Tests.TestSupport;

/// <summary>Compares a description of a public contract with the copy committed under <c>Javbuddy.Tests/Snapshots/</c>,
/// and says of each difference whether docs/compatibility.md allows it within a major version. Prose and order aren't
/// part of the contract, so <see cref="Normalize"/> takes them out of both.</summary>
internal static class ContractSnapshot
{
    public const string UpdateVariable = "JAVBUDDY_UPDATE_SNAPSHOTS";

    private const string UpdateCommand =
        UpdateVariable + "=1 dotnet test Javbuddy.Tests/Javbuddy.Tests.csproj --filter \"FullyQualifiedName~ContractSnapshotTests\"";

    private static readonly JsonSerializerOptions Written = new()
    {
        WriteIndented = true,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Objects whose members each stand on their own, so one more changes nothing for a client. A new member of
    /// any other object (a <c>maximum</c>, a <c>requestBody</c>) says something new about what was there already. So does a
    /// new status code: docs/compatibility.md allows one only for a request that wasn't accepted before.</summary>
    private static readonly HashSet<string> Collections = ["paths", "schemas", "securitySchemes", "properties", "content", "tools", "destructiveTools", "watchHistoryTools", "prompts", "descendingByDefault"];

    /// <summary>Limits on what a request may hold. Raising an upper one, lowering a lower one or dropping either takes
    /// nothing from a client; a new one on something that was there already does.</summary>
    private static readonly HashSet<string> UpperLimits = ["maximum", "maxItems", "maxLength"];
    private static readonly HashSet<string> LowerLimits = ["minimum", "minItems", "minLength"];

    /// <summary>What a schema or an operation leaves out when it's empty.</summary>
    private static readonly HashSet<string> LeftOutWhenEmpty = ["properties", "parameters", "required"];

    /// <summary>Fails when <paramref name="current"/> differs from the committed file, or rewrites the file when
    /// <see cref="UpdateVariable"/> is 1, which CI refuses.</summary>
    public static void Verify(string fileName, JsonNode current)
    {
        current = Normalize(current)!;
        var path = Path.Combine(RepositoryRoot.Find(), "Javbuddy.Tests", "Snapshots", fileName);
        if (IsUpdate())
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, current.ToJsonString(Written) + "\n");
            return;
        }

        Assert.True(File.Exists(path), $"Javbuddy.Tests/Snapshots/{fileName} is missing. Write it with:\n  {UpdateCommand}");
        var committed = Normalize(JsonNode.Parse(File.ReadAllText(path)))!;
        if (!JsonNode.DeepEquals(committed, current))
        {
            Assert.Fail(Message(fileName, Compare(committed, current)));
        }
    }

    /// <summary>As <see cref="Verify"/> for the part of a documentation page that is made from the contract: what stands
    /// between <paramref name="start"/> and <paramref name="end"/>, each on a line of its own. The rest of the page is
    /// written by hand and stays as it is.</summary>
    /// <param name="page">The page's path in the repository.</param>
    public static void VerifyPagePart(string page, string start, string end, string current)
    {
        var path = Path.Combine(RepositoryRoot.Find(), page);
        Assert.True(File.Exists(path), $"{page} is missing. Restore it: only the part between \"{start}\" and \"{end}\" can be written by a test.");
        var text = File.ReadAllText(path).ReplaceLineEndings("\n");
        var updated = ReplacePagePart(text, start, end, current);
        Assert.True(updated is not null, $"{page} must have \"{start}\" and after it \"{end}\", each once and on a line of its own.");
        if (IsUpdate())
        {
            File.WriteAllText(path, updated);
            return;
        }

        if (updated != text)
        {
            var (old, now) = (text.Split('\n'), updated!.Split('\n'));
            Assert.Fail($"{page} differs from the app.\n\nNOT ON THE PAGE:\n{Lines(now.Except(old))}\n\nONLY ON THE PAGE:\n{Lines(old.Except(now))}\n\n"
                + $"EXPECTED between \"{start}\" and \"{end}\":\n\n{current}\n\nWrite it with:\n  {UpdateCommand}");
        }
    }

    /// <summary>The page with <paramref name="part"/> between the two marker lines, a blank line around it; null when a
    /// marker is missing, there twice or in the wrong order.</summary>
    public static string? ReplacePagePart(string page, string start, string end, string part)
    {
        var lines = page.Split('\n');
        var (from, to) = (Array.IndexOf(lines, start), Array.IndexOf(lines, end));
        return from < 0 || to < from || Array.LastIndexOf(lines, start) != from || Array.LastIndexOf(lines, end) != to
            ? null
            : string.Join('\n', [.. lines[..(from + 1)], "", part, "", .. lines[to..]]);
    }

    private static bool IsUpdate()
    {
        if (Environment.GetEnvironmentVariable(UpdateVariable) != "1") return false;
        Assert.True(string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CI")), $"{UpdateVariable} is set in CI, where snapshots are only compared.");
        return true;
    }

    private static string Message(string fileName, Differences differences)
    {
        var text = $"The public contract differs from Javbuddy.Tests/Snapshots/{fileName}.\n";
        if (differences.Breaking.Count > 0)
        {
            text += $"\nREMOVED OR CHANGED. A renamed field shows as one removed and one added. This breaks clients, and docs/compatibility.md rules it out within a major version, unless clients can't notice: a request field is no longer required, a response field is never null any more, a new status code only answers requests that were refused before, a new limit belongs to a route that is new too, or only a schema's name changed. Otherwise undo it:\n{Lines(differences.Breaking)}\n";
        }
        if (differences.Allowed.Count > 0)
        {
            text += $"\nADDED OR LOOSENED. Fine to accept in a minor release:\n{Lines(differences.Allowed)}\n";
        }
        return text + $"\nIf every difference is intended, update the file, check its git diff and commit it with your change:\n  {UpdateCommand}";
    }

    private static string Lines(IEnumerable<string> differences) => string.Join('\n', differences.Select(d => "  - " + d));

    /// <summary>The node without prose and tags, its members and lists sorted.</summary>
    public static JsonNode? Normalize(JsonNode? node) => node switch
    {
        JsonObject members => new JsonObject(members
            .Where(m => !IsProse(m.Key, m.Value))
            .OrderBy(m => m.Key, StringComparer.Ordinal)
            // A default is a value a client gets, so a list in one keeps its order.
            .Select(m => KeyValuePair.Create(m.Key, m is { Key: "default", Value: JsonArray list } ? list.DeepClone() : Normalize(m.Value)))),
        JsonArray items => new JsonArray([.. items.Select(Normalize).OrderBy(Text, StringComparer.Ordinal)]),
        _ => node?.DeepClone(),
    };

    /// <summary>A field that happens to be called "description" or "tags" holds a schema, an object, and stays.</summary>
    private static bool IsProse(string key, JsonNode? value) =>
        (key is "summary" or "description" && value is JsonValue) || (key is "tags" && value is JsonArray);

    /// <param name="Allowed">Additions and loosened limits.</param>
    public sealed record Differences(List<string> Breaking, List<string> Allowed);

    /// <summary>What changed between two normalized nodes, each difference once, at the outermost place it shows.</summary>
    public static Differences Compare(JsonNode before, JsonNode after)
    {
        var differences = new Differences([], []);
        Compare("", "", "", before, after, differences);
        return differences;
    }

    private static void Compare(string where, string parentKey, string key, JsonNode? before, JsonNode? after, Differences differences)
    {
        if (before is JsonObject old && after is JsonObject now)
        {
            // Only a request refuses fields it doesn't list, and only the arguments of an MCP tool or prompt are an input schema.
            var isInput = now["additionalProperties"] is JsonValue open && open.GetValueKind() == JsonValueKind.False || key == "inputSchema";
            foreach (var name in old.Select(m => m.Key).Union(now.Select(m => m.Key)).Order(StringComparer.Ordinal))
            {
                var place = where.Length == 0 ? name : $"{where} > {name}";
                var had = old.TryGetPropertyValue(name, out var oldValue);
                var has = now.TryGetPropertyValue(name, out var newValue);
                if (LeftOutWhenEmpty.Contains(name) && (oldValue ?? newValue) is JsonArray or JsonObject)
                {
                    JsonNode empty = (oldValue ?? newValue) is JsonArray ? new JsonArray() : new JsonObject();
                    (oldValue, newValue, had, has) = (oldValue ?? empty, newValue ?? empty, true, true);
                }

                // Under a collection "maximum" is a field's name, not a limit.
                if (had && !Collections.Contains(key) && IsLoosened(name, oldValue, newValue))
                {
                    differences.Allowed.Add($"{place}: {(has ? $"loosened from {Short(oldValue)} to {Short(newValue)}" : $"removed (was {Short(oldValue)})")}");
                }
                else if (!has)
                {
                    differences.Breaking.Add($"{place}: removed (was {Short(oldValue)})");
                }
                else if (!had)
                {
                    // A path's members are its methods.
                    var standsAlone = Collections.Contains(key) || parentKey == "paths";
                    (standsAlone ? differences.Allowed : differences.Breaking).Add($"{place}: added {Short(newValue)}");
                }
                else if (name is "required" or "enum" or "parameters" && oldValue is JsonArray oldItems && newValue is JsonArray newItems)
                {
                    CompareLists(place, name, isInput, oldItems, newItems, differences);
                }
                else
                {
                    Compare(place, key, name, oldValue, newValue, differences);
                }
            }
        }
        else if (before is JsonArray oldParts && after is JsonArray newParts && oldParts.Count == newParts.Count && oldParts.Concat(newParts).All(part => part is JsonObject))
        {
            // The alternatives of a oneOf, in the same order on both sides since they're sorted.
            for (var i = 0; i < oldParts.Count; i++)
            {
                Compare($"{where}[{i}]", parentKey, key, oldParts[i], newParts[i], differences);
            }
        }
        else if (!JsonNode.DeepEquals(before, after))
        {
            differences.Breaking.Add($"{where}: changed from {Short(before)} to {Short(after)}");
        }
    }

    private static bool IsLoosened(string name, JsonNode? before, JsonNode? after)
    {
        if (!(UpperLimits.Contains(name) || LowerLimits.Contains(name)) || before?.GetValueKind() != JsonValueKind.Number)
        {
            return false;
        }
        return after is null || after.GetValueKind() == JsonValueKind.Number
            && Math.Sign(Number(after).CompareTo(Number(before))) == (UpperLimits.Contains(name) ? 1 : -1);

        static decimal Number(JsonNode node) => decimal.Parse(node.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture);
    }

    private static void CompareLists(string where, string key, bool isInput, JsonArray before, JsonArray after, Differences differences)
    {
        var old = before.ToDictionary(ItemName);
        var now = after.ToDictionary(ItemName);
        foreach (var name in old.Keys.Union(now.Keys))
        {
            if (!now.TryGetValue(name, out var newItem))
            {
                differences.Breaking.Add($"{where}: {name} removed");
            }
            else if (!old.TryGetValue(name, out var oldItem))
            {
                var nowNeeded = key == "required" ? isInput : newItem is JsonObject parameter && parameter["required"]?.GetValue<bool>() == true;
                (nowNeeded ? differences.Breaking : differences.Allowed).Add($"{where}: {name} added{(nowNeeded ? ", so a request without it is now refused" : "")}");
            }
            else
            {
                Compare($"{where} > {name}", key, name, oldItem, newItem, differences);
            }
        }
    }

    private static string ItemName(JsonNode? item) => item is JsonObject parameter ? $"{parameter["name"]} ({parameter["in"]})" : Text(item);

    private static string Text(JsonNode? node) => node?.ToJsonString(Compact) ?? "null";

    private static readonly JsonSerializerOptions Compact = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static string Short(JsonNode? node) => Text(node) is { Length: > 160 } text ? text[..160] + "..." : Text(node);
}

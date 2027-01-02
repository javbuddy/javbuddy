using System.Text.Json;
using Javbuddy.Services.Api;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Javbuddy.Services.Mcp;

/// <summary>Checks a call's arguments against its tool before the tool runs, and refuses it with one invalid-arguments
/// tool error that names everything wrong at once: the required arguments left out (<see cref="McpRequiredArguments"/>),
/// for a tool that isn't read-only the names that are almost right (<see cref="McpUnknownArguments"/>), the values a closed
/// set doesn't have (<see cref="McpEnumArguments"/>) and those of a wrong type (<see cref="McpArgumentTypes"/>). The SDK's
/// binding would answer only "An error occurred invoking …". Any other argument the tool doesn't have is left alone
/// (<see cref="McpUnknownArgumentFilter"/>).</summary>
public static class McpArgumentFilter
{
    public static McpRequestHandler<CallToolRequestParams, CallToolResult> Apply(McpRequestHandler<CallToolRequestParams, CallToolResult> next) =>
        async (context, ct) =>
        {
            if (context.MatchedPrimitive is McpServerTool tool)
            {
                var checkedArguments = Check(tool, context.Params?.Arguments);
                if (!checkedArguments.IsSuccess)
                {
                    return McpToolResults.Error(checkedArguments.Error);
                }
                context.Params?.Arguments = checkedArguments.Value;
            }
            return await next(context, ct);
        };

    /// <summary>The arguments to call <paramref name="tool"/> with, each enum value spelled as its schema lists it, or
    /// the error that names every argument that is missing or wrong: the missing ones first, then the names that are almost
    /// right, then the wrong values.</summary>
    public static ApiOutcome<IDictionary<string, JsonElement>> Check(McpServerTool tool, IDictionary<string, JsonElement>? sent)
    {
        var arguments = sent is null ? [] : new Dictionary<string, JsonElement>(sent);
        var (nearMisses, otherwise) = NearMisses(tool.ProtocolTool, arguments);
        // delete_movie with id lacks movieId and has an unknown id, but that is one mistake: only the near miss is named.
        var meant = nearMisses.Where(n => n.Suggestions.Count == 1).Select(n => n.Suggestions[0]).ToHashSet();
        var missing = McpRequiredArguments.Check(tool.ProtocolTool, arguments, meant);
        // A missing argument (also one sent as null) is only named as missing, or as meant.
        var present = arguments.Where(a => !meant.Contains(a.Key) && missing?.FieldErrors?.ContainsKey(a.Key) != true).ToDictionary();

        var notInSet = McpEnumArguments.Normalize(tool.ProtocolTool.InputSchema, present);
        var wrongType = McpArgumentTypes.Check(tool, present.Where(a => !notInSet.ContainsKey(a.Key)));
        if (missing is null && nearMisses.Count == 0 && notInSet.Count == 0 && wrongType.Count == 0)
        {
            return ApiOutcome.Ok<IDictionary<string, JsonElement>>(present);
        }

        // In the order they were sent.
        var wrong = present.Keys
            .Select(name => (Name: name, Errors: notInSet.GetValueOrDefault(name) ?? wrongType.GetValueOrDefault(name)))
            .Where(w => w.Errors is not null)
            .ToDictionary(w => w.Name, w => w.Errors!);
        string?[] messages = [missing?.Message, .. nearMisses.Select(n => n.Message), otherwise, .. wrong.Values.SelectMany(errors => errors)];
        return new ApiError(
            ApiErrorKind.Invalid,
            string.Join(" ", messages.Where(message => message is not null)),
            // By the tool's own names: what was sent instead is the caller's text.
            (missing?.FieldErrors ?? new Dictionary<string, string[]>())
                .Concat(nearMisses.SelectMany(n => n.Suggestions.Select(name => KeyValuePair.Create(name, new[] { n.Message }))))
                .Concat(wrong)
                .GroupBy(e => e.Key, e => e.Value)
                .ToDictionary(e => e.Key, e => e.SelectMany(errors => errors).ToArray()));
    }

    /// <summary>"create_tag has no parentId; did you mean parentTagId?" for each argument <paramref name="tool"/> refuses, and what
    /// follows them: to leave it out if that isn't what was meant, and how many aren't shown.</summary>
    private static (IReadOnlyList<(IReadOnlyList<string> Suggestions, string Message)> Shown, string? Otherwise) NearMisses(Tool tool, Dictionary<string, JsonElement> arguments)
    {
        var refused = McpUnknownArguments.Find(tool, arguments).Where(a => a.IsRefused).ToList();
        var shown = refused.DistinctBy(a => a.Name).Take(McpUnknownArguments.MaxNames).ToList();
        if (refused.Count == 0)
        {
            return ([], null);
        }
        var rest = refused.Count - shown.Count;
        var otherwise = $"If not, leave {(refused.Count == 1 ? "it" : "them")} out.";
        return (
            [.. shown.Select(a => (a.Suggestions, $"{tool.Name} has no {a.Shown}; did you mean {McpUnknownArguments.Either(a.Suggestions)}?"))],
            rest == 0 ? otherwise : $"{otherwise} {rest} more {(rest == 1 ? "argument has a name that is" : "arguments have names that are")} almost right.");
    }
}

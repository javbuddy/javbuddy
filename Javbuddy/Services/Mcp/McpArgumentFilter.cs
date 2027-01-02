using System.Text.Json;
using Javbuddy.Services.Api;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Javbuddy.Services.Mcp;

/// <summary>Checks a call's arguments against its tool before the tool runs, and refuses it with one invalid-arguments
/// tool error that names everything wrong at once: the required arguments left out (<see cref="McpRequiredArguments"/>),
/// the values a closed set doesn't have (<see cref="McpEnumArguments"/>) and those of a wrong type
/// (<see cref="McpArgumentTypes"/>). The SDK's binding would answer only "An error occurred invoking …". An argument the
/// tool doesn't have is left alone (<see cref="McpUnknownArgumentFilter"/>).</summary>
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
    /// the error that names every argument that is missing or wrong, the missing ones first.</summary>
    public static ApiOutcome<IDictionary<string, JsonElement>> Check(McpServerTool tool, IDictionary<string, JsonElement>? sent)
    {
        var arguments = sent is null ? [] : new Dictionary<string, JsonElement>(sent);
        var missing = McpRequiredArguments.Check(tool.ProtocolTool, arguments);
        // A missing argument (also one sent as null) is only named as missing.
        var present = arguments.Where(a => missing?.FieldErrors?.ContainsKey(a.Key) != true).ToDictionary();

        var notInSet = McpEnumArguments.Normalize(tool.ProtocolTool.InputSchema, present);
        var wrongType = McpArgumentTypes.Check(tool, present.Where(a => !notInSet.ContainsKey(a.Key)));
        if (missing is null && notInSet.Count == 0 && wrongType.Count == 0)
        {
            return ApiOutcome.Ok<IDictionary<string, JsonElement>>(present);
        }

        // In the order they were sent.
        var wrong = present.Keys
            .Select(name => (Name: name, Errors: notInSet.GetValueOrDefault(name) ?? wrongType.GetValueOrDefault(name)))
            .Where(w => w.Errors is not null)
            .ToDictionary(w => w.Name, w => w.Errors!);
        if (missing is null)
        {
            return ApiError.Invalid(wrong);
        }
        return missing with
        {
            Message = string.Join(" ", wrong.Values.SelectMany(messages => messages).Prepend(missing.Message)),
            FieldErrors = missing.FieldErrors!.Concat(wrong).ToDictionary(),
        };
    }
}

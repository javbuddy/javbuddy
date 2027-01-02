using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Javbuddy.Services.Mcp;

/// <summary>Refuses a prompt whose required arguments are missing or blank, or that has an argument that isn't text, with an
/// invalid-params error that names them. The SDK's binding would answer with an internal error that names nothing. A prompt's
/// result can't be an error as a tool's can, so it is a JSON-RPC one.</summary>
public static class McpPromptArgumentFilter
{
    public static McpRequestHandler<GetPromptRequestParams, GetPromptResult> Apply(McpRequestHandler<GetPromptRequestParams, GetPromptResult> next) =>
        async (context, ct) =>
        {
            if (context.MatchedPrimitive is McpServerPrompt prompt && Check(prompt.ProtocolPrompt, context.Params?.Arguments) is { } problem)
            {
                throw new McpProtocolException(problem, McpErrorCode.InvalidParams);
            }
            return await next(context, ct);
        };

    /// <summary>What is wrong with the arguments, or null. The text holds only the prompt's own names, nothing the caller
    /// sent.</summary>
    public static string? Check(Prompt prompt, IDictionary<string, JsonElement>? sent)
    {
        List<string> missing = [], notText = [];
        foreach (var argument in prompt.Arguments ?? [])
        {
            if (sent is null || !sent.TryGetValue(argument.Name, out var value) || value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined
                || (value.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(value.GetString())))
            {
                if (argument.Required == true) missing.Add(argument.Name);
            }
            else if (value.ValueKind != JsonValueKind.String)
            {
                notText.Add(argument.Name);
            }
        }
        List<string> problems = [];
        if (missing.Count > 0)
        {
            problems.Add($"{prompt.Name} requires {string.Join(", ", missing)}; it takes {string.Join(", ", prompt.Arguments!.Select(a => a.Name))}.");
        }
        problems.AddRange(notText.Select(name => $"{name} must be text."));
        return problems.Count == 0 ? null : string.Join(' ', problems);
    }
}

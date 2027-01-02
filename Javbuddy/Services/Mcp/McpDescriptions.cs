namespace Javbuddy.Services.Mcp;

/// <summary>What the descriptions of tools say that are always offered, where it depends on whether the tools of
/// <c>Mcp__AllowDestructive=true</c> are too: a description may only name a tool that is offered, or has to say which setting
/// offers it. An attribute holds the text without them.</summary>
public static class McpDescriptions
{
    public const string UserLooksUp = "the user presses Look up in Activity > Queue in the web UI";

    private const string ToolLooksUp = "use look_up_download";

    /// <summary>The description while the tools of <c>Mcp__AllowDestructive=true</c> are offered.</summary>
    public static string WithDestructiveTools(string description) => description.Replace(UserLooksUp, ToolLooksUp, StringComparison.Ordinal);
}

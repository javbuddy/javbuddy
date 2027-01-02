namespace Javbuddy.Services.Mcp;

/// <summary>Texts the descriptions of several tools share. One is different where it depends on whether the tools of
/// <c>Mcp__AllowDestructive=true</c> are offered: a description may only name a tool that is offered, or has to say which setting
/// offers it. An attribute holds the text without them.</summary>
public static class McpDescriptions
{
    public const string UserLooksUp = "the user presses Look up in Activity > Queue in the web UI";

    /// <summary>Of a tool whose change can reach a movie's .nfo file. The server instructions say more, but not every client
    /// passes them on.</summary>
    public const string NfoBySetting = "An .nfo file is only written if the setting Resolve .nfo drift automatically allows it.";

    private const string ToolLooksUp = "use look_up_download";

    /// <summary>The description while the tools of <c>Mcp__AllowDestructive=true</c> are offered.</summary>
    public static string WithDestructiveTools(string description) => description.Replace(UserLooksUp, ToolLooksUp, StringComparison.Ordinal);
}

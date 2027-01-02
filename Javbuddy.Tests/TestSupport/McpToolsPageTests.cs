namespace Javbuddy.Tests.TestSupport;

/// <summary>How docs/mcp-tools.md is made from the tools (<see cref="McpToolsPage"/>) and put between its markers
/// (<see cref="ContractSnapshot.ReplacePagePart"/>). That it lists the real ones is checked by
/// ContractSnapshotTests.</summary>
public sealed class McpToolsPageTests
{
    [Theory]
    [InlineData("Add a movie. Then look.", "Add a movie.")]
    [InlineData("Only one sentence.", "Only one sentence.")]
    [InlineData("No full stop", "No full stop")]
    [InlineData("Search Prowlarr. total is how many it found.", "Search Prowlarr.")]
    [InlineData("Run a task (e.g. a rescan. Or not) now. Poll it.", "Run a task (e.g. a rescan. Or not) now.")]
    [InlineData("Give a tag, e.g. Drama, to a movie. More.", "Give a tag, e.g. Drama, to a movie.")]
    [InlineData("Lists tags, actors etc. by name. More.", "Lists tags, actors etc. by name.")]
    [InlineData("Ends with etc.", "Ends with etc.")]
    [InlineData("Finds \"Who? Me.\" in a name. More.", "Finds \"Who? Me.\" in a name.")]
    [InlineData("Compare the .nfo and the r18.dev dump, v1.5 too. More.", "Compare the .nfo and the r18.dev dump, v1.5 too.")]
    [InlineData("First line.\nSecond line.", "First line.")]
    public void FirstSentence_EndsWhereTheSentenceDoes(string text, string expected) =>
        Assert.Equal(expected, McpToolsPage.FirstSentence(text));

    [Theory]
    [InlineData("a|b <c> [d] *e* `f` \\g", "a\\|b \\<c> \\[d] \\*e\\* \\`f\\` \\\\g")]
    [InlineData("two\r\nlines  and\ttabs", "two lines and tabs")]
    public void Cell_ShowsTheTextAsItIs(string text, string expected) => Assert.Equal(expected, McpToolsPage.Cell(text));

    [Theory]
    [InlineData(true, null, "read")]
    [InlineData(false, null, "write")]
    [InlineData(false, "Mcp__AllowDestructive", "needs `Mcp__AllowDestructive`")]
    [InlineData(true, "Mcp__AllowWatchHistory", "needs `Mcp__AllowWatchHistory`")]
    public void Row_SaysWhatTheToolNeeds(bool readOnly, string? neededSetting, string access) =>
        Assert.Equal($"| `do_it` | Do it. | {access} |", McpToolsPage.Row(new("do_it", "Do it. Returns it.", readOnly, neededSetting)));

    [Fact]
    public void ReplacePagePart_KeepsTheRestOfThePage()
    {
        const string Page = "# Title\n\nstart\n\n| old |\n\nend\n\nBy hand.\n";

        var updated = ContractSnapshot.ReplacePagePart(Page, "start", "end", "| new |");

        Assert.Equal("# Title\n\nstart\n\n| new |\n\nend\n\nBy hand.\n", updated);
        Assert.Equal(updated, ContractSnapshot.ReplacePagePart(updated!, "start", "end", "| new |"));
    }

    [Theory]
    [InlineData("start\n")]
    [InlineData("end\n")]
    [InlineData("end\nstart\n")]
    [InlineData("start\nstart\nend\n")]
    [InlineData("start\nend\nend\n")]
    public void ReplacePagePart_NeedsBothMarkersOnce(string page) => Assert.Null(ContractSnapshot.ReplacePagePart(page, "start", "end", ""));
}

using Javbuddy.Services.Mcp;

namespace Javbuddy.Tests.Services.Mcp;

public sealed class McpMovieWriteToolsTests
{
    [Fact]
    public void ToBody_LeavesOutNullFields_AndSendsAnEmptyOneAsNull()
    {
        var body = McpMovieWriteTools.ToBody(new Dictionary<string, string?>
        {
            ["title"] = "New",
            ["studio"] = null,
            ["series"] = "",
        });

        Assert.Equal("""{"title":"New","series":null}""", body.GetRawText());
    }
}

using Javbuddy.Services.Actors;
using Javbuddy.Services.Api;
using Javbuddy.Services.Mcp;

namespace Javbuddy.Tests.Services.Mcp;

/// <summary>The wording itself. That every tool gets it, and that what it recommends works, is tested over the server in
/// McpErrorWordingEndpointsTests.</summary>
public sealed class McpErrorWordingTests
{
    [Fact]
    public void AFieldTheToolCallsSomethingElse_IsRenamed_InTheMessageAndTheArguments()
    {
        var error = ApiError.Invalid(new Dictionary<string, string[]> { ["q"] = ["q is required."], ["take"] = ["take must be between 1 and 50."] });

        var (message, arguments) = McpErrorWording.For(error, "search_library");

        Assert.Equal("query is required. take must be between 1 and 50.", message);
        Assert.Equal(["query", "take"], arguments);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("list_movies")]
    public void AnotherToolsNames_DontApply(string? tool)
    {
        var (message, arguments) = McpErrorWording.For(ApiError.Invalid("ids", "ids must hold between 1 and 5 queue ids."), tool);

        Assert.Equal("ids must hold between 1 and 5 queue ids.", message);
        Assert.Equal(["ids"], arguments);
    }

    [Fact]
    public void AReplacedText_IsReplacedAmongOthers()
    {
        var error = ApiError.Invalid(new Dictionary<string, string[]>
        {
            ["releaseDate"] = [ApiMappers.ReleaseDateInvalid],
            ["manualTitle"] = ["manualTitle can be at most 300 characters."],
        });

        var (message, _) = McpErrorWording.For(error, "update_movie_metadata");

        Assert.Equal("releaseDate must be a date, such as \"2024-05-01\"; an empty string clears it. manualTitle can be at most 300 characters.", message);
        Assert.Equal($"{ApiMappers.ReleaseDateInvalid} manualTitle can be at most 300 characters.", error.Message);
    }

    [Fact]
    public void AnEnding_IsReplacedAfterTheNames()
    {
        var error = ApiError.Conflict($"Alias \"/A B\" is already assigned to actor \"C\". {ActorAliasClashes.UseMergeTool}");

        var (message, _) = McpErrorWording.For(error, "add_actor_alias");

        Assert.StartsWith("Alias \"/A B\" is already assigned to actor \"C\". If these are the same person, use merge_actors instead", message);
        Assert.DoesNotContain("Merge tool", message);
    }
}

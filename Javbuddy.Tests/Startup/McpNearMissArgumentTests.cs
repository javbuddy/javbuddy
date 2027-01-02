using System.Text.Json;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Mcp;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Javbuddy.Tests.Startup;

/// <summary>A tool that changes something refuses an argument whose name is almost right, over the real app with every tool
/// there is.</summary>
public sealed class McpNearMissArgumentTests(McpAllSettingsAppFactory factory) : IClassFixture<McpAllSettingsAppFactory>
{
    private List<McpServerTool> Tools => [.. factory.Services.GetServices<McpServerTool>()];

    private static List<string> Names(McpServerTool tool) =>
        tool.ProtocolTool.InputSchema.TryGetProperty("properties", out var properties) ? [.. properties.EnumerateObject().Select(p => p.Name)] : [];

    private static List<string> Required(McpServerTool tool) =>
        tool.ProtocolTool.InputSchema.TryGetProperty("required", out var required) ? [.. required.EnumerateArray().Select(n => n.GetString()!)] : [];

    private static bool IsReadOnly(McpServerTool tool) => tool.ProtocolTool.Annotations?.ReadOnlyHint == true;

    private static IReadOnlyList<McpUnknownArgument> Find(McpServerTool tool, params IEnumerable<string> names) =>
        // true is a value any argument can be suggested for.
        McpUnknownArguments.Find(tool.ProtocolTool, names.Distinct().ToDictionary(n => n, _ => JsonSerializer.SerializeToElement(true)));

    private static string Text(CallToolResult result) => Assert.IsType<TextContentBlock>(result.Content[0]).Text;

    private static async Task<CallToolResult> CallAsync(McpClient client, string tool, Dictionary<string, object?> arguments) =>
        await client.CallToolAsync(tool, arguments, cancellationToken: CancellationToken.None);

    private async Task<T> ReadAsync<T>(Func<AppDbContext, Task<T>> read)
    {
        await using var db = await factory.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync();
        return await read(db);
    }

    private async Task<T> SeedAsync<T>(T entity) where T : class
    {
        await factory.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().AddAsync(entity);
        return entity;
    }

    // ---- over every tool ----

    // Every call is refused before its tool runs, so nothing is called for real.
    [Fact]
    public async Task EveryToolThatIsNotReadOnly_RefusesAMisspellingOfEachOfItsArguments()
    {
        await using var client = await factory.ConnectMcpAsync();
        var calls = 0;

        foreach (var tool in Tools.Where(t => !IsReadOnly(t)))
        {
            foreach (var name in Names(tool))
            {
                var result = await CallAsync(client, tool.ProtocolTool.Name, new() { [$"{name}_"] = true });
                calls++;

                Assert.True(result.IsError, $"{tool.ProtocolTool.Name} took {name}_");
                Assert.Contains($"{tool.ProtocolTool.Name} has no {name}_; did you mean {name}?", Text(result));
                Assert.DoesNotContain("Ignored unknown", Text(result));
            }
        }

        Assert.True(calls > 80, $"Only {calls} calls were made.");
    }

    [Fact]
    public void AReadOnlyTool_RefusesNone_ButSuggestsTheSame()
    {
        foreach (var tool in Tools.Where(IsReadOnly))
        {
            foreach (var name in Names(tool))
            {
                var unknown = Assert.Single(Find(tool, $"{name}_"));
                Assert.False(unknown.IsRefused, $"{tool.ProtocolTool.Name} refuses {name}_");
                Assert.Equal([name], unknown.Suggestions);
            }
        }
    }

    [Fact]
    public void WhatN8nAdds_IsNeverRefusedNorNamed_AlsoWhereItResemblesAnArgument()
    {
        foreach (var tool in Tools)
        {
            Assert.Empty(Find(tool, McpUnknownArguments.AddedByN8n));
            Assert.Empty(Find(tool, [.. Required(tool), .. McpUnknownArguments.AddedByN8n]));
        }

        // "files" would: the same name in another spelling is taken for fileId.
        var setVersion = Tools.Single(t => t.ProtocolTool.Name == "set_movie_version");
        Assert.Equal(["fileId"], Assert.Single(Find(setVersion, "Files")).Suggestions);
    }

    /// <summary>A client may add a whole record of its own input, which nearly always has an id.</summary>
    [Fact]
    public void ABareId_IsNotRefused_BesideTheArgumentsAToolRequires()
    {
        foreach (var tool in Tools)
        {
            Assert.All(Find(tool, [.. Required(tool), "id"]), a => Assert.False(a.IsRefused, $"{tool.ProtocolTool.Name} refuses id"));
        }
    }

    [Theory]
    // Some of the words, in order, however they are written.
    [InlineData("create_tag", "name", "parentId", "parentTagId")]
    [InlineData("create_tag", "name", "parentid", "parentTagId")]
    [InlineData("create_tag", "name", "parent_ID", "parentTagId")]
    [InlineData("create_tag", "name", "tagId", "parentTagId")]
    [InlineData("merge_tags", "sourceTagIds,targetTagId", "createRule", "createReplacementRule")]
    [InlineData("add_actor_photo", "actorId,url", "album", "albumId")]
    [InlineData("set_actor_favorite", "isFavorite", "actor", "actorId")]
    [InlineData("update_movie_metadata", "movieId,title", "relaseDate", "releaseDate")]
    // All that fit.
    [InlineData("update_actor", "actorId", "name", "firstName,lastName,japaneseNameKanji,japaneseNameKana")]
    [InlineData("bulk_update_movies", "movieIds", "tags", "addTagIds,removeTagIds")]
    [InlineData("set_movie_version", "movieId,fileId", "type", "contentType,vrType")]
    [InlineData("tag_movie", "movieId", "tag", "tagId,tagName")]
    // The closest only.
    [InlineData("bulk_update_movies", "movieIds", "addTags", "addTagIds")]
    [InlineData("update_actor", "actorId", "wastCm", "waistCm")]
    [InlineData("update_movie_metadata", "movieId", "titles", "title")]
    [InlineData("merge_tags", "", "tagId", "targetTagId")]
    [InlineData("merge_tags", "", "tagIds", "sourceTagIds")]
    // Some of them were sent: the others.
    [InlineData("bulk_update_movies", "movieIds,removeTagIds", "tags", "addTagIds")]
    [InlineData("update_actor", "actorId,firstName", "name", "lastName,japaneseNameKanji,japaneseNameKana")]
    [InlineData("update_actor", "actorId,japaneseNameKanji", "japaneseName", "japaneseNameKana")]
    [InlineData("set_movie_version", "movieId,fileId,contentType", "type", "vrType")]
    [InlineData("move_actor_photo", "actorId,photoId,removeFromAlbum", "album", "albumId")]
    // All of them were sent, or a required one that it most likely repeats.
    [InlineData("bulk_update_movies", "movieIds,addTagIds,removeTagIds", "tags", "")]
    [InlineData("tag_movie", "movieId,tagId,tagName", "tag", "")]
    [InlineData("update_tag", "tagId", "tag", "")]
    [InlineData("merge_tags", "sourceTagIds,targetTagId", "tagIds", "")]
    [InlineData("merge_actors", "sourceActorId", "actorId", "")]
    // Nothing is close, or the words are in another order.
    [InlineData("create_tag", "name", "id", "")]
    [InlineData("create_tag", "name", "color", "")]
    [InlineData("update_movie_metadata", "movieId", "dateRelease", "")]
    [InlineData("add_movie", "code", "query", "")]
    // One letter off, but another word.
    [InlineData("update_actor", "actorId", "weightCm", "")]
    public void ANearMiss_IsRefused_WithTheArgumentsItResembles(string tool, string sent, string unknown, string suggestions)
    {
        string[] names = [.. sent.Split(',', StringSplitOptions.RemoveEmptyEntries), unknown];

        var found = Assert.Single(Find(Tools.Single(t => t.ProtocolTool.Name == tool), names));

        Assert.Equal(suggestions.Split(',', StringSplitOptions.RemoveEmptyEntries).Order(), found.Suggestions.Order());
        Assert.Equal(suggestions.Length > 0, found.IsRefused);
    }

    [Theory]
    [InlineData("move_actor_photo", "fromAlbum", "3", "")]
    [InlineData("move_actor_photo", "fromAlbum", "true", "removeFromAlbum")]
    [InlineData("move_actor_photo", "fromAlbum", "\"true\"", "removeFromAlbum")]
    [InlineData("move_actor_photo", "fromAlbum", "\"Beach 2024\"", "")]
    [InlineData("move_actor_photo", "album", "3", "albumId")]
    [InlineData("move_actor_photo", "album", "true", "albumId,removeFromAlbum")]
    [InlineData("set_movie_version", "vr", "\"flat\"", "vrType")]
    [InlineData("move_actor_photo", "remove_from_album", "1", "removeFromAlbum")]
    // No other type is looked at: the name says what was meant.
    [InlineData("move_actor_photo", "album", "\"Beach 2024\"", "albumId")]
    [InlineData("link_actor", "actor", "\"Sample Actor\"", "actorId")]
    public void AYesNoArgument_IsOnlySuggestedForAYesOrNo(string tool, string unknown, string value, string suggestions)
    {
        var found = Assert.Single(McpUnknownArguments.Find(
            Tools.Single(t => t.ProtocolTool.Name == tool).ProtocolTool, McpToolCall.Arguments($$"""{"{{unknown}}": {{value}}}""")));

        Assert.Equal(suggestions.Split(',', StringSplitOptions.RemoveEmptyEntries).Order(), found.Suggestions.Order());
        Assert.Equal(suggestions.Length > 0, found.IsRefused);
    }

    // ---- nothing is changed ----

    [Fact]
    public async Task BulkUpdateMovies_WithTagsBesideTheTagsToRemove_ChangesNothing()
    {
        var movie = await SeedAsync(new Movie { Code = "NEARMISS-2" });
        var tag = await SeedAsync(new Tag { Name = "Nearmiss Kept" });
        var other = await SeedAsync(new Tag { Name = "Nearmiss Other" });
        await using var client = await factory.ConnectMcpAsync();
        var tagged = await CallAsync(client, "tag_movie", new() { ["movieId"] = movie.Id, ["tagId"] = tag.Id });
        Assert.True(tagged.IsError is not true, Text(tagged));

        var refused = await CallAsync(client, "bulk_update_movies", new() { ["movieIds"] = new[] { movie.Id }, ["removeTagIds"] = new[] { tag.Id }, ["tags"] = new[] { other.Id } });

        Assert.True(refused.IsError);
        Assert.Equal("Invalid arguments: bulk_update_movies has no tags; did you mean addTagIds? If not, leave it out. (arguments: addTagIds)", Text(refused));
        Assert.Equal([tag.Id], await ReadAsync(db => db.Movies.Where(m => m.Id == movie.Id).SelectMany(m => m.MovieTags.Select(t => t.TagId)).ToListAsync()));
    }

    [Fact]
    public async Task UpdateActor_WithANameBesideTheFirstName_ChangesNothing()
    {
        var actor = await SeedAsync(new Actor { FirstName = "Before", LastName = "Nearmiss" });
        await using var client = await factory.ConnectMcpAsync();

        var refused = await CallAsync(client, "update_actor", new() { ["actorId"] = actor.Id, ["firstName"] = "After", ["name"] = "Sample" });

        Assert.True(refused.IsError);
        Assert.Contains("update_actor has no name; did you mean lastName, ", Text(refused));
        Assert.DoesNotContain("firstName", Text(refused));
        Assert.Equal("Before", await ReadAsync(db => db.Actors.Where(a => a.Id == actor.Id).Select(a => a.FirstName).SingleAsync()));
    }

    [Fact]
    public async Task CreateTag_WithAParentUnderAWrongName_CreatesNothing()
    {
        var parent = await SeedAsync(new Tag { Name = "Nearmiss Parent" });
        await using var client = await factory.ConnectMcpAsync();

        var refused = await CallAsync(client, "create_tag", new() { ["name"] = "Nearmiss Child", ["parentId"] = parent.Id, ["toolCallId"] = "call_1" });

        Assert.True(refused.IsError);
        Assert.Equal("Invalid arguments: create_tag has no parentId; did you mean parentTagId? If not, leave it out. (arguments: parentTagId)", Text(refused));
        Assert.False(await ReadAsync(db => db.Tags.AnyAsync(t => t.Name == "Nearmiss Child")));

        // What n8n adds and a name that resembles nothing are still ignored.
        var created = await CallAsync(client, "create_tag", new()
        {
            ["name"] = "Nearmiss Child",
            ["parentTagId"] = parent.Id,
            ["toolCallId"] = "call_2",
            ["sessionId"] = "s",
            ["files"] = Array.Empty<string>(),
            ["color"] = "blue",
        });
        Assert.True(created.IsError is not true, Text(created));
        Assert.EndsWith(" Ignored unknown arguments: color.", Text(created));
        Assert.Equal(parent.Id, await ReadAsync(db => db.Tags.Where(t => t.Name == "Nearmiss Child").Select(t => t.ParentTagId).SingleAsync()));
    }

    [Fact]
    public async Task MergeTags_WithTheRuleUnderAWrongName_MergesNothing()
    {
        var source = await SeedAsync(new Tag { Name = "Nearmiss Source" });
        var target = await SeedAsync(new Tag { Name = "Nearmiss Target" });
        await using var client = await factory.ConnectMcpAsync();

        var refused = await CallAsync(client, "merge_tags", new() { ["sourceTagIds"] = new[] { source.Id }, ["targetTagId"] = target.Id, ["createRule"] = true });

        Assert.True(refused.IsError);
        Assert.Equal("Invalid arguments: merge_tags has no createRule; did you mean createReplacementRule? If not, leave it out. (arguments: createReplacementRule)", Text(refused));
        Assert.True(await ReadAsync(db => db.Tags.AnyAsync(t => t.Id == source.Id)));
    }

    [Fact]
    public async Task UpdateMovieMetadata_WithAMisspelledField_SavesNoneOfThem()
    {
        var movie = await SeedAsync(new Movie { Code = "NEARMISS-1", MetaTitle = "Before" });
        await using var client = await factory.ConnectMcpAsync();

        var refused = await CallAsync(client, "update_movie_metadata", new() { ["movieId"] = movie.Id, ["title"] = "After", ["relaseDate"] = "2024-01-01" });

        Assert.True(refused.IsError);
        Assert.Equal("Invalid arguments: update_movie_metadata has no relaseDate; did you mean releaseDate? If not, leave it out. (arguments: releaseDate)", Text(refused));
        Assert.Equal("Before", await ReadAsync(db => db.Movies.Where(m => m.Id == movie.Id).Select(m => m.MetaTitle).SingleAsync()));
    }
}

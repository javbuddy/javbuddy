using System.Net;
using System.Text.Json;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;

namespace Javbuddy.Tests.Startup;

/// <summary>The checks on typed names and texts, over the API (a 400 naming the field) and MCP (an error naming the
/// argument).</summary>
public sealed class TypedTextEndpointsTests(McpAllToolsAppFactory factory) : IClassFixture<McpAllToolsAppFactory>
{
    private async Task<T> SeedAsync<T>(T entity) where T : class
    {
        await using var db = await CreateDbAsync();
        db.Add(entity);
        await db.SaveChangesAsync();
        return entity;
    }

    private Task<AppDbContext> CreateDbAsync() => factory.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync();

    private async Task<Movie> ReadMovieAsync(int id)
    {
        await using var db = await CreateDbAsync();
        return await db.Movies.AsNoTracking().SingleAsync(m => m.Id == id);
    }

    /// <summary>Sends the same arguments to a route and a tool, and checks that both refuse <paramref name="field"/> with
    /// <paramref name="message"/>.</summary>
    private async Task AssertRefusedAsync(HttpMethod method, string route, object body, string tool, Dictionary<string, object?> arguments, string field, string message)
    {
        using var request = new HttpRequestMessage(method, $"/api/v1{route}") { Content = JsonContent.Create(body) };
        var problem = await (await factory.CreateApiClient().SendAsync(request)).ProblemAsync(HttpStatusCode.BadRequest);
        await using var client = await factory.ConnectMcpAsync();
        var refused = await client.CallCheckedAsync(tool, arguments);

        Assert.Equal(message, Assert.Single(problem.GetProperty("errors").GetProperty(field).EnumerateArray()).GetString());
        Assert.True(refused.IsError);
        Assert.Equal($"Invalid arguments: {message} (arguments: {field})", Text(refused));
    }

    private static string Text(CallToolResult result) => Assert.IsType<TextContentBlock>(result.Content[0]).Text;

    [Theory]
    [InlineData("manualTitle", 301, "300")]
    [InlineData("title", 1_001, "1,000")]
    [InlineData("originalTitle", 1_001, "1,000")]
    [InlineData("studio", 201, "200")]
    [InlineData("label", 201, "200")]
    [InlineData("series", 201, "200")]
    [InlineData("director", 201, "200")]
    [InlineData("description", 20_001, "20,000")]
    public async Task AMovieTextOverItsLimit_IsRefused(string field, int length, string max)
    {
        var movie = await SeedAsync(new Movie { Code = $"TXTA-{length}{field}" });
        var text = new string('x', length);

        await AssertRefusedAsync(
            HttpMethod.Patch, $"/movies/{movie.Id}/metadata", new Dictionary<string, string> { [field] = text },
            "update_movie_metadata", new() { ["movieId"] = movie.Id, [field] = text },
            field, $"{field} can be at most {max} characters.");
    }

    [Fact]
    public async Task ATitleWithALineBreak_IsRefused_ButADescriptionMayHaveThem()
    {
        var movie = await SeedAsync(new Movie { Code = "TXTB-101" });
        await using var client = await factory.ConnectMcpAsync();

        await AssertRefusedAsync(
            HttpMethod.Patch, $"/movies/{movie.Id}/metadata", new { title = "One\nTwo" },
            "update_movie_metadata", new() { ["movieId"] = movie.Id, ["title"] = "One\nTwo" },
            "title", "title can't contain a line break.");
        await (await factory.CreateApiClient().PatchAsJsonAsync($"/api/v1/movies/{movie.Id}/metadata", new { description = "One\nTwo" })).JsonAsync();
        Assert.Equal("One\nTwo", (await ReadMovieAsync(movie.Id)).MetaDescription);
        Assert.NotEqual(true, (await client.CallCheckedAsync("update_movie_metadata", new Dictionary<string, object?> { ["movieId"] = movie.Id, ["description"] = "Three\nFour" })).IsError);
        Assert.Equal("Three\nFour", (await ReadMovieAsync(movie.Id)).MetaDescription);
    }

    /// <summary>A client that reads a movie, changes one field and sends them all back isn't refused for the others.</summary>
    [Fact]
    public async Task AnImportedText_CanBeSentBackAsItIs()
    {
        var title = $"One\n{new string('x', 1_500)}";
        var movie = await SeedAsync(new Movie { Code = "TXTC-101", MetaTitle = title });
        await using var client = await factory.ConnectMcpAsync();

        await (await factory.CreateApiClient().PatchAsJsonAsync($"/api/v1/movies/{movie.Id}/metadata", new { title, series = "From the API" })).JsonAsync();
        Assert.Equal((title, "From the API"), ((await ReadMovieAsync(movie.Id)).MetaTitle, (await ReadMovieAsync(movie.Id)).MetaSeries));
        var tool = await client.CallCheckedAsync("update_movie_metadata", new Dictionary<string, object?> { ["movieId"] = movie.Id, ["series"] = "From MCP" });

        Assert.NotEqual(true, tool.IsError);
        Assert.Equal((title, "From MCP"), ((await ReadMovieAsync(movie.Id)).MetaTitle, (await ReadMovieAsync(movie.Id)).MetaSeries));
    }

    /// <summary>GET gives the manual title as the title while the movie has no other.</summary>
    [Fact]
    public async Task AManualTitleShownAsTheTitle_CanBeSentBackAsItIs()
    {
        var movie = await SeedAsync(new Movie { Code = "TXTD-101", Title = "One\nTwo" });
        var http = factory.CreateApiClient();

        var title = (await (await http.GetAsync($"/api/v1/movies/{movie.Id}")).JsonAsync()).GetProperty("title").GetString();
        await (await http.PatchAsJsonAsync($"/api/v1/movies/{movie.Id}/metadata", new { title, series = "A series" })).JsonAsync();

        Assert.Equal(("One\nTwo", "A series"), (title, (await ReadMovieAsync(movie.Id)).MetaSeries));
    }

    /// <summary>It would be saved, and then the .nfo couldn't be written.</summary>
    [Fact]
    public async Task AControlCharacterInTheDescription_OrALineBreakInTheStudio_IsRefused()
    {
        var movie = await SeedAsync(new Movie { Code = "TXTE-101" });
        foreach (var (field, text, message) in new[]
        {
            ("description", "One\u0007Two", "description can't contain a control character (U+0007)."),
            ("studio", "One\nTwo", "studio can't contain a line break."),
        })
        {
            await AssertRefusedAsync(
                HttpMethod.Patch, $"/movies/{movie.Id}/metadata", new Dictionary<string, string> { [field] = text },
                "update_movie_metadata", new() { ["movieId"] = movie.Id, [field] = text },
                field, message);
        }
    }

    [Fact]
    public async Task AnAlbumNameWithALineBreak_IsRefused_ForANewAlbumAndARename()
    {
        var actor = await SeedAsync(new Actor { FirstName = "Rin", LastName = "Txtalbum" });
        var album = await SeedAsync(new ActorAlbum { ActorId = actor.Id, Name = "Beach" });

        await AssertRefusedAsync(
            HttpMethod.Post, $"/actors/{actor.Id}/albums", new { name = "One\nTwo" },
            "create_actor_album", new() { ["actorId"] = actor.Id, ["name"] = "One\nTwo" },
            "name", "An album's name can't contain a line break.");
        await AssertRefusedAsync(
            HttpMethod.Patch, $"/actors/{actor.Id}/albums/{album.Id}", new { name = "One\u0007Two" },
            "rename_actor_album", new() { ["actorId"] = actor.Id, ["albumId"] = album.Id, ["name"] = "One\u0007Two" },
            "name", "An album's name can't contain a control character (U+0007).");

        await using var db = await CreateDbAsync();
        Assert.Equal("Beach", await db.ActorAlbums.Where(a => a.ActorId == actor.Id).Select(a => a.Name).SingleAsync());
    }

    [Fact]
    public async Task AnAliasWithACommaOrALineBreak_IsRefused()
    {
        var actor = await SeedAsync(new Actor { FirstName = "Rin", LastName = "Txtalias" });
        foreach (var (name, message) in new[]
        {
            ("One, Two", "\"One, Two\" can't contain a comma or a semicolon: they stand between the names of different people, so this would look like more than one person."),
            ("One\nTwo", "An alias can't contain a line break."),
        })
        {
            await AssertRefusedAsync(
                HttpMethod.Post, $"/actors/{actor.Id}/aliases", new { name },
                "add_actor_alias", new() { ["actorId"] = actor.Id, ["name"] = name },
                "name", message);
        }

        await using var db = await CreateDbAsync();
        Assert.False(await db.ActorAliases.AnyAsync(a => a.ActorId == actor.Id));
    }

    [Theory]
    [InlineData("hello")]
    [InlineData("hello world")]
    [InlineData("ABC-1")]
    public async Task ALookupOfTextThatIsNoCode_IsRefusedAsAddingItIs(string code)
    {
        await using var client = await factory.ConnectMcpAsync();
        var http = factory.CreateApiClient();
        var message = $"\"{code}\" isn't a release code. Send one like VLVO-135.";

        var lookup = await client.CallCheckedAsync("lookup_movie", new Dictionary<string, object?> { ["code"] = code });
        var add = await client.CallCheckedAsync("add_movie", new Dictionary<string, object?> { ["code"] = code });
        var lookupRoute = await (await http.GetAsync($"/api/v1/movies/lookup?code={Uri.EscapeDataString(code)}")).ProblemAsync(HttpStatusCode.BadRequest);
        var addRoute = await (await http.PostAsJsonAsync("/api/v1/movies", new { code })).ProblemAsync(HttpStatusCode.BadRequest);

        Assert.True(lookup.IsError);
        Assert.Equal($"Invalid arguments: {message} (arguments: code)", Text(lookup));
        Assert.Equal(Text(add), Text(lookup));
        Assert.Equal(message, lookupRoute.GetProperty("errors").GetProperty("code")[0].GetString());
        Assert.True(JsonElement.DeepEquals(addRoute.GetProperty("errors"), lookupRoute.GetProperty("errors")));
    }
}

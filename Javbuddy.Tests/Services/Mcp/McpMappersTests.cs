using System.Text.Json;
using Javbuddy.Models;
using Javbuddy.Services.Api;
using Javbuddy.Services.Mcp;
using Javbuddy.Services.Movies;

namespace Javbuddy.Tests.Services.Mcp;

public sealed class McpMappersTests
{
    private static MovieDetail Detail()
    {
        var movie = new Movie
        {
            Id = 4,
            Code = "ABP-1",
            MetaTitle = "Title",
            MetaDescription = "A long description",
            Status = MovieStatus.Got,
            IsFavorite = true,
            HasBrokenBFrames = true,
            CleanupBlacklisted = true,
            LastReviewedAt = new DateTime(2026, 12, 1, 8, 0, 0),
            NfoDriftKind = NfoDriftKind.JavbuddyChanged,
        };
        movie.MovieTags.Add(new MovieTag { TagId = 8, Tag = new Tag { Id = 8, Name = "Short", ParentTagId = 7, ParentTag = new Tag { Id = 7, Name = "Hair" } }, IsExplicit = true });
        movie.MovieFiles.Add(new MovieFile { Id = 1, FileName = "ABP-1.mp4", IsPrimary = true });
        return ApiMappers.ToMovieDetail(movie, [new MovieCastEntry("Actress", 5, HasImage: true), new MovieCastEntry("Unknown", null, HasImage: false)], "http://jf", null, "/jb");
    }

    [Fact]
    public void ToMovieState_KeepsWhatTheWritesChange()
    {
        var detail = Detail();

        var state = McpMappers.ToMovieState(detail);

        Assert.Equal(4, state.Id);
        Assert.Equal("ABP-1", state.Code);
        Assert.Equal("Title", state.Title);
        Assert.Equal(ApiMovieStatus.Got, state.Status);
        Assert.True(state.IsFavorite);
        Assert.True(state.HasBrokenBFrames);
        Assert.Equal([new McpMovieTag(8, "Hair › Short")], state.Tags);
        Assert.Equal([new McpCastName("Actress", 5), new McpCastName("Unknown", null)], state.Cast);
        Assert.Equal(detail.Review, state.Review);
        Assert.True(state.Review.Blacklisted);
        Assert.Equal(ApiNfoDrift.JavbuddyChanged, state.NfoDrift);
        Assert.Equal("/jb/movies/ABP-1", state.WebUrl);
    }

    [Fact]
    public void ToMovieState_SerializesEnumsAsNames_WithoutTheDetailOnlyParts()
    {
        var json = JsonSerializer.SerializeToElement(McpMappers.ToMovieState(Detail()), McpToolResults.SerializerOptions);

        Assert.Equal("got", json.GetProperty("status").GetString());
        Assert.Equal("javbuddyChanged", json.GetProperty("nfoDrift").GetString());
        Assert.EndsWith("Z", json.GetProperty("review").GetProperty("lastReviewedAt").GetString());
        foreach (var detailOnly in new[] { "description", "versions", "genres", "streamUrl", "jellyfinUrl" })
        {
            Assert.False(json.TryGetProperty(detailOnly, out _), detailOnly);
        }
    }

    [Fact]
    public void MetadataFieldValues_ReadsTheStoredFields_ByTheirCanonicalNames()
    {
        var movie = new Movie
        {
            Title = "Manual",
            MetaTitle = "  ",
            MetaReleaseDate = new DateTime(2024, 5, 1),
            MetaRuntimeMinutes = 120,
            MetaActresses = "A, B",
            MetaGenres = "Drama",
            MetaCoverUrl = "https://cover",
            ContentType = MovieContentType.Uncensored,
        };

        var values = McpMappers.MetadataFieldValues(movie, ["MANUALTITLE", "title", "releaseDate", "runtime", "cast", "genres", "cover", "contentType", "series", "nonsense"]);

        Assert.Equal(new Dictionary<string, string?>
        {
            ["manualTitle"] = "Manual",
            ["title"] = null,
            ["releaseDate"] = "2024-05-01",
            ["runtime"] = "120",
            ["cast"] = "A, B",
            ["genres"] = "Drama",
            ["cover"] = "https://cover",
            ["contentType"] = "uncensored",
            ["series"] = null,
        }, values);
    }

    [Fact]
    public void ToBody_LeavesOutNullFields_AndSendsAnEmptyOneAsNull()
    {
        var body = McpMappers.ToBody(new Dictionary<string, string?>
        {
            ["title"] = "New",
            ["studio"] = null,
            ["series"] = "",
        });

        Assert.Equal("""{"title":"New","series":null}""", body.GetRawText());
    }
}

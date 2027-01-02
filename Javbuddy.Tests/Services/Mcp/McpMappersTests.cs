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
            CleanupBlacklisted = true,
            LastReviewedAt = new DateTime(2026, 12, 1, 8, 0, 0),
            NfoDriftKind = NfoDriftKind.JavbuddyChanged,
        };
        movie.MovieTags.Add(new MovieTag { TagId = 8, Tag = new Tag { Id = 8, Name = "Short", ParentTagId = 7, ParentTag = new Tag { Id = 7, Name = "Hair" } }, IsExplicit = true });
        movie.MovieFiles.Add(new MovieFile { Id = 1, FileName = "ABP-1.mp4", IsPrimary = true });
        return ApiMappers.ToMovieDetail(movie, [new MovieCastEntry("Actress", 5, HasImage: true), new MovieCastEntry("Unknown", null, HasImage: false)], "http://jf", null);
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
        Assert.Equal([new McpMovieTag(8, "Hair › Short")], state.Tags);
        Assert.Equal([new McpCastName("Actress", 5), new McpCastName("Unknown", null)], state.Cast);
        Assert.Equal(detail.Review, state.Review);
        Assert.True(state.Review.Blacklisted);
        Assert.Equal(ApiNfoDrift.JavbuddyChanged, state.NfoDrift);
        Assert.Equal("/movies/ABP-1", state.WebUrl);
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

    /// <summary>Every value but the flags differs, so that a field mapped from the wrong one shows.</summary>
    private static ActorDetail Actor() => new(
        5, "Sample Actor", "Actor", "Sample", "漢字", "かな", [new ActorAliasItem(6, "Other Name")], true, false, true, false,
        new DateOnly(1993, 8, 16), 33, 160, "E", 85, 58, 86, 7, 4, 3, new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc),
        "/actor-image/5/thumb", true, "/actors/5", "/actors/5/missing", LinkedMovies: 2, Changed: true);

    /// <summary><see cref="Actor"/> once for each flag, with only that one set, so that two swapped flags show.</summary>
    private static IEnumerable<ActorDetail> ActorsByFlag()
    {
        var none = Actor() with { IsFavorite = false, IsRetired = false, IsTransgender = false, IsPlaceholder = false, HasUploadedPortrait = false, Changed = false };
        return
        [
            none with { IsFavorite = true }, none with { IsRetired = true }, none with { IsTransgender = true }, none with { IsPlaceholder = true },
            none with { HasUploadedPortrait = true }, none with { Changed = true },
        ];
    }

    private static JsonElement Json<T>(T value) => JsonSerializer.SerializeToElement(value, McpToolResults.SerializerOptions);

    /// <summary>The properties of <paramref name="value"/> and their values, without <paramref name="except"/>.</summary>
    private static List<string> Properties<T>(T value, params string[] except) =>
        [.. Json(value).EnumerateObject().Where(p => !except.Contains(p.Name)).Select(p => $"{p.Name}: {p.Value.GetRawText()}")];

    [Fact]
    public void ToActorDetail_HasTheWholeProfile_WithoutWhatOnlyAChangeAnswers() =>
        Assert.All(ActorsByFlag(), actor => Assert.Equal(Properties(actor, "linkedMovies", "changed"), Properties(McpMappers.ToActorDetail(actor))));

    [Fact]
    public void ToMovieDetail_HasTheWholeMovie_WithoutWhatOnlyAddingAnswers()
    {
        // Every text and number differs, and one of the two flags is set at a time, so that a field mapped from the wrong one shows.
        var detail = Detail() with
        {
            OriginalTitle = "Original title",
            Director = "Director",
            Studio = "Studio",
            Label = "Label",
            Series = "Series",
            RuntimeMinutes = 120,
            RatingScore = 4.5,
            RatingVotes = 12,
            JellyfinUrl = "/jellyfin",
            StreamUrl = "/stream",
            PosterUrl = "/poster",
            MatchedCode = "ABP-001",
            MetadataFound = true,
            MetadataSource = AddedMetadataSource.Library,
            MetadataError = "Error",
            DeletedAt = DateTime.UtcNow,
        };

        Assert.All(
            [detail with { IsFavorite = true, IsVr = false }, detail with { IsFavorite = false, IsVr = true }],
            movie => Assert.Equal(
                Properties(movie, "metadataFound", "metadataSource", "metadataError", "deletedAt"),
                Properties(McpMappers.ToMovieDetail(movie))));
    }

    [Fact]
    public void TheActorStates_HaveTheActorsValues() =>
        Assert.All(ActorsByFlag(), actor =>
        {
            var all = Properties(actor);
            Assert.All(
                [
                    Properties(McpMappers.ToActorState(actor)), Properties(McpMappers.ToActorAdded(actor)), Properties(McpMappers.ToActorAliasAdded(actor)),
                    Properties(McpMappers.ToActorAliasRemoved(actor)), Properties(McpMappers.ToActorPortraitSet(actor)), Properties(McpMappers.ToActorPortraitReset(actor)),
                    Properties(McpMappers.ToActorMerged(actor, []), "fields"), Properties(McpMappers.ToActorUpdated(actor, []), "fields"),
                ],
                state => Assert.Empty(state.Except(all)));
        });

    [Fact]
    public void ToActorUpdated_HasTheValueOfEachEditedField()
    {
        string[] edited =
        [
            "firstName", "lastName", "japaneseNameKanji", "japaneseNameKana", "birthDate", "cupSize", "heightCm", "bustCm", "waistCm", "hipsCm",
            "isRetired", "isTransgender",
        ];

        Assert.Equal(new Dictionary<string, string?>
        {
            ["firstName"] = "Actor",
            ["lastName"] = "Sample",
            ["japaneseNameKanji"] = "漢字",
            ["japaneseNameKana"] = "かな",
            ["birthDate"] = "1993-08-16",
            ["cupSize"] = "E",
            ["heightCm"] = "160",
            ["bustCm"] = "85",
            ["waistCm"] = "58",
            ["hipsCm"] = "86",
            ["isRetired"] = "false",
            ["isTransgender"] = "true",
        }, McpMappers.ToActorUpdated(Actor(), edited).Fields);
        Assert.Null(McpMappers.ToActorUpdated(Actor() with { HeightCm = null }, ["heightCm"]).Fields["heightCm"]);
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

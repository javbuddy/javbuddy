using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Api;
using Javbuddy.Services.Common;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Mcp;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Tags;
using Javbuddy.Startup.Api;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Javbuddy.Tests.Services.Api;

// The shared operations REST and MCP both run: their validation, caps and how an error maps to a status.
public class ApiOperationsTests
{
    [Theory]
    [InlineData(ApiErrorKind.Invalid, 400)]
    [InlineData(ApiErrorKind.NotFound, 404)]
    [InlineData(ApiErrorKind.Conflict, 409)]
    [InlineData(ApiErrorKind.Gone, 410)]
    [InlineData(ApiErrorKind.TooLarge, 413)]
    [InlineData(ApiErrorKind.Unprocessable, 422)]
    [InlineData(ApiErrorKind.BadGateway, 502)]
    [InlineData(ApiErrorKind.Unavailable, 503)]
    public void EveryErrorKindHasAStatus(ApiErrorKind kind, int status) =>
        Assert.Equal(status, ApiOutcomeResults.StatusCode(kind));

    [Fact]
    public void IsSuccess_TellsAValueFromAnError_AlsoForANullOrDefaultValue()
    {
        ApiOutcome<int?> failed = ApiError.NotFound("No.");

        Assert.True(ApiOutcome.Ok<int?>(null).IsSuccess);
        Assert.True(ApiOutcome.Ok(0).IsSuccess);
        Assert.False(failed.IsSuccess);
        Assert.Equal("No.", failed.Error.Message);
    }

    [Fact]
    public void ToProblem_InvalidIsAValidationProblem_WithTheFieldErrors()
    {
        var result = Assert.IsType<ValidationProblem>(ApiError.Invalid("code", "code is required.").ToProblem());

        Assert.Equal(["code is required."], result.ProblemDetails.Errors["code"]);
    }

    [Fact]
    public void ToProblem_ConflictCarriesItsExtensions()
    {
        var result = Assert.IsType<ProblemHttpResult>(ApiMovieWriteOperations.AlreadyTracked(new Movie { Id = 4, Code = "ABP-4" }).ToProblem());

        Assert.Equal(StatusCodes.Status409Conflict, result.StatusCode);
        Assert.Equal(4, result.ProblemDetails.Extensions["movieId"]);
        Assert.Equal("ABP-4", result.ProblemDetails.Extensions["matchedCode"]);
    }

    [Fact]
    public void Unprocessable_RedactsPaths_AndHasAFallback()
    {
        Assert.DoesNotContain("/srv/media", ApiError.Unprocessable("Couldn't read /srv/media/ABP-1/ABP-1.nfo").Message);
        Assert.Equal("The change couldn't be made.", ApiError.Unprocessable(null).Message);
    }

    [Theory]
    [InlineData(" ABP-001 ", "ABP-001")]
    [InlineData("hrbp00511", "hrbp00511")]
    [InlineData("118ABW-001", "118ABW-001")]
    [InlineData("carib-010120-001", "carib-010120-001")]
    [InlineData("FC2-PPV-1234567", "FC2-PPV-1234567")]
    public async Task ValidateCode_TrimsAGoodCode(string code, string expected) =>
        Assert.Equal(expected, (await ApiMovieWriteOperations.ValidateCodeAsync(code, Library(), default)).Value);

    private static ILibraryCodeMatcher Library(params string[] codes)
    {
        var index = new LibraryCodeIndex(codes.Select((code, i) => new TrackedMovieRef(i + 1, code, MovieStatus.Missing)));
        var matcher = Substitute.For<ILibraryCodeMatcher>();
        matcher.MatchAsync(Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(call => index.Match(call.Arg<string?>()));
        return matcher;
    }

    /// <summary>Text that is no code is only taken for the code of a movie the library has, and for no other movie that loose
    /// matching finds.</summary>
    [Theory]
    [InlineData("hello world", "HELLO WORLD", true)]
    [InlineData("Hello-World", "HELLO WORLD", true)]
    [InlineData("abp1", "ABP-1", true)]
    [InlineData("ABP-1", "ABP-001", true)]
    [InlineData("118ABP-1", "ABP-1", true)]
    [InlineData("hello world", "HELLO-010", false)]
    [InlineData("summer-best 10", "SUMMER-010", false)]
    [InlineData("summer-best10", "SUMMER-010", false)]
    [InlineData("summer 10", "SUMMER-010", false)]
    [InlineData("summer-hd", "SUMMER", false)]
    [InlineData("ABP-1", "ABP-010", false)]
    public async Task ValidateCode_TakesAnUnusualCode_OnlyOfThatTrackedMovie(string text, string tracked, bool taken) =>
        Assert.Equal(taken, (await ApiMovieWriteOperations.ValidateCodeAsync(text, Library(tracked), default)).IsSuccess);

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    [InlineData("---")]
    [InlineData("hello world")]
    [InlineData("summer2024 best")]
    [InlineData("HRBP")]
    [InlineData("A12345678901234567890123456789012345678901234567890")]
    public async Task ValidateCode_RejectsANonCode(string? code) =>
        Assert.Equal(ApiErrorKind.Invalid, (await ApiMovieWriteOperations.ValidateCodeAsync(code, Library(), default)).Error!.Kind);

    [Fact]
    public async Task ValidateCode_OtherText_IsRefusedWithAnExample() =>
        Assert.Equal(["\"hello world\" isn't a release code. Send one like VLVO-135."], (await ApiMovieWriteOperations.ValidateCodeAsync("hello world", Library(), default)).Error!.FieldErrors!["code"]);

    /// <summary>Every form of a code that adding a movie takes reaches the lookup as it was sent.</summary>
    [Theory]
    [InlineData("ABC-123")]
    [InlineData(" abc123 ")]
    [InlineData("abc00123")]
    [InlineData("118abc00123")]
    [InlineData("h_068abc00123")]
    [InlineData("FC2-PPV-1234567")]
    [InlineData("010120-001-CARIB")]
    public async Task LookupAsync_TakesWhatAddingTakes(string code)
    {
        var lookup = Substitute.For<IMovieLookupService>();
        lookup.LookupAsync(default!, default).ReturnsForAnyArgs(new MovieLookupOutcome(null, Failure: JavinizerScrapeFailure.NotConfigured));

        Assert.True((await ApiMovieWriteOperations.ValidateCodeAsync(code, Library(), default)).IsSuccess);
        var outcome = await ApiMovieOperations.LookupAsync(code, lookup, Library(), default);

        Assert.Equal(ApiErrorKind.Unavailable, outcome.Error!.Kind);
        await lookup.Received(1).LookupAsync(code.Trim(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task LookupAsync_OtherText_NeverReachesTheService_UnlessItIsATrackedMoviesCode()
    {
        var lookup = Substitute.For<IMovieLookupService>();
        lookup.LookupAsync(default!, default).ReturnsForAnyArgs(new MovieLookupOutcome(null, Failure: JavinizerScrapeFailure.NotConfigured));

        var refused = await ApiMovieOperations.LookupAsync("hello world", lookup, Library(), default);
        await lookup.DidNotReceiveWithAnyArgs().LookupAsync(default!, default);
        var tracked = await ApiMovieOperations.LookupAsync("hello world", lookup, Library("HELLO WORLD"), default);

        Assert.Equal(ApiErrorKind.Invalid, refused.Error!.Kind);
        Assert.Equal(ApiErrorKind.Unavailable, tracked.Error!.Kind);
    }

    [Fact]
    public async Task AddAsync_AnInvalidCode_NeverReachesTheService()
    {
        var adds = Substitute.For<IMovieAddService>();

        var outcome = await ApiMovieWriteOperations.AddAsync("  ", adds, Library(), default);

        Assert.Equal(ApiErrorKind.Invalid, outcome.Error!.Kind);
        await adds.DidNotReceiveWithAnyArgs().AddIfNotTrackedAsync(default!, default);
    }

    [Theory]
    [InlineData(200, 200, true)]
    [InlineData(200, 201, false)]
    [InlineData(500, 201, true)]
    [InlineData(500, 0, false)]
    public async Task BulkEditAsync_CapsTheIdsAtTheCallersLimit(int max, int count, bool accepted)
    {
        var bulk = Substitute.For<IMovieBulkEditService>();
        bulk.ApplyAsync(Arg.Any<IReadOnlyList<int>>(), Arg.Any<MovieBulkEdit>(), Arg.Any<CancellationToken>())
            .Returns(new MovieBulkEditOutcome(null, []));

        var outcome = await ApiMovieWriteOperations.BulkEditAsync(
            new MovieBulkEditRequest([.. Enumerable.Range(1, count)], IsFavorite: true), max, bulk, Substitute.For<ITagService>(), default);

        Assert.Equal(accepted, outcome.Error is null);
        if (!accepted)
        {
            Assert.Contains($"between 1 and {max}", outcome.Error!.FieldErrors!["movieIds"][0]);
            await bulk.DidNotReceiveWithAnyArgs().ApplyAsync(default!, default!, default);
        }
    }

    [Fact]
    public async Task BulkEditAsync_NeedsAnEdit_AndATagCantBeAddedAndRemoved()
    {
        var bulk = Substitute.For<IMovieBulkEditService>();

        var empty = await ApiMovieWriteOperations.BulkEditAsync(new MovieBulkEditRequest([1]), 200, bulk, Substitute.For<ITagService>(), default);
        var both = await ApiMovieWriteOperations.BulkEditAsync(new MovieBulkEditRequest([1], AddTagIds: [3], RemoveTagIds: [3]), 200, bulk, Substitute.For<ITagService>(), default);

        Assert.Contains("", empty.Error!.FieldErrors!.Keys);
        Assert.Contains("removeTagIds", both.Error!.FieldErrors!.Keys);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("delete")]
    public async Task ReviewAsync_AnUnknownAction_IsInvalid(string? action)
    {
        var outcome = await ApiMovieWriteOperations.ReviewAsync(1, action, Substitute.For<IMovieCleanupService>(), Substitute.For<IMovieDetailQueryService>(), default);

        Assert.Equal(ApiErrorKind.Invalid, outcome.Error!.Kind);
        Assert.Contains("snooze", outcome.Error.FieldErrors!["action"][0]);
    }

    [Fact]
    public async Task ReviewAsync_RunsTheNamedAction_AnyCase()
    {
        var cleanup = Substitute.For<IMovieCleanupService>();
        var details = Substitute.For<IMovieDetailQueryService>();
        details.ExistsAsync(1, Arg.Any<CancellationToken>()).Returns(true);
        details.GetByIdAsync(1, Arg.Any<CancellationToken>()).Returns(new Movie { Id = 1, Code = "ABC-123" });
        details.GetCastAsync(Arg.Any<Movie>(), Arg.Any<CancellationToken>()).Returns([]);
        cleanup.StampReviewedAsync(1, Arg.Any<CancellationToken>()).Returns(OperationResult.Ok());

        var outcome = await ApiMovieWriteOperations.ReviewAsync(1, " Reviewed ", cleanup, details, default);

        Assert.Equal(1, outcome.Value?.Id);
        await cleanup.Received(1).StampReviewedAsync(1, Arg.Any<CancellationToken>());
    }

    [Fact]
    public void JavinizerFieldNames_AreTheCamelCaseContractNames()
    {
        Assert.Contains("originalTitle", ApiEnum.Names<JavinizerField>());
        Assert.Equal(Enum.GetValues<JavinizerField>().Length, ApiEnum.Names<JavinizerField>().Count);
    }

    [Theory]
    [InlineData("originalTitle", JavinizerField.OriginalTitle)]
    [InlineData(" GENRES ", JavinizerField.Genres)]
    public void TryParseJavinizerField_AnyCase(string name, JavinizerField expected)
    {
        Assert.True(ApiEnum.TryParse<JavinizerField>(name, out var field));
        Assert.Equal(expected, field);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("poster")]
    [InlineData("1")]
    public void TryParseJavinizerField_RejectsAnUnknownName(string? name) =>
        Assert.False(ApiEnum.TryParse<JavinizerField>(name, out _));

    [Fact]
    public async Task DeleteAsync_AFolderThatCantBeDeleted_IsUnprocessable_WithoutItsPath()
    {
        var details = Substitute.For<IMovieDetailQueryService>();
        details.GetByIdAsync(7, Arg.Any<CancellationToken>()).Returns(new Movie { Id = 7, Code = "ABP-7" });
        var movies = Substitute.For<IMovieService>();
        movies.DeleteAsync(7, true, Arg.Any<CancellationToken>())
            .Returns(OperationResult.Fail("Refusing to delete \"/srv/media/ABP-7\": it isn't a folder directly inside a configured local library root."));

        var outcome = await ApiMovieWriteOperations.DeleteAsync(7, deleteFiles: true, movies, details, default);

        Assert.Equal(ApiErrorKind.Unprocessable, outcome.Error?.Kind);
        Assert.DoesNotContain("/srv/media", outcome.Error!.Message);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, Assert.IsType<ProblemHttpResult>(outcome.Error.ToProblem()).StatusCode);
    }

    [Fact]
    public async Task DeleteAsync_AnUnknownMovie_IsNotFound_AndNeverReachesTheService()
    {
        var movies = Substitute.For<IMovieService>();

        var outcome = await ApiMovieWriteOperations.DeleteAsync(8, deleteFiles: false, movies, Substitute.For<IMovieDetailQueryService>(), default);

        Assert.Equal(ApiErrorKind.NotFound, outcome.Error?.Kind);
        await movies.DidNotReceiveWithAnyArgs().DeleteAsync(default, default, default);
    }

    [Fact]
    public void Refused_ADuplicateName_IsAConflictNamingTheActorOrTag()
    {
        var actor = ApiActorOperations.Refused(ActorOperationResult.Duplicate(3, "Taken."));
        var tag = ApiTagOperations.Refused(TagOperationResult.Duplicate(4, "Taken."));
        var other = ApiTagOperations.Refused(TagOperationResult.Fail("No."));

        Assert.Equal(3, Assert.IsType<ProblemHttpResult>(actor.ToProblem()).ProblemDetails.Extensions["actorId"]);
        Assert.Equal(StatusCodes.Status409Conflict, Assert.IsType<ProblemHttpResult>(tag.ToProblem()).StatusCode);
        Assert.Equal(4, tag.Extensions!["tagId"]);
        Assert.Equal(ApiErrorKind.Unprocessable, other.Kind);
    }

    [Fact]
    public async Task MergeAsync_AnUnidentifiedPerformer_NeverRewritesNfoFiles()
    {
        var actors = Substitute.For<IActorService>();
        var merges = Substitute.For<IActorMergeService>();
        actors.GetByIdAsync(1, Arg.Any<CancellationToken>()).Returns(new Actor { Id = 1, FirstName = "Unidentified 1", LastName = "ABP-1", PlaceholderMovieId = 9 });
        actors.ExistsAsync(2, Arg.Any<CancellationToken>()).Returns(true);
        merges.MergeAsync(1, 2, Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(ActorOperationResult.Fail("stop here"));

        await ApiActorOperations.MergeAsync(1, 2, updateNfoOnDisk: true, actors, merges, default);

        await merges.Received(1).MergeAsync(1, 2, false, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AMovieChangedElsewhere_IsAConflict_OverRestAndMcp()
    {
        var details = Substitute.For<IMovieDetailQueryService>();
        details.ExistsAsync(5, Arg.Any<CancellationToken>()).Returns(true);
        var cleanup = Substitute.For<IMovieCleanupService>();
        cleanup.BlacklistAsync(5, Arg.Any<CancellationToken>()).Returns(OperationResult.ChangedElsewhere());

        var outcome = await ApiMovieWriteOperations.SetBlacklistedAsync(5, true, cleanup, details, default);

        Assert.Equal(409, Assert.IsType<ProblemHttpResult>(outcome.Error!.ToProblem()).StatusCode);
        var text = Assert.IsType<ModelContextProtocol.Protocol.TextContentBlock>(Assert.Single(Javbuddy.Services.Mcp.McpToolResults.Error(outcome.Error!).Content)).Text;
        Assert.Equal($"Conflict: {OperationResult.ChangedElsewhereMessage}", text);
    }

    public static TheoryData<OperationResult, int, string> RefusedMetadataEdits => new()
    {
        { OperationResult.ChangedElsewhere(), 409, $"Conflict: {OperationResult.ChangedElsewhereMessage}" },
        { OperationResult.Fail("The studio can't be saved."), 422, "Refused: The studio can't be saved." },
    };

    [Theory]
    [MemberData(nameof(RefusedMetadataEdits))]
    public async Task ARefusedMetadataEdit_SaysWhy_OverRestAndMcp(OperationResult refusal, int status, string message)
    {
        var (movies, details) = MovieToEdit(refusal);

        var rest = await PatchTitleAsync(movies, details);
        var mcp = await MovieTools(movies, details).UpdateMovieMetadata(5, title: "New");

        Assert.Equal(status, Assert.IsType<ProblemHttpResult>(rest.Error!.ToProblem()).StatusCode);
        Assert.True(mcp.IsError);
        Assert.Equal(message, TextOf(mcp));
    }

    // Deleted right after the edit was saved: gone when the operation reads it back, or only when the MCP tool reads the
    // fields it answers. The movie was still there when the edit started.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task AMovieDeletedRightAfterItsMetadataEdit_IsNotFound_OverRestAndMcp(int readsBeforeItIsGone)
    {
        var (movies, details) = MovieToEdit(OperationResult.Ok());
        var movie = new Movie { Id = 5, Code = "ABP-5", MetaTitle = "New" };
        var reads = 0;
        details.GetByIdAsync(5, Arg.Any<CancellationToken>()).Returns(_ => ++reads <= readsBeforeItIsGone ? movie : null);

        var mcp = await MovieTools(movies, details).UpdateMovieMetadata(5, title: "New");

        Assert.True(mcp.IsError);
        Assert.Contains("No movie has the id 5.", TextOf(mcp));
        Assert.Equal(readsBeforeItIsGone + 1, reads);

        details.GetByIdAsync(5, Arg.Any<CancellationToken>()).Returns((Movie?)null);
        var rest = await PatchTitleAsync(movies, details);

        Assert.Equal(404, Assert.IsType<ProblemHttpResult>(rest.Error!.ToProblem()).StatusCode);
    }

    /// <summary>A client that applies all changed fields would store the length from before the scenes were removed.</summary>
    [Fact]
    public async Task AFetchForAMovieWithRemovedScenes_ShowsTheFullRuntime_ButNotAsAChange()
    {
        var (movies, details) = MovieToEdit(OperationResult.Ok());
        movies.FetchJavinizerMetadataAsync(5, Arg.Any<CancellationToken>())
            .Returns(new MovieMetadataFetchResult(true, Scraped: new MovieViewDto { Runtime = 120 }, IsShortened: true));

        var fetched = await ApiMovieWriteOperations.FetchJavinizerAsync(5, movies, details, new ApiHandoffCache(TimeProvider.System), default);

        Assert.Equal(new JavinizerFieldDiff(JavinizerField.Runtime, null, "120", false), fetched.Value!.Diff.Single(d => d.Field == JavinizerField.Runtime));
    }

    [Theory]
    [MemberData(nameof(RefusedMetadataEdits))]
    public async Task ARefusedApplyOfFetchedMetadata_SaysWhy_OverMcp(OperationResult refusal, int status, string message)
    {
        var (movies, details) = MovieToEdit(OperationResult.Ok());
        details.ExistsAsync(5, Arg.Any<CancellationToken>()).Returns(true);
        movies.ApplyJavinizerMetadataAsync(5, Arg.Any<MovieViewDto>(), Arg.Any<MovieMetadataImportOptions>(), Arg.Any<CancellationToken>()).Returns(refusal);
        var handoffs = new ApiHandoffCache(TimeProvider.System);

        var rest = await ApiMovieWriteOperations.ApplyJavinizerAsync(5, Fetched(handoffs), [JavinizerField.Title], movies, details, handoffs, default);
        var mcp = await MovieTools(movies, details, handoffs).ApplyMovieMetadata(Fetched(handoffs), [JavinizerField.Title]);

        Assert.Equal(status, Assert.IsType<ProblemHttpResult>(rest.Error!.ToProblem()).StatusCode);
        Assert.True(mcp.IsError);
        Assert.Equal(message, TextOf(mcp));
    }

    // Gone before the fields are applied, when the operation reads the movie back, or when the tool reads the fields it answers.
    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(1)]
    public async Task AMovieDeletedAroundAnApplyOfFetchedMetadata_IsNotFound_OverMcp(int? readsBeforeItIsGone)
    {
        var (movies, details) = MovieToEdit(OperationResult.Ok());
        details.ExistsAsync(5, Arg.Any<CancellationToken>()).Returns(readsBeforeItIsGone is not null);
        var reads = 0;
        details.GetByIdAsync(5, Arg.Any<CancellationToken>()).Returns(_ => ++reads <= readsBeforeItIsGone ? new Movie { Id = 5, Code = "ABP-5" } : null);
        movies.ApplyJavinizerMetadataAsync(5, Arg.Any<MovieViewDto>(), Arg.Any<MovieMetadataImportOptions>(), Arg.Any<CancellationToken>()).Returns(new MovieMetadataApplied([MovieMetadataField.Title], []));
        var handoffs = new ApiHandoffCache(TimeProvider.System);

        var mcp = await MovieTools(movies, details, handoffs).ApplyMovieMetadata(Fetched(handoffs), [JavinizerField.Title]);

        Assert.True(mcp.IsError);
        Assert.Contains("No movie has the id 5.", TextOf(mcp));
        Assert.Equal(readsBeforeItIsGone + 1 ?? 0, reads);
        await movies.Received(readsBeforeItIsGone is null ? 0 : 1)
            .ApplyJavinizerMetadataAsync(5, Arg.Any<MovieViewDto>(), Arg.Any<MovieMetadataImportOptions>(), Arg.Any<CancellationToken>());
    }

    private static string Fetched(ApiHandoffCache handoffs) =>
        handoffs.Add(5, new MovieMetadataFetchResult(true, Scraped: new MovieViewDto { Title = "New" })).Id;

    private static (IMovieService Movies, IMovieDetailQueryService Details) MovieToEdit(OperationResult result)
    {
        var details = Substitute.For<IMovieDetailQueryService>();
        details.GetByIdAsync(5, Arg.Any<CancellationToken>()).Returns(new Movie { Id = 5, Code = "ABP-5", MetaTitle = "Old" });
        details.GetCastAsync(Arg.Any<Movie>(), Arg.Any<CancellationToken>()).Returns([]);
        var movies = Substitute.For<IMovieService>();
        movies.UpdateMetadataAsync(5, Arg.Is<MovieMetadataUpdate>(update => update.MetaTitle == "New"), Arg.Any<bool>(),
            Arg.Is<MovieMetadataUpdate?>(loaded => loaded != null), Arg.Any<CancellationToken>()).Returns(result);
        return (movies, details);
    }

    /// <summary>What the REST route does once it has found the movie.</summary>
    private static Task<ApiOutcome<MovieMetadataPatchResult>> PatchTitleAsync(IMovieService movies, IMovieDetailQueryService details) =>
        ApiMovieWriteOperations.PatchMetadataAsync(new Movie { Id = 5, Code = "ABP-5", MetaTitle = "Old" },
            System.Text.Json.JsonSerializer.SerializeToElement(new { title = "New" }), createMissingNfo: true, movies, details, default);

    private static McpMovieWriteTools MovieTools(IMovieService movies, IMovieDetailQueryService details, ApiHandoffCache? handoffs = null) => new(
        Substitute.For<IMovieAddService>(), Library(), movies, details, Substitute.For<IMovieCleanupService>(), Substitute.For<IMovieRescanService>(),
        Substitute.For<IMovieBulkEditService>(), Substitute.For<ITagService>(), Substitute.For<IActorService>(), handoffs ?? new ApiHandoffCache(TimeProvider.System));

    private static string TextOf(ModelContextProtocol.Protocol.CallToolResult result) =>
        Assert.IsType<ModelContextProtocol.Protocol.TextContentBlock>(Assert.Single(result.Content)).Text;

    [Fact]
    public async Task AStatusOrFavoriteThatKeepsLosing_IsAConflict()
    {
        var movies = Substitute.For<IMovieService>();
        var details = Substitute.For<IMovieDetailQueryService>();
        movies.SetStatusAsync(5, MovieStatus.Got, Arg.Any<CancellationToken>()).ThrowsAsync(new MovieConflictException([5]));
        movies.SetFavoriteAsync(5, true, Arg.Any<CancellationToken>()).ThrowsAsync(new MovieConflictException([5]));

        var status = await ApiMovieWriteOperations.SetStatusAsync(5, ApiMovieStatus.Got, movies, details, default);
        var favorite = await ApiMovieWriteOperations.SetFavoriteAsync(5, true, movies, details, default);

        Assert.Equal((ApiErrorKind.Conflict, ApiErrorKind.Conflict), (status.Error!.Kind, favorite.Error!.Kind));
        Assert.Equal(OperationResult.ChangedElsewhereMessage, status.Error.Message);
    }

    [Fact]
    public async Task AnActorEditThatKeepsLosing_IsAConflict_OnEveryActorWrite()
    {
        var actors = Substitute.For<IActorService>();
        var merges = Substitute.For<IActorMergeService>();
        var lost = ActorOperationResult.Fail("Changed elsewhere.") with { IsConflict = true };
        actors.GetByIdAsync(1, Arg.Any<CancellationToken>()).Returns(new Actor { Id = 1, FirstName = "Aika" });
        actors.ExistsAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(true);
        actors.AddAliasAsync(1, "Rin", Arg.Any<CancellationToken>()).Returns(lost);
        merges.MergeAsync(1, 2, Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(lost);

        var alias = await ApiActorOperations.AddAliasAsync(1, "Rin", actors, default);
        var merge = await ApiActorOperations.MergeAsync(1, 2, false, actors, merges, default);

        Assert.Equal(ApiErrorKind.Conflict, ApiActorOperations.Refused(lost).Kind);
        Assert.Equal((ApiErrorKind.Conflict, ApiErrorKind.Conflict), (alias.Error!.Kind, merge.Error!.Kind));
    }

    [Theory]
    [InlineData("""{"tagIds":[1],"action":"merge"}""", "targetTagId")]
    [InlineData("""{"tagIds":[]}""", "tagIds")]
    public async Task BulkAsync_ValidatesTheActionsArguments_BeforeReachingTheService(string json, string field)
    {
        var tags = Substitute.For<ITagService>();
        var request = System.Text.Json.JsonSerializer.Deserialize<TagBulkRequest>(json, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));

        var outcome = await ApiTagOperations.BulkAsync(request, 500, tags, default);

        Assert.Equal(ApiErrorKind.Invalid, outcome.Error?.Kind);
        Assert.True(outcome.Error!.FieldErrors!.ContainsKey(field), outcome.Error.Message);
        Assert.Empty(tags.ReceivedCalls());
    }

    [Fact]
    public async Task CheckFilterIds_AsksOncePerKind_AndOnlyForTheKindsSent()
    {
        var actors = Substitute.For<IActorService>();
        actors.GetUnknownIdsAsync(Arg.Any<IReadOnlyCollection<int>>(), Arg.Any<CancellationToken>()).Returns([3]);
        var tags = Substitute.For<ITagService>();
        var errors = new Dictionary<string, string[]>();

        await ApiMovieOperations.CheckFilterIdsAsync(null, actors, tags, errors, CancellationToken.None);
        await ApiMovieOperations.CheckFilterIdsAsync(new MovieQueryFilter(ActorTagIds: []), actors, tags, errors, CancellationToken.None);
        Assert.Empty(actors.ReceivedCalls());
        Assert.Empty(tags.ReceivedCalls());

        await ApiMovieOperations.CheckFilterIdsAsync(new MovieQueryFilter(ActorIds: [1, 3], ExcludedActorIds: [3, 2]), actors, tags, errors, CancellationToken.None);

        Assert.Single(actors.ReceivedCalls());
        Assert.Empty(tags.ReceivedCalls());
        Assert.Equal(["filter.actorIds", "filter.excludedActorIds"], errors.Keys);
        Assert.All(errors.Values, message => Assert.Equal(["No actor has the id 3."], message));
    }
}

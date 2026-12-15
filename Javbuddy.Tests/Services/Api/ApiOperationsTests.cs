using Javbuddy.Models;
using Javbuddy.Services.Api;
using Javbuddy.Services.Common;
using Javbuddy.Services.Movies;
using Javbuddy.Startup.Api;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using NSubstitute;

namespace Javbuddy.Tests.Services.Api;

// The shared operations REST and MCP both run: their validation, caps and how an error maps to a status.
public class ApiOperationsTests
{
    [Theory]
    [InlineData(ApiErrorKind.Invalid, 400)]
    [InlineData(ApiErrorKind.NotFound, 404)]
    [InlineData(ApiErrorKind.Conflict, 409)]
    [InlineData(ApiErrorKind.Gone, 410)]
    [InlineData(ApiErrorKind.Unprocessable, 422)]
    [InlineData(ApiErrorKind.BadGateway, 502)]
    [InlineData(ApiErrorKind.Unavailable, 503)]
    public void EveryErrorKindHasAStatus(ApiErrorKind kind, int status) =>
        Assert.Equal(status, ApiOutcomeResults.StatusCode(kind));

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
    [InlineData("abp1", "abp1")]
    public void ValidateCode_TrimsAGoodCode(string code, string expected) =>
        Assert.Equal(expected, ApiMovieWriteOperations.ValidateCode(code).Value);

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    [InlineData("---")]
    [InlineData("A12345678901234567890123456789012345678901234567890")]
    public void ValidateCode_RejectsANonCode(string? code) =>
        Assert.Equal(ApiErrorKind.Invalid, ApiMovieWriteOperations.ValidateCode(code).Error!.Kind);

    [Fact]
    public async Task AddAsync_AnInvalidCode_NeverReachesTheService()
    {
        var adds = Substitute.For<IMovieAddService>();

        var outcome = await ApiMovieWriteOperations.AddAsync("  ", adds, default);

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
            new MovieBulkEditRequest([.. Enumerable.Range(1, count)], IsFavorite: true), max, bulk, default);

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

        var empty = await ApiMovieWriteOperations.BulkEditAsync(new MovieBulkEditRequest([1]), 200, bulk, default);
        var both = await ApiMovieWriteOperations.BulkEditAsync(new MovieBulkEditRequest([1], AddTagIds: [3], RemoveTagIds: [3]), 200, bulk, default);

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
        details.GetByIdAsync(1, Arg.Any<CancellationToken>()).Returns(new Movie { Id = 1, Code = "ABP-1" });
        cleanup.StampReviewedAsync(1, Arg.Any<CancellationToken>()).Returns(OperationResult.Ok());

        var outcome = await ApiMovieWriteOperations.ReviewAsync(1, " Reviewed ", cleanup, details, default);

        Assert.True(outcome.Value);
        await cleanup.Received(1).StampReviewedAsync(1, Arg.Any<CancellationToken>());
    }

    [Fact]
    public void JavinizerFieldNames_AreTheCamelCaseContractNames()
    {
        Assert.Contains("originalTitle", ApiMappers.JavinizerFieldNames);
        Assert.Equal(Enum.GetValues<JavinizerField>().Length, ApiMappers.JavinizerFieldNames.Count);
    }

    [Theory]
    [InlineData("originalTitle", JavinizerField.OriginalTitle)]
    [InlineData(" GENRES ", JavinizerField.Genres)]
    public void TryParseJavinizerField_AnyCase(string name, JavinizerField expected)
    {
        Assert.True(ApiMappers.TryParseJavinizerField(name, out var field));
        Assert.Equal(expected, field);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("poster")]
    [InlineData("1")]
    public void TryParseJavinizerField_RejectsAnUnknownName(string? name) =>
        Assert.False(ApiMappers.TryParseJavinizerField(name, out _));
}

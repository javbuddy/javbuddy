using Javbuddy.Services.Api;

namespace Javbuddy.Startup.Api;

/// <summary>Turns the shared API operations' <see cref="ApiOutcome{T}"/> into the REST routes' responses: the value
/// through the route's own success result, an <see cref="ApiError"/> as its RFC 7807 problem.</summary>
public static class ApiOutcomeResults
{
    public static IResult ToResult<T>(this ApiOutcome<T> outcome, Func<T, IResult> ok) =>
        outcome.IsSuccess ? ok(outcome.Value) : outcome.Error.ToProblem();

    public static async Task<IResult> ToResultAsync<T>(this Task<ApiOutcome<T>> outcome, Func<T, IResult> ok) =>
        (await outcome).ToResult(ok);

    public static IResult ToProblem(this ApiError error) => error.Kind switch
    {
        ApiErrorKind.Invalid => TypedResults.ValidationProblem(error.FieldErrors ?? new Dictionary<string, string[]> { [""] = [error.Message] }),
        _ => TypedResults.Problem(statusCode: StatusCode(error.Kind), detail: error.Message, extensions: error.Extensions),
    };

    public static int StatusCode(ApiErrorKind kind) => kind switch
    {
        ApiErrorKind.Invalid => StatusCodes.Status400BadRequest,
        ApiErrorKind.NotFound => StatusCodes.Status404NotFound,
        ApiErrorKind.Conflict => StatusCodes.Status409Conflict,
        ApiErrorKind.Gone => StatusCodes.Status410Gone,
        ApiErrorKind.TooLarge => StatusCodes.Status413PayloadTooLarge,
        ApiErrorKind.Unprocessable => StatusCodes.Status422UnprocessableEntity,
        ApiErrorKind.BadGateway => StatusCodes.Status502BadGateway,
        ApiErrorKind.Unavailable => StatusCodes.Status503ServiceUnavailable,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };
}

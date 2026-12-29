using System.Diagnostics.CodeAnalysis;
using Javbuddy.Services.Common;

namespace Javbuddy.Services.Api;

/// <summary>Why an API operation failed. Each adapter turns it into its own error: the REST routes into a
/// ProblemDetails status (see <c>ApiOutcomeResults</c>), the MCP tools into a tool error.</summary>
public enum ApiErrorKind
{
    /// <summary>A bad argument (REST 400 ValidationProblem); <see cref="ApiError.FieldErrors"/> says which.</summary>
    Invalid,

    /// <summary>An unknown id or code (REST 404).</summary>
    NotFound,

    /// <summary>Already running, already tracked, a name another item has, or a movie changed elsewhere while it was
    /// being edited (REST 409).</summary>
    Conflict,

    /// <summary>A handoff id that's unknown or expired (REST 410).</summary>
    Gone,

    /// <summary>The request body, or a file in it, holds more bytes than the server takes (REST 413). A limit on
    /// anything else (how many files, how many pixels, a name's length) isn't this.</summary>
    TooLarge,

    /// <summary>The service refused, with its reason (REST 422).</summary>
    Unprocessable,

    /// <summary>An integration failed (REST 502).</summary>
    BadGateway,

    /// <summary>An integration isn't configured, or the r18.dev catalog isn't imported (REST 503).</summary>
    Unavailable,
}

/// <summary>One failed API operation: its kind, a message for the caller (never carrying a server path), the per-field
/// messages of an <see cref="ApiErrorKind.Invalid"/> one, and any extra members a REST problem carries (the id a 409
/// names, the ids a queue removal's 502 lists).</summary>
public sealed record ApiError(
    ApiErrorKind Kind,
    string Message,
    IReadOnlyDictionary<string, string[]>? FieldErrors = null,
    IReadOnlyDictionary<string, object?>? Extensions = null)
{
    public static ApiError Invalid(Dictionary<string, string[]> errors) =>
        new(ApiErrorKind.Invalid, string.Join(" ", errors.SelectMany(e => e.Value)), errors);

    public static ApiError Invalid(string field, string message) =>
        Invalid(new Dictionary<string, string[]> { [field] = [message] });

    /// <summary>A setter's body (<see cref="FlagRequest"/>) without its flag.</summary>
    public static ApiError FlagRequired() => Invalid("value", "value must be true or false.");

    public static ApiError NotFound(string message) => new(ApiErrorKind.NotFound, message);

    public static ApiError Conflict(string message, IReadOnlyDictionary<string, object?>? extensions = null) =>
        new(ApiErrorKind.Conflict, message, Extensions: extensions);

    public static ApiError Gone(string message) => new(ApiErrorKind.Gone, message);

    public static ApiError TooLarge(string message) => new(ApiErrorKind.TooLarge, message);

    /// <summary>The service refused: its reason, with any server path replaced.</summary>
    public static ApiError Unprocessable(string? message) =>
        new(ApiErrorKind.Unprocessable, ApiMappers.RedactPaths(message) ?? "The change couldn't be made.");

    /// <summary>What a service refused: a <see cref="Conflict"/> when the movie was changed elsewhere since it was read, a
    /// <see cref="BadGateway"/> when an integration failed, else <see cref="Unprocessable"/>.</summary>
    public static ApiError Refused(OperationResult result) =>
        result.IsConflict
            ? Conflict(ApiMappers.RedactPaths(result.ErrorMessage) ?? OperationResult.ChangedElsewhereMessage)
            : result.IsIntegrationFailure
                ? BadGateway(ApiMappers.RedactPaths(result.ErrorMessage) ?? "An integration failed.")
                : Unprocessable(result.ErrorMessage);

    public static ApiError BadGateway(string message, IReadOnlyDictionary<string, object?>? extensions = null) =>
        new(ApiErrorKind.BadGateway, message, Extensions: extensions);

    public static ApiError Unavailable(string message) => new(ApiErrorKind.Unavailable, message);

    public static ApiError MovieNotFound(int id) => NotFound($"No movie has the id {id}.");

    public static ApiError ActorNotFound(int id) => NotFound($"No actor has the id {id}.");

    public static ApiError TagNotFound(int id) => NotFound($"No tag has the id {id}.");
}

/// <summary>An API operation's result: a value, or the <see cref="ApiError"/> it failed with. Shared by the REST routes
/// and the MCP tools, so both answer the same thing for the same input. Test <see cref="IsSuccess"/> before using either:
/// it tells the compiler which of the two isn't null (for a nullable <typeparamref name="T"/>, a successful value may
/// still be null). A deliberate exception to the "no generic result type, no implicit conversion" coding rule; see
/// docs/architecture.md, Public API.</summary>
public sealed class ApiOutcome<T>
{
    private ApiOutcome(T? value, ApiError? error)
    {
        Value = value;
        Error = error;
    }

    [MemberNotNullWhen(true, nameof(Value))]
    [MemberNotNullWhen(false, nameof(Error))]
    public bool IsSuccess => Error is null;

    public T? Value { get; }

    public ApiError? Error { get; }

    public static ApiOutcome<T> Ok(T value) => new(value, null);

    public static ApiOutcome<T> Fail(ApiError error) => new(default, error);

    public static implicit operator ApiOutcome<T>(ApiError error) => Fail(error);
}

public static class ApiOutcome
{
    public static ApiOutcome<T> Ok<T>(T value) => ApiOutcome<T>.Ok(value);
}

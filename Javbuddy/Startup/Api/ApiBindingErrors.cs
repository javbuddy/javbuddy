using System.Text.Json;
using System.Text.RegularExpressions;

namespace Javbuddy.Startup.Api;

/// <summary>Turns a minimal-API binding failure on <c>/api/v1</c> and <c>/mcp</c> (a malformed JSON body, a field or an
/// enum name the contract doesn't have, <c>?take=abc</c>) into the documented 400 ValidationProblem naming the field, instead of
/// a bare 400 (Production) or the developer exception page (Development). Binding runs before an operation does, so
/// these failures never reach the operations' own validation. It needs
/// <see cref="Microsoft.AspNetCore.Routing.RouteHandlerOptions.ThrowOnBadRequest"/> on, which
/// <see cref="UseBareBadRequests"/> undoes for every other route.</summary>
public static partial class ApiBindingErrors
{
    /// <summary>Answers a <see cref="BadHttpRequestException"/> thrown below as a ProblemDetails body: a 400 is a
    /// ValidationProblem (see <see cref="ToErrors"/>), any other status (415 for a body that isn't JSON, 413 for one too
    /// large) a ProblemDetails with that status.</summary>
    public static IApplicationBuilder UseApiBindingErrors(this IApplicationBuilder app) =>
        app.Use(async (context, next) =>
        {
            try
            {
                await next(context);
            }
            catch (BadHttpRequestException exception) when (!context.Response.HasStarted)
            {
                context.Response.Clear();
                await ToResult(exception).ExecuteAsync(context);
            }
        });

    /// <summary>A binding failure answers its status with no body, as minimal APIs do when they don't throw, so the
    /// status-code pages above handle it as before.</summary>
    public static IApplicationBuilder UseBareBadRequests(this IApplicationBuilder app) =>
        app.Use(async (context, next) =>
        {
            try
            {
                await next(context);
            }
            catch (BadHttpRequestException exception) when (!context.Response.HasStarted)
            {
                context.Response.Clear();
                context.Response.StatusCode = exception.StatusCode;
            }
        });

    public static IResult ToResult(BadHttpRequestException exception) =>
        exception.StatusCode == StatusCodes.Status400BadRequest
            ? TypedResults.ValidationProblem(ToErrors(exception))
            : TypedResults.Problem(statusCode: exception.StatusCode, detail: exception.Message);

    /// <summary>The field errors for a 400 binding failure, keyed as the operations key theirs: a body field by its
    /// JSON path without the leading <c>$.</c> ("status", "movieIds[1]"; the body as a whole is ""), a query or route
    /// parameter by its name. Malformed JSON is keyed "".</summary>
    public static Dictionary<string, string[]> ToErrors(BadHttpRequestException exception)
    {
        if (exception.InnerException is JsonException json)
        {
            var field = FieldOf(json.Path);
            var message = JsonMessage(json, field);
            // Malformed JSON is the body's fault as a whole, wherever the reader gave up.
            return new() { [message == NotJson ? "" : field] = [message] };
        }

        var match = ParameterPattern().Match(exception.Message);
        if (!match.Success)
        {
            return new() { [""] = [exception.Message] };
        }
        var type = match.Groups["type"].Value;
        var name = match.Groups["name"].Value;
        if (exception.Message.StartsWith("Required parameter", StringComparison.Ordinal))
        {
            return new() { [name] = [$"{name} is required."] };
        }
        if (exception.Message.StartsWith("Failed to read parameter", StringComparison.Ordinal))
        {
            return new() { [""] = ["The body must be a JSON object."] };
        }
        var value = SourceValuePattern().Match(exception.Message) is { Success: true } source ? source.Groups["value"].Value : null;
        var expected = ExpectedOf(type);
        return new() { [name] = [value is null ? $"{name} must be {expected}." : $"{name} must be {expected}; \"{value}\" isn't."] };
    }

    /// <summary>"$.status" → "status"; "$" or none → "" (the body as a whole). A name the path quotes, as it does one
    /// with a space, a dot or an apostrophe in it, is given as it was sent: "$['odd name']" → "odd name".</summary>
    public static string FieldOf(string? path) =>
        path is null or "$" ? "" : QuotedNamePattern().Replace(path, match => "." + match.Groups["name"].Value.Replace("\\'", "'")).TrimStart('$').TrimStart('.');

    /// <summary>Whether the body was refused for a field its type doesn't have (the API's JSON options, set in
    /// ServiceRegistration, refuse those).</summary>
    private static bool IsUnknownField(JsonException json) =>
        json.Message.Contains("could not be mapped to any .NET member", StringComparison.Ordinal);

    private static string JsonMessage(JsonException json, string field)
    {
        // The contract's own converters say what they take ("The value must be one of wanted, got."); the serializer's
        // messages name .NET types, so they're replaced.
        if (json.Message.StartsWith("The value must be", StringComparison.Ordinal))
        {
            return json.Message;
        }
        if (IsUnknownField(json))
        {
            return "Unknown field.";
        }
        if (json.Message.Contains("could not be converted", StringComparison.Ordinal))
        {
            return field.Length == 0 ? "The body must be a JSON object." : $"{field} has a value of the wrong type.";
        }
        return NotJson;
    }

    private const string NotJson = "The body isn't valid JSON.";

    /// <summary>What a parameter of the type takes. The type is as ASP.NET writes it: an optional number is a
    /// "Nullable&lt;int&gt;".</summary>
    private static string ExpectedOf(string type) => NullablePattern().Replace(type, "${type}") switch
    {
        "int" or "long" or "short" => "a whole number",
        "double" or "float" or "decimal" => "a number",
        "bool" => "true or false",
        "DateTime" or "DateTimeOffset" => "an ISO-8601 time",
        "DateOnly" => "a date (yyyy-mm-dd)",
        "Guid" => "a GUID",
        _ => "a valid value",
    };

    [GeneratedRegex("parameter \"(?<type>[^\"]+) (?<name>[^ \"]+)\"")]
    private static partial Regex ParameterPattern();

    [GeneratedRegex("^Nullable<(?<type>.+)>$")]
    private static partial Regex NullablePattern();

    [GeneratedRegex(@"\['(?<name>(?:\\'|[^'])*)'\]")]
    private static partial Regex QuotedNamePattern();

    [GeneratedRegex("from \"(?<value>.*)\"\\.$")]
    private static partial Regex SourceValuePattern();
}

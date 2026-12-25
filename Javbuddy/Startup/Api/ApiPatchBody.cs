using System.Text.Json;
using Javbuddy.Services.Api;

namespace Javbuddy.Startup.Api;

/// <summary>Reads a PATCH route's JSON body. It is read here rather than bound, so a field left out and a field sent as
/// null differ, and the route's <c>Accepts</c> stays its documented schema.</summary>
public static class ApiPatchBody
{
    /// <summary>Answers with <paramref name="apply"/> over the request's body, or a 400 when it isn't JSON.</summary>
    public static async Task<IResult> ApplyAsync(HttpContext http, Func<JsonElement, Task<IResult>> apply, CancellationToken ct)
    {
        JsonElement body;
        try
        {
            using var document = await JsonDocument.ParseAsync(http.Request.Body, cancellationToken: ct);
            body = document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return ApiError.Invalid("", "The body must be a JSON object.").ToProblem();
        }
        return await apply(body);
    }
}

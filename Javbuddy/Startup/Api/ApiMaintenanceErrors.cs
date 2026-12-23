using System.Globalization;
using Javbuddy.Services.Infrastructure;

namespace Javbuddy.Startup.Api;

/// <summary>Answers a request on <c>/api</c> that database maintenance kept from saving
/// (<see cref="DatabaseMaintenanceException"/>) with a 503 ProblemDetails and <c>Retry-After</c>, whichever route it was. Any
/// other database error stays a 500. MCP tools report theirs themselves (<c>McpMaintenanceFilter</c>).</summary>
public static class ApiMaintenanceErrors
{
    public static IApplicationBuilder UseApiMaintenanceErrors(this IApplicationBuilder app) =>
        app.Use(async (context, next) =>
        {
            try
            {
                await next(context);
            }
            catch (DatabaseMaintenanceException exception) when (!context.Response.HasStarted)
            {
                context.Response.Clear();
                context.Response.Headers.RetryAfter = ((int)DatabaseMaintenanceException.RetryAfter.TotalSeconds).ToString(CultureInfo.InvariantCulture);
                await TypedResults.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, detail: exception.Message).ExecuteAsync(context);
            }
        });
}

namespace Javbuddy.Startup;

/// <summary>Two headers on every answer. <c>nosniff</c>: a browser takes the content type as sent and never runs, say, a
/// text as a script. <c>same-origin</c>: another site, such as the host of a remote cover, isn't told Javbuddy's address.
/// The <c>frame-ancestors</c> policy on pages comes from Blazor.</summary>
public static class SecurityHeaders
{
    public static void UseSecurityHeaders(this IApplicationBuilder app) => app.Use((context, next) =>
    {
        // As the answer starts, not now: the exception handler clears every header before it writes the error page.
        context.Response.OnStarting(static state =>
        {
            var headers = ((HttpResponse)state).Headers;
            headers.XContentTypeOptions = "nosniff";
            headers["Referrer-Policy"] = "same-origin";
            return Task.CompletedTask;
        }, context.Response);
        return next(context);
    });
}

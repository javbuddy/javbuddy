using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Primitives;

namespace Javbuddy.Startup;

/// <summary>Refuses a request to <c>/mcp</c> whose <c>Origin</c> isn't Javbuddy's own address, with a 403: the MCP
/// specification asks for it, against DNS rebinding. A browser names the page's address there, and a page can't change that. Most
/// clients that aren't in a browser don't send it, so a request without it is let through.
/// <para>A page on another address couldn't use <c>/mcp</c> before either, without CORS headers. What this newly refuses
/// is a browser extension or a desktop app that sends an origin of its own, and a page that a proxy adds CORS headers
/// for.</para>
/// <para>Javbuddy's own address is the one the request came in on, after <see cref="ForwardedHeadersSetup"/> applied what a trusted
/// proxy forwards. That its host name is really Javbuddy's is what <see cref="HostNameFilter"/> checks, earlier.</para>
/// <para>ASP.NET Core's own cross-origin check (<c>ICsrfProtection</c>) lets every GET through and skips endpoints
/// without antiforgery, and CORS only sets headers.</para></summary>
public sealed partial class McpOriginFilter(RequestDelegate next, ILogger<McpOriginFilter> logger)
{
    /// <summary>How many different refusals are logged, so that nobody can fill the log. One is the origin with the own
    /// address, so that somebody who changes their proxy sees what Javbuddy gets now.</summary>
    public const int MaxLoggedRefusals = 20;

    private const string Detail =
        "Javbuddy's MCP server refused this request because its Origin header isn't the address Javbuddy was asked on. Web pages, browser "
        + "extensions and some desktop apps send that header. Use a client that doesn't send it, or a web page on Javbuddy's own address. If "
        + "it is a page on that address, the reverse proxy in front of Javbuddy has to send X-Forwarded-Proto: https and X-Forwarded-Host.";

    private readonly HashSet<(string Origin, string Own)> logged = [];

    public Task InvokeAsync(HttpContext context)
    {
        var header = context.Request.Headers.Origin;
        if (header.Count == 0) return next(context);

        var origin = ParseSingle(header);
        var own = GetOwn(context.Request);
        if (origin is not null && origin == own) return next(context);

        LogRefusal(origin, own);
        return TypedResults.Problem(Detail, statusCode: StatusCodes.Status403Forbidden).ExecuteAsync(context);
    }

    private static Address? ParseSingle(StringValues header) => header.Count == 1 ? Parse(header[0]) : null;

    /// <summary>From the <c>Host</c> header, which the forwarded-headers middleware overwrites with the forwarded host. Unlike
    /// <see cref="HttpRequest.Host"/> it has an international name as punycode, as browsers send it in <c>Origin</c>.</summary>
    private static Address? GetOwn(HttpRequest request) => Parse($"{request.Scheme}://{request.Headers.Host}");

    /// <summary>The address in the form browsers send it, or null for anything else: <c>null</c>, a path (even only a
    /// slash), a user name, another scheme. Parsed by hand, since <see cref="Uri"/> accepts and repairs too much.</summary>
    private static Address? Parse(string? value)
    {
        if (value is null || AddressPattern().Match(value) is not { Success: true } match) return null;

        var scheme = match.Groups["scheme"].Value.ToLowerInvariant();
        var host = match.Groups["host"].Value.ToLowerInvariant();
        if (host.StartsWith('['))
        {
            if (!IPAddress.TryParse(host, out var address)) return null;
            host = $"[{address}]";
        }
        var port = match.Groups["port"] is { Success: true } group
            ? int.Parse(group.Value, NumberStyles.None, CultureInfo.InvariantCulture)
            : scheme == "https" ? 443 : 80;
        return port <= IPEndPoint.MaxPort ? new Address(scheme, host, port) : null;
    }

    [GeneratedRegex(@"\A(?<scheme>[Hh][Tt][Tt][Pp][Ss]?)://(?<host>[A-Za-z0-9._-]{1,253}|\[[0-9A-Fa-f:.]{2,45}\])(:(?<port>[1-9][0-9]{0,4}))?\z", RegexOptions.ExplicitCapture)]
    private static partial Regex AddressPattern();

    private void LogRefusal(Address? origin, Address? own)
    {
        // Only what parsed is repeated: the rest can hold anything.
        var refusal = (Origin: origin?.ToString() ?? "(not a web address)", Own: own?.ToString() ?? "(not a web address)");
        bool last;
        lock (logged)
        {
            if (logged.Count >= MaxLoggedRefusals || !logged.Add(refusal)) return;
            last = logged.Count == MaxLoggedRefusals;
        }
        logger.LogWarning(
            "Refused an MCP request with the origin {Origin}: Javbuddy was asked on {Own}, and only answers web pages on that address. If both are your Javbuddy, the reverse proxy has to send X-Forwarded-Proto: https and X-Forwarded-Host. Further requests with these two addresses are refused without a log line.",
            refusal.Origin, refusal.Own);
        if (last)
        {
            logger.LogWarning("Refused MCP requests with {Count} different pairs of origin and own address since the start; further ones are refused without a log line.", MaxLoggedRefusals);
        }
    }

    private sealed record Address(string Scheme, string Host, int Port)
    {
        public override string ToString() => $"{Scheme}://{Host}:{Port.ToString(CultureInfo.InvariantCulture)}";
    }
}

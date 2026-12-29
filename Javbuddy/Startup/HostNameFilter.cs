using System.Net;
using System.Net.Sockets;
using Javbuddy.Services.Infrastructure;
using Microsoft.AspNetCore.HostFiltering;
using Microsoft.Extensions.Primitives;

namespace Javbuddy.Startup;

/// <summary>Which <c>Host</c> headers Javbuddy answers to. A web page can point its own name at Javbuddy's address (DNS
/// rebinding); the browser then counts Javbuddy as part of that page's site and lets it read everything. The name stays
/// the page's own, so refusing names that exist on the internet stops it. Always accepted are IP addresses,
/// <c>localhost</c>, names without a dot and <see cref="LocalEndings"/>; <c>AllowedHosts</c> adds other names, and
/// <c>*</c> in it accepts everything.</summary>
public sealed class HostNameRules
{
    public const string Key = "AllowedHosts";

    /// <summary>Endings nobody can register on the internet: reserved for local use, or never delegated.</summary>
    public static readonly IReadOnlyList<string> LocalEndings = [".local", ".lan", ".home", ".internal", ".home.arpa", ".localhost", ".localdomain"];

    // What ASP.NET Core's own host filtering also takes as "every host".
    private static readonly string[] AnyHost = ["*", "[::]", "0.0.0.0"];

    private readonly List<StringSegment> listed = [];
    private readonly bool acceptsAll;

    public HostNameRules(IConfiguration configuration, ILogger? logger = null)
    {
        foreach (var entry in EnvConfig.GetList(configuration, Key, Split))
        {
            if (AnyHost.Contains(entry, StringComparer.Ordinal))
            {
                acceptsAll = true;
            }
            else if (ToPattern(entry) is { } pattern)
            {
                listed.Add(pattern);
            }
            else
            {
                logger?.LogWarning("Configuration: ignoring {Key} entry \"{Entry}\": not a host name such as jav.example.com (no https://, no path).", Key, entry);
            }
        }
    }

    /// <summary>Whether <c>AllowedHosts</c> holds a usable entry.</summary>
    public bool IsConfigured => acceptsAll || listed.Count > 0;

    /// <param name="hostHeader">The raw <c>Host</c> header, with its port.</param>
    public bool Accepts(string? hostHeader)
    {
        // A browser always names a host. A bare HTTP/1.0 probe doesn't, and ASP.NET Core's own filtering lets it in too.
        if (acceptsAll || string.IsNullOrEmpty(hostHeader)) return true;

        if (GetHost(hostHeader) is not { } host) return false;

        return ParseAddress(host) is not null
            || !host.Contains('.')
            || LocalEndings.Any(ending => host.EndsWith(ending, StringComparison.OrdinalIgnoreCase))
            || HostString.MatchesAny(host, listed);
    }

    /// <summary>The host of a <c>Host</c> header without its port, or null when it is anything but a plain name or
    /// address, which must not be repeated in a log or an answer.</summary>
    public static string? GetHost(string? hostHeader)
    {
        // "nas." is "nas", written as a full DNS name.
        var host = new HostString(hostHeader ?? "").Host.TrimEnd('.');
        return ParseAddress(host) is not null || IsPlainName(host) ? host : null;
    }

    private static bool IsPlainName(string host) =>
        host.Length is > 0 and <= 253 && host.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');

    private static IPAddress? ParseAddress(string host)
    {
        if (host is ['[', .. var inner, ']'])
        {
            // No zone ("%eth0"): browsers don't send one.
            return !inner.Contains('%') && IPAddress.TryParse(inner, out var v6) && v6.AddressFamily == AddressFamily.InterNetworkV6 ? v6 : null;
        }
        return IPAddress.TryParse(host, out var v4) && v4.AddressFamily == AddressFamily.InterNetwork ? v4 : null;
    }

    /// <summary>An entry as <see cref="HostString.MatchesAny"/> compares it, or null when it isn't a host name. ASP.NET
    /// Core never matches an entry with a port, so the port is dropped: an address copied from the browser works.</summary>
    private static string? ToPattern(string entry)
    {
        if (entry.Contains('/')) return null;
        try
        {
            // Browsers send an international name as punycode.
            var host = new HostString(new HostString(entry).ToUriComponent()).Host.TrimEnd('.');
            return ParseAddress(host) is not null || IsPlainName(host.StartsWith("*.", StringComparison.Ordinal) ? host[2..] : host) ? host : null;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static List<string> Split(string scalar) =>
        scalar.Split([';', ',', '\n', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
}

/// <summary>Refuses a request whose host name <see cref="HostNameRules"/> doesn't accept, with a 400 that says which
/// setting to change.</summary>
public sealed class HostNameFilter(RequestDelegate next, IConfiguration configuration, ILogger<HostNameFilter> logger)
{
    /// <summary>How many different refused names are logged, so that a scanner can't fill the log.</summary>
    public const int MaxLoggedNames = 20;

    private readonly HostNameRules rules = new(configuration, logger);
    private readonly HashSet<string> loggedNames = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Puts the filter ahead of everything, in place of ASP.NET Core's own, which accepts only what is listed,
    /// not even the health check's 127.0.0.1, and can't explain itself. As the first startup filter it also runs before
    /// the forwarded-headers middleware that <c>ASPNETCORE_FORWARDEDHEADERS_ENABLED</c> adds: a page can send its own
    /// <c>X-Forwarded-Host</c>, but not its own <c>Host</c>.</summary>
    public static void Register(IServiceCollection services)
    {
        services.Configure<HostFilteringOptions>(options => options.AllowedHosts = ["*"]);
        services.Insert(0, ServiceDescriptor.Transient<IStartupFilter, StartupFilter>());
    }

    public Task InvokeAsync(HttpContext context)
    {
        var header = context.Request.Headers.Host.ToString();
        return rules.Accepts(header) ? next(context) : RefuseAsync(context, HostNameRules.GetHost(header));
    }

    private Task RefuseAsync(HttpContext context, string? host)
    {
        LogRefusal(host);
        context.Response.Headers.XContentTypeOptions = "nosniff";
        context.Response.Headers["Referrer-Policy"] = "same-origin";
        context.Response.Headers.CacheControl = "no-store";
        if (ApiEndpoints.IsApiRequest(context.Request))
        {
            return TypedResults.Problem(ApiDetail(host), statusCode: StatusCodes.Status400BadRequest).ExecuteAsync(context);
        }

        // Plain text, so that nothing in the name can become markup.
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        context.Response.ContentType = "text/plain; charset=utf-8";
        return context.Response.WriteAsync(Page(host), context.RequestAborted);
    }

    /// <summary>What to set <c>AllowedHosts</c> to, for a refused <paramref name="host"/>.</summary>
    private string Setting(string? host) =>
        $"{HostNameRules.Key}={(rules.IsConfigured ? "<what it lists now>;" : "")}{host ?? "jav.example.com"}";

    private string ApiDetail(string? host) =>
        $"Javbuddy doesn't answer to the host name of this request. If the name is yours, set the environment variable {Setting(host)} "
        + "and restart Javbuddy.";

    private string Page(string? host) =>
        $"""
        Javbuddy doesn't answer to {(host is null ? "this host name" : $"the host name {host}")}.

        This protects Javbuddy from web pages that try to reach it through your browser.
        If the name isn't yours, close this page.

        If it is your own name for Javbuddy, set this environment variable on Javbuddy and restart it:

            {Setting(host)}

        More: https://github.com/javbuddy/javbuddy/blob/main/docs/configuration.md#host-names

        """;

    private void LogRefusal(string? host)
    {
        var name = host ?? "(not a valid name)";
        bool last;
        lock (loggedNames)
        {
            if (loggedNames.Count >= MaxLoggedNames || !loggedNames.Add(name)) return;
            last = loggedNames.Count == MaxLoggedNames;
        }
        logger.LogWarning(
            "Refused a request for the host name {Host}. If it is your own name for Javbuddy, set {Setting} and restart. Further requests for this name are refused without a log line.",
            name, Setting(host));
        if (last)
        {
            logger.LogWarning("Refused requests for {Count} different host names since the start; further names are refused without a log line.", MaxLoggedNames);
        }
    }

    private sealed class StartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.UseMiddleware<HostNameFilter>();
            next(app);
        };
    }
}

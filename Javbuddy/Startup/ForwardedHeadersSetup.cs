using System.Net;
using Javbuddy.Services.Infrastructure;
using Microsoft.AspNetCore.HttpOverrides;

namespace Javbuddy.Startup;

/// <summary>Honours <c>X-Forwarded-For/Proto/Host</c> from a reverse proxy through ASP.NET Core's own middleware, so
/// <c>Request.Scheme</c>, <c>Request.Host</c> and <c>IsHttps</c> (HSTS) are right behind a proxy that terminates TLS,
/// and every absolute link built from the request (DeoVR, the OpenAPI server) follows. The headers are believed only
/// from a trusted proxy: by default any loopback or private-network address (what a proxy on the same host, Docker
/// network or LAN has), or exactly what <c>ForwardedHeaders:KnownProxies</c> / <c>ForwardedHeaders:KnownNetworks</c> list;
/// <c>ForwardedHeaders:Enabled=false</c> turns it off.</summary>
public static class ForwardedHeadersSetup
{
    public const string EnabledKey = "ForwardedHeaders:Enabled";
    public const string KnownProxiesKey = "ForwardedHeaders:KnownProxies";
    public const string KnownNetworksKey = "ForwardedHeaders:KnownNetworks";

    /// <summary>Loopback, the RFC 1918 private ranges, IPv6 unique-local and link-local: where a proxy in front of a
    /// self-hosted app normally sits. Used only when neither list is set.</summary>
    public static readonly IReadOnlyList<string> DefaultNetworks =
        ["127.0.0.0/8", "::1/128", "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "fc00::/7", "fe80::/10"];

    /// <summary>The key behind the ASP.NET Core image's <c>ASPNETCORE_FORWARDEDHEADERS_ENABLED</c>.</summary>
    public const string FrameworkEnabledKey = "ForwardedHeaders_Enabled";

    public static bool IsEnabled(IConfiguration configuration) => EnvConfig.GetBool(configuration, EnabledKey) ?? true;

    /// <summary>Whether <c>ASPNETCORE_FORWARDEDHEADERS_ENABLED=true</c> already has the framework add its own
    /// forwarded-headers middleware (a startup filter, ahead of the whole pipeline). It reads the same
    /// <see cref="ForwardedHeadersOptions"/>, so with <see cref="Configure"/> applied it trusts what Javbuddy trusts;
    /// Program.cs then adds no second one, which would apply the headers twice (a client on a private address could
    /// then have its own <c>X-Forwarded-For</c> entry believed on the second pass).</summary>
    public static bool IsAddedByFramework(IConfiguration configuration) =>
        string.Equals(configuration[FrameworkEnabledKey], "true", StringComparison.OrdinalIgnoreCase);

    public static void Configure(ForwardedHeadersOptions options, IConfiguration configuration, ILogger? logger = null)
    {
        options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost;
        // The framework's default trusts only loopback; replace it with the configured (or default) trust.
        options.KnownProxies.Clear();
        options.KnownIPNetworks.Clear();

        var proxies = EnvConfig.GetList(configuration, KnownProxiesKey, Split);
        var networks = EnvConfig.GetList(configuration, KnownNetworksKey, Split);
        foreach (var proxy in proxies)
        {
            if (IPAddress.TryParse(proxy, out var address)) options.KnownProxies.Add(address);
            else logger?.LogWarning("Configuration: ignoring {Key} entry \"{Entry}\": not an IP address.", EnvVarName(KnownProxiesKey), proxy);
        }
        foreach (var network in networks)
        {
            if (System.Net.IPNetwork.TryParse(network, out var parsed)) options.KnownIPNetworks.Add(parsed);
            else logger?.LogWarning("Configuration: ignoring {Key} entry \"{Entry}\": not a CIDR range such as 10.0.0.0/8.", EnvVarName(KnownNetworksKey), network);
        }

        if (options.KnownProxies.Count == 0 && options.KnownIPNetworks.Count == 0)
        {
            // Nothing (valid) configured: the defaults. Never fall through to "trust everyone", which an empty list means.
            foreach (var network in DefaultNetworks) options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(network));
        }
    }

    private static string EnvVarName(string key) => key.Replace(":", "__", StringComparison.Ordinal);

    private static List<string> Split(string scalar) =>
        scalar.Split([',', ';', '\n', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
}

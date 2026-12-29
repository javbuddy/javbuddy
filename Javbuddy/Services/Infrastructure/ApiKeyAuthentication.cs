using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace Javbuddy.Services.Infrastructure;

/// <summary>Options for <see cref="ApiKeyAuthenticationHandler"/>: the one key a caller must present. A null or
/// blank key accepts no request.</summary>
public sealed class ApiKeyAuthenticationOptions : AuthenticationSchemeOptions
{
    public string? Key { get; set; }
}

/// <summary>Authenticates a request by a shared API key, read from the <c>X-Api-Key</c> header or an
/// <c>Authorization: Bearer</c> header (in that order), and compared in constant time. A key in the query string is
/// ignored, so it can't leak into proxy access logs or browser history. A failed or missing key is challenged with a
/// 401 ProblemDetails body, and a wrong key is logged at Warning with the caller's address (never the key). Register it as a named scheme that only
/// an authorization policy refers to, never as the default scheme, so it guards just the endpoints that ask for it.</summary>
public sealed class ApiKeyAuthenticationHandler(
    IOptionsMonitor<ApiKeyAuthenticationOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder) : AuthenticationHandler<ApiKeyAuthenticationOptions>(options, logger, encoder)
{
    private const int MaxLoggedPathLength = 200;

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var presented = ApiKeyAuthentication.ReadPresentedKey(Request);
        if (presented is null)
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        if (string.IsNullOrWhiteSpace(Options.Key) || !ApiKeyAuthentication.KeysMatch(presented, Options.Key))
        {
            // The caller picks the path. Escaped, a line break in it can't forge a log line; cut, it can't fill the log.
            var path = Request.Path.ToUriComponent();
            Logger.LogWarning("Rejected an API request to {Path} from {RemoteIp}: the API key is not valid.",
                path.Length > MaxLoggedPathLength ? path[..MaxLoggedPathLength] + "…" : path, Context.Connection.RemoteIpAddress?.ToString() ?? "unknown");
            return Task.FromResult(AuthenticateResult.Fail("The API key is not valid."));
        }

        var identity = new ClaimsIdentity([new Claim(ClaimTypes.Name, "api-key")], Scheme.Name);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
    }

    // A body (and so a content type) also keeps UseStatusCodePagesWithReExecute from replacing the 401 with the
    // app's HTML not-found page.
    protected override async Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        var result = await HandleAuthenticateOnceSafeAsync();
        var detail = result.Failure is not null
            ? "The API key is not valid."
            : $"An API key is required: send it in the {ApiKeyAuthentication.HeaderName} header or as Authorization: Bearer <key>.";
        Response.Headers.WWWAuthenticate = "Bearer";
        await Results.Problem(statusCode: StatusCodes.Status401Unauthorized, detail: detail).ExecuteAsync(Context);
    }
}

public static class ApiKeyAuthentication
{
    public const string HeaderName = "X-Api-Key";

    /// <summary>Adds <see cref="ApiKeyAuthenticationHandler"/> under <paramref name="scheme"/>, accepting
    /// <paramref name="key"/>.</summary>
    public static AuthenticationBuilder AddApiKey(this AuthenticationBuilder builder, string scheme, string? key) =>
        builder.AddScheme<ApiKeyAuthenticationOptions, ApiKeyAuthenticationHandler>(scheme, options => options.Key = key);

    /// <summary>The key the request presents, or null when it carries none: the <c>X-Api-Key</c> header first, then an
    /// <c>Authorization: Bearer</c> header. The query string is never read.</summary>
    public static string? ReadPresentedKey(HttpRequest request)
    {
        var header = request.Headers[HeaderName].ToString();
        if (!string.IsNullOrWhiteSpace(header)) return header.Trim();

        const string bearer = "Bearer ";
        var authorization = request.Headers.Authorization.ToString();
        return authorization.StartsWith(bearer, StringComparison.OrdinalIgnoreCase)
            && authorization[bearer.Length..].Trim() is { Length: > 0 } token
            ? token
            : null;
    }

    /// <summary>Compares the two keys in constant time. Both are hashed first, so the comparison's duration doesn't
    /// reveal the expected key's length either.</summary>
    public static bool KeysMatch(string presented, string expected) =>
        CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.UTF8.GetBytes(presented)),
            SHA256.HashData(Encoding.UTF8.GetBytes(expected)));
}

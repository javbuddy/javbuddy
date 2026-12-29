using Javbuddy.Startup;
using Javbuddy.Tests.TestSupport;
using Microsoft.AspNetCore.Http;

namespace Javbuddy.Tests.Startup;

/// <summary>The rules behind <c>AllowedHosts</c> and what a refusal logs and answers. The app wired for real is in
/// <see cref="HostNameFilterAppTests"/>.</summary>
public sealed class HostNameFilterTests
{
    private static HostNameRules Rules(string? allowedHosts = null) => new(TestConfig.Of(("AllowedHosts", allowedHosts)));

    [Theory]
    [InlineData("localhost")]
    [InlineData("LOCALHOST:8080")]
    [InlineData("127.0.0.1:8080")]
    [InlineData("192.168.1.10")]
    [InlineData("203.0.113.7:8080")]
    [InlineData("[::1]")]
    [InlineData("[::1]:8080")]
    [InlineData("[fe80::1]:8080")]
    [InlineData("[2001:db8::5]")]
    [InlineData("nas")]
    [InlineData("nas.:8080")]
    [InlineData("media_javbuddy_1:8080")]
    [InlineData("nas.local")]
    [InlineData("NAS.LAN:8080")]
    [InlineData("jb.home")]
    [InlineData("host.docker.internal:8080")]
    [InlineData("jb.home.arpa")]
    [InlineData("nas.localdomain")]
    [InlineData("jb.localhost:5143")]
    [InlineData("javbuddy.media.svc.cluster.local:8080")]
    [InlineData("")]
    [InlineData(null)]
    public void Unset_AcceptsAddressesAndLocalNames(string? host) => Assert.True(Rules().Accepts(host));

    [Theory]
    [InlineData("evil.example")]
    [InlineData("evil.example:8080")]
    [InlineData("evil.example.")]
    [InlineData("jav.example.com")]
    [InlineData("localhost.evil.example")]
    [InlineData("127.0.0.1.evil.example")]
    [InlineData("192.168.1.10.nip.io")]
    [InlineData("nas.local.evil.example")]
    [InlineData("evillocal.example")]
    [InlineData("notlan.xlan")]
    [InlineData("nas.fritz.box")]
    [InlineData("javbuddy.media")]
    [InlineData("javbuddy.media.svc:8080")]
    [InlineData("[evil.example]")]
    [InlineData("evil%2eexample")]
    [InlineData("<script>")]
    [InlineData("a:b:c")]
    [InlineData(".")]
    public void Unset_RefusesEverythingElse(string host) => Assert.False(Rules().Accepts(host));

    /// <summary>The entries match as in ASP.NET Core's own host filtering, which read the setting before.</summary>
    [Theory]
    [InlineData("jav.example.com", "jav.example.com:8443", true)]
    [InlineData("jav.example.com", "www.jav.example.com", false)]
    [InlineData("jav.example.com", "evil.example", false)]
    [InlineData("*.example.com", "jav.example.com", true)]
    [InlineData("*.example.com", "example.com", false)]
    [InlineData("jav.example.com;nas.fritz.box", "nas.fritz.box:8080", true)]
    [InlineData("jäv.example", "xn--jv-via.example", true)]
    [InlineData("jav.example.com", "a:b:c", false)]
    // More forgiving than ASP.NET Core, where these entries match nothing.
    [InlineData("jav.example.com, nas.fritz.box", "nas.fritz.box", true)]
    [InlineData("jav.example.com:8443", "jav.example.com:8443", true)]
    [InlineData("jav.example.com", "jav.example.com.", true)]
    [InlineData("jav.example.com.", "jav.example.com", true)]
    public void AList_AddsNames(string allowed, string host, bool accepted) => Assert.Equal(accepted, Rules(allowed).Accepts(host));

    [Theory]
    [InlineData("localhost:8080")]
    [InlineData("127.0.0.1:8080")]
    [InlineData("[::1]:8080")]
    [InlineData("192.168.1.10:8080")]
    [InlineData("[fd00::5]:8080")]
    [InlineData("nas")]
    [InlineData("nas.local")]
    public void AList_KeepsTheDefault(string host) => Assert.True(Rules("jav.example.com").Accepts(host));

    [Theory]
    [InlineData("*")]
    [InlineData("jav.example.com;*")]
    [InlineData("[::]")]
    [InlineData("0.0.0.0")]
    public void AWildcard_AcceptsEverything(string allowed) => Assert.True(Rules(allowed).Accepts("anything.example"));

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("https://jav.example.com/")]
    [InlineData("https://jav.example.com")]
    [InlineData("a..b/<x>")]
    [InlineData("*:8080")]
    public void ABlankOrUnusableValue_IsTheDefault_NotEverything(string allowed)
    {
        var rules = Rules(allowed);

        Assert.False(rules.IsConfigured);
        Assert.True(rules.Accepts("nas"));
        Assert.False(rules.Accepts("evil.example"));
    }

    [Fact]
    public void IndexedEnvironmentKeys_AreAList()
    {
        var rules = new HostNameRules(TestConfig.Of(("AllowedHosts:0", "jav.example.com"), ("AllowedHosts:1", "nas.fritz.box")));

        Assert.True(rules.Accepts("nas.fritz.box:8080"));
        Assert.False(rules.Accepts("evil.example"));
    }

    [Fact]
    public void AnUnusableEntry_IsLogged()
    {
        var logger = new ListLogger<HostNameFilter>();

        _ = new HostNameRules(TestConfig.Of(("AllowedHosts", "https://jav.example.com;nas;192.168.1.10;fd00::5;[fd00::5]")), logger);

        Assert.Contains("https://jav.example.com", Assert.Single(logger.Entries).Message);
    }

    private static async Task<string> RefuseAsync(HostNameFilter filter, string host)
    {
        var context = new DefaultHttpContext();
        context.Request.Headers.Host = host;
        using var body = new MemoryStream();
        context.Response.Body = body;
        await filter.InvokeAsync(context);
        Assert.Equal(StatusCodes.Status400BadRequest, context.Response.StatusCode);
        return System.Text.Encoding.UTF8.GetString(body.ToArray());
    }

    private static HostNameFilter Filter(ListLogger<HostNameFilter> logger, string? allowedHosts = null) =>
        new(_ => throw new InvalidOperationException("The request got through."), TestConfig.Of(("AllowedHosts", allowedHosts)), logger);

    [Fact]
    public async Task ARefusal_NamesTheSettingAndItsValue()
    {
        var page = await RefuseAsync(Filter(new()), "jav.example.com:8443");

        Assert.Contains("    AllowedHosts=jav.example.com\n", page.ReplaceLineEndings("\n"));
    }

    [Fact]
    public async Task ARefusalUnderAList_SaysToAddToIt_WithoutGivingItAway()
    {
        var page = await RefuseAsync(Filter(new(), "secret.example.com"), "jav.example.com");

        Assert.Contains("AllowedHosts=<what it lists now>;jav.example.com", page);
        Assert.DoesNotContain("secret", page);
    }

    [Theory]
    [InlineData("<script>alert(1)</script>.example")]
    [InlineData("a\r\nb.example")]
    public async Task AnInvalidName_IsRepeatedNowhere(string host)
    {
        var logger = new ListLogger<HostNameFilter>();

        var page = await RefuseAsync(Filter(logger), host);

        Assert.DoesNotContain("script", page);
        Assert.DoesNotContain("b.example", page);
        Assert.Contains("AllowedHosts=jav.example.com", page);
        Assert.Contains("(not a valid name)", Assert.Single(logger.Entries).Message);
    }

    [Fact]
    public async Task EachRefusedName_IsLoggedOnce_UpToALimit()
    {
        var logger = new ListLogger<HostNameFilter>();
        var filter = Filter(logger);

        await RefuseAsync(filter, "a.example");
        await RefuseAsync(filter, "A.example:8080");
        Assert.Single(logger.Entries);

        for (var i = 0; i < HostNameFilter.MaxLoggedNames * 2; i++) await RefuseAsync(filter, $"n{i}.example");
        // The names, then one line that no more are logged.
        Assert.Equal(HostNameFilter.MaxLoggedNames + 1, logger.Entries.Count);
        Assert.Contains("further names", logger.Entries.Last().Message);
    }
}

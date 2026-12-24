using System.Net;
using System.Text.Json;
using Javbuddy.Models;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Torrents;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.Configuration;
using NSubstitute;

namespace Javbuddy.Tests.Services.Javinizer;

public class JavinizerDestinationAccessServiceTests
{
    private static JavinizerSecurityConfigDto Security(string[] allowed, string[]? denied = null) => new()
    {
        AllowedDirectories = [.. allowed],
        DeniedDirectories = [.. denied ?? []],
        AllowUnc = true,
        AllowedUncServers = ["nas"]
    };

    private static DestinationAccessPath Dest(string name, string path) => new(DestinationAccessPathKind.Destination, name, path);

    private static IPathMappingService Mappings(params (string Qb, string Jv)[] mappings)
    {
        var service = Substitute.For<IPathMappingService>();
        service.GetAllAsync(Arg.Any<CancellationToken>())
            .Returns(mappings.Select(m => new PathMapping { QBittorrentPrefix = m.Qb, JavinizerPrefix = m.Jv }).ToList());
        return service;
    }

    private static IConfiguration Aliases(params (string Name, string Path)[] aliases)
    {
        var values = new Dictionary<string, string?>();
        for (var i = 0; i < aliases.Length; i++)
        {
            values[$"Javinizer:DestinationAliases:{i}:Name"] = aliases[i].Name;
            values[$"Javinizer:DestinationAliases:{i}:Path"] = aliases[i].Path;
        }
        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    [Theory]
    [InlineData("/library/jav", "/library/jav", true)]
    [InlineData("/library/jav/sub", "/library/jav", true)]
    [InlineData("/library/jav/", "/library/jav", true)]
    [InlineData("/library/jav", "/library/jav/", true)]
    [InlineData("/library2/vr", "/library", false)]
    [InlineData("/library/javx", "/library/jav", false)]
    [InlineData("/library/jav/../vr", "/library/jav", false)]
    [InlineData("/library//jav/./x", "/library/jav", true)]
    [InlineData(@"D:\media\jav", "D:/media", true)]
    [InlineData("/library/jav", "", false)]
    public void IsWithin_MatchesByWholeSegments(string path, string baseDir, bool expected) =>
        Assert.Equal(expected, DestinationAccessChecker.IsWithin(path, baseDir));

    [Fact]
    public void Evaluate_ReportsUncoveredAndDeniedAliases()
    {
        var aliases = new[]
        {
            Dest("jav", "/library/jav"),
            Dest("vr", "/library2/vr"),
            Dest("private", "/library/jav/private")
        };

        var issues = DestinationAccessChecker.Evaluate(aliases, Security(["/library/jav", "/library/vr"], ["/library/jav/private"]));

        Assert.Equal(
            [new DestinationAccessIssue(aliases[1], DestinationAccessProblem.NotAllowed), new DestinationAccessIssue(aliases[2], DestinationAccessProblem.Denied)],
            issues);
    }

    [Theory]
    [InlineData("/")]
    [InlineData(@"C:\")]
    [InlineData("C:")]
    public void IsAllowed_FilesystemRootEntry_FailsClosed(string root)
    {
        Assert.False(DestinationAccessChecker.IsAllowed("/library/jav", [root]));
        Assert.False(DestinationAccessChecker.IsAllowed(@"C:\library\jav", [root]));
    }

    [Fact]
    public void Evaluate_EmptyAllowlist_ReportsEveryAlias()
    {
        var issues = DestinationAccessChecker.Evaluate([Dest("jav", "/library/jav")], Security([]));

        Assert.Equal(DestinationAccessProblem.NotAllowed, Assert.Single(issues).Problem);
    }

    [Fact]
    public async Task CheckAsync_NoAliases_DoesNotCallJavinizer()
    {
        var client = Substitute.For<IJavinizerClient>();
        var service = new JavinizerDestinationAccessService(client, Mappings(), new ConfigurationBuilder().Build());

        var report = await service.CheckAsync();

        Assert.Same(DestinationAccessReport.None, report);
        await client.DidNotReceive().GetSecurityConfigAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CheckAsync_ChecksPathMappingJavinizerSide()
    {
        var client = Substitute.For<IJavinizerClient>();
        client.GetSecurityConfigAsync(Arg.Any<CancellationToken>()).Returns(new JavinizerSecurityConfigResult(true, Security(["/library/jav", "/downloads/ok"]), null));
        var service = new JavinizerDestinationAccessService(client,
            Mappings(("/qb/ok", "/downloads/ok"), ("/qb/javbuddy", "/downloads/javbuddy")), Aliases(("jav", "/library/jav")));

        var report = await service.CheckAsync();

        Assert.Equal(
            new DestinationAccessIssue(new DestinationAccessPath(DestinationAccessPathKind.DownloadFolder, "/qb/javbuddy", "/downloads/javbuddy"), DestinationAccessProblem.NotAllowed),
            Assert.Single(report.Issues));
    }

    [Fact]
    public async Task CheckAsync_ConfigUnreadable_ReturnsCheckError()
    {
        var client = Substitute.For<IJavinizerClient>();
        client.GetSecurityConfigAsync(Arg.Any<CancellationToken>()).Returns(new JavinizerSecurityConfigResult(false, null, "javinizer-go returned 401: nope"));
        var service = new JavinizerDestinationAccessService(client, Mappings(), Aliases(("jav", "/library/jav")));

        var report = await service.CheckAsync();

        Assert.Empty(report.Issues);
        Assert.Equal("javinizer-go returned 401: nope", report.CheckError);
    }

    [Fact]
    public async Task AllowDirectoryAsync_AppendsPathAndSendsOtherFieldsBack()
    {
        var client = Substitute.For<IJavinizerClient>();
        client.GetSecurityConfigAsync(Arg.Any<CancellationToken>())
            .Returns(new JavinizerSecurityConfigResult(true, Security(["/library/jav"], ["/library/jav/private"]), null));
        client.UpdateSecurityConfigAsync(Arg.Any<JavinizerSecurityConfigDto>(), Arg.Any<CancellationToken>())
            .Returns(c => new JavinizerSecurityConfigResult(true, c.Arg<JavinizerSecurityConfigDto>(), null));
        var service = new JavinizerDestinationAccessService(client, Mappings(), Aliases(("vr", "/library2/vr")));

        var result = await service.AllowDirectoryAsync("/library2/vr");

        Assert.True(result.Success);
        await client.Received(1).UpdateSecurityConfigAsync(Arg.Is<JavinizerSecurityConfigDto>(s =>
            s.AllowedDirectories.SequenceEqual(new[] { "/library/jav", "/library2/vr" }) &&
            s.DeniedDirectories.SequenceEqual(new[] { "/library/jav/private" }) &&
            s.AllowUnc && s.AllowedUncServers.SequenceEqual(new[] { "nas" })), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AllowDirectoryAsync_AlreadyCovered_DoesNotWrite()
    {
        var client = Substitute.For<IJavinizerClient>();
        client.GetSecurityConfigAsync(Arg.Any<CancellationToken>()).Returns(new JavinizerSecurityConfigResult(true, Security(["/library"]), null));
        var service = new JavinizerDestinationAccessService(client, Mappings(), new ConfigurationBuilder().Build());

        var result = await service.AllowDirectoryAsync("/library/vr");

        Assert.True(result.Success);
        await client.DidNotReceive().UpdateSecurityConfigAsync(Arg.Any<JavinizerSecurityConfigDto>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AllowDirectoryAsync_UpdateRejected_ReturnsError()
    {
        var client = Substitute.For<IJavinizerClient>();
        client.GetSecurityConfigAsync(Arg.Any<CancellationToken>()).Returns(new JavinizerSecurityConfigResult(true, Security(["/library/jav"]), null));
        client.UpdateSecurityConfigAsync(Arg.Any<JavinizerSecurityConfigDto>(), Arg.Any<CancellationToken>())
            .Returns(new JavinizerSecurityConfigResult(false, null, "javinizer-go returned 400: bad"));
        var service = new JavinizerDestinationAccessService(client, Mappings(), new ConfigurationBuilder().Build());

        var result = await service.AllowDirectoryAsync("/library2/vr");

        Assert.False(result.Success);
        Assert.Equal("javinizer-go returned 400: bad", result.ErrorMessage);
    }

    [Fact]
    public async Task Client_GetAndUpdateSecurityConfig_UseRealEndpointsAndFieldNames()
    {
        using var factory = new TestDbContextFactory();
        await using (var db = await factory.CreateDbContextAsync())
        {
            db.JavinizerSettings.Add(new JavinizerSettings { BaseUrl = "http://localhost:8765", ApiToken = "t" });
            await db.SaveChangesAsync();
        }

        string? putBody = null;
        var handler = new FakeHttpMessageHandler(async (req, ct) =>
        {
            if (req.Method == HttpMethod.Get)
            {
                Assert.Equal("http://localhost:8765/api/v1/config", req.RequestUri?.ToString());
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"api":{"security":{"allowed_directories":["/library/jav"],"denied_directories":[],"allow_unc":false,"allowed_unc_servers":null,"max_files_per_scan":100}},"config_file_path":"/c.yaml"}""")
                };
            }

            Assert.Equal(HttpMethod.Put, req.Method);
            Assert.Equal("http://localhost:8765/api/v1/config/security", req.RequestUri?.ToString());
            putBody = await req.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"security":{"allowed_directories":["/library/jav","/library/vr"],"denied_directories":[],"allow_unc":false,"allowed_unc_servers":[]}}""")
            };
        });
        var client = new JavinizerClient(new FakeHttpClientFactory(handler), factory, new ConfigurationBuilder().Build());

        var get = await client.GetSecurityConfigAsync();
        Assert.True(get.Success);
        Assert.Equal(["/library/jav"], get.Security!.AllowedDirectories);
        Assert.Empty(get.Security.AllowedUncServers);

        get.Security.AllowedDirectories.Add("/library/vr");
        var put = await client.UpdateSecurityConfigAsync(get.Security);

        Assert.True(put.Success);
        Assert.Equal(["/library/jav", "/library/vr"], put.Security!.AllowedDirectories);
        using var json = JsonDocument.Parse(putBody!);
        Assert.Equal(["allowed_directories", "denied_directories", "allow_unc", "allowed_unc_servers"],
            json.RootElement.EnumerateObject().Select(p => p.Name));
    }

    [Theory]
    [InlineData("/downloads/jav/ABC-123", "/downloads/jav", "/downloads/jav")]
    [InlineData("/elsewhere/ABC-123", "/downloads/jav", "/elsewhere/ABC-123")]
    [InlineData("/downloads/ABC-123", null, "/downloads/ABC-123")]
    [InlineData("/ABC-123", "/", "/ABC-123")]
    [InlineData("/", "/", null)]
    [InlineData("/media/ABC-123", "/media", null)]
    public async Task CheckScanPathAsync_NotAllowed_OffersTheSaveFolderWhenItHoldsTheScannedOne(string scanPath, string? savePath, string? offered)
    {
        var client = Substitute.For<IJavinizerClient>();
        client.GetSecurityConfigAsync(Arg.Any<CancellationToken>()).Returns(new JavinizerSecurityConfigResult(true, Security(["/media"]), null));
        var service = new JavinizerDestinationAccessService(client, Mappings(), new ConfigurationBuilder().Build());

        var issue = await service.CheckScanPathAsync(scanPath, savePath);

        Assert.Equal(offered, issue?.Path.Path);
        if (offered is not null) Assert.Equal(DestinationAccessProblem.NotAllowed, issue!.Problem);
    }

    [Fact]
    public async Task CheckScanPathAsync_Denied_ReportsTheScannedFolder()
    {
        var client = Substitute.For<IJavinizerClient>();
        client.GetSecurityConfigAsync(Arg.Any<CancellationToken>()).Returns(new JavinizerSecurityConfigResult(true, Security(["/downloads"], ["/downloads/x"]), null));
        var service = new JavinizerDestinationAccessService(client, Mappings(), new ConfigurationBuilder().Build());

        var issue = await service.CheckScanPathAsync("/downloads/x/ABC-123", "/downloads");

        Assert.Equal(("/downloads/x/ABC-123", DestinationAccessProblem.Denied), (issue!.Path.Path, issue.Problem));
    }
}

using System.Net;
using System.Text.Json.Nodes;
using Javbuddy.Models;
using Javbuddy.Services.Common;
using Javbuddy.Services.Javinizer;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.Configuration;
using NSubstitute;

namespace Javbuddy.Tests.Services.Javinizer;

public class JavinizerLayoutProfileServiceTests
{
    private static readonly JavinizerProfileResult NotFound = new(false, null, "javinizer-go returned 404: profile not found", HttpStatusCode.NotFound);

    private static (JavinizerLayoutProfileService Service, IJavinizerClient Client) Create(JavinizerProfileResult existing)
    {
        var client = Substitute.For<IJavinizerClient>();
        client.GetProfileAsync("javbuddy", Arg.Any<CancellationToken>()).Returns(existing);
        client.CreateProfileAsync(Arg.Any<JavinizerProfileDto>(), Arg.Any<CancellationToken>()).Returns(new JavinizerProfileResult(true, new(), null, HttpStatusCode.Created));
        client.UpdateProfileAsync(Arg.Any<JavinizerProfileDto>(), Arg.Any<CancellationToken>()).Returns(new JavinizerProfileResult(true, new(), null, HttpStatusCode.OK));
        client.SetJobProfileAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(OperationResult.Ok());
        return (new JavinizerLayoutProfileService(client), client);
    }

    private static JavinizerProfileResult Existing(string overrides) =>
        new(true, new JavinizerProfileDto { Id = "id-1", Slug = "javbuddy", Name = "Mine", Overrides = JsonNode.Parse(overrides)!.AsObject() }, null, HttpStatusCode.OK);

    [Fact]
    public async Task GetStatus_TellsMissingFromUnreadable()
    {
        Assert.Equal(new LayoutProfileStatus(true), await Create(Existing("{}")).Service.GetStatusAsync());
        Assert.Equal(new LayoutProfileStatus(false), await Create(NotFound).Service.GetStatusAsync());
        Assert.Equal(new LayoutProfileStatus(false, "timed out"), await Create(new(false, null, "timed out")).Service.GetStatusAsync());
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict, true)]
    [InlineData(HttpStatusCode.Forbidden, false)]
    public async Task SetUp_ProfileThatExistsIsFine_OtherErrorsAreNot(HttpStatusCode status, bool success)
    {
        var (service, client) = Create(NotFound);
        client.CreateProfileAsync(Arg.Any<JavinizerProfileDto>(), Arg.Any<CancellationToken>()).Returns(new JavinizerProfileResult(false, null, "no", status));

        Assert.Equal(success, (await service.SetUpAsync()).Success);
    }

    [Fact]
    public async Task Fix_WithoutProfile_CreatesItWithOnlyTheGivenSettings_AndMovesTheJob()
    {
        var (service, client) = Create(NotFound);
        JavinizerProfileDto? sent = null;
        await client.CreateProfileAsync(Arg.Do<JavinizerProfileDto>(p => sent = p), Arg.Any<CancellationToken>());

        Assert.True((await service.FixAsync("job-1", ["poster_format", "subfolder_format"])).Success);

        Assert.Equal("javbuddy", sent!.Slug);
        Assert.True(JsonNode.DeepEquals(sent.Overrides, JsonNode.Parse("""{"output":{"poster_format":"poster.jpg","subfolder_format":[]}}""")));
        await client.Received(1).SetJobProfileAsync("job-1", "javbuddy", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Fix_ChangesOnlyTheGivenSettings()
    {
        var (service, client) = Create(Existing("""{"output":{"folder_format":"<ID> <TITLE>","poster_format":"x.jpg","subfolder_format":["<STUDIO>"]},"scrapers":{"priority":["dmm"]}}"""));
        JavinizerProfileDto? sent = null;
        await client.UpdateProfileAsync(Arg.Do<JavinizerProfileDto>(p => sent = p), Arg.Any<CancellationToken>());

        Assert.True((await service.FixAsync("job-1", ["poster_format", "folder_format"])).Success);

        Assert.Equal(("id-1", "Mine"), (sent!.Id, sent.Name));
        Assert.True(JsonNode.DeepEquals(sent.Overrides, JsonNode.Parse(
            """{"output":{"folder_format":"<ID>","poster_format":"poster.jpg","subfolder_format":["<STUDIO>"]},"scrapers":{"priority":["dmm"]}}""")));
        await client.Received(1).SetJobProfileAsync("job-1", "javbuddy", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Fix_ProfileAlreadyRight_OnlyMovesTheJob()
    {
        var (service, client) = Create(Existing("""{"output":{"subfolder_format":[]}}"""));

        Assert.True((await service.FixAsync("job-1", ["subfolder_format"])).Success);

        await client.DidNotReceive().UpdateProfileAsync(Arg.Any<JavinizerProfileDto>(), Arg.Any<CancellationToken>());
        await client.Received(1).SetJobProfileAsync("job-1", "javbuddy", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Fix_SaveRejected_LeavesTheJobAlone()
    {
        var (service, client) = Create(Existing("{}"));
        client.UpdateProfileAsync(Arg.Any<JavinizerProfileDto>(), Arg.Any<CancellationToken>()).Returns(new JavinizerProfileResult(false, null, "bad", HttpStatusCode.BadRequest));

        Assert.Equal("bad", (await service.FixAsync("job-1", ["poster_format"])).ErrorMessage);
        await client.DidNotReceive().SetJobProfileAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Client_UsesRealEndpoints_AndSendsUnknownOverridesBack()
    {
        using var factory = new TestDbContextFactory();
        await using (var db = await factory.CreateDbContextAsync())
        {
            db.JavinizerSettings.Add(new JavinizerSettings { BaseUrl = "http://localhost:8765", ApiToken = "t" });
            await db.SaveChangesAsync();
        }
        var requests = new List<string>();
        JsonNode? putBody = null;
        // As javinizer-go 1.8.6 answers.
        const string profileJson = """{"id":"id-1","slug":"javbuddy","name":"Javbuddy","description":"x","source_dir":"","destination_dir":"","selected_scrapers":[],"overrides":{"output":{"subfolder_format":[],"new_setting":{"a":1}}},"overridden_sections":["output"],"version":1}""";
        var handler = new FakeHttpMessageHandler(async (req, ct) =>
        {
            requests.Add($"{req.Method} {req.RequestUri!.AbsolutePath}");
            if (req.Method == HttpMethod.Put) putBody = JsonNode.Parse(await req.Content!.ReadAsStringAsync(ct));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(profileJson) };
        });
        var client = new JavinizerClient(new FakeHttpClientFactory(handler), factory, new ConfigurationBuilder().Build());

        var profile = (await client.GetProfileAsync("javbuddy")).Profile!;
        await client.UpdateProfileAsync(profile);
        await client.CreateProfileAsync(profile);
        await client.SetJobProfileAsync("job-1", "javbuddy");

        Assert.Equal(["GET /api/v1/profiles/javbuddy", "PUT /api/v1/profiles/id-1", "POST /api/v1/profiles", "PATCH /api/v1/batch/job-1/profile"], requests);
        Assert.Equal(1, (int)putBody!["overrides"]!["output"]!["new_setting"]!["a"]!);
    }

    [Fact]
    public async Task SetUp_CreatesTheWholeLayout()
    {
        var (service, client) = Create(NotFound);
        JavinizerProfileDto? sent = null;
        await client.CreateProfileAsync(Arg.Do<JavinizerProfileDto>(p => sent = p), Arg.Any<CancellationToken>());

        Assert.True((await service.SetUpAsync()).Success);

        Assert.Equal(JavinizerLayout.OutputSettings, sent!.Overrides!["output"]!.AsObject().Select(p => p.Key));
        Assert.True((bool)sent.Overrides["metadata"]!["nfo"]!["enabled"]!);
    }

    [Fact]
    public async Task ProfileFoundOnlyByItsName_IsNotJavbuddys()
    {
        var other = Existing("{}");
        other.Profile!.Slug = "my-own";
        var (service, client) = Create(other);

        Assert.Equal(new LayoutProfileStatus(false), await service.GetStatusAsync());
        Assert.True((await service.FixAsync("job-1", ["poster_format"])).Success);

        await client.DidNotReceive().UpdateProfileAsync(Arg.Any<JavinizerProfileDto>(), Arg.Any<CancellationToken>());
        await client.Received(1).CreateProfileAsync(Arg.Any<JavinizerProfileDto>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Fix_ProfileUnreadable_ChangesNothing()
    {
        var (service, client) = Create(new(false, null, "timed out"));

        Assert.Equal("timed out", (await service.FixAsync("job-1", ["poster_format"])).ErrorMessage);

        await client.DidNotReceive().CreateProfileAsync(Arg.Any<JavinizerProfileDto>(), Arg.Any<CancellationToken>());
        await client.DidNotReceive().SetJobProfileAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Fix_JobCannotBeMoved_ReturnsTheError()
    {
        var (service, client) = Create(Existing("{}"));
        client.SetJobProfileAsync("job-1", "javbuddy", Arg.Any<CancellationToken>()).Returns(OperationResult.Fail("409"));

        Assert.Equal("409", (await service.FixAsync("job-1", ["poster_format"])).ErrorMessage);
    }
}

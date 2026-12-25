using Javbuddy.Components.Shared;
using Javbuddy.Models;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Prowlarr;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.Configuration;

namespace Javbuddy.Tests.Components.Shared;

public class ConnectionSettingsFormTests
{
    private readonly List<string> calls = [];
    private ConnectionTestResult answer = new(true, "Connected successfully.");

    private async Task<(ConnectionSettingsForm<ProwlarrSettings, ConnectionTestResult> Connection, EnvFieldForm<ProwlarrSettings> Fields)> LoadedAsync(IConfiguration? configuration = null)
    {
        var fields = new EnvFieldForm<ProwlarrSettings>(ProwlarrEnvConfig.Fields, configuration ?? TestConfig.Empty,
            urls: [new UrlField<ProwlarrSettings>(nameof(ProwlarrSettings.BaseUrl), "Base URL", x => x.BaseUrl)]);
        var connection = new ConnectionSettingsForm<ProwlarrSettings, ConnectionTestResult>(fields,
            () => Task.FromResult(new ProwlarrSettings { BaseUrl = "http://saved:9696" }),
            row => { calls.Add($"save {row.BaseUrl}"); return Task.CompletedTask; },
            () => { calls.Add("test"); return Task.FromResult(answer); });
        await connection.LoadAsync();
        return (connection, fields);
    }

    [Fact]
    public async Task Test_SavesFirst_ThenKeepsTheResult_AndASaveClearsIt()
    {
        answer = new ConnectionTestResult(false, "Rejected.");
        var (connection, fields) = await LoadedAsync();
        fields.Settings!.BaseUrl = "http://typed:9696";

        await connection.TestAsync();

        Assert.Equal(["save http://typed:9696", "test"], calls);
        Assert.Equal((false, "Rejected."), connection.TestSummary);
        Assert.True(connection.Saved);
        Assert.False(connection.Testing);

        await connection.SaveAsync();
        Assert.Null(connection.TestResult);
        Assert.Null(connection.TestSummary);
    }

    [Fact]
    public async Task Test_WithAMalformedUrl_NeitherSavesNorTests()
    {
        var (connection, fields) = await LoadedAsync();
        fields.Settings!.BaseUrl = "prowlarr:9696";

        await connection.TestAsync();

        Assert.Empty(calls);
        Assert.NotNull(fields.UrlError);
        Assert.False(connection.Saved);
        Assert.False(connection.Testing);
    }

    [Fact]
    public async Task Test_WithEveryFieldFromTheEnvironment_SavesNothing()
    {
        var (connection, _) = await LoadedAsync(TestConfig.Of(
            ("Prowlarr:BaseUrl", "http://env:9696"), ("Prowlarr:ExternalUrl", "http://env:9696"), ("Prowlarr:ApiKey", "key")));

        await connection.TestAsync();

        Assert.Equal(["test"], calls);
        Assert.False(connection.Saved);
    }
}

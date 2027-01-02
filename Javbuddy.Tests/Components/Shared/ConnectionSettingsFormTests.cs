using Bunit;
using Javbuddy.Components.Shared;
using Javbuddy.Models;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Prowlarr;
using Javbuddy.Tests.TestSupport;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Javbuddy.Tests.Components.Shared;

public class ConnectionSettingsFormTests
{
    private readonly List<string> calls = [];
    private ConnectionTestResult answer = new(true, "Connected successfully.");

    private async Task<(ConnectionSettingsForm<ProwlarrSettings, ConnectionTestResult> Connection, EnvFieldForm<ProwlarrSettings> Fields)> LoadedAsync(IConfiguration? configuration = null)
    {
        var fields = new EnvFieldForm<ProwlarrSettings>(ProwlarrEnvConfig.Fields, configuration ?? TestConfig.Empty,
            urls: [new UrlField<ProwlarrSettings>(nameof(ProwlarrSettings.BaseUrl), "Base URL", x => x.BaseUrl)]);
        var connection = new ConnectionSettingsForm<ProwlarrSettings, ConnectionTestResult>(new ServiceCollection().BuildServiceProvider(), fields,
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
        Assert.NotNull(fields.Error);
        Assert.False(connection.Saved);
        Assert.False(connection.Testing);
    }

    [Fact]
    public async Task TheSaveButton_RaisesSavedOnlyAfterASave()
    {
        var (connection, fields) = await LoadedAsync();
        var onSaved = new EventCallback(null, () => calls.Add("saved"));
        fields.Settings!.BaseUrl = "prowlarr:9696";

        await connection.SaveAsync(onSaved);
        Assert.Empty(calls);

        fields.Settings.BaseUrl = "http://typed:9696";
        await connection.SaveAsync(onSaved);
        Assert.Equal(["save http://typed:9696", "saved"], calls);
    }

    [Fact]
    public async Task Test_WithEveryFieldFromTheEnvironment_SavesNothing()
    {
        var (connection, _) = await LoadedAsync(TestConfig.Of([
            ("Prowlarr:BaseUrl", "http://env:9696"), ("Prowlarr:ExternalUrl", "http://env:9696"), ("Prowlarr:SearchWantedMovies", "false"), ("Prowlarr:ApiKey", "key"),
            ("Prowlarr:SearchIndexers", "Alpha"), ("Prowlarr:SearchAgain", "Weekly"),
            .. ProwlarrEnvConfig.NumberRanges.Select(n => (n.Key, (string?)n.Minimum.ToString(System.Globalization.CultureInfo.InvariantCulture)))]));

        await connection.TestAsync();

        Assert.Equal(["test"], calls);
        Assert.False(connection.Saved);
    }

    /// <summary>One circuit with the Prowlarr form loaded.</summary>
    private static async Task<(ConnectionSettingsForm<ProwlarrSettings, ConnectionTestResult> Connection, EnvFieldForm<ProwlarrSettings> Fields, Func<Task<CircuitSnapshot>> Pause)>
        CircuitAsync(BunitContext context, CircuitSnapshot snapshot, ProwlarrSettings saved)
    {
        var pause = snapshot.Start(context);
        var fields = new EnvFieldForm<ProwlarrSettings>(ProwlarrEnvConfig.Fields, TestConfig.Empty,
            new SecretField<ProwlarrSettings>(nameof(ProwlarrSettings.ApiKey), x => x.ApiKey, (x, v) => x.ApiKey = v));
        var connection = new ConnectionSettingsForm<ProwlarrSettings, ConnectionTestResult>(context.Services, fields,
            () => Task.FromResult(saved),
            row => { (saved.BaseUrl, saved.ExternalUrl, saved.ApiKey) = (row.BaseUrl, row.ExternalUrl, row.ApiKey); return Task.CompletedTask; },
            () => Task.FromResult(new ConnectionTestResult(true, "")));
        await connection.LoadAsync();
        return (connection, fields, pause);
    }

    [Fact]
    public async Task ALongDisconnect_KeepsTheTypedUrl_ButPutsNeitherTheSavedNorTheTypedKeyInTheSnapshot()
    {
        var saved = new ProwlarrSettings { BaseUrl = "http://saved:9696", ApiKey = "saved-key" };
        await using var first = new BunitContext();
        var (_, typed, pause) = await CircuitAsync(first, new(), saved);
        typed.Settings!.BaseUrl = "http://typed:9696";
        typed.SecretInput = "typed-key";

        var snapshot = await pause();

        Assert.Contains("http://typed:9696", snapshot.Text);
        Assert.DoesNotContain("-key", snapshot.Text);

        await using var second = new BunitContext();
        var (connection, fields, _) = await CircuitAsync(second, snapshot, saved);
        Assert.Equal("http://typed:9696", fields.Settings!.BaseUrl);
        Assert.True(string.IsNullOrEmpty(fields.SecretInput));
        Assert.True(fields.SecretLost);

        // What the page says: a blank key keeps the saved one.
        Assert.True(await connection.SaveAsync());
        Assert.Equal(("http://typed:9696", "saved-key"), (saved.BaseUrl, saved.ApiKey));
        Assert.False(fields.SecretLost);
    }

    [Fact]
    public async Task ALongDisconnect_KeepsTheRequestToClearTheSavedKey()
    {
        var saved = new ProwlarrSettings { BaseUrl = "http://saved:9696", ApiKey = "saved-key" };
        await using var first = new BunitContext();
        var (_, cleared, pause) = await CircuitAsync(first, new(), saved);
        cleared.ToggleClearSecret();
        var snapshot = await pause();

        await using var second = new BunitContext();
        var (connection, fields, _) = await CircuitAsync(second, snapshot, saved);
        Assert.True(fields.ClearRequested);
        Assert.False(fields.SecretLost);

        await connection.SaveAsync();
        Assert.True(string.IsNullOrEmpty(saved.ApiKey));
    }
}

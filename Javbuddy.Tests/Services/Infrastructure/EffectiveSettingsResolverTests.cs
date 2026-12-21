using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Javinizer;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace Javbuddy.Tests.Services.Infrastructure;

public class SettingsResolverTests
{
    private static IConfiguration Config(params (string Key, string? Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value))).Build();

    private static EffectiveSettingsResolver<JavinizerSettings> CreateResolver(
        TestDbContextFactory factory, IConfiguration configuration, Func<AppDbContext, CancellationToken, Task<JavinizerSettings?>>? query = null) =>
        new(
            factory,
            configuration,
            JavinizerEnvConfig.Fields,
            query ?? ((db, ct) => db.JavinizerSettings.FirstOrDefaultAsync(ct)),
            JavinizerEnvConfig.HasRequiredFields);

    private static async Task SaveRowAsync(TestDbContextFactory factory, JavinizerSettings row)
    {
        await using var db = await factory.CreateDbContextAsync();
        db.JavinizerSettings.Add(row);
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task EveryFieldFromTheEnvironment_IsUsedWithoutQueryingTheDb()
    {
        using var factory = new TestDbContextFactory();
        var queried = false;
        var configuration = Config(("Javinizer:BaseUrl", "http://env.test"), ("Javinizer:ExternalUrl", "https://ext.test"), ("Javinizer:ApiKey", "env-key"));

        var result = await CreateResolver(factory, configuration, (db, ct) => { queried = true; return db.JavinizerSettings.FirstOrDefaultAsync(ct); })
            .ResolveAsync(CancellationToken.None);

        Assert.Equal(("http://env.test", "https://ext.test", "env-key"), (result!.BaseUrl, result.ExternalUrl, result.ApiToken));
        Assert.False(queried);
    }

    [Fact]
    public async Task ALoneEnvironmentSecret_IsMergedWithTheSavedUrl()
    {
        using var factory = new TestDbContextFactory();
        await SaveRowAsync(factory, new JavinizerSettings { BaseUrl = "http://db.test", ExternalUrl = "https://db-ext.test", ApiToken = null });

        var result = await CreateResolver(factory, Config(("Javinizer:ApiKey", "env-key"))).ResolveAsync(CancellationToken.None);

        Assert.Equal(("http://db.test", "https://db-ext.test", "env-key"), (result!.BaseUrl, result.ExternalUrl, result.ApiToken));
    }

    [Fact]
    public async Task AnEnvironmentField_OverridesOnlyItsOwnSavedField()
    {
        using var factory = new TestDbContextFactory();
        await SaveRowAsync(factory, new JavinizerSettings { BaseUrl = "http://db.test", ExternalUrl = "https://db-ext.test", ApiToken = "db-token" });

        var result = await CreateResolver(factory, Config(("Javinizer:ExternalUrl", "https://env-ext.test"))).ResolveAsync(CancellationToken.None);

        Assert.Equal(("http://db.test", "https://env-ext.test", "db-token"), (result!.BaseUrl, result.ExternalUrl, result.ApiToken));
    }

    [Fact]
    public async Task APartialEnvironment_WithNothingSaved_IsNotConfigured()
    {
        using var factory = new TestDbContextFactory();

        Assert.Null(await CreateResolver(factory, Config(("Javinizer:BaseUrl", "http://env.test"))).ResolveAsync(CancellationToken.None));
    }

    [Fact]
    public async Task ABlankEnvironmentValue_DoesNotOverrideTheSavedField()
    {
        using var factory = new TestDbContextFactory();
        await SaveRowAsync(factory, new JavinizerSettings { BaseUrl = "http://db.test", ApiToken = "db-token" });

        var result = await CreateResolver(factory, Config(("Javinizer:BaseUrl", " "), ("Javinizer:ApiKey", ""))).ResolveAsync(CancellationToken.None);

        Assert.Equal(("http://db.test", "db-token"), (result!.BaseUrl, result.ApiToken));
    }

    [Fact]
    public async Task ResolveAsync_ReturnsNull_WhenNeitherEnvNorDbHaveRequiredFields()
    {
        using var factory = new TestDbContextFactory();

        Assert.Null(await CreateResolver(factory, Config()).ResolveAsync(CancellationToken.None));
    }

    [Fact]
    public async Task ResolveAsync_ReturnsNull_WhenDbRowMissingRequiredField()
    {
        using var factory = new TestDbContextFactory();
        await SaveRowAsync(factory, new JavinizerSettings { BaseUrl = "http://db.test", ApiToken = null });

        Assert.Null(await CreateResolver(factory, Config()).ResolveAsync(CancellationToken.None));
    }

    [Fact]
    public async Task ResolveMergedAsync_ReturnsTheMergeEvenWhenIncomplete()
    {
        using var factory = new TestDbContextFactory();

        var merged = await CreateResolver(factory, Config(("Javinizer:BaseUrl", "http://env.test"))).ResolveMergedAsync(CancellationToken.None);

        Assert.Equal(("http://env.test", null), (merged.BaseUrl, merged.ApiToken));
    }

    [Fact]
    public async Task TheDeprecatedApiToken_StillWorks_ButApiKeyWins()
    {
        using var factory = new TestDbContextFactory();

        var old = await CreateResolver(factory, Config(("Javinizer:BaseUrl", "http://env.test"), ("Javinizer:ApiToken", "old-token")))
            .ResolveAsync(CancellationToken.None);
        var both = await CreateResolver(factory, Config(("Javinizer:BaseUrl", "http://env.test"), ("Javinizer:ApiToken", "old-token"), ("Javinizer:ApiKey", "new-key")))
            .ResolveAsync(CancellationToken.None);

        Assert.Equal("old-token", old!.ApiToken);
        Assert.Equal("new-key", both!.ApiToken);
    }

    [Fact]
    public async Task ResolveAsync_ForwardsCallersTokenToTheDbQuery()
    {
        using var factory = new TestDbContextFactory();
        using var cts = new CancellationTokenSource();
        CancellationToken observed = default;

        await CreateResolver(factory, Config(), (db, ct) => { observed = ct; return db.JavinizerSettings.FirstOrDefaultAsync(ct); })
            .ResolveAsync(cts.Token);

        Assert.Equal(cts.Token, observed);
    }

    [Fact]
    public async Task ResolveAsync_CancelledDuringDbQuery_Throws()
    {
        using var factory = new TestDbContextFactory();
        using var cts = new CancellationTokenSource();
        var resolver = CreateResolver(factory, Config(), (db, ct) =>
        {
            cts.Cancel();
            return db.JavinizerSettings.FirstOrDefaultAsync(ct);
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => resolver.ResolveAsync(cts.Token));
    }
}

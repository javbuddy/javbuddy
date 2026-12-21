using Javbuddy.Data;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Infrastructure;

/// <summary>An integration's settings in effect, per field: each environment variable in <paramref name="envFields"/>
/// that is set overrides its own field, every other field comes from the single-row DB settings table, and the
/// required-fields check runs on the merged result (null when it fails). So a secret can come from the environment
/// while the rest is saved on the Settings page. The DB isn't queried when the environment sets every field.</summary>
public sealed class EffectiveSettingsResolver<TSettings>(
    IDbContextFactory<AppDbContext> dbFactory,
    IConfiguration configuration,
    EnvFieldSet<TSettings> envFields,
    Func<AppDbContext, CancellationToken, Task<TSettings?>> queryDb,
    Func<TSettings, bool> hasRequiredFields) where TSettings : class, new()
{
    private readonly IDbContextFactory<AppDbContext> dbFactory = dbFactory;
    private readonly IConfiguration configuration = configuration;
    private readonly EnvFieldSet<TSettings> envFields = envFields;
    private readonly Func<AppDbContext, CancellationToken, Task<TSettings?>> queryDb = queryDb;
    private readonly Func<TSettings, bool> hasRequiredFields = hasRequiredFields;

    /// <summary>The merged settings, or null when they lack a required field.</summary>
    public async Task<TSettings?> ResolveAsync(CancellationToken ct)
    {
        var merged = await ResolveMergedAsync(ct);
        return hasRequiredFields(merged) ? merged : null;
    }

    /// <summary>The merged settings whether or not they are complete.</summary>
    public async Task<TSettings> ResolveMergedAsync(CancellationToken ct)
    {
        TSettings? stored = null;
        if (!envFields.AllSet(configuration))
        {
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            stored = await queryDb(db, ct);
        }
        return envFields.Merge(configuration, stored);
    }
}

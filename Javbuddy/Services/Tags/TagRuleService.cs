using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Common;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Scenes;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Tags;

public interface ITagRuleService
{
    Task<IReadOnlyList<TagReplacementRuleItem>> GetReplacementRulesAsync(CancellationToken ct = default);
    Task<TagOperationResult> AddReplacementRuleAsync(string sourceValue, TagMatchMode matchMode, int targetTagId, CancellationToken ct = default);
    Task DeleteReplacementRuleAsync(int ruleId, CancellationToken ct = default);
    Task<int> ApplyReplacementRulesToLibraryAsync(CancellationToken ct = default);

    Task<IReadOnlyList<IgnoredTagItem>> GetIgnoredTagsAsync(CancellationToken ct = default);
    Task<OperationResult> AddIgnoredTagAsync(string value, TagMatchMode matchMode, CancellationToken ct = default);
    Task RemoveIgnoredTagAsync(int id, CancellationToken ct = default);
    Task<int> StripIgnoredTagsFromLibraryAsync(CancellationToken ct = default);

    Task<bool> GetAutoIgnoreNonLatinAsync(CancellationToken ct = default);
    Task SetAutoIgnoreNonLatinAsync(bool enabled, CancellationToken ct = default);

    Task<int> RunDiscoveryAsync(CancellationToken ct = default);
}

/// <summary>The rules that shape the tag library automatically: replacement rules, the ignore list and the
/// non-Latin auto-ignore setting, and applying them to the whole library. clipActors wakes the
/// stored-actor refresh after a library pass marked every movie stale.</summary>
public sealed class TagRuleService(IDbContextFactory<AppDbContext> dbFactory, ClipActorRefreshSignal clipActors) : ITagRuleService
{
    private readonly SingleRowSettingsRepository<TagSettings> settingsRepository = new(dbFactory,
        (existing, changed) => existing.AutoIgnoreNonLatinTags = changed.AutoIgnoreNonLatinTags);

    public async Task<IReadOnlyList<TagReplacementRuleItem>> GetReplacementRulesAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.TagReplacementRules
            .AsNoTracking()
            .OrderBy(r => r.SourceValue)
            .Select(r => new TagReplacementRuleItem(r.Id, r.SourceValue, r.MatchMode, r.TargetTagId, r.TargetTag.Name, r.CreatedAt))
            .ToListAsync(ct);
    }

    public async Task<TagOperationResult> AddReplacementRuleAsync(string sourceValue, TagMatchMode matchMode, int targetTagId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(sourceValue))
        {
            return TagOperationResult.Fail("Source value is required.");
        }

        var trimmed = sourceValue.Trim();
        if (trimmed.Length > 200)
        {
            return TagOperationResult.Fail("Source value cannot exceed 200 characters.");
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var target = await db.Tags.FirstOrDefaultAsync(t => t.Id == targetTagId, ct);
        if (target is null)
        {
            return TagOperationResult.Fail("Target tag not found.");
        }

        // The DB unique index on (SourceValue, MatchMode) only catches exact literal duplicates, which is
        // right for an exact rule: one in another case matches other names. A case-insensitive one can't
        // be duplicated by casing alone. NOCASE rather than ToUpper(), which SQLite only applies to ASCII.
        var duplicate = await db.TagReplacementRules.AnyAsync(r => r.MatchMode == matchMode
            && (r.SourceValue == trimmed || (matchMode == TagMatchMode.CaseInsensitive && DbText.NoCase(r.SourceValue) == trimmed)), ct);
        if (duplicate)
        {
            return TagOperationResult.Fail($"A rule for \"{trimmed}\" already exists.");
        }

        var rule = new TagReplacementRule { SourceValue = trimmed, MatchMode = matchMode, TargetTagId = target.Id };
        db.TagReplacementRules.Add(rule);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (DbConstraintErrors.IsDuplicateKey(ex))
        {
            // Added by somebody else since the check above.
            return TagOperationResult.Fail($"A rule for \"{trimmed}\" already exists.");
        }

        return TagOperationResult.Ok(target);
    }

    public async Task DeleteReplacementRuleAsync(int ruleId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var rule = await db.TagReplacementRules.FindAsync([ruleId], ct);
        if (rule is null) return;
        db.TagReplacementRules.Remove(rule);
        await db.SaveChangesAsync(ct);
    }

    public Task<int> ApplyReplacementRulesToLibraryAsync(CancellationToken ct = default) => ApplyToLibraryAsync(ct);

    public async Task<IReadOnlyList<IgnoredTagItem>> GetIgnoredTagsAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.IgnoredTags
            .AsNoTracking()
            .OrderBy(i => i.Value)
            .Select(i => new IgnoredTagItem(i.Id, i.Value, i.MatchMode, i.CreatedAt))
            .ToListAsync(ct);
    }

    public async Task<OperationResult> AddIgnoredTagAsync(string value, TagMatchMode matchMode, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return OperationResult.Fail("Value is required.");
        }

        var trimmed = value.Trim();
        if (trimmed.Length > 200)
        {
            return OperationResult.Fail("Value cannot exceed 200 characters.");
        }

        // Creating a tag takes its name off this list (TagNormalization.LiftIgnoreAsync).
        using var catalog = await TagNormalization.LockCatalogAsync(ct);
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        // See AddReplacementRuleAsync.
        var duplicate = await db.IgnoredTags.AnyAsync(i => i.MatchMode == matchMode
            && (i.Value == trimmed || (matchMode == TagMatchMode.CaseInsensitive && DbText.NoCase(i.Value) == trimmed)), ct);
        if (duplicate)
        {
            return OperationResult.Fail($"\"{trimmed}\" is already on the ignore list.");
        }

        db.IgnoredTags.Add(new IgnoredTag { Value = trimmed, MatchMode = matchMode });
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (DbConstraintErrors.IsDuplicateKey(ex))
        {
            // Added by somebody else since the check above.
            return OperationResult.Fail($"\"{trimmed}\" is already on the ignore list.");
        }

        return OperationResult.Ok();
    }

    public async Task RemoveIgnoredTagAsync(int id, CancellationToken ct = default)
    {
        using var catalog = await TagNormalization.LockCatalogAsync(ct);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var ignored = await db.IgnoredTags.FindAsync([id], ct);
        if (ignored is null) return;
        db.IgnoredTags.Remove(ignored);
        await db.SaveChangesAsync(ct);
    }

    public Task<int> StripIgnoredTagsFromLibraryAsync(CancellationToken ct = default) => ApplyToLibraryAsync(ct);

    public async Task<bool> GetAutoIgnoreNonLatinAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var settings = await db.TagSettings.ReadSingleRowAsync(ct);
        return settings?.AutoIgnoreNonLatinTags ?? false;
    }

    public Task SetAutoIgnoreNonLatinAsync(bool enabled, CancellationToken ct = default) =>
        settingsRepository.SaveAsync(new TagSettings { AutoIgnoreNonLatinTags = enabled }, ct);

    public Task<int> RunDiscoveryAsync(CancellationToken ct = default) => ApplyToLibraryAsync(ct);

    private async Task<int> ApplyToLibraryAsync(CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        try
        {
            return await TagNormalization.ApplyToLibraryAsync(db, ct);
        }
        finally
        {
            // Also when it was cancelled or failed halfway: the movies done by then are marked stale.
            clipActors.Signal();
        }
    }
}

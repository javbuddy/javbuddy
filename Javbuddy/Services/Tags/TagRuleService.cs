using System.Linq.Expressions;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Common;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Scenes;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Tags;

/// <summary>Which rules <see cref="ITagRuleService.GetRulesPageAsync"/> lists.</summary>
public enum TagRuleFilter
{
    All,
    Ignored,
    Replacement,
}

/// <summary>An entry of the ignore list, or a replacement rule, which has a <paramref name="Target"/>. The two are in
/// separate tables, so an entry and a rule can have the same id.</summary>
public sealed record TagRuleRow(int Id, string Value, TagMatchMode MatchMode, TagRuleTarget? Target);

public sealed record TagRuleTarget(int TagId, string Name, string? ParentName);

public sealed record TagRulePage(IReadOnlyList<TagRuleRow> Rules, int TotalCount);

public interface ITagRuleService
{
    Task<IReadOnlyList<TagReplacementRuleItem>> GetReplacementRulesAsync(CancellationToken ct = default);
    Task<TagOperationResult> AddReplacementRuleAsync(string sourceValue, TagMatchMode matchMode, int targetTagId, CancellationToken ct = default);

    /// <summary>Deletes the rule and returns what it was; null when there is no such rule (any more).</summary>
    Task<TagRuleRow?> DeleteReplacementRuleAsync(int ruleId, CancellationToken ct = default);

    Task<int> ApplyReplacementRulesToLibraryAsync(CancellationToken ct = default);

    Task<IReadOnlyList<IgnoredTagItem>> GetIgnoredTagsAsync(CancellationToken ct = default);
    Task<OperationResult> AddIgnoredTagAsync(string value, TagMatchMode matchMode, CancellationToken ct = default);

    /// <summary>Takes the entry off the ignore list and returns what it was; null when there is no such entry (any
    /// more).</summary>
    Task<TagRuleRow?> RemoveIgnoredTagAsync(int id, CancellationToken ct = default);

    Task<int> StripIgnoredTagsFromLibraryAsync(CancellationToken ct = default);

    /// <summary>One page of the ignore list and the replacement rules together: the ignored names first, each kind by name
    /// (ignoring case) and then by id. <paramref name="search"/> is text in the name, or in a replacement's target tag or
    /// that tag's parent.</summary>
    Task<TagRulePage> GetRulesPageAsync(TagRuleFilter filter, string? search, int skip, int take, CancellationToken ct = default);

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

    private static readonly Expression<Func<IgnoredTag, TagRuleRow>> IgnoredRow = i => new TagRuleRow(i.Id, i.Value, i.MatchMode, null);

    private static readonly Expression<Func<TagReplacementRule, TagRuleRow>> ReplacementRow = r => new TagRuleRow(
        r.Id, r.SourceValue, r.MatchMode, new TagRuleTarget(r.TargetTagId, r.TargetTag.Name, r.TargetTag.ParentTag != null ? r.TargetTag.ParentTag.Name : null));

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

    public async Task<TagRuleRow?> DeleteReplacementRuleAsync(int ruleId, CancellationToken ct = default)
    {
        // A merge moves the rules of the merged tags, and fails when one of them is deleted after it read them.
        using var catalog = await TagNormalization.LockCatalogAsync(ct);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await DeleteAsync(db.TagReplacementRules.Where(r => r.Id == ruleId), ReplacementRow, ct);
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

    public async Task<TagRuleRow?> RemoveIgnoredTagAsync(int id, CancellationToken ct = default)
    {
        using var catalog = await TagNormalization.LockCatalogAsync(ct);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await DeleteAsync(db.IgnoredTags.Where(i => i.Id == id), IgnoredRow, ct);
    }

    /// <summary>Deletes the one row and returns it. The delete itself says whether it was still there, so of two calls at the
    /// same moment only one gets it.</summary>
    private static async Task<TagRuleRow?> DeleteAsync<T>(IQueryable<T> one, Expression<Func<T, TagRuleRow>> toRow, CancellationToken ct) where T : class
    {
        var row = await one.Select(toRow).FirstOrDefaultAsync(ct);
        return row is not null && await one.ExecuteDeleteAsync(ct) > 0 ? row : null;
    }

    public async Task<TagRulePage> GetRulesPageAsync(TagRuleFilter filter, string? search, int skip, int take, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var ignored = db.IgnoredTags.AsNoTracking();
        var replacements = db.TagReplacementRules.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(search))
        {
            const string esc = SqlLike.EscapeChar;
            var pattern = SqlLike.Contains(search.Trim());
            ignored = ignored.Where(i => DbText.Like(i.Value, pattern, esc));
            replacements = replacements.Where(r => DbText.Like(r.SourceValue, pattern, esc)
                || DbText.Like(r.TargetTag.Name, pattern, esc)
                || (r.TargetTag.ParentTag != null && DbText.Like(r.TargetTag.ParentTag.Name, pattern, esc)));
        }

        // The page is cut from the one table and then the other, which needs no union of the two.
        var ignoredCount = filter == TagRuleFilter.Replacement ? 0 : await ignored.CountAsync(ct);
        var replacementCount = filter == TagRuleFilter.Ignored ? 0 : await replacements.CountAsync(ct);
        var rows = new List<TagRuleRow>();
        if (skip < ignoredCount)
        {
            rows.AddRange(await ignored.OrderBy(i => DbText.NoCase(i.Value)).ThenBy(i => i.Id)
                .Skip(skip).Take(take).Select(IgnoredRow).ToListAsync(ct));
        }
        var skipReplacements = Math.Max(0, skip - ignoredCount);
        if (rows.Count < take && skipReplacements < replacementCount)
        {
            rows.AddRange(await replacements.OrderBy(r => DbText.NoCase(r.SourceValue)).ThenBy(r => r.Id)
                .Skip(skipReplacements).Take(take - rows.Count).Select(ReplacementRow).ToListAsync(ct));
        }
        return new TagRulePage(rows, ignoredCount + replacementCount);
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

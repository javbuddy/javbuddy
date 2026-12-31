using System.Security.Cryptography;
using System.Text;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.LocalLibrary;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Nfo;

/// <summary>An earlier version of a movie's .nfo, as listed in the Edit .nfo modal's history.</summary>
public sealed record NfoGenerationItem(int Id, DateTime ReplacedAtUtc, NfoWriteTrigger Trigger, string Content);

/// <summary>Outcome of <see cref="INfoHistoryService.RestoreAsync"/>. Nothing was written unless it's Restored.</summary>
public enum NfoRestoreResult
{
    Restored,
    FileChanged,
    NotFoundOrUnwritable,

    /// <summary>The generation is gone: later .nfo writes pushed it out of the ones kept, or the movie was deleted.</summary>
    VersionNotFound,
}

/// <summary>The .nfo was written, but the text it replaced couldn't be stored in the history. Message is shown to the
/// user as is and says what the file holds now.</summary>
public sealed class NfoHistoryNotStoredException(ConditionalNfoSaveResult putBack, Exception innerException)
    : Exception(MessageFor(putBack), innerException)
{
    private static string MessageFor(ConditionalNfoSaveResult putBack) => putBack switch
    {
        ConditionalNfoSaveResult.Saved =>
            "The version this replaces couldn't be stored in the history, so the .nfo was put back as it was. Check the log and the free disk space, then try again.",
        ConditionalNfoSaveResult.FileChanged =>
            "The version this replaces couldn't be stored in the history, and something else has changed the .nfo since, so it was left as it is now. Copy the text you still need from this window, then close and reopen the editor to load the latest version.",
        _ =>
            "The version this replaces couldn't be stored in the history, and the .nfo couldn't be put back, so it may hold the new text. The earlier text is only left in this window: copy it from the diff before you close it.",
    };
}

public interface INfoHistoryService
{
    /// <summary>The movie's stored .nfo versions, newest first.</summary>
    Task<IReadOnlyList<NfoGenerationItem>> GetGenerationsAsync(int movieId, CancellationToken ct = default);

    /// <summary>The Edit .nfo modal's save: overwrites the movie's .nfo with <paramref name="content"/> only while
    /// the file still holds <paramref name="expectedContent"/>, the text the editor was opened on (see
    /// ILocalNfoStore.SaveRawNfoIfUnchangedAsync), and keeps that replaced text as a generation. Returns
    /// FileChanged, writing nothing, when something else rewrote the .nfo meanwhile, so a stale editor can't revert
    /// it. Throws <see cref="NfoHistoryNotStoredException"/>, after putting the file back, when the replaced text can't
    /// be stored.</summary>
    Task<ConditionalNfoSaveResult> SaveIfUnchangedAsync(int movieId, string expectedContent, string content, CancellationToken ct = default);

    /// <summary>Writes a stored generation back to the movie's .nfo, only while the file still holds
    /// <paramref name="expectedContent"/>, the text shown next to the history (see <see cref="SaveIfUnchangedAsync"/>).
    /// The content it replaces becomes a new generation itself, so a restore can be undone. Throws
    /// <see cref="NfoHistoryNotStoredException"/> like a save.</summary>
    Task<NfoRestoreResult> RestoreAsync(int movieId, int generationId, string expectedContent, CancellationToken ct = default);
}

/// <summary>Keeps each movie's earlier .nfo versions in the database, in generations,
/// instead of a ".nfo.bak" next to the file in the media folder. Every Javbuddy .nfo write goes
/// through NfoFileWriter, which returns the content it replaced; the writer's caller stores it via
/// <see cref="AddGenerationAsync"/>. History is lost with the database, which is accepted.</summary>
public sealed class NfoHistoryService(IDbContextFactory<AppDbContext> dbFactory, ILocalNfoStore nfoStore, DatabaseMaintenanceGate maintenanceGate, TimeProvider timeProvider) : INfoHistoryService
{
    /// <summary>How many versions a movie keeps. Automatic writes (<see cref="NfoWriteTrigger.AutoResolve"/>) can leave it
    /// more until the next other write: they only ever remove versions an automatic write made.</summary>
    public const int GenerationsKept = 5;

    /// <summary>Stages <paramref name="previousContent"/> as the movie's newest generation on
    /// <paramref name="db"/> and removes the ones beyond <see cref="GenerationsKept"/>, those an automatic write made first; the caller's
    /// SaveChangesAsync persists both. Nothing is staged for a write that didn't change the file.</summary>
    public static async Task AddGenerationAsync(
        AppDbContext db,
        int movieId,
        string? previousContent,
        string? newContent,
        NfoWriteTrigger trigger,
        DateTime now,
        CancellationToken ct)
    {
        if (previousContent is null || string.Equals(previousContent, newContent, StringComparison.Ordinal)) return;

        var stored = await db.NfoGenerations
            .Where(g => g.MovieId == movieId)
            .OrderBy(g => g.ReplacedAtUtc)
            .ThenBy(g => g.Id)
            .ToListAsync(ct);
        var madeAutomatically = stored.Where(g => g.MadeAutomatically).ToList();
        var removable = trigger == NfoWriteTrigger.AutoResolve ? madeAutomatically : [.. madeAutomatically, .. stored.Where(g => !g.MadeAutomatically)];
        db.NfoGenerations.RemoveRange(removable.Take(stored.Count - (GenerationsKept - 1)));

        db.NfoGenerations.Add(new NfoGeneration
        {
            MovieId = movieId,
            ReplacedAtUtc = now,
            Trigger = trigger,
            // Only what the last automatic write wrote, to the letter: anything else was edited, imported or sorted since.
            MadeAutomatically = stored is [.., { ReplacedByHash: { } last }] && last == Hash(previousContent),
            ReplacedByHash = trigger == NfoWriteTrigger.AutoResolve && newContent is not null ? Hash(newContent) : null,
            Content = previousContent,
        });
    }

    private static string Hash(string content) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content)));

    public async Task<IReadOnlyList<NfoGenerationItem>> GetGenerationsAsync(int movieId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.NfoGenerations
            .AsNoTracking()
            .Where(g => g.MovieId == movieId)
            .OrderByDescending(g => g.ReplacedAtUtc)
            .ThenByDescending(g => g.Id)
            .Select(g => new NfoGenerationItem(g.Id, g.ReplacedAtUtc, g.Trigger, g.Content))
            .ToListAsync(ct);
    }

    public Task<ConditionalNfoSaveResult> SaveIfUnchangedAsync(int movieId, string expectedContent, string content, CancellationToken ct = default) =>
        SaveIfUnchangedAsync(movieId, expectedContent, content, NfoWriteTrigger.ManualEdit, ct);

    private async Task<ConditionalNfoSaveResult> SaveIfUnchangedAsync(
        int movieId, string expectedContent, string content, NfoWriteTrigger trigger, CancellationToken ct)
    {
        // Refused before the file is overwritten when the text it replaces couldn't be kept.
        using var access = maintenanceGate.EnterSharedOrThrow();
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var code = await db.Movies.Where(m => m.Id == movieId).Select(m => m.Code).FirstOrDefaultAsync(ct);
        if (string.IsNullOrWhiteSpace(code)) return ConditionalNfoSaveResult.NotFoundOrUnwritable;

        var result = await nfoStore.SaveRawNfoIfUnchangedAsync(code, expectedContent, content, ct);
        if (result is not ConditionalNfoSaveResult.Saved) return result;

        try
        {
            // The write only happens while the file still matched expectedContent, so that's what it replaced.
            await AddGenerationAsync(db, movieId, expectedContent, content, trigger, timeProvider.GetUtcNow().UtcDateTime, ct);
            await db.SaveChangesAsync(ct);
        }
        catch (Exception ex)
        {
            // The replaced text couldn't be kept (a full disk, say) and now exists nowhere else: put it back, unless
            // something else has rewritten the file since.
            var putBack = await nfoStore.SaveRawNfoIfUnchangedAsync(code, content, expectedContent, CancellationToken.None);
            if (ex is OperationCanceledException) throw;
            throw new NfoHistoryNotStoredException(putBack, ex);
        }
        return result;
    }

    public async Task<NfoRestoreResult> RestoreAsync(int movieId, int generationId, string expectedContent, CancellationToken ct = default)
    {
        string? content;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            content = await db.NfoGenerations
                .Where(g => g.Id == generationId && g.MovieId == movieId)
                .Select(g => g.Content)
                .FirstOrDefaultAsync(ct);
        }

        if (content is null) return NfoRestoreResult.VersionNotFound;
        return await SaveIfUnchangedAsync(movieId, expectedContent, content, NfoWriteTrigger.Restore, ct) switch
        {
            ConditionalNfoSaveResult.Saved => NfoRestoreResult.Restored,
            ConditionalNfoSaveResult.FileChanged => NfoRestoreResult.FileChanged,
            _ => NfoRestoreResult.NotFoundOrUnwritable,
        };
    }
}

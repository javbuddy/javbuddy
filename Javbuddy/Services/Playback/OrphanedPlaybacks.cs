using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Movies;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Playback;

/// <summary>The playbacks of deleted movies as they were when read, by code: for adding many movies, where
/// <see cref="PlaybackHistoryService.ReconnectAsync"/> would look through all of them for each one. It doesn't know the movies
/// deleted since, so whoever keeps it for a while has to look again in a newer one. Safe to share between threads.</summary>
public sealed class OrphanedPlaybacks
{
    private readonly ILookup<string, int> byNormalizedCode;
    private readonly ILookup<string, int> byCanonicalKey;

    private OrphanedPlaybacks(List<(string Code, List<int> Ids)> playbacks)
    {
        byNormalizedCode = ByKey(CodeNormalization.Normalize);
        byCanonicalKey = ByKey(CodeNormalization.GetCanonicalKey);

        ILookup<string, int> ByKey(Func<string, string> keyOf) =>
            playbacks.SelectMany(p => p.Ids, (p, id) => (Key: keyOf(p.Code), Id: id)).ToLookup(p => p.Key, p => p.Id);
    }

    public static async Task<OrphanedPlaybacks> LoadAsync(AppDbContext db, CancellationToken ct = default)
    {
        var playbacks = await db.MoviePlaybacks
            .Where(p => p.MovieId == null)
            .Select(p => new { p.Id, p.MovieCode })
            .ToListAsync(ct);
        return new OrphanedPlaybacks([.. playbacks.GroupBy(p => p.MovieCode, p => p.Id).Select(g => (g.Key, g.ToList()))]);
    }

    /// <summary>Whether there are playbacks of a deleted movie with this code, which can be written differently.</summary>
    public bool Has(string code) => Find(code).Any();

    /// <summary>As <see cref="PlaybackHistoryService.ReconnectAsync"/>. A playback that another movie got since stays there.</summary>
    public async Task ReconnectAsync(AppDbContext db, Movie added, CancellationToken ct = default)
    {
        var ids = Find(added.Code).ToList();
        if (ids.Count == 0) return;
        await db.MoviePlaybacks
            .Where(p => ids.Contains(p.Id) && p.MovieId == null)
            .ExecuteUpdateAsync(u => u.SetProperty(p => p.MovieId, added.Id).SetProperty(p => p.MovieCode, added.Code), ct);
    }

    private IEnumerable<int> Find(string code) =>
        byNormalizedCode[CodeNormalization.Normalize(code)].Union(byCanonicalKey[CodeNormalization.GetCanonicalKey(code)]);
}

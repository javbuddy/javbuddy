using Javbuddy.Data;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Javinizer;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Torrents;

/// <summary>What settles a <see cref="SortActorConflict"/> that asks whether two names are the same person, once the user has
/// said that they are.</summary>
public enum SamePersonAnswer
{
    /// <summary>Only the user's answer in the web UI: neither name is an actor's, or one is several actors'.</summary>
    InWebUi,

    /// <summary>One name is an actor's and the other nobody's, so the actor can get the other as an alias.</summary>
    Alias,

    /// <summary>The names are two actors', which can be merged. Neither can get the other's name as an alias.</summary>
    Merge,
}

/// <summary>A cast member javinizer-go can't place, which keeps it from organizing the movie until somebody decides.</summary>
/// <param name="ContentId">javinizer-go's id of the movie (<see cref="MovieViewDto.Code"/>).</param>
/// <param name="ScrapedName">The name the movie's metadata lists.</param>
/// <param name="KnownName">The name of the actress javinizer-go linked it to.</param>
/// <param name="AllowedResolutions">The <see cref="JavinizerConflictResolution"/> values javinizer-go accepts.</param>
public sealed record SortActorConflict(long Id, string ContentId, string MovieId, bool IsIdentity, string ScrapedName, string KnownName, IReadOnlyList<string> AllowedResolutions)
{
    /// <summary>Goes by the actors Javbuddy had when <see cref="ISortActorConflictService.SettleAsync"/> left it open. Says
    /// nothing when <see cref="IsIdentity"/>.</summary>
    public SamePersonAnswer Answer { get; init; }
}

/// <summary>Settles the conflicts between a sorting job's scraped casts and javinizer-go's own actress database, as far as
/// Javbuddy's tracked actors answer them.</summary>
public interface ISortActorConflictService
{
    /// <summary>Settles what it can for the job's movies that aren't excluded, and returns the conflicts left for the user.
    /// A conflict that can't be read is left out: javinizer-go still refuses to organize the movie then.</summary>
    Task<IReadOnlyList<SortActorConflict>> SettleAsync(BatchJobResponseDto job, CancellationToken ct = default);
}

/// <summary>Javbuddy's actors have the last word, so what javinizer-go has stored about an actress only matters where Javbuddy
/// doesn't know the name: a photo never holds up a sort, a name and an identity only when it isn't clear which tracked actor
/// they are.</summary>
public sealed class SortActorConflictService(
    IJavinizerClient javinizerClient,
    IDbContextFactory<AppDbContext> dbFactory,
    ILogger<SortActorConflictService> logger) : ISortActorConflictService
{
    public async Task<IReadOnlyList<SortActorConflict>> SettleAsync(BatchJobResponseDto job, CancellationToken ct = default)
    {
        var movies = (job.Results?.Values ?? Enumerable.Empty<BatchFileResultDto>())
            .Where(r => !job.IsExcluded(r) && !string.IsNullOrWhiteSpace(r.Movie?.Code))
            .Select(r => r.Movie!)
            .DistinctBy(m => m.Code)
            .ToList();

        ActorMatching.ActorIndex? actors = null;
        List<SortActorConflict> open = [];
        foreach (var movie in movies)
        {
            var conflicts = await ReadAsync(movie, ct);
            if (conflicts.Count == 0) continue;

            actors ??= await LoadActorsAsync(ct);
            var settled = false;
            foreach (var conflict in conflicts)
            {
                settled |= await TrySettleAsync(conflict, actors, ct);
            }

            // Read again: settling one can close or change the others of the same cast member.
            if (settled) conflicts = await ReadAsync(movie, ct);
            open.AddRange(conflicts.Select(c => new SortActorConflict(
                c.Id, movie.Code!, movie.Id ?? movie.Code!, c.Field == JavinizerConflictField.Identity, c.ReportedValue, KnownName(c), c.AllowedResolutions ?? [])
            {
                Answer = FindAnswer(c, actors),
            }));
        }

        return open;
    }

    private async Task<IReadOnlyList<ActressConflictDto>> ReadAsync(MovieViewDto movie, CancellationToken ct)
    {
        var result = await javinizerClient.GetActressConflictsAsync(movie.Code!, ct);
        if (result.Success) return result.Conflicts ?? [];
        logger.LogWarning("Could not read the actor conflicts of {Movie} from javinizer-go: {Error}", movie.Id, result.ErrorMessage);
        return [];
    }

    private async Task<ActorMatching.ActorIndex> LoadActorsAsync(CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return new ActorMatching.ActorIndex(await ActorMatching.LoadActorLookupsAsync(db, ct));
    }

    private async Task<bool> TrySettleAsync(ActressConflictDto conflict, ActorMatching.ActorIndex actors, CancellationToken ct)
    {
        switch (conflict.Field)
        {
            case JavinizerConflictField.Photo:
                return await ResolveAsync(conflict, JavinizerConflictResolution.KeepKnown, null, ct);

            case JavinizerConflictField.Name:
                if (actors.FindSingleMatch(conflict.ReportedValue.Trim()) is not { } scraped) return false;
                var known = MatchKnown(actors, conflict);
                if (known.Ambiguous) return false;
                // Only the scraped name is one of Javbuddy's, so that is the one the .nfo needs.
                if (known.ActorId is null) return await ResolveAsync(conflict, JavinizerConflictResolution.UseScraped, null, ct);
                if (known.ActorId != scraped.Id) return false;
                // javinizer-go refuses the alias when it has given that name to somebody else; the movie can still be sorted.
                return await ResolveAsync(conflict, JavinizerConflictResolution.AddAlias, null, ct)
                    || await ResolveAsync(conflict, JavinizerConflictResolution.KeepKnown, null, ct);

            case JavinizerConflictField.Identity:
                if (actors.FindSingleMatch(conflict.ReportedValue.Trim()) is not { } actor) return false;
                // With a DMM id javinizer-go recognizes her from now on. Without one, confirming her as a new actress would only
                // add one more of the same name, so the credit goes to one it already has.
                if (conflict.CurrentActress?.DmmId > 0) return await ResolveAsync(conflict, JavinizerConflictResolution.UseScraped, null, ct);
                var candidates = await javinizerClient.SearchActressesAsync(conflict.ReportedValue.Trim(), ct);
                var target = candidates.Actresses?
                    .Where(a => a is { Verified: true, Id: > 0 } && a.Id != conflict.CurrentActressId && Match(actors, Names(a)) is { Ambiguous: false } m && m.ActorId == actor.Id)
                    .MinBy(a => a.Id);
                return target is not null && await ResolveAsync(conflict, JavinizerConflictResolution.Reassign, target.Id, ct);

            default:
                return false;
        }
    }

    /// <summary>What would make <see cref="TrySettleAsync"/> settle it the next time.</summary>
    private static SamePersonAnswer FindAnswer(ActressConflictDto conflict, ActorMatching.ActorIndex actors)
    {
        if (conflict.Field != JavinizerConflictField.Name
            || conflict.AllowedResolutions?.Any(r => r is JavinizerConflictResolution.AddAlias or JavinizerConflictResolution.KeepKnown) != true) return SamePersonAnswer.InWebUi;

        var scraped = Match(actors, [conflict.ReportedValue]);
        var known = MatchKnown(actors, conflict);
        if (scraped.Ambiguous || known.Ambiguous || scraped.ActorId == known.ActorId) return SamePersonAnswer.InWebUi;
        return scraped.ActorId is null || known.ActorId is null ? SamePersonAnswer.Alias : SamePersonAnswer.Merge;
    }

    private async Task<bool> ResolveAsync(ActressConflictDto conflict, string resolution, int? targetActressId, CancellationToken ct)
    {
        if (conflict.AllowedResolutions?.Contains(resolution) != true) return false;

        var result = await javinizerClient.ResolveActressConflictAsync(conflict.Id, resolution, targetActressId, ct);
        if (result.Success)
        {
            logger.LogInformation("Settled the {Field} conflict of {Scraped} with {Known} in javinizer-go: {Resolution}", conflict.Field, conflict.ReportedValue, conflict.CanonicalValue, resolution);
        }
        else
        {
            logger.LogWarning("Could not settle the {Field} conflict of {Scraped} with {Known} in javinizer-go: {Error}", conflict.Field, conflict.ReportedValue, conflict.CanonicalValue, result.ErrorMessage);
        }
        return result.Success;
    }

    /// <summary>The one tracked actor all of an actress's names lead to. Ambiguous when one of them fits several actors, or
    /// they lead to different ones.</summary>
    private static (int? ActorId, bool Ambiguous) Match(ActorMatching.ActorIndex actors, IEnumerable<string?> names)
    {
        var ids = new HashSet<int>();
        foreach (var name in names)
        {
            if (!string.IsNullOrWhiteSpace(name)) actors.AddMatchingIds(name.Trim(), ids);
        }
        return ids.Count == 1 ? (ids.Single(), false) : (null, ids.Count > 1);
    }

    private static (int? ActorId, bool Ambiguous) MatchKnown(ActorMatching.ActorIndex actors, ActressConflictDto conflict) =>
        Match(actors, [conflict.CanonicalValue, .. Names(conflict.CurrentActress)]);

    private static IEnumerable<string?> Names(ActressViewDto? actress) =>
        actress is null ? [] : [ActorDisplayName.Format(actress.FirstName ?? "", actress.LastName), actress.JapaneseName];

    private static string KnownName(ActressConflictDto conflict) =>
        !string.IsNullOrWhiteSpace(conflict.CanonicalValue)
            ? conflict.CanonicalValue
            : Names(conflict.CurrentActress).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n)) ?? "";
}

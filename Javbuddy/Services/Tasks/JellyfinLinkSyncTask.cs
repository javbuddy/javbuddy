using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Jellyfin;
using Javbuddy.Services.Movies;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Tasks;

/// <summary>Looks up every Got movie that isn't yet linked to a Jellyfin library item, and every unlinked actor, and
/// links those a match turns up for. One Jellyfin doesn't have is looked up again after a wait that doubles with each miss
/// (from the task's interval up to <see cref="MaximumRetryDelay"/>). Movie links made by versions up to 0.16.1 are cleared
/// first, so they are looked up again. Only the link is stored; a match never changes the
/// movie's status. Stops when all links are removed while it runs (<see cref="JellyfinLinkRemovals"/>). Fails after
/// <see cref="MaxConsecutiveFailures"/> failed lookups in a row; the links made before that stay.</summary>
public sealed class JellyfinLinkSyncTask(
    IJellyfinClient jellyfinClient,
    IDbContextFactory<AppDbContext> dbFactory,
    IConfiguration configuration,
    JellyfinLinkRemovals linkRemovals,
    MovieChangeNotifier movieChangeNotifier,
    TimeProvider timeProvider) : IScheduledTask
{
    private static readonly TimeSpan DefaultInterval = TimeSpan.FromHours(6);
    private static readonly TimeSpan MinimumInterval = TimeSpan.FromMinutes(15);

    /// <summary>The longest wait before a movie or actor Jellyfin didn't have is looked up again.</summary>
    public static readonly TimeSpan MaximumRetryDelay = TimeSpan.FromDays(7);

    /// <summary>A retry due this soon after a run starts is taken along, so one due an interval later isn't put off by a
    /// whole run because the scheduler was a moment early.</summary>
    private static readonly TimeSpan RetrySlack = TimeSpan.FromMinutes(5);

    /// <summary>Writes only this task's stats; the connection fields belong to the Settings form.</summary>
    private readonly SingleRowSettingsRepository<JellyfinSettings> syncStats = new(dbFactory,
        (existing, run) =>
        {
            existing.LastLinkSyncAt = run.LastLinkSyncAt;
            existing.LastLinkSyncChecked = run.LastLinkSyncChecked;
            existing.LastLinkSyncMatched = run.LastLinkSyncMatched;
        });

    public string Name => "Jellyfin Link Sync";

    public string Slug => "jellyfin-link-sync";

    public string Description =>
        "Links movies and actors not yet matched to Jellyfin items so \"Open in Jellyfin\" works.";

    public TimeSpan GetInterval() => ReadInterval(configuration);

    /// <summary><c>Jellyfin:LinkSyncIntervalHours</c> as the task runs it (default 6 hours, at least 15 minutes).</summary>
    public static TimeSpan ReadInterval(IConfiguration configuration) => GetConfiguredInterval(configuration) ?? DefaultInterval;

    /// <summary><c>Jellyfin:LinkSyncIntervalHours</c>, from 15 minutes to <see cref="EnvConfig.MaxInterval"/>, or null when unset or unusable.</summary>
    public static TimeSpan? GetConfiguredInterval(IConfiguration configuration) =>
        EnvConfig.GetInterval(configuration, "Jellyfin:LinkSyncIntervalHours", TimeSpan.FromHours, MinimumInterval);

    public async Task<string?> RunAsync(CancellationToken ct, IProgress<TaskProgress> progress)
    {
        // Before the settings are read: a removal after that may be there because they changed.
        var removalsAtStart = linkRemovals.Count;
        if (await jellyfinClient.GetLookupSettingsAsync(ct) is not { } lookupSettings)
        {
            return "skipped — Jellyfin integration is disabled";
        }

        // With Jellyfin down every lookup would wait out its own request timeout on the shared scheduler,
        // so one cheap check up front replaces thousands of timeouts.
        var connection = await jellyfinClient.TestConnectionAsync(ct);
        if (!connection.Success)
        {
            return $"skipped — Jellyfin is not reachable ({connection.Message})";
        }

        // Without a server id the answer wasn't Jellyfin's (a proxy or another app that answers with JSON), and its empty
        // searches would replace nothing.
        var cleared = string.IsNullOrWhiteSpace(connection.ServerId) ? 0 : await ClearUnverifiedLinksAsync(ct);
        var clearedNote = cleared > 0 ? $"cleared {cleared} movie links made by an older version; " : "";

        var runStartedAt = timeProvider.GetUtcNow().UtcDateTime;
        var dueBy = runStartedAt + RetrySlack;

        // A Missing movie has no file, so Jellyfin can't have it either. Matches are reloaded and saved in their own
        // short-lived context below.
        List<LinkTarget> targets;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            targets = await db.Movies
                .Where(m => m.Status == MovieStatus.Got && m.Code != "" && m.JellyfinItemId == null
                    && (m.JellyfinRetryAt == null || m.JellyfinRetryAt <= dueBy))
                .Select(m => new LinkTarget(m.Id, m.Code, m.JellyfinCheckedAt, m.JellyfinRetryAt))
                .ToListAsync(ct);
        }

        var checkedCount = 0;
        var matched = 0;
        var consecutiveFailures = 0;
        var aborted = false;

        foreach (var movie in targets)
        {
            if (ct.IsCancellationRequested) break;
            checkedCount++;
            progress.Report(new TaskProgress(checkedCount, targets.Count, "Checking Jellyfin"));

            var result = await jellyfinClient.LookupMovieAsync(movie.Code, lookupSettings, ct);
            consecutiveFailures = result.Success ? 0 : consecutiveFailures + 1;
            if (consecutiveFailures >= MaxConsecutiveFailures)
            {
                aborted = true;
                break;
            }

            // A failed lookup says nothing about whether Jellyfin has the movie: try again next run.
            if (!result.Success) continue;

            var match = JellyfinMetadataMapper.FindMatch(result.Items, movie.Code);
            using var save = await linkRemovals.TryBeginSaveAsync(removalsAtStart, ct);
            if (save is null) return clearedNote + RemovedMessage;
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            if (match is null)
            {
                // Both times count from the run's start: the wait between them is what the next miss doubles, so it mustn't
                // shrink by how long the run took to get here.
                var retryAt = runStartedAt + NextRetryDelay(movie.CheckedAt, movie.RetryAt, dueBy);
                await db.Movies
                    .Where(m => m.Id == movie.Id && m.Status == MovieStatus.Got && m.JellyfinItemId == null)
                    .ExecuteUpdateAsync(s => s
                        .SetProperty(m => m.JellyfinCheckedAt, runStartedAt)
                        .SetProperty(m => m.JellyfinRetryAt, retryAt), ct);
                continue;
            }

            var tracked = await db.Movies.FindAsync(new object?[] { movie.Id }, ct);
            if (tracked is null) continue;

            JellyfinMetadataMapper.ApplyMatch(tracked, match, timeProvider.GetUtcNow().UtcDateTime);
            // Skipped only when the movie was deleted meanwhile: a link never conflicts with another change.
            if ((await db.SaveSkippingConflictsAsync(ct)).Count == 0) matched++;
        }

        if (matched > 0)
        {
            movieChangeNotifier.NotifyChanged();
        }

        if (aborted)
        {
            throw new InvalidOperationException(clearedNote + StoppedMessage(checkedCount, matched));
        }

        // The server id is only read when an actor needs it, and at most once per scan.
        string? serverId = null;
        var serverIdRead = false;
        async Task<string?> GetServerIdOnceAsync()
        {
            if (!serverIdRead)
            {
                serverIdRead = true;
                serverId = await jellyfinClient.GetServerIdAsync(ct);
            }
            return serverId;
        }

        // Actors linked before the server id was stored (or by hand) get it filled in here.
        List<int> missingServerIdActorIds;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            missingServerIdActorIds = await db.Actors
                .Where(a => a.JellyfinPersonId != null && a.JellyfinPersonId != ""
                    && (a.JellyfinServerId == null || a.JellyfinServerId == ""))
                .Select(a => a.Id)
                .ToListAsync(ct);
        }

        if (missingServerIdActorIds.Count > 0 && !ct.IsCancellationRequested)
        {
            var backfillServerId = await GetServerIdOnceAsync();
            if (!string.IsNullOrWhiteSpace(backfillServerId))
            {
                using var save = await linkRemovals.TryBeginSaveAsync(removalsAtStart, ct);
                if (save is null) return clearedNote + RemovedMessage;
                await using var db = await dbFactory.CreateDbContextAsync(ct);
                await db.Actors
                    .Where(a => missingServerIdActorIds.Contains(a.Id) && (a.JellyfinServerId == null || a.JellyfinServerId == ""))
                    .ExecuteUpdateAsync(s => s.SetProperty(a => a.JellyfinServerId, backfillServerId), ct);
            }
        }

        // A backed-off actor is looked up early when something changed since their last check: a new alias to search by,
        // or one of their movies got linked, which means Jellyfin now has a movie they are credited in.
        // The checks count from here, not from each lookup, so an alias added or a movie linked during the pass is still newer.
        var actorPassStartedAt = timeProvider.GetUtcNow().UtcDateTime;
        List<ActorTarget> unlinkedActors;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            unlinkedActors = await db.Actors
                .Where(a => a.PlaceholderMovieId == null && (a.JellyfinPersonId == null || a.JellyfinPersonId == "")
                    && (a.JellyfinRetryAt == null || a.JellyfinRetryAt <= dueBy
                        || a.Aliases.Any(alias => alias.CreatedAt > a.JellyfinCheckedAt)
                        || a.MovieActors.Any(ma => ma.Movie.JellyfinItemId != null && ma.Movie.JellyfinCheckedAt > a.JellyfinCheckedAt)))
                .OrderBy(a => a.Id)
                .AsSingleQuery()
                .Select(a => new ActorTarget(a.Id, a.FirstName, a.LastName, a.JapaneseNameKanji,
                    a.Aliases.OrderBy(alias => alias.Id).Select(alias => alias.Name).ToList(), a.JellyfinCheckedAt, a.JellyfinRetryAt))
                .ToListAsync(ct);
        }

        var actorCheckedCount = 0;
        var actorMatched = 0;
        consecutiveFailures = 0;

        foreach (var actor in unlinkedActors)
        {
            if (ct.IsCancellationRequested) break;
            actorCheckedCount++;
            progress.Report(new TaskProgress(actorCheckedCount, unlinkedActors.Count, "Checking Jellyfin"));

            JellyfinPersonDto? person = null;
            var lookupFailed = false;
            foreach (var candidate in CandidateNames(actor))
            {
                var result = await jellyfinClient.LookupPersonAsync(candidate, lookupSettings, ct);
                lookupFailed = !result.Success;
                person = string.IsNullOrWhiteSpace(result.Person?.Id) ? null : result.Person;
                if (lookupFailed || person is not null) break;
            }

            consecutiveFailures = lookupFailed ? consecutiveFailures + 1 : 0;
            if (consecutiveFailures >= MaxConsecutiveFailures)
            {
                aborted = true;
                break;
            }
            if (lookupFailed) continue;

            // Asked before the save below, which must not wait for Jellyfin.
            var personServerId = person is null ? null
                : !string.IsNullOrWhiteSpace(person.ServerId) ? person.ServerId : await GetServerIdOnceAsync();
            using var save = await linkRemovals.TryBeginSaveAsync(removalsAtStart, ct);
            if (save is null) return clearedNote + RemovedMessage;
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            if (person is null)
            {
                var retryAt = actorPassStartedAt + NextRetryDelay(actor.CheckedAt, actor.RetryAt, dueBy);
                // Not for an actor renamed since the pass started: the new name hasn't been looked up.
                await db.Actors
                    .Where(a => a.Id == actor.Id && (a.JellyfinPersonId == null || a.JellyfinPersonId == "")
                        && a.FirstName == actor.FirstName && a.LastName == actor.LastName && a.JapaneseNameKanji == actor.JapaneseNameKanji)
                    .ExecuteUpdateAsync(s => s
                        .SetProperty(a => a.JellyfinCheckedAt, actorPassStartedAt)
                        .SetProperty(a => a.JellyfinRetryAt, retryAt), ct);
                continue;
            }

            var trackedActor = await db.Actors.FindAsync(new object?[] { actor.Id }, ct);
            if (trackedActor is null) continue;

            trackedActor.JellyfinPersonId = person.Id;
            trackedActor.JellyfinServerId = personServerId;
            trackedActor.JellyfinCheckedAt = timeProvider.GetUtcNow().UtcDateTime;
            trackedActor.JellyfinRetryAt = null;
            await db.SaveChangesAsync(ct);
            actorMatched++;
        }

        if (aborted)
        {
            throw new InvalidOperationException(clearedNote + StoppedMessage(checkedCount + actorCheckedCount, matched + actorMatched));
        }

        // Domain-specific stats shown on the Connections page's Jellyfin card, in addition to
        // the generic ScheduledTaskRun history this task also gets from ScheduledTaskRunner.
        await syncStats.SaveAsync(new JellyfinSettings
        {
            LastLinkSyncAt = timeProvider.GetUtcNow().UtcDateTime,
            LastLinkSyncChecked = checkedCount + actorCheckedCount,
            LastLinkSyncMatched = matched + actorMatched
        }, ct);

        if (actorCheckedCount > 0)
        {
            return clearedNote + $"checked {checkedCount + actorCheckedCount}, linked {matched + actorMatched} (movies: {matched}/{checkedCount}, actors: {actorMatched}/{actorCheckedCount})";
        }

        return clearedNote + $"checked {checkedCount}, linked {matched}";
    }

    /// <summary>Clears the movie links of versions up to 0.16.1, which could open a movie with a similar code, so that this
    /// run looks them up again. Only once Jellyfin has answered: until then nothing could replace them. It is one statement
    /// and a cleared link is an ordinary empty one, so a run that stops halfway leaves the rest to the next.</summary>
    private async Task<int> ClearUnverifiedLinksAsync(CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var cleared = await db.Movies
            .Where(m => m.JellyfinItemId != null && !m.JellyfinLinkVerified)
            .ExecuteUpdateAsync(s => s
                .SetProperty(m => m.JellyfinItemId, (string?)null)
                .SetProperty(m => m.JellyfinServerId, (string?)null)
                .SetProperty(m => m.JellyfinRetryAt, (DateTime?)null), ct);
        if (cleared > 0)
        {
            movieChangeNotifier.NotifyChanged();
        }
        return cleared;
    }

    private const int MaxConsecutiveFailures = 3;

    private const string RemovedMessage = "stopped — all Jellyfin links were removed meanwhile; the next run looks everything up again";

    private static string StoppedMessage(int checkedCount, int matched) =>
        $"stopped after {MaxConsecutiveFailures} consecutive failed lookups — Jellyfin stopped responding; checked {checkedCount}, linked {matched}";

    /// <summary>How long to wait after a miss: twice the previous wait, which is the time from the last check to the retry
    /// it set. It starts over at the task's interval after a first miss, and for a target taken before its retry was due
    /// because something about it changed.</summary>
    private TimeSpan NextRetryDelay(DateTime? checkedAt, DateTime? retryAt, DateTime dueBy)
    {
        var interval = GetInterval();
        if (checkedAt is null || retryAt is null || retryAt > dueBy) return interval;

        var doubled = (retryAt.Value - checkedAt.Value) * 2;
        if (doubled > MaximumRetryDelay) doubled = MaximumRetryDelay;
        return doubled > interval ? doubled : interval;
    }

    /// <summary>The names to try in turn: display name, Western order, aliases, then the kanji name.</summary>
    private static IEnumerable<string> CandidateNames(ActorTarget actor) =>
        new[]
            {
                ActorDisplayName.Format(actor.FirstName ?? string.Empty, actor.LastName),
                ActorDisplayName.WesternOrder(actor.FirstName, actor.LastName),
            }
            .Concat(actor.AliasNames)
            .Append(actor.JapaneseNameKanji)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Select(name => name!.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase);

    private sealed record LinkTarget(int Id, string Code, DateTime? CheckedAt, DateTime? RetryAt);

    private sealed record ActorTarget(int Id, string? FirstName, string? LastName, string? JapaneseNameKanji,
        List<string> AliasNames, DateTime? CheckedAt, DateTime? RetryAt);
}

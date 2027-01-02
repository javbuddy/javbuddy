using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Tasks;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.MovieDiscovery;

public interface IMovieDiscoveryService
{
    /// <summary>Candidates awaiting a decision, grouped one section per studio and ordered by that
    /// studio's freshest known release (undated-only studios last); each candidate has its credited
    /// actress name(s) resolved against tracked Actors.</summary>
    Task<IReadOnlyList<DiscoveredStudioSection>> GetCandidateSectionsAsync(CancellationToken ct = default);

    /// <summary>Candidates awaiting a decision as one list, newest release first (undated ones last, then the most
    /// recently seen, then in the order they were stored, so the order is stable for paging); each candidate has its
    /// credited actress name(s) resolved against tracked Actors.</summary>
    Task<IReadOnlyList<DiscoveredMovieCandidateView>> GetCandidatesAsync(CancellationToken ct = default);

    /// <summary>One page of <see cref="GetCandidatesAsync"/>'s list, in the same order, without reading the rest of it.
    /// <paramref name="studio"/> keeps one studio's: its name as the releases give it or its source's name, case ignored
    /// (<see cref="DbText.NoCase"/>); null or blank keeps them all.</summary>
    Task<DiscoveredCandidatePage> GetCandidatePageAsync(string? studio, int skip, int take, CancellationToken ct = default);

    /// <summary>The names the studio filter of <see cref="GetCandidatePageAsync"/> finds something for: the studios of the
    /// candidates awaiting a decision and their sources', each once.</summary>
    Task<IReadOnlyList<string>> GetCandidateStudiosAsync(CancellationToken ct = default);

    /// <summary>One candidate, whatever its status, with its actress name(s) resolved against tracked Actors; null when
    /// there's no such candidate.</summary>
    Task<DiscoveredMovieCandidateView?> GetCandidateViewAsync(int candidateId, CancellationToken ct = default);

    /// <summary>Runs every registered <see cref="IStudioDiscoverySource"/> and upserts the results —
    /// shared by the manual "Scan Now" button and the weekly <c>MovieDiscoveryScanTask</c>.</summary>
    Task<MovieDiscoveryScanResult> RunScanAsync(IProgress<TaskProgress>? progress = null, CancellationToken ct = default);

    /// <summary>One candidate, whatever its status, or null when there's no such candidate.</summary>
    Task<DiscoveredMovieCandidate?> GetCandidateAsync(int candidateId, CancellationToken ct = default);

    /// <summary>Adds the candidate to the library via <see cref="IMovieAddService.AddWithFallbackAsync"/> and marks it
    /// Added. When the library already tracks a movie the code matches (added since the scan), nothing is added, the
    /// candidate is marked Added as a scan would mark it, and the outcome's <c>Existing</c> names that movie.</summary>
    Task<MovieAddOutcome> AddCandidateAsync(int candidateId, CancellationToken ct = default);

    Task DismissCandidateAsync(int candidateId, CancellationToken ct = default);

    /// <summary>Whether the candidate still waits for a decision.</summary>
    Task<bool> IsUndecidedAsync(int candidateId, CancellationToken ct = default);
}

public sealed class MovieDiscoveryService(
    IEnumerable<IStudioDiscoverySource> sources,
    IDbContextFactory<AppDbContext> dbFactory,
    IMovieAddService movieAddService,
    TimeProvider timeProvider,
    ILogger<MovieDiscoveryService> logger) : IMovieDiscoveryService
{
    private readonly List<IStudioDiscoverySource> sources = sources.ToList();

    public async Task<IReadOnlyList<DiscoveredStudioSection>> GetCandidateSectionsAsync(CancellationToken ct = default)
    {
        // GroupBy below preserves the list's newest-first order within each group, so it doesn't need re-sorting.
        var views = await GetCandidatesAsync(ct);
        var logoBySource = sources.ToDictionary(s => s.SourceName, s => s.Logo, StringComparer.OrdinalIgnoreCase);

        // Sections are ordered by each studio's own freshest known release date (a studio with
        // only undated/upcoming candidates sorts last, same nulls-last convention as the
        // per-candidate sort in GetCandidatesAsync), so whichever studio just dropped something new floats to the top.
        return views
            .GroupBy(v => v.Candidate.SourceName)
            .Select(group =>
            {
                var groupCandidates = (IReadOnlyList<DiscoveredMovieCandidateView>)group.ToList();
                var freshest = groupCandidates
                    .Where(v => v.Candidate.ReleaseDate is not null)
                    .Select(v => v.Candidate.ReleaseDate!.Value)
                    .DefaultIfEmpty(DateTime.MinValue)
                    .Max();
                var section = new DiscoveredStudioSection(
                    group.Key,
                    groupCandidates[0].Candidate.Studio,
                    logoBySource.GetValueOrDefault(group.Key),
                    groupCandidates);
                return (Section: section, Freshest: freshest);
            })
            .OrderByDescending(x => x.Freshest)
            .Select(x => x.Section)
            .ToList();
    }

    public async Task<IReadOnlyList<DiscoveredMovieCandidateView>> GetCandidatesAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var candidates = await NewestFirst(AwaitingDecision(db)).ToListAsync(ct);
        return await ToViewsAsync(db, candidates, ct);
    }

    public async Task<DiscoveredCandidatePage> GetCandidatePageAsync(string? studio, int skip, int take, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var matching = AwaitingDecision(db);
        if (!string.IsNullOrWhiteSpace(studio))
        {
            var name = studio.Trim();
            matching = matching.Where(c => DbText.NoCase(c.Studio) == name || DbText.NoCase(c.SourceName) == name);
        }

        var total = await matching.CountAsync(ct);
        var candidates = await NewestFirst(matching).Skip(skip).Take(take).ToListAsync(ct);
        return new DiscoveredCandidatePage(await ToViewsAsync(db, candidates, ct), total);
    }

    public async Task<IReadOnlyList<string>> GetCandidateStudiosAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var names = await AwaitingDecision(db).Select(c => new { c.Studio, c.SourceName }).Distinct().ToListAsync(ct);
        return
        [
            .. names.SelectMany(n => new[] { n.Studio, n.SourceName })
                // The filter trims the studio it is given, so it can't find one stored with a space at either end.
                .Where(n => !string.IsNullOrWhiteSpace(n) && n == n.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.OrdinalIgnoreCase),
        ];
    }

    private static IQueryable<DiscoveredMovieCandidate> AwaitingDecision(AppDbContext db) =>
        db.DiscoveredMovieCandidates.AsNoTracking().Where(c => c.Status == DiscoveredMovieStatus.New);

    /// <summary>Most recent/soonest activity first: dated candidates newest-first, undated ones (a pre-order listing with
    /// no exact per-item date — see UpTimelyHtmlParser.ParseReserveListing) last since there's nothing to sort them by.
    /// One scan stamps the same FirstSeenAt on everything it finds, so the id breaks the remaining ties.</summary>
    private static IQueryable<DiscoveredMovieCandidate> NewestFirst(IQueryable<DiscoveredMovieCandidate> candidates) =>
        candidates
            .OrderBy(c => c.ReleaseDate == null)
            .ThenByDescending(c => c.ReleaseDate)
            .ThenByDescending(c => c.FirstSeenAt)
            .ThenBy(c => c.Id);

    private static async Task<IReadOnlyList<DiscoveredMovieCandidateView>> ToViewsAsync(
        AppDbContext db, List<DiscoveredMovieCandidate> candidates, CancellationToken ct)
    {
        // Every actor is read to match the names, so not when there are none.
        var lookups = candidates.Any(c => c.ActressNames.Count > 0) ? await ActorMatching.LoadActorLookupsAsync(db, ct) : [];
        var actors = new ActorMatching.ActorIndex(lookups);
        return candidates.Select(candidate => ToView(candidate, actors)).ToList();
    }

    public async Task<DiscoveredMovieCandidateView?> GetCandidateViewAsync(int candidateId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var candidate = await db.DiscoveredMovieCandidates.AsNoTracking().FirstOrDefaultAsync(c => c.Id == candidateId, ct);
        if (candidate is null)
        {
            return null;
        }
        var actors = new ActorMatching.ActorIndex(await ActorMatching.LoadActorLookupsAsync(db, ct));
        return ToView(candidate, actors);
    }

    private static DiscoveredMovieCandidateView ToView(DiscoveredMovieCandidate candidate, ActorMatching.ActorIndex actors) => new(
        candidate,
        candidate.ActressNames
            .Select(name =>
            {
                var match = actors.FindMatch(name);
                return new DiscoveredMovieActress(name, match?.Id, match?.DisplayName);
            })
            .ToList());

    public async Task<MovieDiscoveryScanResult> RunScanAsync(IProgress<TaskProgress>? progress = null, CancellationToken ct = default)
    {
        var found = new List<(IStudioDiscoverySource Source, DiscoveredMovieItem Item)>();

        HashSet<string> enabled;
        await using (var settingsDb = await dbFactory.CreateDbContextAsync(ct))
        {
            enabled = await DiscoverySettingsService.EnabledSourceNamesAsync(settingsDb, ct);
        }
        var enabledSources = sources.Where(s => enabled.Contains(s.SourceName)).ToList();

        for (var i = 0; i < enabledSources.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var source = enabledSources[i];
            progress?.Report(new TaskProgress(i, enabledSources.Count, $"Scanning {source.SourceName}"));

            try
            {
                var items = await source.ScanAsync(ct);
                found.AddRange(items.Select(item => (source, item)));
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Discovery source {Source} failed", source.SourceName);
            }
        }

        // Two sites, or one site's released and pre-order lists, can name the same code, and Code is unique. The first one
        // wins: within a site that's the released title, which has a date, over the pre-order.
        found = found.DistinctBy(f => f.Item.Code, StringComparer.OrdinalIgnoreCase).ToList();

        progress?.Report(new TaskProgress(enabledSources.Count, enabledSources.Count, "Saving results"));

        var now = timeProvider.GetUtcNow().UtcDateTime;
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        // The rule AddCandidateAsync goes by, so the scan doesn't offer a movie the library has under another form of the
        // code (SOD's site says 3DSVR-2035 where the library may say DSVR-2035).
        var library = new LibraryCodeIndex(
            await db.Movies.Select(m => new TrackedMovieRef(m.Id, m.Code, m.Status)).ToListAsync(ct));

        var existingCandidates = await db.DiscoveredMovieCandidates.ToDictionaryAsync(
            c => c.Code, c => c, StringComparer.OrdinalIgnoreCase, ct);

        var newCount = 0;
        var alreadyTrackedCount = 0;

        foreach (var (source, item) in found)
        {
            if (library.Match(item.Code).Tracked is not null)
            {
                alreadyTrackedCount++;
                if (existingCandidates.TryGetValue(item.Code, out var trackedCandidate)
                    && trackedCandidate.Status != DiscoveredMovieStatus.Added)
                {
                    trackedCandidate.Status = DiscoveredMovieStatus.Added;
                    trackedCandidate.LastSeenAt = now;
                }
                continue;
            }

            if (existingCandidates.TryGetValue(item.Code, out var candidate))
            {
                candidate.Title = item.Title;
                candidate.Studio = item.Studio;
                candidate.SourceName = source.SourceName;
                candidate.CoverImageUrl = item.CoverImageUrl;
                candidate.GalleryImageUrls = item.GalleryImageUrls.ToList();
                candidate.ActressNames = item.ActressNames.ToList();
                candidate.ReleaseDate = item.ReleaseDate;
                candidate.IsUpcoming = item.IsUpcoming;
                candidate.LastSeenAt = now;
                // Status is intentionally left alone: a Dismissed or Added candidate shouldn't
                // reappear as New just because a later scan saw the same code again.
            }
            else
            {
                db.DiscoveredMovieCandidates.Add(new DiscoveredMovieCandidate
                {
                    Code = item.Code,
                    Title = item.Title,
                    Studio = item.Studio,
                    SourceName = source.SourceName,
                    CoverImageUrl = item.CoverImageUrl,
                    GalleryImageUrls = item.GalleryImageUrls.ToList(),
                    ActressNames = item.ActressNames.ToList(),
                    ReleaseDate = item.ReleaseDate,
                    IsUpcoming = item.IsUpcoming,
                    FirstSeenAt = now,
                    LastSeenAt = now,
                    Status = DiscoveredMovieStatus.New,
                });
                newCount++;
            }
        }

        await db.SaveChangesAsync(ct);

        return new MovieDiscoveryScanResult(found.Count, newCount, alreadyTrackedCount);
    }

    public async Task<DiscoveredMovieCandidate?> GetCandidateAsync(int candidateId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.DiscoveredMovieCandidates.AsNoTracking().FirstOrDefaultAsync(c => c.Id == candidateId, ct);
    }

    public async Task<MovieAddOutcome> AddCandidateAsync(int candidateId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var candidate = await db.DiscoveredMovieCandidates.FirstOrDefaultAsync(c => c.Id == candidateId, ct)
            ?? throw new InvalidOperationException($"Discovered movie candidate {candidateId} not found.");

        // javinizer-go/r18.dev only index a release once it's actually out, so an upcoming/
        // pre-order title normally comes back with no metadata at all — fall back to what the
        // studio's own site (and so this candidate) already told us, rather than leaving the
        // newly-added Movie blank until a real provider catches up. A movie the library already
        // had keeps its own metadata.
        var outcome = await movieAddService.AddWithFallbackAsync(candidate.Code, (movie, token) => MovieConcurrency.RetryAsync(async () =>
        {
            await using var movieDb = await dbFactory.CreateDbContextAsync(token);
            if (await movieDb.Movies.FindAsync([movie.Id], token) is not { } tracked) return;
            DiscoveredCandidateMetadataMapper.Apply(tracked, candidate, timeProvider.GetUtcNow().UtcDateTime);
            await MovieActorAssociation.SynchronizeAsync(movieDb, tracked, token);
            await movieDb.SaveChangesAsync(token);
        }), ct);

        candidate.Status = DiscoveredMovieStatus.Added;
        candidate.LastSeenAt = timeProvider.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);

        return outcome;
    }

    public async Task<bool> IsUndecidedAsync(int candidateId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.DiscoveredMovieCandidates.AnyAsync(c => c.Id == candidateId && c.Status == DiscoveredMovieStatus.New, ct);
    }

    public async Task DismissCandidateAsync(int candidateId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var candidate = await db.DiscoveredMovieCandidates.FirstOrDefaultAsync(c => c.Id == candidateId, ct)
            ?? throw new InvalidOperationException($"Discovered movie candidate {candidateId} not found.");

        candidate.Status = DiscoveredMovieStatus.Dismissed;
        await db.SaveChangesAsync(ct);
    }
}

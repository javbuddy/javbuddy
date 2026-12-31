using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Common;
using Javbuddy.Services.Playback;
using Javbuddy.Services.Scenes;
using Javbuddy.Services.Statistics.Wrapped;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Statistics;

// Javbuddy Wrapped, the recap of a year. The whole history up to its end is read once, and everything that needs only that is
// worked out in memory by the Wrapped* helpers; the database can't tell the server's days and hours.
public sealed partial class LibraryStatisticsService
{
    private const int WrappedCoverCount = 24;

    public async Task<IReadOnlyList<int>> GetWrappedYearsAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await WrappedYearsAsync(db, ct);
    }

    private async Task<IReadOnlyList<int>> WrappedYearsAsync(AppDbContext db, CancellationToken ct)
    {
        var years = new List<int>();
        if (await db.MoviePlaybacks.MinAsync(p => (DateTime?)p.StartedAt, ct) is not { } since) return years;
        for (var year = LocalNow.Year; year >= Local(since).Year; year--)
        {
            var (from, to) = YearRange(year);
            if (await db.MoviePlaybacks.AnyAsync(p => p.StartedAt >= from && p.StartedAt < to, ct)) years.Add(year);
        }
        return years;
    }

    public async Task<WrappedYear?> GetWrappedAsync(int year, CancellationToken ct = default)
    {
        // Also keeps the address from making years that no calendar has.
        if (!(await GetWrappedYearsAsync(ct)).Contains(year)) return null;
        return await GetAsync(cache.Wrapped(year), (db, token) => ComputeWrappedAsync(db, year, token), ct);
    }

    private (DateTime From, DateTime To) YearRange(int year) => (Utc(new DateTime(year, 1, 1)), Utc(new DateTime(year + 1, 1, 1)));

    private async Task<WrappedYear?> ComputeWrappedAsync(AppDbContext db, int year, CancellationToken ct)
    {
        var (from, to) = YearRange(year);
        var today = LocalNow.Date;
        var running = year == today.Year;
        var all = await LoadWrappedPlaybacksAsync(db, to, ct);
        var start = new DateTime(year, 1, 1);
        var playbacks = all.Where(p => p.StartedAt >= start).ToList();
        // The history was cleared just now.
        if (playbacks.Count == 0) return null;
        var input = new WrappedInput(
            year, running ? today.AddDays(1) : start.AddYears(1), playbacks, [.. all.Where(p => p.StartedAt < start)],
            await LoadWrappedActorsAsync(db, all, ct),
            await LoadWrappedTagsAsync(db, all, ct))
        {
            IsRunning = running,
            Birthdays = await LoadWrappedBirthdaysAsync(db, playbacks, ct),
        };
        var sessions = WrappedRhythm.Sessions(playbacks);

        return new WrappedYear(
            year,
            running ? today : null,
            input.Earlier.Count == 0 ? input.Since : null,
            WrappedFavorites.Covers(input, WrappedCoverCount),
            WrappedRhythm.Time(input, sessions),
            WrappedRhythm.Calendar(input),
            WrappedRhythm.Clock(input),
            WrappedFavorites.Months(input),
            WrappedFavorites.Movies(input),
            WrappedFavorites.Actors(input),
            WrappedFavorites.Birthdays(input),
            await WrappedClipsAsync(db, input, from, to, ct),
            WrappedFavorites.Taste(input),
            await WrappedDiscoveriesAsync(db, input, ct),
            await WrappedLibraryAsync(db, input, from, to, ct),
            WrappedRhythm.Records(input, sessions),
            ViewerTypes.Of(input, sessions));
    }

    /// <summary>Everything watched before <paramref name="to"/>, oldest first, with the actors it counts for as in
    /// <see cref="Credits"/>, and the tags by the same rule.</summary>
    private async Task<List<WrappedPlayback>> LoadWrappedPlaybacksAsync(AppDbContext db, DateTime to, CancellationToken ct)
    {
        var playbacks = db.MoviePlaybacks.AsNoTracking().Where(p => p.StartedAt < to);
        var plays = await playbacks.Where(PlaybackRules.IsPlay).Select(p => p.Id).ToHashSetAsync(ct);
        var clipPlays = await playbacks.Where(PlaybackRules.IsClipPlay).Select(p => p.Id).ToHashSetAsync(ct);
        var rows = await playbacks
            .OrderBy(p => p.StartedAt).ThenBy(p => p.Id)
            .Select(p => new
            {
                p.Id,
                p.MovieId,
                Code = p.MovieCode,
                p.Kind,
                p.SceneId,
                p.HighlightId,
                p.ClipDetailsKept,
                p.StartedAt,
                p.SecondsPlayed,
                p.MovieSeconds,
                p.MovieStudio,
                p.MovieSeries,
                p.MovieDirector,
                p.MovieReleaseYear,
                p.MovieIsVr,
            })
            .ToListAsync(ct);
        // On their own: a movie's row is large, and joined it would be read again for each of its playbacks.
        var movies = await db.Movies.AsNoTracking().Where(m => playbacks.Any(p => p.MovieId == m.Id))
            .Select(m => new { m.Id, m.MetaStudio, m.MetaSeries, m.MetaDirector, m.MetaReleaseDate, m.VrType })
            .ToDictionaryAsync(m => m.Id, ct);
        // The leader of grouped apexes, which play as one clip.
        var apexes = new Dictionary<int, int>();
        foreach (var link in await db.MoviePlaybackApexes.AsNoTracking().OrderBy(a => a.Apex.GroupLeaderId != null).ThenBy(a => a.ApexId)
            .Select(a => new { a.PlaybackId, a.ApexId }).ToListAsync(ct))
        {
            apexes.TryAdd(link.PlaybackId, link.ApexId);
        }

        var movieActors = await SetsAsync(db.MovieActors.Where(a => playbacks.Any(p => p.MovieId == a.MovieId)).Select(a => new WrappedLink { OwnerId = a.MovieId, OtherId = a.ActorId }));
        var sceneActors = await SetsAsync(db.SceneEffectiveActors.Where(a => playbacks.Any(p => p.SceneId == a.SceneId)).Select(a => new WrappedLink { OwnerId = a.SceneId, OtherId = a.ActorId }));
        var highlightActors = await SetsAsync(db.HighlightEffectiveActors.Where(a => playbacks.Any(p => p.HighlightId == a.HighlightId)).Select(a => new WrappedLink { OwnerId = a.HighlightId, OtherId = a.ActorId }));
        // By playback: a group of apexes is one, and so is what was saved of a deleted movie or clip.
        var ownActors = await SetsAsync(
            (from link in db.MoviePlaybackApexes
             join a in db.ApexEffectiveActors on link.ApexId equals a.ApexId
             select new WrappedLink { OwnerId = link.PlaybackId, OtherId = a.ActorId })
            .Concat(db.MoviePlaybackActors.Select(a => new WrappedLink { OwnerId = a.PlaybackId, OtherId = a.ActorId })));

        var movieTags = await SetsAsync(db.MovieTags.Where(t => playbacks.Any(p => p.MovieId == t.MovieId)).Select(t => new WrappedLink { OwnerId = t.MovieId, OtherId = t.TagId }));
        var sceneTags = await SetsAsync(ClipRollupQueries.SceneTags(db).Where(t => playbacks.Any(p => p.SceneId == t.OwnerId)).Select(t => new WrappedLink { OwnerId = t.OwnerId, OtherId = t.TagId }));
        var highlightTags = await SetsAsync(ClipRollupQueries.HighlightTags(db).Where(t => playbacks.Any(p => p.HighlightId == t.OwnerId)).Select(t => new WrappedLink { OwnerId = t.OwnerId, OtherId = t.TagId }));
        var ownTags = await SetsAsync(
            (from link in db.MoviePlaybackApexes
             join t in ClipRollupQueries.ApexTags(db) on link.ApexId equals t.OwnerId
             select new WrappedLink { OwnerId = link.PlaybackId, OtherId = t.TagId })
            .Concat(db.MoviePlaybackTags.Select(t => new WrappedLink { OwnerId = t.PlaybackId, OtherId = t.TagId })));

        return [.. rows.Select(r =>
        {
            var (startedAt, endedUtc) = (Local(r.StartedAt), r.StartedAt.AddSeconds(r.SecondsPlayed));
            var clipId = r.SceneId ?? r.HighlightId ?? (apexes.TryGetValue(r.Id, out var apexId) ? apexId : null);
            var movie = r.MovieId is { } known ? movies.GetValueOrDefault(known) : null;
            // A clip deleted before its actors were saved counts for the whole movie.
            var whole = r.Kind == PlaybackKind.Movie || (clipId is null && !r.ClipDetailsKept);
            return new WrappedPlayback(
                r.Id, r.MovieId, r.Code, r.Kind, clipId is { } id ? new ClipReference(r.Kind, id) : null, startedAt, r.SecondsPlayed, r.MovieSeconds,
                plays.Contains(r.Id), clipPlays.Contains(r.Id),
                // What was saved with the playbacks of a deleted movie also stands in for one added again without metadata.
                movie?.MetaStudio ?? r.MovieStudio, movie?.MetaSeries ?? r.MovieSeries, movie?.MetaDirector ?? r.MovieDirector,
                movie?.MetaReleaseDate?.Year ?? r.MovieReleaseYear,
                r.MovieId is null ? r.MovieIsVr : !string.IsNullOrEmpty(movie?.VrType) || (r.MovieIsVr ?? false),
                Union(movieActors, sceneActors, highlightActors, ownActors),
                Union(movieTags, sceneTags, highlightTags, ownTags))
            {
                Offset = (startedAt - r.StartedAt, Local(endedUtc) - endedUtc),
            };

            IReadOnlySet<int> Union(Dictionary<int, HashSet<int>> movies, Dictionary<int, HashSet<int>> scenes, Dictionary<int, HashSet<int>> highlights, Dictionary<int, HashSet<int>> own)
            {
                if (whole && r.MovieId is { } movieId) return movies.GetValueOrDefault(movieId) ?? [];
                var ofClip = r.SceneId is { } sceneId ? scenes.GetValueOrDefault(sceneId) : r.HighlightId is { } highlightId ? highlights.GetValueOrDefault(highlightId) : null;
                var ofPlayback = own.GetValueOrDefault(r.Id);
                return ofClip is null ? ofPlayback ?? [] : ofPlayback is null ? ofClip : [.. ofClip, .. ofPlayback];
            }
        })];

        async Task<Dictionary<int, HashSet<int>>> SetsAsync(IQueryable<WrappedLink> links)
        {
            var sets = new Dictionary<int, HashSet<int>>();
            foreach (var link in await links.AsNoTracking().ToListAsync(ct))
            {
                if (!sets.TryGetValue(link.OwnerId, out var set)) sets[link.OwnerId] = set = [];
                set.Add(link.OtherId);
            }
            return sets;
        }
    }

    private static async Task<IReadOnlyDictionary<int, ActorStat>> LoadWrappedActorsAsync(AppDbContext db, List<WrappedPlayback> playbacks, CancellationToken ct)
    {
        var watched = playbacks.SelectMany(p => p.Actors).ToHashSet();
        var unidentified = await db.Actors.Where(a => a.PlaceholderMovieId != null).Select(a => a.Id).ToListAsync(ct);
        watched.ExceptWith(unidentified);
        var named = await NameActorsAsync(db, [[.. watched.Select(id => new ActorValue(id, 0))]], ct);
        return named[0].ToDictionary(a => a.Id);
    }

    private static async Task<IReadOnlyDictionary<int, DateTime>> LoadWrappedBirthdaysAsync(AppDbContext db, List<WrappedPlayback> playbacks, CancellationToken ct)
    {
        var watched = playbacks.SelectMany(p => p.Actors).Distinct().ToList();
        return await db.Actors.AsNoTracking().Where(a => watched.Contains(a.Id) && a.BirthDate != null).ToDictionaryAsync(a => a.Id, a => a.BirthDate!.Value, ct);
    }

    private static async Task<IReadOnlyDictionary<int, string>> LoadWrappedTagsAsync(AppDbContext db, List<WrappedPlayback> playbacks, CancellationToken ct)
    {
        var watched = playbacks.SelectMany(p => p.Tags).Distinct().ToList();
        return await db.Tags.AsNoTracking().Where(t => watched.Contains(t.Id) && !t.IsActorTag).ToDictionaryAsync(t => t.Id, t => t.Name, ct);
    }

    private async Task<WrappedClips?> WrappedClipsAsync(AppDbContext db, WrappedInput input, DateTime from, DateTime to, CancellationToken ct)
    {
        if (input.Playbacks.Count(p => p.IsClipPlay) < WrappedLimits.ClipPlays) return null;

        PlaybackKind[] kinds = [PlaybackKind.Scene, PlaybackKind.Highlight, PlaybackKind.Apex];
        var top = kinds.Select(kind => (Kind: kind, Clips: WrappedFavorites.TopClips(input, kind))).ToList();
        var names = await NameClipsAsync([.. top.SelectMany(t => t.Clips).Select(c => KeyOf(c.Playback))], ct);
        var movieIds = top.SelectMany(t => t.Clips).Select(c => c.Playback.MovieId!.Value).Distinct().ToList();
        var movies = await db.Movies.Where(m => movieIds.Contains(m.Id))
            .Select(m => new { m.Id, HasLocalVideo = m.LocalFileSizeBytes != null, m.JellyfinItemId, m.JellyfinServerId, m.MediaDurationSeconds })
            .ToDictionaryAsync(m => m.Id, ct);

        var scenes = await db.Scenes.CountAsync(s => s.CreatedAt >= from && s.CreatedAt < to, ct);
        var highlights = await db.MovieHighlights.CountAsync(h => h.CreatedAt >= from && h.CreatedAt < to, ct);
        var apexes = await db.MovieApexes.CountAsync(a => a.CreatedAt >= from && a.CreatedAt < to, ct);
        var marked = scenes + highlights + apexes;
        var parts = top.Select(t => new WrappedClipPart(
                t.Kind, input.Playbacks.Count(p => p.IsClipPlay && p.Kind == t.Kind), [.. t.Clips.Select(c => Named(c.Playback, c.Plays)).OfType<WrappedClip>()]))
            .Where(p => p.Top.Count > 0);
        return new WrappedClips([.. parts], WrappedInput.Best(
        [
            new WrappedExtra(WrappedText.Count(marked, "clip"), "marked this year", marked / 10.0),
            .. WrappedFavorites.ClipExtras(input),
        ]));

        static ClipKey KeyOf(WrappedPlayback playback) => new(playback.Clip!.Kind, playback.Clip.Id, playback.MovieId!.Value);

        // One deleted since it was read has no name any more.
        WrappedClip? Named(WrappedPlayback playback, int plays) =>
            names.GetValueOrDefault(KeyOf(playback)) is { } name && movies.GetValueOrDefault(playback.MovieId!.Value) is { } movie
                ? new WrappedClip(
                    playback.Clip!.Kind, playback.Clip.Id, movie.Id, playback.Code, name.Title, name.StartSeconds, name.EndSeconds, name.ThumbVersion, name.PreviewVersion, plays,
                    movie.HasLocalVideo, movie.JellyfinItemId, movie.JellyfinServerId, movie.MediaDurationSeconds)
                : null;
    }

    private async Task<WrappedDiscoveries?> WrappedDiscoveriesAsync(AppDbContext db, WrappedInput input, CancellationToken ct)
    {
        if (WrappedFavorites.NewActors(input) is not { } added) return null;

        // The movies played for the first time ever.
        var first = input.Earlier.Concat(input.Playbacks)
            .Where(p => p.IsPlay)
            .DistinctBy(p => p.Code, StringComparer.OrdinalIgnoreCase)
            .Where(p => p.MovieId is not null && p.StartedAt >= input.Start)
            .ToList();
        var ids = first.Select(p => p.MovieId!.Value).ToList();
        var arrived = await db.Movies.Where(m => ids.Contains(m.Id) && m.FileAddedAt != null).ToDictionaryAsync(m => m.Id, m => m.FileAddedAt!.Value, ct);
        var grabbed = await Grabs(db).Where(d => ids.Contains(d.MovieId))
            .GroupBy(d => d.MovieId)
            .Select(g => new { MovieId = g.Key, At = g.Min(d => d.GrabbedAt) })
            .ToDictionaryAsync(d => d.MovieId, d => d.At, ct);

        // One added before the history began may have been watched before it, too.
        var waited = first
            .Where(p => arrived.ContainsKey(p.MovieId!.Value))
            .Select(p => (Play: p, Added: Local(arrived[p.MovieId!.Value])))
            .Where(p => p.Added >= input.Since && p.Play.StartedAt - p.Added >= TimeSpan.FromDays(180))
            .OrderByDescending(p => p.Play.StartedAt - p.Added)
            .FirstOrDefault();
        var fastest = first
            // A movie that was there before was only grabbed once more.
            .Where(p => grabbed.TryGetValue(p.MovieId!.Value, out var at) && !(arrived.TryGetValue(p.MovieId.Value, out var added) && added < at))
            .Select(p => (Play: p, After: p.StartedUtc - grabbed[p.MovieId!.Value]))
            .Where(p => p.After > TimeSpan.Zero && p.After < TimeSpan.FromDays(1))
            .OrderBy(p => p.After)
            .FirstOrDefault();

        WrappedStory?[] stories =
        [
            WrappedFavorites.Returned(input),
            waited.Play is null ? null : Story(waited.Play, "Worth the wait?", $"{waited.Play.Code} spent {WrappedText.Span(waited.Play.StartedAt - waited.Added)} on the shelf"),
            fastest.Play is null ? null : Story(fastest.Play, "Hot off the press", $"{fastest.Play.Code}, played {WrappedText.Duration(fastest.After.TotalSeconds)} after the grab"),
        ];
        return new WrappedDiscoveries(added.Count, added.Top, [.. stories.OfType<WrappedStory>()]);

        static WrappedStory Story(WrappedPlayback play, string title, string text) => new(new WrappedMovie(play.Code, false), title, text);
    }

    private async Task<WrappedLibrary?> WrappedLibraryAsync(AppDbContext db, WrappedInput input, DateTime from, DateTime to, CancellationToken ct)
    {
        var local = db.Movies.AsNoTracking().Where(m => m.LocalFileSizeBytes != null);
        var added = await local.Where(m => m.FileAddedAt >= from && m.FileAddedAt < to)
            .OrderBy(m => m.FileAddedAt).ThenBy(m => m.Id)
            .Select(m => new { m.Id, m.Code, FileAddedAt = m.FileAddedAt!.Value, m.MetaStudio, IsNewFavorite = m.IsFavorite && m.FavoritedAt >= from && m.FavoritedAt < to })
            .ToListAsync(ct);
        if (added.Count < WrappedLimits.MoviesAdded) return null;

        // Until now, not only in the year: what was watched since then isn't unwatched any more.
        var plays = db.MoviePlaybacks.Where(PlaybackRules.IsPlay);
        var later = await plays
            .Where(p => p.StartedAt >= to && local.Any(m => m.Id == p.MovieId && m.FileAddedAt >= from && m.FileAddedAt < to))
            .GroupBy(p => p.MovieId!.Value)
            .Select(g => new { MovieId = g.Key, At = g.Min(p => p.StartedAt) })
            .ToListAsync(ct);
        var firstPlays = input.Earlier.Concat(input.Playbacks).Where(p => p.IsPlay && p.MovieId is not null).GroupBy(p => p.MovieId!.Value).ToDictionary(g => g.Key, g => g.First().StartedAt);
        foreach (var play in later) firstPlays.TryAdd(play.MovieId, Local(play.At));
        var waits = added.Where(m => firstPlays.ContainsKey(m.Id)).Select(m => (firstPlays[m.Id] - Local(m.FileAddedAt)).TotalDays).Where(days => days >= 0).Order().ToList();
        var typical = waits.Count < 5 ? 0 : Math.Max(1, waits[waits.Count / 2]);

        var favorites = local.Where(m => m.IsFavorite && m.FavoritedAt >= from && m.FavoritedAt < to);
        var unplayed = await favorites.CountAsync(m => !plays.Any(p => p.MovieId == m.Id), ct);
        var downloaded = await db.TorrentDownloads.Where(d => d.CompletedAt >= from && d.CompletedAt < to).SumAsync(d => d.Size ?? 0, ct);
        // Of a movie deleted since then nobody knows when it was added, so not how many there were either.
        // The second list has those whose files stayed, but can be cleared.
        var growthIsKnown = !await db.MovieFileDeletions.AnyAsync(d => d.DeletedAt >= from, ct)
            && !await db.DeletedMovies.AnyAsync(d => d.DeletedAt >= from && d.PreviousStatus == MovieStatus.Got, ct);
        var before = await local.CountAsync(m => m.FileAddedAt == null || m.FileAddedAt < from, ct);
        var after = await local.CountAsync(m => m.FileAddedAt == null || m.FileAddedAt < to, ct);
        var busiest = added.GroupBy(m => Local(m.FileAddedAt).Date).Select(g => (Day: g.Key, Count: g.Count())).MaxBy(d => d.Count);
        var studio = added.Where(m => !string.IsNullOrWhiteSpace(m.MetaStudio)).GroupBy(m => m.MetaStudio!)
            .Select(g => (Name: g.Key, Count: g.Count())).OrderByDescending(s => s.Count).ThenBy(s => s.Name, StringComparer.Ordinal).FirstOrDefault();

        var waiting = added.Where(m => !firstPlays.ContainsKey(m.Id)).Select(m => m.Id).ToHashSet();
        var favoriteMovies = await db.Movies.CountAsync(m => m.IsFavorite && m.FavoritedAt >= from && m.FavoritedAt < to, ct);
        var favoriteActors = await db.Actors.CountAsync(a => a.IsFavorite && a.FavoritedAt >= from && a.FavoritedAt < to, ct);
        var freed = await FreedInYearAsync(db, input.Start, ct);
        WrappedFact?[] facts =
        [
            !input.CoversYear || waiting.Count == 0 ? null : new WrappedFact($"{waiting.Count:N0}", "not watched yet", Added: waiting),
            favoriteMovies == 0 ? null : new WrappedFact(
                $"{favoriteMovies:N0}", favoriteMovies == 1 ? "new favorite movie" : "new favorite movies",
                // They may all be older ones.
                Added: added.Where(m => m.IsNewFavorite).Select(m => m.Id).ToHashSet() is { Count: > 0 } favorite ? favorite : null),
            favoriteActors == 0 ? null : new WrappedFact($"{favoriteActors:N0}", favoriteActors == 1 ? "new favorite actor" : "new favorite actors"),
            freed == 0 ? null : new WrappedFact(ByteSizeFormatter.Format(freed), "freed by deleting and trimming"),
        ];

        return new WrappedLibrary(
            [.. added.Select(m => new WrappedAdded(m.Id, m.Code, Local(m.FileAddedAt), firstPlays.TryGetValue(m.Id, out var first) ? first : null))],
            growthIsKnown && before >= 50 && after - before >= before * 0.1 ? (before, after) : null,
            [.. facts.OfType<WrappedFact>()],
            WrappedInput.Best(
                !input.CoversYear || typical == 0 ? null : new WrappedExtra(WrappedText.Span(TimeSpan.FromDays(typical)), "typically from added to first play", 30 / typical),
                !input.CoversYear ? null : new WrappedExtra(WrappedText.Count(unplayed, "favorite"), "marked this year, not played yet", unplayed),
                new WrappedExtra(ByteSizeFormatter.Format(downloaded), "downloaded", downloaded / (250.0 * 1024 * 1024 * 1024)),
                new WrappedExtra(
                    WrappedText.Count(busiest.Count, "movie"), $"arrived on {WrappedText.Day(busiest.Day)}", busiest.Count / 5.0,
                    Added: added.Where(m => Local(m.FileAddedAt).Date == busiest.Day).Select(m => m.Id).ToHashSet()),
                studio.Name is null ? null : new WrappedExtra(
                    WrappedText.Count(studio.Count, "movie"), $"added from {studio.Name}", studio.Count / 5.0,
                    Added: added.Where(m => m.MetaStudio == studio.Name).Select(m => m.Id).ToHashSet())),
            input.CoversYear);
    }

    private async Task<long> FreedInYearAsync(AppDbContext db, DateTime january, CancellationToken ct)
    {
        var deletions = await ComputeDeletionsAsync(db, january, ct);
        var removals = await ComputeSceneRemovalsAsync(db, january, ct);
        return deletions.PerMonth.Sum(m => m.Bytes) + removals.PerMonth.Sum(m => m.Bytes);
    }

    // Properties instead of constructor parameters, which EF Core can't filter by.
    private sealed record WrappedLink
    {
        public int OwnerId { get; init; }
        public int OtherId { get; init; }
    }
}

using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Images;
using Javbuddy.Services.Movies;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Actors;

public interface IActorDetailQueryService
{
    /// <summary>The movies the actor is linked to, newest first, slimmed to what the filmography's cards, in-memory
    /// filters and sorts read (see <see cref="ActorDetailQueryService.GetMoviesAsync"/>).</summary>
    Task<List<Movie>> GetMoviesAsync(int actorId, CancellationToken ct = default);

    Task<int> GetPhotoCountAsync(int actorId, CancellationToken ct = default);

    /// <summary>Codes with an active or finished torrent, for the poster grid's Downloading status.</summary>
    Task<HashSet<string>> GetDownloadingCodesAsync(CancellationToken ct = default);
}

/// <summary>Actor Detail's reads, kept out of the page so it doesn't open a DbContext itself.</summary>
public class ActorDetailQueryService(IDbContextFactory<AppDbContext> dbFactory) : IActorDetailQueryService
{
    // Shared, never-modified stand-ins for a movie's clips: the filters and sorts only count them (and scenes' favorite
    // flag), so a movie holds references to these rather than a full row per clip.
    private static readonly Scene FavoriteSceneStub = new() { IsFavorite = true };
    private static readonly Scene SceneStub = new();
    private static readonly MovieHighlight HighlightStub = new();
    private static readonly MovieApex ApexStub = new();

    /// <summary>Kept for the page's lifetime so its filters can run in memory, so only what the poster cards (the
    /// Movies grid's columns), the filters and the sorts read is loaded: no description or other long text, each tag
    /// with only its name and parent's name (one shared instance per tag), each cast member with only the flags the
    /// filters read (one shared instance per actor), and each clip as a shared stand-in that only counts.</summary>
    public async Task<List<Movie>> GetMoviesAsync(int actorId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var rows = await db.Movies
            .AsNoTracking()
            .Where(m => m.MovieActors.Any(link => link.ActorId == actorId))
            .OrderByDescending(m => m.CreatedAt)
            .Select(m => new
            {
                Movie = new Movie
                {
                    Id = m.Id,
                    Code = m.Code,
                    Status = m.Status,
                    CreatedAt = m.CreatedAt,
                    FileAddedAt = m.FileAddedAt,
                    MetaSourceName = m.MetaSourceName,
                    MetaTitle = m.MetaTitle,
                    Title = m.Title,
                    MetaStudio = m.MetaStudio,
                    MetaReleaseDate = m.MetaReleaseDate,
                    MetaRuntimeMinutes = m.MetaRuntimeMinutes,
                    MetaActresses = m.MetaActresses,
                    MetaFetchedAt = m.MetaFetchedAt,
                    MetaCoverUrl = m.MetaCoverUrl,
                    ContentType = m.ContentType,
                    LocalRootPath = m.LocalRootPath,
                    LocalFileSizeBytes = m.LocalFileSizeBytes,
                    FileCount = m.FileCount,
                    VrType = m.VrType,
                    MediaWidth = m.MediaWidth,
                    MediaHeight = m.MediaHeight,
                    MediaScanType = m.MediaScanType,
                    MediaVideoCodec = m.MediaVideoCodec,
                    MediaVideoBitRateKbps = m.MediaVideoBitRateKbps,
                    MediaOverallBitRateKbps = m.MediaOverallBitRateKbps,
                    MediaSubtitleCount = m.MediaSubtitleCount,
                    MediaHasSubtitleFile = m.MediaHasSubtitleFile,
                    MediaHasTrailerFile = m.MediaHasTrailerFile,
                    HasBrokenBFrames = m.HasBrokenBFrames,
                    HasUnmatchedActors = m.HasUnmatchedActors,
                    UnmatchedActorNames = m.UnmatchedActorNames,
                    NfoDriftKind = m.NfoDriftKind,
                    IsFavorite = m.IsFavorite,
                    FavoritedAt = m.FavoritedAt,
                },
                TagIds = m.MovieTags.Select(mt => mt.TagId).ToList(),
                Scenes = m.Scenes.Select(sc => sc.IsFavorite).ToList(),
                Highlights = m.Highlights.Count(),
                Apexes = m.Apexes.Count(),
                ActorIds = m.MovieActors.Select(ma => ma.ActorId).ToList(),
            })
            .ToListAsync(ct);

        var tagIds = rows.SelectMany(r => r.TagIds).Distinct().ToList();
        var tags = (await db.Tags.AsNoTracking()
                .Where(t => tagIds.Contains(t.Id))
                .Select(t => new { t.Id, t.Name, ParentName = t.ParentTag != null ? t.ParentTag.Name : null })
                .ToListAsync(ct))
            .ToDictionary(t => t.Id, t => new Tag { Id = t.Id, Name = t.Name, ParentTag = t.ParentName is null ? null : new Tag { Name = t.ParentName } });
        var actorIds = rows.SelectMany(r => r.ActorIds).Distinct().ToList();
        var actors = await db.Actors.AsNoTracking()
            .Where(a => actorIds.Contains(a.Id))
            .Select(a => new Actor
            {
                Id = a.Id,
                FirstName = a.FirstName,
                LastName = a.LastName,
                IsFavorite = a.IsFavorite,
                FavoritedAt = a.FavoritedAt,
                IsRetired = a.IsRetired,
                IsTransgender = a.IsTransgender,
                PlaceholderMovieId = a.PlaceholderMovieId,
            })
            .ToDictionaryAsync(a => a.Id, ct);

        var movies = new List<Movie>(rows.Count);
        foreach (var row in rows)
        {
            var movie = row.Movie;
            foreach (var tagId in row.TagIds)
            {
                if (tags.TryGetValue(tagId, out var tag)) movie.MovieTags.Add(new MovieTag { MovieId = movie.Id, TagId = tagId, Tag = tag });
            }
            foreach (var favorite in row.Scenes) movie.Scenes.Add(favorite ? FavoriteSceneStub : SceneStub);
            for (var i = 0; i < row.Highlights; i++) movie.Highlights.Add(HighlightStub);
            for (var i = 0; i < row.Apexes; i++) movie.Apexes.Add(ApexStub);
            foreach (var castId in row.ActorIds)
            {
                if (actors.TryGetValue(castId, out var actor)) movie.MovieActors.Add(new MovieActor { MovieId = movie.Id, ActorId = castId, Actor = actor });
            }
            movies.Add(movie);
        }

        // Same poster versions as the Movies grid, so a cropped cover isn't the browser's cached old one.
        await PosterVersion.ApplyAsync(db, movies, ct);
        return movies;
    }

    public async Task<int> GetPhotoCountAsync(int actorId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.ActorPhotos.CountAsync(photo => photo.ActorId == actorId, ct);
    }

    public async Task<HashSet<string>> GetDownloadingCodesAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await MovieGridQueryService.QueryDownloadingCodesAsync(db, ct);
    }
}

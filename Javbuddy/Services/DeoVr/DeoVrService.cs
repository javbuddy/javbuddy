using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Scenes;
using Javbuddy.Services.Trickplay;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.DeoVr;

/// <summary>Builds DeoVR's JSON documents: the /deovr list (one list per group, in
/// order) and one movie's document, with its versions as encodings and the
/// movie's scenes as chapters and its trickplay as the timeline preview.</summary>
public interface IDeoVrService
{
    /// <param name="baseUrl">The address the request came in on, without a trailing slash.</param>
    Task<DeoVrScenesResponse> GetScenesAsync(string baseUrl, CancellationToken ct = default);

    /// <summary>Null when the movie doesn't exist or has no local video file.</summary>
    Task<DeoVrVideoResponse?> GetVideoAsync(int movieId, string baseUrl, CancellationToken ct = default);
}

public sealed class DeoVrService(
    IDbContextFactory<AppDbContext> dbFactory,
    IDeoVrGroupService groupService,
    IMovieGridQueryService gridQuery,
    ITrickplayStore trickplayStore,
    IMovieSubtitleService subtitleService) : IDeoVrService
{
    public async Task<DeoVrScenesResponse> GetScenesAsync(string baseUrl, CancellationToken ct = default)
    {
        // With every group deleted this is an empty list; DeoVR then shows nothing to browse.
        var scenes = new List<DeoVrScene>();
        foreach (var group in await groupService.ListAsync(ct))
        {
            // A new seed per request, so a Random group reshuffles each time DeoVR reloads the list.
            var sort = group.Sort with { RandomSeed = Random.Shared.Next(1, int.MaxValue) };
            scenes.Add(new DeoVrScene(group.Name, ToListItems(await gridQuery.GetWithFilesAsync(group.Filter, sort, ct), baseUrl)));
        }
        return new DeoVrScenesResponse(scenes);
    }

    public async Task<DeoVrVideoResponse?> GetVideoAsync(int movieId, string baseUrl, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var movie = await db.Movies.AsNoTracking()
            .Include(m => m.MovieFiles)
            .Include(m => m.MovieActors).ThenInclude(a => a.Actor)
            .Include(m => m.MovieTags).ThenInclude(t => t.Tag)
            .FirstOrDefaultAsync(m => m.Id == movieId, ct);
        if (movie is null || movie.MovieFiles.Count == 0) return null;

        var scenes = await db.Scenes.AsNoTracking().Where(s => s.MovieId == movieId).ToListAsync(ct);
        var files = movie.MovieFiles.MainFirst().ToList();
        var primary = files[0];
        var projection = DeoVrProjection.FromVrType(primary.VrType, primary.FileName);
        // DeoVR takes one projection per video too, so a version with another one would play distorted. An unknown format
        // isn't another one.
        if (IsFormatKnown(primary)) files.RemoveAll(f => IsFormatKnown(f) && DeoVrProjection.FromVrType(f.VrType, f.FileName) != projection);

        // DeoVR takes one timeline per video, so every version shares the main file's trickplay
        //; only a locally generated set has sheets to build it from.
        var identity = TrickplayIdentity.For(primary.FileName, primary.DurationSeconds, primary.Width, primary.Height);
        var timeline = identity is not null && !string.IsNullOrWhiteSpace(movie.Code) && await trickplayStore.GetSetAsync(movie.Code, identity, ct) is not null
            ? DeoVrUrls.Timeline(baseUrl, movie.Id, identity)
            : null;

        // MetaActresses is the full cast in metadata order; MovieActors only has the tracked ones.
        var actors = SplitNames(movie.MetaActresses);
        if (actors.Count == 0) actors = movie.MovieActors.Where(a => !a.Actor.IsPlaceholder).Select(a => a.Actor.DisplayName).Where(n => !string.IsNullOrWhiteSpace(n)).ToList();
        var tags = movie.MovieTags.Select(t => t.Tag.Name).Where(n => !string.IsNullOrWhiteSpace(n))
            .Order(StringComparer.OrdinalIgnoreCase).ToList();
        if (tags.Count == 0) tags = SplitNames(movie.MetaGenres);
        var subtitles = (await subtitleService.GetTracksAsync(movie.Id, null, ct))
            .Select((t, i) => new DeoVrSubtitle(t.Label, t.Language, DeoVrUrls.Subtitle(baseUrl, movie.Id, i)))
            .ToList();

        return new DeoVrVideoResponse(
            Id: movie.Id,
            Title: Title(movie),
            VideoLength: (int)(primary.DurationSeconds ?? LengthSeconds(movie)),
            ScreenType: projection.ScreenType,
            StereoMode: projection.StereoMode,
            ThumbnailUrl: DeoVrUrls.Thumbnail(baseUrl, movie.Id),
            Encodings: files
                .Select(f => new DeoVrEncoding(
                    MovieVersionParser.FormatVersionLabel(f),
                    [new DeoVrVideoSource(f.Height ?? 0, DeoVrUrls.Stream(baseUrl, movie.Id, f.Id, f.FileName), f.Width, f.Height, f.FileSizeBytes > 0 ? f.FileSizeBytes : null)]))
                .ToList(),
            TimeStamps: SceneRanges.ResolveEffectiveRanges(scenes, null)
                .Select(s => new DeoVrTimestamp((int)s.Scene.StartSeconds, s.DisplayTitle))
                .ToList(),
            TimelinePreview: timeline,
            Description: string.IsNullOrWhiteSpace(movie.MetaDescription) ? null : movie.MetaDescription,
            // Unix seconds, the form DeoVR's own documents use (an ISO string is only read by some players).
            Date: movie.MetaReleaseDate is { } released ? new DateTimeOffset(DateTime.SpecifyKind(released.Date, DateTimeKind.Utc)).ToUnixTimeSeconds() : null,
            Paysite: string.IsNullOrWhiteSpace(movie.MetaStudio) ? null : new DeoVrNamed(movie.MetaStudio),
            Actors: actors.Count == 0 ? null : actors.Select(n => new DeoVrNamed(n)).ToList(),
            Categories: tags.Count == 0 ? null : tags.Select(n => new DeoVrCategory(new DeoVrNamed(n))).ToList(),
            IsFavorite: movie.IsFavorite ? true : null,
            Subtitles: subtitles.Count == 0 ? null : subtitles);
    }

    // Without a format a version is flat video, but only once it was probed (VrFormat.Detect goes by the frame too) or the user
    // said so.
    private static bool IsFormatKnown(MovieFile file) =>
        file.VrType is not null || file.VrTypePinned || file is { Width: not null, Height: not null };

    private static List<DeoVrListItem> ToListItems(IEnumerable<Movie> movies, string baseUrl) =>
        movies
            .Select(m => new DeoVrListItem(Title(m), (int)LengthSeconds(m), DeoVrUrls.Video(baseUrl, m.Id), DeoVrUrls.Thumbnail(baseUrl, m.Id)))
            .ToList();

    /// <summary>"CODE Title": the title as-is when it already starts with the code (some scrapers
    /// put it there), just the code when there's no title.</summary>
    private static string Title(Movie movie)
    {
        var name = movie.DisplayName;
        return string.IsNullOrWhiteSpace(movie.Code) || name.StartsWith(movie.Code, StringComparison.OrdinalIgnoreCase)
            ? name
            : $"{movie.Code} {name}";
    }

    private static List<string> SplitNames(string? joined) =>
        (joined ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    private static double LengthSeconds(Movie movie) =>
        movie.MediaDurationSeconds ?? (movie.MetaRuntimeMinutes ?? 0) * 60.0;
}

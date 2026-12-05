using System.Linq.Expressions;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Trickplay;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.SceneMedia;

/// <summary>The video file a movie's clip media is sampled from: its main file, picked as
/// MovieVideoFiles.FindMainAsync and TrickplayMainFiles do. The default value is a movie without any
/// MovieFile row.</summary>
public readonly record struct ClipMediaSource(int? FileId, string? FileName, string? Identity, bool MultipleVersions)
{
    /// <summary>Stamped on a row whose file can't be known: never equal to a file's key.</summary>
    public const string UnknownKey = "unknown";

    private const char Separator = ':';

    /// <summary>The columns From reads, for a query that loads a movie's files along with something else.</summary>
    public static readonly Expression<Func<MovieFile, MovieFile>> Columns = f => new MovieFile
    {
        Id = f.Id,
        MovieId = f.MovieId,
        FileName = f.FileName,
        IsPrimary = f.IsPrimary,
        DurationSeconds = f.DurationSeconds,
        Width = f.Width,
        Height = f.Height,
    };

    /// <summary>The part of a key that stands for the file's name.</summary>
    public string? NameKey => FileName is null ? null : TrickplayIdentity.ForFileName(FileName);

    /// <summary>What a cache row sampled from this file is stamped with: its name's key, followed by
    /// its trickplay identity once it has been probed. Null without a file.</summary>
    public string? Key => Identity is null ? NameKey : $"{NameKey}{Separator}{Identity}";

    /// <summary>Whether a row stamped <paramref name="stamp"/> was sampled from this file: the same
    /// name, and the same content where both the stamp and the file have been probed — so a first
    /// probe, or one that failed, changes nothing. A row cached before files were recorded (null) is
    /// trusted only while the movie has a single version, which it can't have switched away from.</summary>
    public bool Matches(string? stamp)
    {
        if (stamp is null) return !MultipleVersions;
        if (NameKey is not { } name) return false;
        var parts = stamp.Split(Separator, 2);
        return parts[0] == name && (parts.Length == 1 || Identity is null || parts[1] == Identity);
    }

    /// <summary>Whether <paramref name="current"/> is another main file than this one, or this one
    /// with other content. Probing a file for the first time is neither.</summary>
    public bool IsReplacedBy(ClipMediaSource current) =>
        FileName is not null
        && (!string.Equals(FileName, current.FileName, StringComparison.OrdinalIgnoreCase)
            || (Identity is not null && current.Identity is not null && Identity != current.Identity));

    public static ClipMediaSource From(ICollection<MovieFile> files)
    {
        // Ordered in memory so the name comparison matches MovieVideoFiles exactly.
        var main = files
            .OrderByDescending(f => f.IsPrimary)
            .ThenBy(f => f.FileName, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
        return main is null
            ? default
            : new ClipMediaSource(main.Id, main.FileName, TrickplayIdentity.For(main.FileName, main.DurationSeconds, main.Width, main.Height), files.Count > 1);
    }

    /// <summary>The same file as trickplay loaded it, which is enough to tell one file from another.</summary>
    public static ClipMediaSource From(TrickplayMainFile main) => new(null, main.FileName, main.Identity, false);

    public static async Task<ClipMediaSource> LoadAsync(AppDbContext db, int movieId, CancellationToken ct = default) =>
        (await LoadAsync(db, [movieId], ct))[movieId];

    /// <summary>Every requested movie is in the result.</summary>
    public static async Task<IReadOnlyDictionary<int, ClipMediaSource>> LoadAsync(AppDbContext db, IReadOnlyCollection<int> movieIds, CancellationToken ct = default)
    {
        var ids = movieIds.Distinct().ToList();
        if (ids.Count == 0) return new Dictionary<int, ClipMediaSource>();
        var files = (await db.MovieFiles.AsNoTracking()
                .Where(f => ids.Contains(f.MovieId))
                .Select(Columns)
                .ToListAsync(ct))
            .ToLookup(f => f.MovieId);
        return ids.ToDictionary(id => id, id => From(files[id].ToList()));
    }
}

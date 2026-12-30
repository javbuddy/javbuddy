using System.Linq.Expressions;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Trickplay;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.SceneMedia;

/// <summary>The video file a movie's clip media is sampled from: its main file, picked as
/// MovieVideoFiles.FindMainAsync and TrickplayMainFiles do. The default value is a movie without any
/// MovieFile row. The VR format picks the eye the media shows (EyeCrops).</summary>
public readonly record struct ClipMediaSource(int? FileId, string? FileName, string? Identity, bool MultipleVersions, string? VrType = null, bool VrTypePinned = false)
{
    /// <summary>Stamped on a row whose file can't be known: never equal to a file's key.</summary>
    public const string UnknownKey = "unknown";

    private const char Separator = ':';

    private const char EyeSeparator = '~';

    /// <summary>Whether the media shows another part of the frame than its shape says, by which it was picked before formats
    /// were looked at: a row that doesn't tell what it shows is outdated then.</summary>
    public bool OtherEye { get; init; }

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
        VrType = f.VrType,
        VrTypePinned = f.VrTypePinned,
    };

    /// <summary>The part of a key that stands for the file's name.</summary>
    public string? NameKey => FileName is null ? null : TrickplayIdentity.ForFileName(FileName);

    /// <summary>What a cache row sampled from this file is stamped with: its name's key, followed by
    /// its trickplay identity once it has been probed, and until then by the eye its VR format names. Null without a file.</summary>
    public string? Key =>
        FileName is null ? null
        : Identity is not null ? $"{NameKey}{Separator}{Identity}"
        : NamedEye is { } eye ? $"{NameKey}{EyeSeparator}{eye}"
        : NameKey;

    private EyeCrop? NamedEye => EyeCrops.NamedBy(VrType, VrTypePinned);

    /// <summary>Whether a row stamped with this source's key, sampled before <paramref name="probed"/> knew the file's
    /// content, shows what it should.</summary>
    public bool ShowsSameEyeAs(ClipMediaSource probed) => NamedEye is null ? !probed.OtherEye : NamedEye == probed.NamedEye;

    /// <summary>Whether a row stamped <paramref name="stamp"/> was sampled from this file: the same
    /// name, and the same content where both the stamp and the file have been probed — so a first
    /// probe, or one that failed, changes nothing. Without the content, the eye the row shows is told by the stamp's own
    /// mark, or else it is the one the frame's shape says. A row cached before files were recorded (null) is
    /// trusted only while the movie has a single version, which it can't have switched away from.</summary>
    public bool Matches(string? stamp)
    {
        if (stamp is null) return !MultipleVersions && !OtherEye;
        if (NameKey is not { } name) return false;
        if (stamp == name) return !OtherEye;
        if (stamp.StartsWith(name + EyeSeparator, StringComparison.Ordinal)) return stamp[(name.Length + 1)..] == NamedEye?.ToString();
        var parts = stamp.Split(Separator, 2);
        return parts[0] == name && parts.Length == 2 && (Identity is null || parts[1] == Identity);
    }

    /// <summary>Whether <paramref name="current"/> is another main file than this one, or this one
    /// with other content or showing another eye. Probing a file for the first time is neither.</summary>
    public bool IsReplacedBy(ClipMediaSource current) =>
        FileName is not null
        && (!string.Equals(FileName, current.FileName, StringComparison.OrdinalIgnoreCase)
            || (Identity is not null && current.Identity is not null ? Identity != current.Identity : NamedEye != current.NamedEye));

    public static ClipMediaSource From(ICollection<MovieFile> files)
    {
        var main = files.MainFirst().FirstOrDefault();
        if (main is null) return default;
        var identity = TrickplayIdentity.For(main);
        return new ClipMediaSource(main.Id, main.FileName, identity, files.Count > 1, main.VrType, main.VrTypePinned)
        {
            OtherEye = identity is null
                ? EyeCrops.NamedBy(main.VrType, main.VrTypePinned) is not null
                : EyeCrops.For(main) != EyeCrops.FromShape(main.Width, main.Height),
        };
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

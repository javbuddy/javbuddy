using System.ComponentModel.DataAnnotations;

namespace Javbuddy.Models;

/// <summary>A scene removal between the moment its shortened file is ready and the moment everything that depends on the
/// file's times has followed: the movie's scenes, highlights and apexes, and its subtitle files. Saved just before the new
/// file takes the original's place and deleted when all is done, so a row that is still there after a crash says exactly
/// what is left to do (SceneRemovalFinisher). Which of the two files is in place is told by its length.</summary>
public sealed class PendingSceneRemoval
{
    public int Id { get; set; }

    public int MovieId { get; set; }
    public Movie Movie { get; set; } = null!;

    [StringLength(4000)]
    public string FilePath { get; set; } = "";

    public long OriginalLength { get; set; }

    public long NewLength { get; set; }

    /// <summary>What was cut and which subtitle files wait to be swapped in (SceneRemovalWork), as JSON.</summary>
    public string WorkJson { get; set; } = "";

    /// <summary>Set in the same transaction that moves the clips, so they are never moved twice.</summary>
    public bool ClipsMoved { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

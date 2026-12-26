using System.ComponentModel.DataAnnotations;

namespace Javbuddy.Models;

/// <summary>Where a <see cref="QueuedSort"/> is. The three in the middle are the one sort that is running.</summary>
public enum SortStage
{
    Waiting,
    Merging,
    Organizing,
    Deleting,

    /// <summary>Set aside with <see cref="QueuedSort.Error"/> until the user tries again or removes it.</summary>
    Failed,
    Sorted,
}

/// <summary>A download in the sort queue, worked off one at a time in the background. One row per download: queueing it
/// again replaces a failed or finished one. The files to sort are those of the javinizer-go job; VR parts to merge first are
/// in <see cref="TorrentMerge"/>.</summary>
public sealed class QueuedSort
{
    public int Id { get; set; }

    public int TorrentDownloadId { get; set; }
    public TorrentDownload? TorrentDownload { get; set; }

    /// <summary>The javinizer-go job the user reviewed. A later lookup gives the download another one, which must not be
    /// sorted unseen.</summary>
    [Required]
    [StringLength(100)]
    public string JavinizerJobId { get; set; } = "";

    /// <summary>The order of the waiting sorts, lowest first.</summary>
    public int Position { get; set; }

    public SortStage Stage { get; set; } = SortStage.Waiting;

    [Required]
    [StringLength(1000)]
    public string Destination { get; set; } = "";

    /// <summary>Delete the torrent and its files once sorted, if the cleanup checks allow it without a confirmation.</summary>
    public bool DeleteAfterwards { get; set; }

    [StringLength(2000)]
    public string? Error { get; set; }

    /// <summary>Why the download is still there although <see cref="DeleteAfterwards"/> was chosen.</summary>
    [StringLength(2000)]
    public string? KeptReason { get; set; }

    public DateTime AddedAt { get; set; } = DateTime.UtcNow;
    public DateTime? StartedAt { get; set; }
    public DateTime? FinishedAt { get; set; }
}

using System.ComponentModel.DataAnnotations;

namespace Javbuddy.Models;

/// <summary>VR parts of a download that are merged into one video before sorting. Planned until <see cref="MergedAt"/> is
/// set, then the record of a merge whose result was verified, which lets the cleanup delete the parts without asking.</summary>
public sealed class TorrentMerge
{
    public int Id { get; set; }

    public int TorrentDownloadId { get; set; }
    public TorrentDownload? TorrentDownload { get; set; }

    /// <summary>The merged video, as Javbuddy sees it. In the parts' folder, named after the movie code.</summary>
    [Required]
    [StringLength(1000)]
    public string OutputPath { get; set; } = "";

    /// <summary>What the chapters are called: "ABCD-123" gives "ABCD-123-A", "ABCD-123-B" and so on.</summary>
    [Required]
    [StringLength(200)]
    public string ChapterName { get; set; } = "";

    public List<TorrentMergePart> Parts { get; set; } = [];

    /// <summary>For a movie that is sorted later than others of the same download, so the sort queue leaves it alone.</summary>
    public bool Later { get; set; }

    public long? MergedSize { get; set; }
    public DateTime? MergedAt { get; set; }
}

public sealed class TorrentMergePart
{
    public int Id { get; set; }

    public int TorrentMergeId { get; set; }
    public TorrentMerge? TorrentMerge { get; set; }

    /// <summary>The part's place in the merged video, from 0.</summary>
    public int Position { get; set; }

    /// <summary>As Javbuddy sees it.</summary>
    [Required]
    [StringLength(1000)]
    public string Path { get; set; } = "";

    public long Size { get; set; }
}

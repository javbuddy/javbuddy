using System.ComponentModel.DataAnnotations;

namespace Javbuddy.Models;

/// <summary>One movie of a download with its files. A pack has several, of which <see cref="TorrentDownload.Movie"/> is only the
/// one it was grabbed for. Rows are written when the download goes to the sort queue, so there are none before, nor for
/// downloads sorted by versions that didn't keep them.</summary>
public sealed class TorrentDownloadMovie
{
    public int Id { get; set; }

    public int TorrentDownloadId { get; set; }
    public TorrentDownload? TorrentDownload { get; set; }

    /// <summary>Set once sorted; null again when the movie is deleted, unless it is the one the download was grabbed for:
    /// then the download goes, and this row with it.</summary>
    public int? MovieId { get; set; }
    public Movie? Movie { get; set; }

    /// <summary>Empty for left-out files that belong to no movie.</summary>
    [StringLength(100)]
    public string MovieCode { get; set; } = "";

    /// <summary>The movie's files as javinizer-go sees them. For parts of a merge the user left out, the parts as Javbuddy sees
    /// them.</summary>
    public List<string> Files { get; set; } = [];

    /// <summary>The user decided not to sort these files, so deleting the download may delete them.</summary>
    public bool LeftOut { get; set; }

    /// <summary>Null while the movie is in the sort queue, and for a left-out one.</summary>
    public DateTime? SortedAt { get; set; }
}

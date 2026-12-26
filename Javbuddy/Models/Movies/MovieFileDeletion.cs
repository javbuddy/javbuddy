using System.ComponentModel.DataAnnotations;

namespace Javbuddy.Models;

/// <summary>The disk space freed by deleting a movie together with its files, kept for the Statistics page. Apart from
/// <see cref="DeletedMovie"/>, which is cleared when the movie is added again or the user clears the history: neither takes
/// the space back.</summary>
public sealed class MovieFileDeletion
{
    public int Id { get; set; }

    /// <summary>The code only: the movie itself is gone.</summary>
    [StringLength(50)]
    public string Code { get; set; } = string.Empty;

    public long FreedBytes { get; set; }

    public DateTime DeletedAt { get; set; }
}

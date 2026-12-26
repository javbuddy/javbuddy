namespace Javbuddy.Models;

/// <summary>A library tag on one highlight. It rolls up, computed, to the scenes the highlight
/// overlaps and, as a clip tag (MovieTag.FromClips), to the movie.</summary>
public sealed class HighlightTag
{
    public int HighlightId { get; set; }
    public MovieHighlight Highlight { get; set; } = null!;

    public int TagId { get; set; }
    public Tag Tag { get; set; } = null!;

    /// <summary>Opt-in: the tag also reaches the clips inside the highlight: the apexes in it as an inherited tag (ClipTagInheritance).
    /// Always false on a new link.</summary>
    public bool PropagatesDown { get; set; }
}

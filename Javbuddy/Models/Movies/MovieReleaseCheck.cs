namespace Javbuddy.Models;

/// <summary>What the search for a wanted movie's releases last found (Settings &gt; Connections &gt; Prowlarr). The releases
/// themselves aren't kept: their links expire and can hold the Prowlarr API key. Apart from <see cref="Movie"/>, so that a
/// search in the background never conflicts with an edit of the movie.</summary>
public sealed class MovieReleaseCheck
{
    public int MovieId { get; set; }
    public Movie? Movie { get; set; }

    /// <summary>When a search last gave an answer: a failed one, or one where Prowlarr skipped every indexer, doesn't count.</summary>
    public DateTime? LastSearchedAt { get; set; }

    /// <summary>When the task last began a search, whether or not it got an answer: the next run takes the others first.</summary>
    public DateTime? LastTriedAt { get; set; }

    /// <summary>The first of the searches in a row that found nothing; null when the last one found a release.</summary>
    public DateTime? NothingFoundSince { get; set; }

    /// <summary>When the first match appeared.</summary>
    public DateTime? FirstFoundAt { get; set; }

    /// <summary>How many releases have the movie's code and a seeder.</summary>
    public int ReleaseCount { get; set; }

    public int BestSeeders { get; set; }

    /// <summary>The first match appeared and the user hasn't opened the movie or its search since.</summary>
    public bool IsNew { get; set; }
}

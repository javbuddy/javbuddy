namespace Javbuddy.Services.Torrents.SortQueue;

public enum SortReadinessState
{
    /// <summary>Nobody has looked up the movie yet.</summary>
    NotLookedUp,
    LookingUp,
    Ready,

    /// <summary><see cref="SortReadiness.Questions"/> say what the user has to settle first.</summary>
    NeedsYou,

    /// <summary>Couldn't be checked, for example because javinizer-go can't be reached.</summary>
    Unavailable,
}

/// <summary>Whether a finished download can be sorted without anybody looking at it.</summary>
/// <param name="JobId">The javinizer-go job that was checked. The download having another one by now makes this outdated.</param>
/// <param name="Questions">Why it can't be sorted yet, as sentences. Never empty for <see cref="SortReadinessState.NeedsYou"/>
/// and <see cref="SortReadinessState.Unavailable"/>.</param>
public sealed record SortReadiness(string? JobId, SortReadinessState State, IReadOnlyList<string> Questions)
{
    /// <summary>The cast member to decide on, when that is the only thing left.</summary>
    public SortActorConflict? ActorConflict { get; init; }

    public string Destination { get; init; } = "";

    /// <summary>The merges the sort starts with.</summary>
    public IReadOnlyList<SortMergeRequest> Merges { get; init; } = [];

    public IReadOnlyList<SortMovieRequest> Movies { get; init; } = [];
    public IReadOnlyList<SortMovieRequest> LeftOut { get; init; } = [];

    /// <summary>The library gets a copy of the files, because the torrent has a seeding goal.</summary>
    public bool KeepsSeeding { get; init; }

    /// <summary>One of the movies is in the library already.</summary>
    public bool HasMovie { get; init; }

    public static SortReadiness NeedsYou(string? jobId, params IReadOnlyList<string> questions) => new(jobId, SortReadinessState.NeedsYou, questions);
}

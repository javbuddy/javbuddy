using Javbuddy.Services.Scenes;

namespace Javbuddy.Services.Tags;

/// <summary>One stored actor tag of a movie: the owner is the movie, scene, highlight or apex <see cref="Level"/> names.</summary>
public sealed record ActorTagRow(ActorTagLevel Level, int OwnerId, int ActorId, int TagId);

/// <summary>Every actor tag stored for a movie and its clips, with the library entries they are labelled from (only
/// those, not the whole library). Movie Detail reads it once and hands it to its cast and scenes sections, and from its
/// prerender to its interactive render, so it holds plain rows that serialize as JSON.</summary>
public sealed record MovieActorTags(IReadOnlyList<ActorTagRow> Rows, IReadOnlyList<ActorTagListItem> Labels)
{
    public static MovieActorTags None { get; } = new([], []);

    /// <summary>The rows by level, for <see cref="ClipActorTags"/>.</summary>
    public ActorTagSets ToSets() => ActorTagSets.From(Rows);
}

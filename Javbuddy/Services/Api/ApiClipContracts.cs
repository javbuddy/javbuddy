using System.ComponentModel;
using System.Text.Json.Serialization;

namespace Javbuddy.Services.Api;

// The /api/v1 clip contracts: a movie's scenes, highlights and apexes, and the library-wide Scenes wall (see
// ApiContracts.cs for the conventions). Read-only: clips are created and edited in the clip editor.

[JsonConverter(typeof(ApiEnumConverter<ClipType>))]
public enum ClipType
{
    [JsonStringEnumMemberName("scene")] Scene,
    [JsonStringEnumMemberName("highlight")] Highlight,
    [JsonStringEnumMemberName("apex")] Apex,
}

/// <summary>Why a clip has a tag: <c>own</c>, set on the clip; <c>inherited</c>, passed down from the movie or a clip
/// around it; <c>rolledUp</c>, carried by a highlight or apex inside it.</summary>
[JsonConverter(typeof(ApiEnumConverter<ClipTagSource>))]
public enum ClipTagSource
{
    [JsonStringEnumMemberName("own")] Own,
    [JsonStringEnumMemberName("inherited")] Inherited,
    [JsonStringEnumMemberName("rolledUp")] RolledUp,
}

/// <summary>Where a clip's actors come from: its <c>own</c>, else inherited from the <c>scene</c> or <c>highlight</c>
/// around it, else the movie's <c>cast</c>.</summary>
[JsonConverter(typeof(ApiEnumConverter<ClipActorSource>))]
public enum ClipActorSource
{
    [JsonStringEnumMemberName("own")] Own,
    [JsonStringEnumMemberName("scene")] Scene,
    [JsonStringEnumMemberName("highlight")] Highlight,
    [JsonStringEnumMemberName("cast")] Cast,
}

/// <summary>A scene, highlight or apex. <c>startSeconds</c>–<c>endSeconds</c> is the range it plays: a scene's runs to
/// the next scene or the end of the file (<c>endSeconds</c> is null when that isn't known); an apex's is the few seconds
/// around <c>apexSeconds</c>, the moment itself, or on the Scenes wall a group of overlapping apexes played as one.
/// <c>title</c> is what Javbuddy shows ("Scene 2", a highlight's title, an apex's actors and tags). <c>tags</c> lists
/// each tag once with why the clip has it. <c>actors</c> are its effective actors and <c>actorsFrom</c> where they
/// come from (null for a group of apexes whose actors come from different places). <c>isHidden</c>: a scene left out of
/// the Scenes overview. <c>thumbUrl</c> and <c>previewUrl</c> are its screenshot and animated preview, null until
/// generated; <c>streamUrl</c> plays the movie, null when it has no local video; <c>webUrl</c> opens the clip on the
/// movie's Javbuddy page.</summary>
public sealed record ClipSummary(
    ClipType Kind,
    int Id,
    int MovieId,
    string Code,
    string? MovieTitle,
    string Title,
    double StartSeconds,
    double? EndSeconds,
    double? ApexSeconds,
    bool IsFavorite,
    bool IsHidden,
    IReadOnlyList<ClipTag> Tags,
    IReadOnlyList<ClipActor> Actors,
    [property: Description("Where the actors come from, null when mixed.")] ClipActorSource? ActorsFrom,
    string? ThumbUrl,
    string? PreviewUrl,
    string? StreamUrl,
    string WebUrl);

/// <summary><c>label</c> is "Parent › Name" for a subtag.</summary>
public sealed record ClipTag(
    int Id,
    string Name,
    string Label,
    [property: Description("Set on it, passed down, or from a clip inside it.")] ClipTagSource Source);

public sealed record ClipActor(int Id, string Name);

/// <summary>GET /movies/{id}/clips: each kind in playback order. Hidden scenes are included (see <c>isHidden</c>);
/// apexes are listed one by one, never grouped.</summary>
public sealed record MovieClipList(int MovieId, string Code, IReadOnlyList<ClipSummary> Scenes, IReadOnlyList<ClipSummary> Highlights, IReadOnlyList<ClipSummary> Apexes);

/// <summary>GET /clips/options: the tags, actor tags and actors that clips of that kind use, for the <c>tagId</c> and
/// <c>actorId</c> of GET /clips.</summary>
public sealed record ClipOptions(IReadOnlyList<NamedOption> Tags, IReadOnlyList<NamedOption> ActorTags, IReadOnlyList<NamedOption> Actors);

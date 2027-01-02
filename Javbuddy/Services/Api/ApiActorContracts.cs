using System.ComponentModel;
using System.Text.Json.Serialization;

namespace Javbuddy.Services.Api;

// The /api/v1 actor and tag contracts (see ApiContracts.cs for the conventions). Birth dates are calendar dates
// ("1993-08-16"), not instants.

/// <summary>An actor in a list. <c>movieCount</c> counts the library's movies they're in, <c>ownedCount</c> those it
/// has (got). <c>imageUrl</c> is their thumbnail, null when they have none; <c>webUrl</c> their Javbuddy page.</summary>
public sealed record ActorSummary(
    int Id,
    string Name,
    string? JapaneseName,
    bool IsFavorite,
    bool IsRetired,
    int MovieCount,
    int OwnedCount,
    string? ImageUrl,
    string WebUrl);

/// <summary>GET /actors/{id}. <c>name</c> is how Javbuddy shows them (family name first); measurements are in cm and
/// <c>age</c> is today's. An unidentified performer (<c>isPlaceholder</c>) belongs to one movie. <c>wantedCount</c>
/// counts the library's movies with them that it doesn't have yet; <c>missingReleasesUrl</c> is their Missing page
/// (their r18.dev releases, with where the library stands on each). <c>hasUploadedPortrait</c>: their picture is one that was
/// set for them, not one from their movies or their metadata. <c>linkedMovies</c> is only in the answer to adding an
/// actor or an alias: how many movies that linked to the actor which weren't before. <c>changed</c> is only in the answer of the
/// MCP tool reset_actor_portrait (the route answers nothing): whether there was an uploaded portrait.</summary>
public sealed record ActorDetail(
    int Id,
    string Name,
    string? FirstName,
    string? LastName,
    string? JapaneseNameKanji,
    string? JapaneseNameKana,
    IReadOnlyList<ActorAliasItem> Aliases,
    bool IsFavorite,
    bool IsRetired,
    bool IsTransgender,
    [property: Description("Unidentified performer.")] bool IsPlaceholder,
    DateOnly? BirthDate,
    int? Age,
    int? HeightCm,
    string? CupSize,
    int? BustCm,
    int? WaistCm,
    int? HipsCm,
    int MovieCount,
    int OwnedCount,
    int WantedCount,
    DateTime AddedAt,
    string? ImageUrl,
    bool HasUploadedPortrait,
    string WebUrl,
    string MissingReleasesUrl,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull), Description("Movies that adding the actor or alias linked.")] int? LinkedMovies = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull), Description("An uploaded portrait was removed.")] bool? Changed = null);

/// <summary>Another name an actor is credited under. <c>id</c> is what DELETE /actors/{id}/aliases/{aliasId}
/// takes.</summary>
public sealed record ActorAliasItem(int Id, string Name);

/// <summary>A tag (actor tags aren't listed). <c>label</c> is "Parent › Name" for a subtag. <c>movieCount</c> counts
/// the movies that have it, themselves or through a clip (its subtags don't count), <c>sceneCount</c> the scenes with the tag itself;
/// <c>needsReview</c> marks one metadata added that hasn't been approved yet. Only the answer to creating a tag has the
/// last two: <c>ignoreLifted</c> true when its name was on the ignore list and was taken off it, and <c>warning</c> when
/// metadata still won't add the tag, with the reason.</summary>
public record TagItem(
    int Id,
    string Name,
    string Label,
    int? ParentTagId,
    string? ParentName,
    int MovieCount,
    [property: Description("Scenes with the tag itself; filtering clips by it also finds scenes that have it passed down from the movie, or from a highlight or an apex.")] int SceneCount,
    int SubtagCount,
    bool NeedsReview,
    DateTime AddedAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull), Description("Creating the tag took it off the ignore list.")] bool? IgnoreLifted = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull), Description("After creating it: why metadata will not add it.")] string? Warning = null);

/// <summary>POST /tags/{id}/merge: the tag merged into, as it is afterwards, and <c>merged</c>, the tag that is gone and
/// what it was on.</summary>
public sealed record TagMergeResult(
    int Id,
    string Name,
    string Label,
    int? ParentTagId,
    string? ParentName,
    int MovieCount,
    int SceneCount,
    int SubtagCount,
    bool NeedsReview,
    DateTime AddedAt,
    TagTakenOffItem Merged)
    : TagItem(Id, Name, Label, ParentTagId, ParentName, MovieCount, SceneCount, SubtagCount, NeedsReview, AddedAt);

/// <summary>The two kinds of tag rule: an <c>ignored</c> name, which metadata never adds as a tag, and a
/// <c>replacement</c>, for which metadata adds another tag instead.</summary>
[JsonConverter(typeof(ApiEnumConverter<TagRuleKind>))]
public enum TagRuleKind
{
    [JsonStringEnumMemberName("ignored")] Ignored,
    [JsonStringEnumMemberName("replacement")] Replacement,
}

/// <summary>How a tag rule compares its name with one in metadata, always the whole name: <c>exact</c> is the same name in
/// the same case, <c>caseInsensitive</c> the same name in any case.</summary>
[JsonConverter(typeof(ApiEnumConverter<TagRuleMatchMode>))]
public enum TagRuleMatchMode
{
    [JsonStringEnumMemberName("exact")] Exact,
    [JsonStringEnumMemberName("caseInsensitive")] CaseInsensitive,
}

/// <summary>A tag rule. <c>ruleId</c> is only unique within its <c>kind</c>. <c>name</c> is the name in metadata the rule is
/// for, and <c>matchMode</c> how it's compared. Only a replacement has <c>targetTagId</c> and <c>targetTagLabel</c>, the tag
/// metadata adds instead ("Parent › Name" for a subtag).</summary>
public sealed record TagRuleItem(
    TagRuleKind Kind,
    [property: Description("Unique only within its kind.")] int RuleId,
    [property: Description("The name in metadata the rule is for.")] string Name,
    TagRuleMatchMode MatchMode,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull), Description("Only for a replacement: the tag added instead.")] int? TargetTagId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? TargetTagLabel = null);

/// <summary>An actor tag: one for an actor within a movie or clip. <c>label</c> is "Parent › Name" for a subtag.
/// <c>movieCount</c> counts the movies carrying it directly on an actor, in the movie or in one of its clips, each
/// once.</summary>
public sealed record ActorTagItem(
    int Id,
    string Name,
    string Label,
    int? ParentTagId,
    string? ParentName,
    int MovieCount,
    int SubtagCount,
    DateTime AddedAt);

/// <summary>GET /tags/tree: a top-level tag with its subtags (tags nest one level). <c>movieCount</c> counts the movies
/// that have the tag itself (also through a clip), <c>totalMovieCount</c> those carrying it or any of its subtags, each
/// once. A subtag's <c>subtags</c> is empty.</summary>
public sealed record TagTreeItem(
    int Id,
    string Name,
    int MovieCount,
    int TotalMovieCount,
    bool NeedsReview,
    DateTime AddedAt,
    IReadOnlyList<TagTreeItem> Subtags);

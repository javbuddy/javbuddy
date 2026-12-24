using System.Text.Json.Serialization;

namespace Javbuddy.Services.Api;

// The /api/v1 actor and tag write contracts: request bodies and what the write routes answer (see ApiContracts.cs for
// the conventions). A request field the route needs is nullable here so that leaving it out is a 400 ValidationProblem
// rather than a silent default. The PATCH bodies are read field by field.

/// <summary>POST /actors: a new actor's name. <c>firstName</c> is required; leave <c>lastName</c> out for an actor
/// known by one name. Javbuddy shows the name family name first ("Kisaragi Sora" for firstName "Sora", lastName
/// "Kisaragi").</summary>
public sealed record ActorCreateRequest([ApiNotNull] string? FirstName, string? LastName = null);

/// <summary>PATCH /actors/{id} (this record documents the body; the route reads it field by field). Only the fields
/// sent change. A text field, <c>birthDate</c> or a measurement sent as <c>null</c> (or "") clears it;
/// <c>firstName</c>, <c>isRetired</c> and <c>isTransgender</c> can't be cleared. Measurements are whole centimeters;
/// <c>cupSize</c> is a capital letter A–K. Renaming keeps the old name as an alias and updates the cast of the actor's movies
/// in Javbuddy (no .nfo is rewritten). An unidentified performer's last name is its movie's code and doesn't change.
/// An unknown field is a 400.</summary>
public sealed record ActorPatch(
    [ApiNotNull] string? FirstName = null,
    string? LastName = null,
    string? JapaneseNameKanji = null,
    string? JapaneseNameKana = null,
    DateOnly? BirthDate = null,
    int? HeightCm = null,
    string? CupSize = null,
    int? BustCm = null,
    int? WaistCm = null,
    int? HipsCm = null,
    [ApiNotNull] bool? IsRetired = null,
    [ApiNotNull] bool? IsTransgender = null);

/// <summary>POST /actors/{id}/aliases: another name the actor is credited under.</summary>
public sealed record ActorAliasRequest([ApiNotNull] string? Name);

/// <summary>POST /actors/{id}/refresh: what refreshing from the library's .nfo files found. <c>updatedFields</c> names
/// the profile fields it filled in (as /actors/{id} names them, plus <c>jellyfinPersonId</c>, <c>r18DevId</c> and
/// <c>r18DevName</c>); a field that already had a value is kept. <c>addedAliases</c> are new aliases,
/// <c>skippedAliases</c> names found that weren't added because another actor already has them, and
/// <c>imageRefreshed</c> says the actor's picture was found.</summary>
public sealed record ActorRefresh(
    ActorDetail Actor,
    string Source,
    IReadOnlyList<string> UpdatedFields,
    IReadOnlyList<string> AddedAliases,
    IReadOnlyList<string> SkippedAliases,
    bool ImageRefreshed);

/// <summary>POST /tags: a new tag, approved. <c>parentTagId</c> makes it a subtag of a top-level, approved tag.</summary>
public sealed record TagCreateRequest([ApiNotNull] string? Name, int? ParentTagId = null);

/// <summary>PATCH /tags/{id} (this record documents the body; the route reads it field by field). Only the fields sent
/// change. <c>name</c> renames the tag, which also approves it, as renaming in the app does; it can't be cleared.
/// <c>parentTagId</c> makes the tag a subtag of that top-level tag, or <c>null</c> a top-level tag. The parent is set
/// before the rename; when the rename is then refused, the new parent stays.</summary>
public sealed record TagPatch([ApiNotNull] string? Name = null, int? ParentTagId = null);

/// <summary>POST /actors/{id}/merge: the actor to merge this one into. <c>updateNfoOnDisk</c> (default false) also
/// rewrites the merged actor's name to the target's in the .nfo files of their movies, as the Merge dialog's option does;
/// it's ignored for an unidentified performer, who is never in an .nfo.</summary>
public sealed record ActorMergeRequest([ApiNotNull] int? TargetActorId, bool? UpdateNfoOnDisk = null);

/// <summary>POST /tags/{id}/merge: the tag to merge this one into. <c>createReplacementRule</c> (default false) also adds
/// a rule so metadata naming the merged tag gets the target from now on.</summary>
public sealed record TagMergeRequest([ApiNotNull] int? TargetTagId, bool? CreateReplacementRule = null);

/// <summary>What POST /tags/bulk does to each tag: <c>approve</c> it, <c>ignore</c> it (delete it from every movie and
/// scene and keep metadata from adding it again, as the Tags page's Ignore does), or <c>merge</c> it into
/// <c>targetTagId</c>.</summary>
[JsonConverter(typeof(ApiEnumConverter<TagBulkAction>))]
public enum TagBulkAction
{
    [JsonStringEnumMemberName("approve")] Approve,
    [JsonStringEnumMemberName("ignore")] Ignore,
    [JsonStringEnumMemberName("merge")] Merge,
}

/// <summary>POST /tags/bulk: one action for up to 500 tags. Repeated ids count once. <c>targetTagId</c> (required) and
/// <c>createReplacementRule</c> (default false) are for <c>merge</c> only; the target among <c>tagIds</c> is skipped,
/// since a tag isn't merged into itself.</summary>
public sealed record TagBulkRequest([ApiNotNull] IReadOnlyList<int>? TagIds, [ApiNotNull] TagBulkAction? Action, int? TargetTagId = null, bool? CreateReplacementRule = null);

/// <summary>POST /tags/bulk. <c>updated</c> counts the tags this call changed: for <c>approve</c>, one already approved
/// or an id that names no tag isn't counted; for <c>ignore</c>, a tag with subtags is skipped and isn't counted; for
/// <c>merge</c>, it's the tags merged into <c>targetTagId</c>, which only a merge answers.</summary>
public sealed record TagBulkResult(
    TagBulkAction Action,
    int Updated,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? TargetTagId = null);

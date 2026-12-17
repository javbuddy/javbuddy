using System.Text.Json.Serialization;

namespace Javbuddy.Services.Api;

// The /api/v1 actor and tag write contracts: request bodies and what the write routes answer (see ApiContracts.cs for
// the conventions). A request field the route needs is nullable here so that leaving it out is a 400 ValidationProblem
// rather than a silent default. The PATCH bodies are read field by field.

/// <summary>POST /actors: a new actor's name. <c>firstName</c> is required; leave <c>lastName</c> out for an actor
/// known by one name. Javbuddy shows the name family name first ("Mikami Yua" for firstName "Yua", lastName
/// "Mikami").</summary>
public sealed record ActorCreateRequest(string? FirstName, string? LastName = null);

/// <summary>PATCH /actors/{id} (this record documents the body; the route reads it field by field). Only the fields
/// sent change. A text field, <c>birthDate</c> or a measurement sent as <c>null</c> (or "") clears it;
/// <c>firstName</c>, <c>isRetired</c> and <c>isTransgender</c> can't be cleared. Measurements are whole centimeters;
/// <c>cupSize</c> is a letter A–K. Renaming keeps the old name as an alias and updates the cast of the actor's movies
/// in Javbuddy (no .nfo is rewritten). An unidentified performer's last name is its movie's code and doesn't change.
/// An unknown field is a 400.</summary>
public sealed record ActorPatch(
    string? FirstName = null,
    string? LastName = null,
    string? JapaneseNameKanji = null,
    string? JapaneseNameKana = null,
    DateOnly? BirthDate = null,
    int? HeightCm = null,
    string? CupSize = null,
    int? BustCm = null,
    int? WaistCm = null,
    int? HipsCm = null,
    bool? IsRetired = null,
    bool? IsTransgender = null);

/// <summary>PUT /actors/{id}/favorite. Favoriting a favorite keeps the time it was first favorited. An unidentified
/// performer can't be a favorite.</summary>
public sealed record ActorFavoriteRequest(bool? IsFavorite);

/// <summary>POST /actors/{id}/aliases: another name the actor is credited under.</summary>
public sealed record ActorAliasRequest(string? Name);

/// <summary>POST /actors/{id}/refresh: what refreshing from the library's .nfo files found. <c>updatedFields</c> names
/// the profile fields it filled in (as /actors/{id} names them, plus <c>jellyfinPersonId</c>, <c>r18DevId</c> and
/// <c>r18DevName</c>); a field that already had a value is kept. <c>addedAliases</c> are new aliases, and
/// <c>imageRefreshed</c> says the actor's picture was found.</summary>
public sealed record ActorRefresh(
    ActorDetail Actor,
    string Source,
    IReadOnlyList<string> UpdatedFields,
    IReadOnlyList<string> AddedAliases,
    bool ImageRefreshed);

/// <summary>POST /tags: a new tag, approved. <c>parentTagId</c> makes it a subtag of a top-level, approved tag.</summary>
public sealed record TagCreateRequest(string? Name, int? ParentTagId = null);

/// <summary>PATCH /tags/{id} (this record documents the body; the route reads it field by field). Only the fields sent
/// change. <c>name</c> renames the tag, which also approves it, as renaming in the app does; it can't be cleared.
/// <c>parentTagId</c> makes the tag a subtag of that top-level tag, or <c>null</c> a top-level tag. The parent is set
/// before the rename; when the rename is then refused, the new parent stays.</summary>
public sealed record TagPatch(string? Name = null, int? ParentTagId = null);

/// <summary>What POST /tags/bulk does to each tag. Only <c>approve</c> for now.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<TagBulkAction>))]
public enum TagBulkAction
{
    [JsonStringEnumMemberName("approve")] Approve,
}

/// <summary>POST /tags/bulk: one action for up to 500 tags. Repeated ids count once.</summary>
public sealed record TagBulkRequest(IReadOnlyList<int>? TagIds, TagBulkAction? Action);

/// <summary>POST /tags/bulk. <c>updated</c> counts the tags this call changed: one already approved, or an id that
/// names no tag, isn't counted.</summary>
public sealed record TagBulkResult(TagBulkAction Action, int Updated);

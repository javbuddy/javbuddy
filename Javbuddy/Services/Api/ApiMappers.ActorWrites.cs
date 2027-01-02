using System.Globalization;
using System.Text.Json;
using Javbuddy.Models;
using Javbuddy.Services.ActorEnrichment;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Tags;

namespace Javbuddy.Services.Api;

/// <summary>What PATCH /tags/{id} asked for: each part applies only when its <c>Set</c> flag is true
/// (<see cref="ParentTagId"/> null there makes it a top-level tag).</summary>
public sealed record TagEdit(bool SetName, string? Name, bool SetParent, int? ParentTagId);

// Actor and tag write mapping (ApiActorWriteContracts.cs), and their PATCH bodies, read field by field so a field left
// out (keep it) and a field sent as null (clear it) differ.
public static partial class ApiMappers
{
    public const int MaxNameLength = 200;
    public const int MaxCupSizeLength = 10;
    public const int MaxMeasurementCm = 300;

    // The PATCH body's errors that offer null. The MCP tools word them differently (McpErrorWording).
    public const string BirthDateInvalid = "birthDate must be a date (\"1993-08-16\") or null.";

    public static string CentimetersInvalid(string name) => $"{name} must be a whole number of centimeters from 1 to {MaxMeasurementCm}, or null to clear it.";

    /// <summary>The refresh result's fields as the API names them (<see cref="ActorDetail"/>'s names; the
    /// measurements carry their unit).</summary>
    public static ActorRefresh ToActorRefresh(ActorDetail actor, ActorEnrichmentResult result) => new(
        actor,
        result.SourceName ?? "",
        [.. (result.UpdatedFieldNames ?? []).Select(ToActorFieldName)],
        result.AddedAliases ?? [],
        result.SkippedAliases ?? [],
        result.ImageRefreshed);

    public static string ToActorFieldName(string field) => field switch
    {
        nameof(Actor.Bust) => "bustCm",
        nameof(Actor.Waist) => "waistCm",
        nameof(Actor.Hips) => "hipsCm",
        _ => JsonNamingPolicy.CamelCase.ConvertName(field),
    };

    /// <summary>Overlays a PATCH /actors/{id} body (see <see cref="ActorPatch"/>) onto <paramref name="current"/>, read
    /// with its dated cup sizes, which are kept. A field left out keeps its value; a text field or <c>birthDate</c> sent as
    /// null or "", or a measurement sent as null, is cleared. Field names match ignoring case. False, with
    /// <paramref name="errors"/> keyed by field, for a body that isn't an object, holds no field, or has an unknown
    /// field or a value of the wrong type or out of range.</summary>
    public static bool TryReadActorPatch(JsonElement body, Actor current, out ActorUpdateModel update, out Dictionary<string, string[]> errors)
    {
        errors = [];
        update = ActorUpdateModel.From(current);
        if (!IsNonEmptyObject(body, errors)) return false;

        foreach (var property in body.EnumerateObject())
        {
            var value = property.Value;
            var name = property.Name;
            switch (name.ToLowerInvariant())
            {
                case "firstname":
                    if (value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString()))
                    {
                        if (value.GetString()!.Trim().Length > MaxNameLength) errors[name] = [$"firstName can be at most {MaxNameLength} characters."];
                        else update.FirstName = value.GetString()!;
                    }
                    else
                    {
                        errors[name] = ["firstName must be a name; it can't be cleared."];
                    }
                    break;
                case "lastname":
                    if (ReadName(value, name, errors, out var lastName)) update.LastName = lastName;
                    break;
                case "japanesenamekanji":
                    if (ReadName(value, name, errors, out var kanji)) update.JapaneseNameKanji = kanji;
                    break;
                case "japanesenamekana":
                    if (ReadName(value, name, errors, out var kana)) update.JapaneseNameKana = kana;
                    break;
                case "cupsize":
                    if (ReadText(value, name, errors, out var cupSize))
                    {
                        if (cupSize?.Trim().Length > MaxCupSizeLength) errors[name] = [$"cupSize can be at most {MaxCupSizeLength} characters."];
                        else if (ActorPhysicalAttributesHelper.NormalizeCupSize(cupSize) is { } spelled && spelled != cupSize) errors[name] = [$"cupSize must be spelled exactly: \"{spelled}\"."];
                        else update.CupSize = cupSize;
                    }
                    break;
                case "birthdate":
                    if (value.ValueKind == JsonValueKind.Null || value.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(value.GetString()))
                    {
                        update.BirthDate = null;
                    }
                    else if (value.ValueKind == JsonValueKind.String
                        && DateOnly.TryParseExact(value.GetString()!.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                    {
                        update.BirthDate = date.ToDateTime(TimeOnly.MinValue);
                    }
                    else
                    {
                        errors[name] = [BirthDateInvalid];
                    }
                    break;
                case "heightcm":
                    if (ReadCentimeters(value, name, errors, out var height)) update.HeightCm = height;
                    break;
                case "bustcm":
                    if (ReadCentimeters(value, name, errors, out var bust)) update.Bust = bust;
                    break;
                case "waistcm":
                    if (ReadCentimeters(value, name, errors, out var waist)) update.Waist = waist;
                    break;
                case "hipscm":
                    if (ReadCentimeters(value, name, errors, out var hips)) update.Hips = hips;
                    break;
                case "isretired":
                    if (ReadFlag(value, name, errors) is { } retired) update.IsRetired = retired;
                    break;
                case "istransgender":
                    if (ReadFlag(value, name, errors) is { } transgender) update.IsTransgender = transgender;
                    break;
                default:
                    errors[name] = [UnknownField(["firstName", "lastName", "japaneseNameKanji", "japaneseNameKana", "birthDate", "heightCm", "cupSize", "bustCm", "waistCm", "hipsCm", "isRetired", "isTransgender"])];
                    break;
            }
        }
        return errors.Count == 0;
    }

    /// <summary>Reads a PATCH /tags/{id} body (see <see cref="TagPatch"/>). False, with <paramref name="errors"/> keyed
    /// by field, for a body that asks nothing, an unknown field, a blank or over-long name, or a value of the wrong
    /// type.</summary>
    public static bool TryReadTagPatch(JsonElement body, string currentName, out TagEdit edit, out Dictionary<string, string[]> errors)
    {
        errors = [];
        edit = new TagEdit(false, null, false, null);
        if (!IsNonEmptyObject(body, errors)) return false;

        foreach (var property in body.EnumerateObject())
        {
            var value = property.Value;
            var name = property.Name;
            switch (name.ToLowerInvariant())
            {
                case "name":
                    if (ValidateTagName(value.ValueKind == JsonValueKind.String ? value.GetString() : null, currentName) is { } nameError) errors[name] = [nameError];
                    else edit = edit with { SetName = true, Name = value.GetString()!.Trim() };
                    break;
                case "parenttagid":
                    if (value.ValueKind == JsonValueKind.Null) edit = edit with { SetParent = true, ParentTagId = null };
                    else if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var parentId)) edit = edit with { SetParent = true, ParentTagId = parentId };
                    else errors[name] = ["parentTagId must be a tag id, or null for a top-level tag."];
                    break;
                default:
                    errors[name] = [UnknownField(["name", "parentTagId"])];
                    break;
            }
        }
        return errors.Count == 0;
    }

    /// <summary>Null for a usable tag name, else why it isn't one. The name the tag already has
    /// (<paramref name="currentName"/>) is always usable.</summary>
    public static string? ValidateTagName(string? name, string? currentName = null) =>
        string.IsNullOrWhiteSpace(name) ? "name is required; it can't be cleared."
        : name.Trim().Length > MaxNameLength ? $"name can be at most {MaxNameLength} characters."
        : name.Trim() == currentName ? null
        : TagNames.Refuse(name.Trim(), "send the parent's id as parentTagId");

    private static bool ReadName(JsonElement value, string name, Dictionary<string, string[]> errors, out string? text)
    {
        if (!ReadText(value, name, errors, out text)) return false;
        if (text?.Trim().Length > MaxNameLength)
        {
            errors[name] = [$"{name} can be at most {MaxNameLength} characters."];
            return false;
        }
        return true;
    }

    private static bool ReadCentimeters(JsonElement value, string name, Dictionary<string, string[]> errors, out int? centimeters)
    {
        centimeters = null;
        if (value.ValueKind == JsonValueKind.Null) return true;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) && number is > 0 and <= MaxMeasurementCm)
        {
            centimeters = number;
            return true;
        }
        errors[name] = [CentimetersInvalid(name)];
        return false;
    }

    private static bool? ReadFlag(JsonElement value, string name, Dictionary<string, string[]> errors)
    {
        if (value.ValueKind is JsonValueKind.True or JsonValueKind.False) return value.GetBoolean();
        errors[name] = [$"{name} must be true or false."];
        return null;
    }
}

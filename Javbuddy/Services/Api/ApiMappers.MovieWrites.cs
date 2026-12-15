using System.Globalization;
using System.Text.Json;
using Javbuddy.Models;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Movies;

namespace Javbuddy.Services.Api;

/// <summary>What PATCH /movies/{id}/files/{fileId} asked for: each part is applied only when set. <see cref="VrType"/>
/// applies when <see cref="SetVrType"/> (null there means flat video).</summary>
public sealed record MovieFileEdit(bool SetPrimary, bool SetVrType, string? VrType, bool DetectVr, MovieContentType? ContentType);

// Movie write mapping (ApiMovieWriteContracts.cs), and the PATCH bodies, read field by field so a field left out (keep
// it) and a field sent as null (clear it) differ.
public static partial class ApiMappers
{
    public const int MaxManualTitleLength = 300;

    public static MovieBulkEditResponse ToMovieBulkEditResponse(MovieBulkEditOutcome outcome) =>
        new([.. outcome.Results.Select(r => new MovieBulkEditItem(r.MovieId, r.Success, RedactPaths(r.ErrorMessage)))]);

    public static MovieRescan ToMovieRescan(int movieId, MovieRescanResult result) => new(
        movieId,
        result.LocalFound,
        result.MediaInfoProbed,
        result.NfoApplied,
        result.ExternalMetadataApplied,
        result.ActorsSynchronized,
        result.JellyfinLinked,
        result.TrickplayQueued,
        RedactPaths(result.Message));

    public static JavinizerFetch ToJavinizerFetch(ApiHandoff handoff, IEnumerable<MovieMetadataFieldDiff> diff) =>
        new(handoff.Id, handoff.ExpiresAt.UtcDateTime, [.. diff.Select(d => new JavinizerFieldDiff(ToJavinizerField(d.Field), d.Current, d.Incoming, d.Changed))]);

    public static JavinizerField ToJavinizerField(MovieMetadataField field) => field switch
    {
        MovieMetadataField.Title => JavinizerField.Title,
        MovieMetadataField.OriginalTitle => JavinizerField.OriginalTitle,
        MovieMetadataField.ReleaseDate => JavinizerField.ReleaseDate,
        MovieMetadataField.Studio => JavinizerField.Studio,
        MovieMetadataField.Label => JavinizerField.Label,
        MovieMetadataField.Series => JavinizerField.Series,
        MovieMetadataField.Director => JavinizerField.Director,
        MovieMetadataField.Runtime => JavinizerField.Runtime,
        MovieMetadataField.Description => JavinizerField.Description,
        MovieMetadataField.Cast => JavinizerField.Cast,
        MovieMetadataField.Genres => JavinizerField.Genres,
        MovieMetadataField.Cover => JavinizerField.Cover,
        _ => throw new ArgumentOutOfRangeException(nameof(field), field, null),
    };

    /// <summary>Each <see cref="JavinizerField"/>'s name as the API takes it ("title", "originalTitle", …).</summary>
    public static readonly IReadOnlyList<string> JavinizerFieldNames =
        [.. Enum.GetValues<JavinizerField>().Select(f => JsonNamingPolicy.CamelCase.ConvertName(f.ToString()))];

    /// <summary>The field named <paramref name="name"/> (see <see cref="JavinizerFieldNames"/>, any case).</summary>
    public static bool TryParseJavinizerField(string? name, out JavinizerField field)
    {
        field = default;
        var trimmed = name?.Trim();
        foreach (var value in Enum.GetValues<JavinizerField>())
        {
            if (string.Equals(value.ToString(), trimmed, StringComparison.OrdinalIgnoreCase))
            {
                field = value;
                return true;
            }
        }
        return false;
    }

    public static MovieMetadataField ToMovieMetadataField(JavinizerField field) => field switch
    {
        JavinizerField.Title => MovieMetadataField.Title,
        JavinizerField.OriginalTitle => MovieMetadataField.OriginalTitle,
        JavinizerField.ReleaseDate => MovieMetadataField.ReleaseDate,
        JavinizerField.Studio => MovieMetadataField.Studio,
        JavinizerField.Label => MovieMetadataField.Label,
        JavinizerField.Series => MovieMetadataField.Series,
        JavinizerField.Director => MovieMetadataField.Director,
        JavinizerField.Runtime => MovieMetadataField.Runtime,
        JavinizerField.Description => MovieMetadataField.Description,
        JavinizerField.Cast => MovieMetadataField.Cast,
        JavinizerField.Genres => MovieMetadataField.Genres,
        JavinizerField.Cover => MovieMetadataField.Cover,
        _ => throw new ArgumentOutOfRangeException(nameof(field), field, null),
    };

    /// <summary>Overlays a PATCH /movies/{id}/metadata body onto <paramref name="current"/>: a field left out keeps its
    /// value, a text field or <c>releaseDate</c> sent as null or "" is cleared, and <c>contentType</c> changes only when
    /// sent (it can't be cleared). Field names match ignoring case. False, with <paramref name="errors"/> keyed by
    /// field, for a body that isn't an object, holds no field, or has an unknown field or a value of the wrong
    /// type.</summary>
    public static bool TryReadMetadataPatch(JsonElement body, Movie current, out MovieMetadataUpdate update, out Dictionary<string, string[]> errors)
    {
        errors = [];
        update = new MovieMetadataUpdate(
            current.Title,
            current.MetaTitle,
            current.MetaOriginalTitle,
            current.MetaReleaseDate,
            current.MetaStudio,
            current.MetaLabel,
            current.MetaSeries,
            current.MetaDirector,
            current.MetaDescription);
        if (!IsNonEmptyObject(body, errors)) return false;

        foreach (var property in body.EnumerateObject())
        {
            var value = property.Value;
            var name = property.Name;
            switch (name.ToLowerInvariant())
            {
                case "manualtitle":
                    if (ReadText(value, name, errors, out var manualTitle))
                    {
                        if (manualTitle?.Trim().Length > MaxManualTitleLength) errors[name] = [$"manualTitle can be at most {MaxManualTitleLength} characters."];
                        else update = update with { Title = manualTitle };
                    }
                    break;
                case "title":
                    if (ReadText(value, name, errors, out var title)) update = update with { MetaTitle = title };
                    break;
                case "originaltitle":
                    if (ReadText(value, name, errors, out var originalTitle)) update = update with { MetaOriginalTitle = originalTitle };
                    break;
                case "studio":
                    if (ReadText(value, name, errors, out var studio)) update = update with { MetaStudio = studio };
                    break;
                case "label":
                    if (ReadText(value, name, errors, out var label)) update = update with { MetaLabel = label };
                    break;
                case "series":
                    if (ReadText(value, name, errors, out var series)) update = update with { MetaSeries = series };
                    break;
                case "director":
                    if (ReadText(value, name, errors, out var director)) update = update with { MetaDirector = director };
                    break;
                case "description":
                    if (ReadText(value, name, errors, out var description)) update = update with { MetaDescription = description };
                    break;
                case "releasedate":
                    if (value.ValueKind == JsonValueKind.Null || value.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(value.GetString()))
                    {
                        update = update with { MetaReleaseDate = null };
                    }
                    else if (value.ValueKind == JsonValueKind.String
                        && DateOnly.TryParseExact(value.GetString()!.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                    {
                        update = update with { MetaReleaseDate = date.ToDateTime(TimeOnly.MinValue) };
                    }
                    else
                    {
                        errors[name] = ["releaseDate must be a date (\"2024-05-01\") or null."];
                    }
                    break;
                case "contenttype":
                    if (ReadContentType(value, name, errors) is { } contentType) update = update with { ContentType = contentType };
                    break;
                default:
                    errors[name] = [UnknownField(["manualTitle", "title", "originalTitle", "releaseDate", "studio", "label", "series", "director", "description", "contentType"])];
                    break;
            }
        }
        return errors.Count == 0;
    }

    /// <summary>Reads a PATCH /movies/{id}/files/{fileId} body (see <see cref="MovieFilePatch"/>). False, with
    /// <paramref name="errors"/> keyed by field, for a body that asks nothing, an unknown field, a value of the wrong
    /// type, <c>isPrimary: false</c>, an unknown VR format, or <c>detectVr: true</c> together with <c>vrType</c>.</summary>
    public static bool TryReadFilePatch(JsonElement body, out MovieFileEdit edit, out Dictionary<string, string[]> errors)
    {
        errors = [];
        edit = new MovieFileEdit(false, false, null, false, null);
        if (!IsNonEmptyObject(body, errors)) return false;

        foreach (var property in body.EnumerateObject())
        {
            var value = property.Value;
            var name = property.Name;
            switch (name.ToLowerInvariant())
            {
                case "isprimary":
                    if (value.ValueKind == JsonValueKind.True) edit = edit with { SetPrimary = true };
                    else errors[name] = ["isPrimary can only be true: to stop a version being primary, make another one primary."];
                    break;
                case "detectvr":
                    if (value.ValueKind is JsonValueKind.True or JsonValueKind.False) edit = edit with { DetectVr = value.GetBoolean() };
                    else errors[name] = ["detectVr must be true or false."];
                    break;
                case "vrtype":
                    if (value.ValueKind == JsonValueKind.Null)
                    {
                        edit = edit with { SetVrType = true, VrType = null };
                    }
                    else if (value.ValueKind == JsonValueKind.String
                        && VrFormat.All.FirstOrDefault(f => string.Equals(f, value.GetString()?.Trim(), StringComparison.OrdinalIgnoreCase)) is { } format)
                    {
                        edit = edit with { SetVrType = true, VrType = format };
                    }
                    else
                    {
                        errors[name] = [$"vrType must be null (flat video) or one of: {string.Join(", ", VrFormat.All)}."];
                    }
                    break;
                case "contenttype":
                    if (ReadContentType(value, name, errors) is { } contentType) edit = edit with { ContentType = contentType };
                    break;
                default:
                    errors[name] = [UnknownField(["isPrimary", "vrType", "detectVr", "contentType"])];
                    break;
            }
        }

        if (edit is { DetectVr: true, SetVrType: true })
        {
            errors["detectVr"] = ["Send either detectVr: true or vrType, not both."];
        }
        else if (errors.Count == 0 && edit is { SetPrimary: false, SetVrType: false, DetectVr: false, ContentType: null })
        {
            errors[""] = ["Send at least one of isPrimary, vrType, detectVr: true or contentType."];
        }
        return errors.Count == 0;
    }

    private static bool IsNonEmptyObject(JsonElement body, Dictionary<string, string[]> errors)
    {
        if (body.ValueKind != JsonValueKind.Object)
        {
            errors[""] = ["The body must be a JSON object."];
            return false;
        }
        if (!body.EnumerateObject().Any())
        {
            errors[""] = ["Send at least one field to change."];
            return false;
        }
        return true;
    }

    private static bool ReadText(JsonElement value, string name, Dictionary<string, string[]> errors, out string? text)
    {
        text = null;
        if (value.ValueKind == JsonValueKind.Null) return true;
        if (value.ValueKind == JsonValueKind.String)
        {
            text = value.GetString();
            return true;
        }
        errors[name] = [$"{name} must be a string, or null to clear it."];
        return false;
    }

    private static MovieContentType? ReadContentType(JsonElement value, string name, Dictionary<string, string[]> errors)
    {
        if (value.ValueKind == JsonValueKind.String
            && Enum.TryParse<MovieContentType>(value.GetString()?.Trim(), ignoreCase: true, out var parsed)
            && Enum.IsDefined(parsed)
            && !int.TryParse(value.GetString(), out _))
        {
            return parsed;
        }
        errors[name] = [$"contentType must be one of {string.Join(", ", Enum.GetNames<MovieContentType>())}; it can't be cleared."];
        return null;
    }

    private static string UnknownField(IEnumerable<string> known) => $"Unknown field. The fields are {string.Join(", ", known)}.";
}

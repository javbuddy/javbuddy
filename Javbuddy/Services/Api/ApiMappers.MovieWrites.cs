using System.Globalization;
using System.Text.Json;
using Javbuddy.Models;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Nfo;

namespace Javbuddy.Services.Api;

/// <summary>The fields an add's answer has about the metadata it found (see <see cref="MovieDetail"/>).</summary>
public sealed record AddedMetadata(bool Found, AddedMetadataSource? Source, string? Error);

// Movie write mapping (ApiMovieWriteContracts.cs), and the PATCH bodies, read field by field so a field left out (keep
// it) and a field sent as null (clear it) differ.
public static partial class ApiMappers
{
    // The PATCH bodies' errors that offer null. The MCP tools word them differently (McpErrorWording).
    public const string ReleaseDateInvalid = "releaseDate must be a date (\"2024-05-01\") or null.";
    public static readonly string VrTypeInvalid = $"vrType must be null (flat video) or one of: {string.Join(", ", VrFormat.All)}.";

    public static MovieBulkEditResponse ToMovieBulkEditResponse(MovieBulkEditOutcome outcome) =>
        new([.. outcome.Results.Select(r => new MovieBulkEditItem(r.MovieId, r.Success, RedactPaths(r.ErrorMessage), r.Changed, r.AddedTagIds, r.RemovedTagIds, r.Warning))]);

    public static MovieRescan ToMovieRescan(int movieId, MovieRescanResult result) => new(
        movieId,
        result.LocalFound,
        result.MediaInfoProbed,
        result.NfoApplied,
        result.NfoUnreadable,
        result.ExternalMetadataApplied,
        result.ActorsSynchronized,
        result.JellyfinLinked,
        result.TrickplayQueued,
        RedactPaths(result.Message),
        result.MetadataSkipped);

    /// <summary>What an add found, for its answer. A movie that got no metadata always has a reason.</summary>
    public static AddedMetadata ToAddedMetadata(MovieAddResult added) => added.MetadataSource switch
    {
        MovieMetadataSource.Library => new(true, AddedMetadataSource.Library, null),
        MovieMetadataSource.Javinizer => new(true, AddedMetadataSource.Javinizer, null),
        _ => new(false, null, added.MetadataFound ? NoNfoInFolder : RedactPaths(added.MetadataError) ?? NoMetadataReturned),
    };

    public const string NoNfoInFolder = "The movie's library folder has no .nfo, and javinizer-go isn't asked for a movie that has a folder.";
    private const string NoMetadataReturned = "javinizer-go returned no metadata.";

    public static NfoPushJob ToNfoPushJob(NfoDriftPushJob job) => new(
        job.Id,
        job.EndedAt is null ? TaskRunStatus.Running : job.Result is null ? TaskRunStatus.Failed : TaskRunStatus.Succeeded,
        job.MovieCount,
        job.IncludeExternal,
        job.StartedAt,
        job.EndedAt,
        job.Processed,
        job.Result?.Written,
        job.Result?.SkippedExternal,
        job.Result?.StillDrifting,
        job.Result?.Failed,
        RedactPaths(job.ErrorMessage));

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

    /// <summary>The movie's metadata as it is, for an edit to start from.</summary>
    public static MovieMetadataUpdate ToMetadataUpdate(Movie movie) => new(
        movie.Title,
        movie.MetaTitle,
        movie.MetaOriginalTitle,
        movie.MetaReleaseDate,
        movie.MetaStudio,
        movie.MetaLabel,
        movie.MetaSeries,
        movie.MetaDirector,
        movie.MetaDescription,
        movie.ContentType);

    /// <summary>Overlays a PATCH /movies/{id}/metadata body onto <paramref name="current"/>: a field left out keeps its
    /// value, a text field or <c>releaseDate</c> sent as null or "" is cleared, and <c>contentType</c> changes only when
    /// sent (it can't be cleared). Field names match ignoring case. False, with <paramref name="errors"/> keyed by
    /// field, for a body that isn't an object, holds no field, or has an unknown field, a value of the wrong type
    /// or a new text that <see cref="MovieTexts"/> refuses.</summary>
    public static bool TryReadMetadataPatch(JsonElement body, Movie current, out MovieMetadataUpdate update, out Dictionary<string, string[]> errors)
    {
        errors = [];
        // Without the content type, which only changes when the body names it.
        update = ToMetadataUpdate(current) with { ContentType = null };
        if (!IsNonEmptyObject(body, errors)) return false;

        foreach (var property in body.EnumerateObject())
        {
            var value = property.Value;
            var name = property.Name;
            switch (name.ToLowerInvariant())
            {
                case "manualtitle":
                    if (ReadMovieText(value, name, MovieTexts.ManualTitle, current.Title, errors, out var manualTitle)) update = update with { Title = manualTitle };
                    break;
                case "title":
                    if (ReadMovieText(value, name, MovieTexts.Title, MovieTexts.ShownTitle(current.MetaTitle, current.Title), errors, out var title)) update = update with { MetaTitle = title };
                    break;
                case "originaltitle":
                    if (ReadMovieText(value, name, MovieTexts.OriginalTitle, current.MetaOriginalTitle, errors, out var originalTitle)) update = update with { MetaOriginalTitle = originalTitle };
                    break;
                case "studio":
                    if (ReadMovieText(value, name, MovieTexts.Studio, current.MetaStudio, errors, out var studio)) update = update with { MetaStudio = studio };
                    break;
                case "label":
                    if (ReadMovieText(value, name, MovieTexts.Label, current.MetaLabel, errors, out var label)) update = update with { MetaLabel = label };
                    break;
                case "series":
                    if (ReadMovieText(value, name, MovieTexts.Series, current.MetaSeries, errors, out var series)) update = update with { MetaSeries = series };
                    break;
                case "director":
                    if (ReadMovieText(value, name, MovieTexts.Director, current.MetaDirector, errors, out var director)) update = update with { MetaDirector = director };
                    break;
                case "description":
                    if (ReadMovieText(value, name, MovieTexts.Description, current.MetaDescription, errors, out var description)) update = update with { MetaDescription = description };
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
                        errors[name] = [ReleaseDateInvalid];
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
        edit = new MovieFileEdit();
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
                    else if (value.ValueKind == JsonValueKind.String && value.GetString() is { } format && VrFormat.All.Contains(format))
                    {
                        edit = edit with { SetVrType = true, VrType = format };
                    }
                    else
                    {
                        errors[name] = [VrTypeInvalid];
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

    /// <summary><see cref="ReadText"/> for one of the movie's texts, which has to follow its rule unless it is what the movie
    /// has (<paramref name="saved"/>).</summary>
    private static bool ReadMovieText(JsonElement value, string name, MovieTextRule rule, string? saved, Dictionary<string, string[]> errors, out string? text)
    {
        if (!ReadText(value, name, errors, out text)) return false;
        if (rule.Refuse(text, saved) is not { } problem) return true;
        errors[name] = [$"{name} {problem}"];
        return false;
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
        if (value.ValueKind == JsonValueKind.String && ApiEnum.TryParseExact<ApiContentType>(value.GetString(), out var parsed))
        {
            return ToMovieContentType(parsed);
        }
        errors[name] = [$"contentType must be one of {string.Join(", ", ApiEnum.Names<ApiContentType>())}; it can't be cleared."];
        return null;
    }

    private static string UnknownField(IEnumerable<string> known) => $"Unknown field. The fields are {string.Join(", ", known)}.";
}

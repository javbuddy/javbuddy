using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Javbuddy.Services.Javinizer;

// Mirrors javinizer-go's internal/api/contracts package (ScrapeRequest,
// ScrapeResponse, MovieView, ActressView, GenreView, ErrorResponse).

public sealed class ScrapeRequestDto
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;
}

public sealed class ScrapeResponseDto
{
    [JsonPropertyName("cached")]
    public bool Cached { get; set; }

    [JsonPropertyName("movie")]
    public MovieViewDto? Movie { get; set; }

    [JsonPropertyName("sources_used")]
    public int SourcesUsed { get; set; }

    [JsonPropertyName("errors")]
    public List<string>? Errors { get; set; }
}

public sealed class MovieViewDto
{
    /// <summary>The human-facing release code (e.g. "MIAA-137") — confirmed live against both
    /// /api/v1/scrape and a real /api/v1/batch job result for the same title. This is what
    /// matches output.folder_format's "&lt;ID&gt;" token and the app's own Movie.Code, NOT the
    /// Code property below despite the name.</summary>
    [JsonPropertyName("id")]
    public string? Id { get; set; }

    /// <summary>javinizer-go's own internal identifier — an all-lowercase, dash-stripped slug
    /// (e.g. "miaa00137" for release code "MIAA-137"), confirmed live. Not the same thing as this
    /// app's Movie.Code — see Id above for the field that matches it.</summary>
    [JsonPropertyName("code")]
    public string? Code { get; set; }

    [JsonPropertyName("display_title")]
    public string? DisplayTitle { get; set; }

    [JsonPropertyName("title")]
    public string? Title { get; set; }

    [JsonPropertyName("original_title")]
    public string? OriginalTitle { get; set; }

    [JsonPropertyName("description")]
    public string? Description { get; set; }

    [JsonPropertyName("release_date")]
    public DateTime? ReleaseDate { get; set; }

    [JsonPropertyName("director")]
    public string? Director { get; set; }

    [JsonPropertyName("maker")]
    public string? Maker { get; set; }

    [JsonPropertyName("label")]
    public string? Label { get; set; }

    [JsonPropertyName("series")]
    public string? Series { get; set; }

    [JsonPropertyName("rating_score")]
    public double? RatingScore { get; set; }

    [JsonPropertyName("rating_votes")]
    public int? RatingVotes { get; set; }

    [JsonPropertyName("poster_url")]
    public string? PosterUrl { get; set; }

    [JsonPropertyName("cover_url")]
    public string? CoverUrl { get; set; }

    /// <summary>Only populated by the batch-job API (GET /api/v1/batch/{id}?include_data=true) —
    /// the plain scrape API has no cropped variant.</summary>
    [JsonPropertyName("cropped_poster_url")]
    public string? CroppedPosterUrl { get; set; }

    [JsonPropertyName("should_crop_poster")]
    public bool? ShouldCropPoster { get; set; }

    [JsonPropertyName("original_should_crop_poster")]
    public bool? OriginalShouldCropPoster { get; set; }

    [JsonPropertyName("poster_crop_bounds")]
    public CropBoundsDto? PosterCropBounds { get; set; }

    [JsonPropertyName("poster_crop_source_full")]
    public bool? PosterCropSourceFull { get; set; }

    [JsonPropertyName("original_poster_url")]
    public string? OriginalPosterUrl { get; set; }

    [JsonPropertyName("original_cover_url")]
    public string? OriginalCoverUrl { get; set; }

    [JsonPropertyName("actresses")]
    public List<ActressViewDto>? Actresses { get; set; }

    /// <summary>Version of the stored cast; javinizer-go requires it back on a PATCH that changes
    /// the cast (with the result's revision), or it rejects the edit with 409.</summary>
    [JsonPropertyName("cast_version")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CastVersion { get; set; }

    [JsonPropertyName("genres")]
    public List<GenreViewDto>? Genres { get; set; }

    [JsonPropertyName("release_year")]
    public int? ReleaseYear { get; set; }

    [JsonPropertyName("runtime")]
    public int? Runtime { get; set; }

    [JsonPropertyName("screenshot_urls")]
    public List<string>? ScreenshotUrls { get; set; }

    [JsonPropertyName("source_name")]
    public string? SourceName { get; set; }

    [JsonPropertyName("source_url")]
    public string? SourceUrl { get; set; }

    [JsonPropertyName("trailer_url")]
    public string? TrailerUrl { get; set; }

    /// <summary>Members javinizer-go sent that this DTO doesn't declare. javinizer-go's PATCH
    /// rebuilds the whole movie from the payload, so they must go back untouched or they're blanked.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}

public sealed class CropBoundsDto
{
    [JsonPropertyName("x")]
    public double X { get; set; }

    [JsonPropertyName("y")]
    public double Y { get; set; }

    [JsonPropertyName("width")]
    public double Width { get; set; }

    [JsonPropertyName("height")]
    public double Height { get; set; }

    [JsonPropertyName("source_aspect")]
    public double? SourceAspect { get; set; }

    /// <summary>Members javinizer-go sent that this DTO doesn't declare. javinizer-go's PATCH
    /// rebuilds the whole movie from the payload, so they must go back untouched or they're blanked.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}

public sealed class ActressViewDto
{
    [JsonPropertyName("id")]
    public int? Id { get; set; }

    [JsonPropertyName("dmm_id")]
    public int? DmmId { get; set; }

    [JsonPropertyName("first_name")]
    public string? FirstName { get; set; }

    [JsonPropertyName("last_name")]
    public string? LastName { get; set; }

    [JsonPropertyName("japanese_name")]
    public string? JapaneseName { get; set; }

    [JsonPropertyName("thumb_url")]
    public string? ThumbUrl { get; set; }

    [JsonPropertyName("aliases")]
    public string? Aliases { get; set; }

    // Round-tripped untouched so an unchanged actress compares equal on javinizer-go's side.
    [JsonPropertyName("name_key")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? NameKey { get; set; }

    [JsonPropertyName("verified")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Verified { get; set; }

    [JsonPropertyName("origin")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Origin { get; set; }

    [JsonPropertyName("thumb_edited")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? ThumbEdited { get; set; }

    /// <summary>Members javinizer-go sent that this DTO doesn't declare. javinizer-go's PATCH
    /// rebuilds the whole movie from the payload, so they must go back untouched or they're blanked.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}

public sealed class UpdateMovieRequestDto
{
    [JsonPropertyName("movie")]
    public MovieViewDto Movie { get; set; } = new();

    /// <summary>Compare-and-swap baseline: the <see cref="BatchFileResultDto.Revision"/> of every part of
    /// the movie, by result id. The PATCH saves all parts at once, and javinizer-go answers 409 when a part
    /// is at another revision or isn't listed. Its singular <c>expected_result_revision</c> covers one part
    /// only, so it refuses every edit of a multi-part movie; both came in the same release (1.5.2).</summary>
    [JsonPropertyName("expected_result_revisions")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, ulong>? ExpectedResultRevisions { get; set; }
}

/// <summary>Request body for POST /api/v1/batch/{id}/results/{resultId}/poster-from-url — the
/// dedicated endpoint javinizer-go's own review UI uses to change a poster. Unlike the generic
/// whole-movie PATCH, this downloads the image server-side and regenerates CroppedPosterUrl, which
/// the generic PATCH leaves stale (confirmed against the real javinizer-go source/instance).</summary>
public sealed class PosterFromUrlRequestDto
{
    [JsonPropertyName("url")]
    public string Url { get; set; } = "";
}

public sealed class GenreViewDto
{
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    /// <summary>Members javinizer-go sent that this DTO doesn't declare. javinizer-go's PATCH
    /// rebuilds the whole movie from the payload, so they must go back untouched or they're blanked.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}

/// <summary>javinizer-go's ErrorResponse (internal/api/contracts/system_types.go): a summary in
/// <c>error</c>, optional per-item details in <c>errors</c>, and a stable machine-readable
/// <c>code</c> (with <c>params</c> for localisation, unused here).</summary>
public sealed class ErrorResponseDto
{
    [JsonPropertyName("error")]
    public string? Error { get; set; }

    [JsonPropertyName("code")]
    public string? Code { get; set; }

    [JsonPropertyName("errors")]
    public List<string>? Errors { get; set; }

    /// <summary>The path asked for, sent only with the 404 for a route javinizer-go doesn't have.</summary>
    [JsonPropertyName("path")]
    public string? Path { get; set; }

    /// <summary>The summary followed by any detail lines ("summary: detail1; detail2"), or null
    /// when the body carried neither.</summary>
    public string? Describe()
    {
        var details = string.Join("; ", (Errors ?? []).Where(e => !string.IsNullOrWhiteSpace(e)));
        if (string.IsNullOrWhiteSpace(Error)) return details.Length > 0 ? details : null;
        return details.Length > 0 ? $"{Error}: {details}" : Error;
    }
}

// javinizer-go v1.5.1's batch-job API (sorting downloads).

/// <summary>The batch job's real lifecycle states. "completed" means scrape/match finished and
/// ready to review — it is NOT the same as "organized", the terminal state after a successful
/// /organize call. Kept as plain string constants (matching this file's other DTOs, which don't
/// use enums for API-shaped fields) rather than a C# enum, so callers compare against these
/// instead of hardcoding the raw JSON strings.</summary>
public static class JavinizerJobStatus
{
    public const string Pending = "pending";
    public const string Running = "running";
    public const string Completed = "completed";
    public const string Failed = "failed";
    public const string Cancelled = "cancelled";
    public const string Organized = "organized";
    public const string Reverted = "reverted";
}

public sealed class ScanRequestDto
{
    [JsonPropertyName("path")]
    public string Path { get; set; } = string.Empty;

    [JsonPropertyName("recursive")]
    public bool Recursive { get; set; }

    [JsonPropertyName("filter")]
    public string? Filter { get; set; }
}

public sealed class BrowseRequestDto
{
    [JsonPropertyName("path")]
    public string Path { get; set; } = string.Empty;
}

/// <summary>What is directly in one folder, also files that aren't videos. Unlike a scan it doesn't tell which movie a file is.</summary>
public sealed class BrowseResponseDto
{
    [JsonPropertyName("current_path")]
    public string CurrentPath { get; set; } = string.Empty;

    /// <summary>Empty for the root.</summary>
    [JsonPropertyName("parent_path")]
    public string? ParentPath { get; set; }

    [JsonPropertyName("items")]
    public List<FileInfoDto> Items { get; set; } = new();
}

public sealed class ScanResponseDto
{
    [JsonPropertyName("files")]
    public List<FileInfoDto> Files { get; set; } = new();

    [JsonPropertyName("count")]
    public int Count { get; set; }

    /// <summary>Paths of files the scan skipped (e.g. non-video, hidden) — verified against a
    /// real javinizer-go response as a string array, not the count the field name suggests.</summary>
    [JsonPropertyName("skipped")]
    public List<string>? Skipped { get; set; }
}

public sealed class FileInfoDto
{
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("path")]
    public string? Path { get; set; }

    [JsonPropertyName("is_dir")]
    public bool IsDir { get; set; }

    [JsonPropertyName("size")]
    public long Size { get; set; }

    [JsonPropertyName("mod_time")]
    public DateTime? ModTime { get; set; }

    [JsonPropertyName("movie_id")]
    public string? MovieId { get; set; }

    [JsonPropertyName("matched")]
    public bool Matched { get; set; }

    [JsonPropertyName("is_multi_part")]
    public bool IsMultiPart { get; set; }

    [JsonPropertyName("part_number")]
    public int? PartNumber { get; set; }

    [JsonPropertyName("part_suffix")]
    public string? PartSuffix { get; set; }
}

public sealed class BatchScrapeRequestDto
{
    [JsonPropertyName("files")]
    public List<string> Files { get; set; } = new();

    [JsonPropertyName("strict")]
    public bool Strict { get; set; }

    [JsonPropertyName("force")]
    public bool Force { get; set; }

    [JsonPropertyName("destination")]
    public string? Destination { get; set; }

    [JsonPropertyName("update")]
    public bool Update { get; set; }

    [JsonPropertyName("selected_scrapers")]
    public List<string>? SelectedScrapers { get; set; }

    [JsonPropertyName("preset")]
    public string? Preset { get; set; }

    [JsonPropertyName("scalar_strategy")]
    public string? ScalarStrategy { get; set; }

    [JsonPropertyName("array_strategy")]
    public string? ArrayStrategy { get; set; }

    [JsonPropertyName("operation_mode")]
    public string? OperationMode { get; set; }

    [JsonPropertyName("manual_inputs")]
    public Dictionary<string, string>? ManualInputs { get; set; }

    /// <summary>A profile's id or slug. javinizer-go answers 404 when it has no such profile.</summary>
    [JsonPropertyName("profile_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ProfileId { get; set; }
}

public sealed class BatchScrapeResponseDto
{
    [JsonPropertyName("job_id")]
    public string JobId { get; set; } = string.Empty;
}

public sealed class BatchJobResponseDto
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("status")]
    public string Status { get; set; } = string.Empty;

    [JsonPropertyName("total_files")]
    public int TotalFiles { get; set; }

    [JsonPropertyName("completed")]
    public int Completed { get; set; }

    [JsonPropertyName("failed")]
    public int Failed { get; set; }

    [JsonPropertyName("operation_count")]
    public int OperationCount { get; set; }

    [JsonPropertyName("reverted_count")]
    public int RevertedCount { get; set; }

    [JsonPropertyName("excluded")]
    public Dictionary<string, bool>? Excluded { get; set; }

    [JsonPropertyName("progress")]
    public double Progress { get; set; }

    [JsonPropertyName("destination")]
    public string? Destination { get; set; }

    [JsonPropertyName("files")]
    public List<string>? Files { get; set; }

    [JsonPropertyName("results")]
    public Dictionary<string, BatchFileResultDto>? Results { get; set; }

    [JsonPropertyName("started_at")]
    public DateTime? StartedAt { get; set; }

    [JsonPropertyName("completed_at")]
    public DateTime? CompletedAt { get; set; }

    [JsonPropertyName("operation_mode_override")]
    public string? OperationModeOverride { get; set; }

    [JsonPropertyName("persist_error")]
    public string? PersistError { get; set; }

    /// <summary>The job's profile was deleted, so javinizer-go applies its own settings to the job.</summary>
    [JsonPropertyName("profile_missing")]
    public bool ProfileMissing { get; set; }

    /// <summary>Whether the user left the file out; javinizer-go keys it by result id or by path.</summary>
    public bool IsExcluded(BatchFileResultDto result) =>
        Excluded is not null
        && ((!string.IsNullOrEmpty(result.ResultId) && Excluded.GetValueOrDefault(result.ResultId))
            || (!string.IsNullOrEmpty(result.FilePath) && Excluded.GetValueOrDefault(result.FilePath)));
}

/// <summary>javinizer-go's OperationListResponse (<c>GET /api/v1/jobs/{id}/operations</c>). Can be
/// empty for an organized job: javinizer-go doesn't always record what it did.</summary>
public sealed class JobOperationsResponseDto
{
    [JsonPropertyName("job_status")]
    public string JobStatus { get; set; } = string.Empty;

    [JsonPropertyName("operations")]
    public List<JobOperationDto>? Operations { get; set; }
}

public sealed class JobOperationDto
{
    [JsonPropertyName("id")]
    public long Id { get; set; }

    [JsonPropertyName("original_path")]
    public string OriginalPath { get; set; } = string.Empty;

    /// <summary>One of <see cref="JavinizerRevertStatus"/>, or "applied" / "noop" for a file left as it was organized.</summary>
    [JsonPropertyName("revert_status")]
    public string RevertStatus { get; set; } = string.Empty;
}

/// <summary>The javinizer-go <c>RevertStatusEnum</c> values of a file that isn't (surely) where organizing put it.</summary>
public static class JavinizerRevertStatus
{
    public const string Applied = "applied";
    public const string NoOp = "noop";
    public const string Reverted = "reverted";
    public const string Failed = "failed";
}

/// <summary>The javinizer-go <c>error_code</c> values of a file it refused to organize because of an actor conflict.</summary>
public static class JavinizerFileErrorCode
{
    public const string ActorConflict = "credit_conflict";
    public const string ActorConflictStatusUnavailable = "credit_status_unavailable";
}

/// <summary>What an <see cref="ActressConflictDto"/> is about.</summary>
public static class JavinizerConflictField
{
    public const string Name = "credited_name";
    public const string Photo = "reported_thumb_url";
    public const string Identity = "identity_link";
}

/// <summary>What <c>POST /api/v1/actresses/collisions/{id}/resolve</c> can do about a conflict.</summary>
public static class JavinizerConflictResolution
{
    /// <summary>The movie uses what javinizer-go has stored.</summary>
    public const string KeepKnown = "keep_identity";
    /// <summary>What was scraped replaces what javinizer-go has stored, and confirms an actress it wasn't sure about.</summary>
    public const string UseScraped = "adopt_canonical";
    /// <summary>As <see cref="KeepKnown"/>, and the scraped name becomes an alias.</summary>
    public const string AddAlias = "adopt_alias";
    /// <summary>The credit goes to another actress, who has to be a verified one.</summary>
    public const string Reassign = "reassign";
}

/// <summary>javinizer-go's collisionResponse (internal/api/actress/candidates.go): a scraped cast member that differs from
/// the actress it was linked to. While one is open, javinizer-go doesn't organize the movie.</summary>
public sealed class ActressConflictDto
{
    [JsonPropertyName("id")]
    public long Id { get; set; }

    /// <summary>One of <see cref="JavinizerConflictField"/>.</summary>
    [JsonPropertyName("field")]
    public string Field { get; set; } = "";

    [JsonPropertyName("reported_value")]
    public string ReportedValue { get; set; } = "";

    [JsonPropertyName("canonical_value")]
    public string CanonicalValue { get; set; } = "";

    [JsonPropertyName("allowed_resolutions")]
    public List<string>? AllowedResolutions { get; set; }

    [JsonPropertyName("current_actress_id")]
    public int CurrentActressId { get; set; }

    [JsonPropertyName("current_actress")]
    public ActressViewDto? CurrentActress { get; set; }
}

public sealed class ActressConflictListDto
{
    [JsonPropertyName("collisions")]
    public List<ActressConflictDto>? Conflicts { get; set; }
}

public sealed class ResolveActressConflictRequestDto
{
    [JsonPropertyName("resolution")]
    public string Resolution { get; set; } = "";

    [JsonPropertyName("target_actress_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? TargetActressId { get; set; }
}

public sealed class BatchFileResultDto
{
    /// <summary>Whether the file has its movie. One that only an actor conflict kept from being organized is "failed" in
    /// javinizer-go, but nothing is wrong with its match.</summary>
    [JsonIgnore]
    public bool IsMatched => Movie is not null
        && (Status != JavinizerJobStatus.Failed || ErrorCode is JavinizerFileErrorCode.ActorConflict or JavinizerFileErrorCode.ActorConflictStatusUnavailable);

    [JsonPropertyName("result_id")]
    public string ResultId { get; set; } = string.Empty;

    [JsonPropertyName("file_path")]
    public string? FilePath { get; set; }

    [JsonPropertyName("movie_id")]
    public string? MovieId { get; set; }

    [JsonPropertyName("status")]
    public string Status { get; set; } = string.Empty;

    [JsonPropertyName("error")]
    public string? Error { get; set; }

    [JsonPropertyName("error_code")]
    public string? ErrorCode { get; set; }

    /// <summary>What organizing did with the video. "skipped" (<see cref="IsSkipped"/>): the library already had one, and the
    /// user chose to keep that. No operation is recorded for it.</summary>
    [JsonPropertyName("video_outcome")]
    public string? VideoOutcome { get; set; }

    [JsonIgnore]
    public bool IsSkipped => VideoOutcome == "skipped";

    [JsonPropertyName("field_sources")]
    public JsonElement? FieldSources { get; set; }

    [JsonPropertyName("actress_sources")]
    public JsonElement? ActressSources { get; set; }

    [JsonPropertyName("movie")]
    public MovieViewDto? Movie { get; set; }

    [JsonPropertyName("is_multi_part")]
    public bool IsMultiPart { get; set; }

    [JsonPropertyName("part_number")]
    public int? PartNumber { get; set; }

    [JsonPropertyName("part_suffix")]
    public string? PartSuffix { get; set; }

    [JsonPropertyName("started_at")]
    public DateTime? StartedAt { get; set; }

    [JsonPropertyName("ended_at")]
    public DateTime? EndedAt { get; set; }

    /// <summary>Server-managed update counter, sent back in expected_result_revisions on a PATCH
    /// (javinizer-go requires it, with the movie's cast_version, for a cast change).</summary>
    [JsonPropertyName("revision")]
    public ulong? Revision { get; set; }
}

/// <summary>javinizer-go's ReviewApplyOverrides: a field that is set overrides the server's configuration, even with
/// false, and a null one leaves it alone.</summary>
public sealed class ReviewApplyOverridesDto
{
    [JsonPropertyName("destination")]
    public string? Destination { get; set; }

    [JsonPropertyName("operation_mode")]
    public string? OperationMode { get; set; }

    [JsonPropertyName("preset")]
    public string? Preset { get; set; }

    [JsonPropertyName("scalar_strategy")]
    public string? ScalarStrategy { get; set; }

    [JsonPropertyName("array_strategy")]
    public string? ArrayStrategy { get; set; }

    [JsonPropertyName("force_overwrite")]
    public bool? ForceOverwrite { get; set; }

    [JsonPropertyName("overwrite_existing_media")]
    public bool? OverwriteExistingMedia { get; set; }

    [JsonPropertyName("preserve_nfo")]
    public bool? PreserveNfo { get; set; }

    [JsonPropertyName("skip_nfo")]
    public bool? SkipNfo { get; set; }

    [JsonPropertyName("skip_download")]
    public bool? SkipDownload { get; set; }
}

/// <summary>Shared by both POST /batch/{id}/results/{resultId}/preview and POST
/// /batch/{id}/organize — the two request bodies are structurally identical.</summary>
public sealed class OrganizePreviewRequestDto
{
    [JsonPropertyName("destination")]
    public string? Destination { get; set; }

    [JsonPropertyName("copy_only")]
    public bool CopyOnly { get; set; }

    [JsonPropertyName("link_mode")]
    public string? LinkMode { get; set; }

    [JsonPropertyName("operation_mode")]
    public string? OperationMode { get; set; }

    [JsonPropertyName("overrides")]
    public ReviewApplyOverridesDto? Overrides { get; set; }

    [JsonPropertyName("skip_nfo")]
    public bool SkipNfo { get; set; }

    [JsonPropertyName("skip_download")]
    public bool SkipDownload { get; set; }

    /// <summary>The files to organize. Without it, javinizer-go skips every file an earlier attempt marked as failed; with
    /// it, every file that isn't listed. Omitted when null.</summary>
    [JsonPropertyName("retry_file_paths")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? RetryFilePaths { get; set; }

    /// <summary>Unsaved-edits override, honored only by the per-result preview endpoint
    /// (javinizer-go OrganizePreviewRequest.Movie): the sort editor's live preview.
    /// Omitted when null, so organize requests are unchanged.</summary>
    [JsonPropertyName("movie")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MovieViewDto? Movie { get; set; }
}

public sealed class OrganizePreviewResponseDto
{
    [JsonPropertyName("folder_name")]
    public string? FolderName { get; set; }

    [JsonPropertyName("file_name")]
    public string? FileName { get; set; }

    [JsonPropertyName("subfolder_path")]
    public string? SubfolderPath { get; set; }

    [JsonPropertyName("full_path")]
    public string? FullPath { get; set; }

    [JsonPropertyName("video_files")]
    public List<string>? VideoFiles { get; set; }

    [JsonPropertyName("nfo_path")]
    public string? NfoPath { get; set; }

    [JsonPropertyName("nfo_paths")]
    public List<string>? NfoPaths { get; set; }

    [JsonPropertyName("poster_path")]
    public string? PosterPath { get; set; }

    [JsonPropertyName("fanart_path")]
    public string? FanartPath { get; set; }

    [JsonPropertyName("extrafanart_path")]
    public string? ExtraFanartPath { get; set; }

    [JsonPropertyName("screenshots")]
    public List<string>? Screenshots { get; set; }

    [JsonPropertyName("trailer_path")]
    public string? TrailerPath { get; set; }

    [JsonPropertyName("source_path")]
    public string? SourcePath { get; set; }

    [JsonPropertyName("operation_mode")]
    public string? OperationMode { get; set; }
}

public sealed class BatchRescrapeRequestDto
{
    [JsonPropertyName("force")]
    public bool Force { get; set; }

    [JsonPropertyName("selected_scrapers")]
    public List<string>? SelectedScrapers { get; set; }

    [JsonPropertyName("manual_search_input")]
    public string? ManualSearchInput { get; set; }

    [JsonPropertyName("preset")]
    public string? Preset { get; set; }

    [JsonPropertyName("scalar_strategy")]
    public string? ScalarStrategy { get; set; }

    [JsonPropertyName("array_strategy")]
    public string? ArrayStrategy { get; set; }
}

public sealed class JavinizerVersionResponseDto
{
    [JsonPropertyName("current")]
    public string? Current { get; set; }

    [JsonPropertyName("version")]
    public string? Version { get; set; }

    [JsonIgnore]
    public string? EffectiveVersion => !string.IsNullOrWhiteSpace(Current) ? Current : Version;
}

/// <summary>Response of GET /api/v1/batch/{id}/results/{resultId}/sources: each scraper's raw
/// result for the movie (javinizer-go contracts.SourceResultsResponse), compared in the sort
/// editor's source viewer.</summary>
public sealed class SourceResultsResponseDto
{
    [JsonPropertyName("results")]
    public List<ScraperSourceResultDto>? Results { get; set; }
}

/// <summary>The subset of javinizer-go's models.ScraperResult the sort editor compares.</summary>
public sealed class ScraperSourceResultDto
{
    [JsonPropertyName("source")]
    public string Source { get; set; } = "";

    [JsonPropertyName("title")]
    public string? Title { get; set; }

    [JsonPropertyName("original_title")]
    public string? OriginalTitle { get; set; }

    [JsonPropertyName("description")]
    public string? Description { get; set; }

    [JsonPropertyName("release_date")]
    public DateTime? ReleaseDate { get; set; }

    [JsonPropertyName("runtime")]
    public int? Runtime { get; set; }

    [JsonPropertyName("director")]
    public string? Director { get; set; }

    [JsonPropertyName("maker")]
    public string? Maker { get; set; }

    [JsonPropertyName("label")]
    public string? Label { get; set; }

    [JsonPropertyName("series")]
    public string? Series { get; set; }

    [JsonPropertyName("actresses")]
    public List<ActressViewDto>? Actresses { get; set; }

    [JsonPropertyName("genres")]
    public List<string>? Genres { get; set; }
}

/// <summary>Request body for POST /api/v1/batch/{id}/results/{resultId}/field-override: take one
/// field's value from a named source (javinizer-go contracts.FieldOverrideRequest).</summary>
public sealed class FieldOverrideRequestDto
{
    [JsonPropertyName("field")]
    public string Field { get; set; } = "";

    [JsonPropertyName("source")]
    public string Source { get; set; } = "";
}

public sealed class FieldOverrideResponseDto
{
    [JsonPropertyName("movie")]
    public MovieViewDto? Movie { get; set; }

    [JsonPropertyName("field_sources")]
    public Dictionary<string, string>? FieldSources { get; set; }

    [JsonPropertyName("actress_sources")]
    public Dictionary<string, string>? ActressSources { get; set; }
}

/// <summary>One entry of GET /api/v1/scrapers (javinizer-go contracts.ScraperInfo).</summary>
public sealed class ScraperInfoDto
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("display_title")]
    public string? DisplayTitle { get; set; }

    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; }
}

public sealed class AvailableScrapersResponseDto
{
    [JsonPropertyName("scrapers")]
    public List<ScraperInfoDto>? Scrapers { get; set; }
}

/// <summary>Request body for POST /api/v1/batch/{id}/results/{resultId}/poster-crop: pixel bounds
/// on the full-size source javinizer-go measures (temp/posters/{job}/{movieId}-full.jpg). The
/// manual crop replaces the scraper auto-crop (javinizer-go contracts.PosterCropRequest).</summary>
public sealed class PosterCropRequestDto
{
    [JsonPropertyName("x")]
    public int X { get; set; }

    [JsonPropertyName("y")]
    public int Y { get; set; }

    [JsonPropertyName("width")]
    public int Width { get; set; }

    [JsonPropertyName("height")]
    public int Height { get; set; }
}

public sealed class PosterCropResponseDto
{
    [JsonPropertyName("cropped_poster_url")]
    public string? CroppedPosterUrl { get; set; }

    [JsonPropertyName("poster_crop_bounds")]
    public CropBoundsDto? PosterCropBounds { get; set; }

    [JsonPropertyName("should_crop_poster")]
    public bool ShouldCropPoster { get; set; }
}

// GET /api/v1/config (internal/api/system: the redacted config.Config) — only the api.security
// block is read here; PUT /api/v1/config/security takes the operator-editable subset of it
// (SecurityUpdateRequest), with all four fields required.

public sealed class JavinizerConfigDto
{
    [JsonPropertyName("api")]
    public JavinizerApiConfigDto? Api { get; set; }
}

public sealed class JavinizerApiConfigDto
{
    [JsonPropertyName("security")]
    public JavinizerSecurityConfigDto? Security { get; set; }
}

public sealed class JavinizerSecurityConfigDto
{
    [JsonPropertyName("allowed_directories")]
    public List<string> AllowedDirectories { get; set; } = [];

    [JsonPropertyName("denied_directories")]
    public List<string> DeniedDirectories { get; set; } = [];

    [JsonPropertyName("allow_unc")]
    public bool AllowUnc { get; set; }

    [JsonPropertyName("allowed_unc_servers")]
    public List<string> AllowedUncServers { get; set; } = [];

    /// <summary>javinizer-go serialises an unset list as <c>null</c> (seen live for
    /// <c>allowed_unc_servers</c>), which overwrites the defaults above.</summary>
    public JavinizerSecurityConfigDto WithoutNulls()
    {
        AllowedDirectories ??= [];
        DeniedDirectories ??= [];
        AllowedUncServers ??= [];
        return this;
    }
}

public sealed class JavinizerSecurityResponseDto
{
    [JsonPropertyName("security")]
    public JavinizerSecurityConfigDto? Security { get; set; }
}

// Profiles (internal/api/profile): named config overrides a batch job can use instead of the plain config.

/// <summary>A profile, both as javinizer-go returns it and as it takes it. Updating one (<c>PUT</c>) replaces all of it, so
/// everything it can hold is here, with <see cref="Overrides"/> as raw JSON to send back settings Javbuddy doesn't know.</summary>
public sealed class JavinizerProfileDto
{
    [JsonPropertyName("id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Id { get; set; }

    [JsonPropertyName("slug")]
    public string Slug { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("description")]
    public string Description { get; set; } = string.Empty;

    [JsonPropertyName("source_dir")]
    public string SourceDir { get; set; } = string.Empty;

    [JsonPropertyName("destination_dir")]
    public string DestinationDir { get; set; } = string.Empty;

    [JsonPropertyName("default_apply_plan")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonNode? DefaultApplyPlan { get; set; }

    [JsonPropertyName("selected_scrapers")]
    public List<string>? SelectedScrapers { get; set; }

    [JsonPropertyName("overrides")]
    public JsonObject? Overrides { get; set; }
}

public sealed class UpdateJobProfileRequestDto
{
    [JsonPropertyName("profile_id")]
    public string ProfileId { get; set; } = string.Empty;
}

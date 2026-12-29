namespace Javbuddy.Services.ActorEnrichment;

public sealed record ActorEnrichmentContext(
    int ActorId,
    string DisplayName,
    string? FirstName,
    string? LastName,
    string? JapaneseNameKanji,
    string? JapaneseNameKana,
    IReadOnlyList<string> ExistingAliases,
    IReadOnlyList<string> LinkedMovieCodes,
    string? JellyfinPersonId = null,
    int? R18DevId = null,
    string? R18DevName = null)
{
    /// <summary>The batch run this lookup belongs to, whose loaded data it may reuse; null for a single-actor run.</summary>
    public ActorEnrichmentRunCache? RunCache { get; init; }
}

public sealed class ActorMetadataResult
{
    public string SourceName { get; set; } = string.Empty;
    public string? FirstName { get; set; }
    public string? LastName { get; set; }
    public string? JapaneseNameKanji { get; set; }
    public string? JapaneseNameKana { get; set; }
    public List<string> Aliases { get; set; } = new();
    public string? JellyfinPersonId { get; set; }
    public int? R18DevId { get; set; }
    public string? R18DevName { get; set; }

    // Biographical fields
    public DateTime? BirthDate { get; set; }
    public int? HeightCm { get; set; }
    public string? CupSize { get; set; }
    public int? Bust { get; set; }
    public int? Waist { get; set; }
    public int? Hips { get; set; }
    public string? Measurements { get; set; }
    public bool? IsRetired { get; set; }
}

public sealed class ActorEnrichmentOptions
{
    /// <summary>Specific source to use (e.g. "Local"), or null to run all available sources in priority order.</summary>
    public string? Source { get; set; }

    /// <summary>Whether to overwrite fields that already contain non-empty values (default: false).</summary>
    public bool OverwriteExisting { get; set; }

    /// <summary>Whether to refresh the cached WebP avatar after enrichment (default: true).</summary>
    public bool RefreshImageCache { get; set; } = true;
}

public sealed record ActorEnrichmentResult(
    bool Success,
    string? ErrorMessage = null,
    string? SourceName = null,
    int FieldsUpdated = 0,
    IReadOnlyList<string>? UpdatedFieldNames = null,
    IReadOnlyList<string>? AddedAliases = null,
    bool ImageRefreshed = false,
    bool Blocked = false,
    IReadOnlyList<string>? SkippedAliases = null,
    bool SourceFailed = false)
{
    public static ActorEnrichmentResult Ok(
        string sourceName,
        int fieldsUpdated,
        IReadOnlyList<string> updatedFieldNames,
        IReadOnlyList<string> addedAliases,
        bool imageRefreshed,
        IReadOnlyList<string>? skippedAliases = null) =>
        new(true, null, sourceName, fieldsUpdated, updatedFieldNames, addedAliases, imageRefreshed, SkippedAliases: skippedAliases);

    public static ActorEnrichmentResult Fail(string error) =>
        new(false, error);

    /// <summary>A source could not be reached because the site served a bot challenge.</summary>
    public static ActorEnrichmentResult BlockedBy(string error) =>
        new(false, error, Blocked: true);

    /// <summary>A source could not be reached, or answered with an error or an unknown page, so whether it knows the
    /// actor is open.</summary>
    public static ActorEnrichmentResult SourceFailure(string error) =>
        new(false, error, SourceFailed: true);
}

public sealed record ActorBatchEnrichmentResult(
    int TotalProcessed,
    int Succeeded,
    int Failed,
    int TotalFieldsUpdated,
    int Blocked = 0,
    int SourceFailed = 0)
{
    /// <summary>The one-line outcome shown in the activity feed and a source's last-batch summary.</summary>
    public string Summary
    {
        get
        {
            var text = $"Enriched {Succeeded} of {TotalProcessed} actors ({TotalFieldsUpdated} fields updated).";
            if (Blocked > 0) text += $" {Blocked} blocked by Cloudflare — configure a challenge solver.";
            if (SourceFailed > 0) text += $" {SourceFailed} not looked up because the source failed — see the log, and try again later.";
            return text;
        }
    }
}

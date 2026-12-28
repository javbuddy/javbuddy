using System.ComponentModel.DataAnnotations;

namespace Javbuddy.Models;

/// <summary>Single-row settings for sorting downloads unattended. Each switch can be overridden by its
/// <c>AutomaticSorting__&lt;Field&gt;</c> environment variable (see AutomaticSortEnvConfig).</summary>
public sealed class AutomaticSortSettings
{
    public int Id { get; set; }

    /// <summary>Look up the movie of a download as soon as it finishes. Moves nothing.</summary>
    public bool PrepareFinished { get; set; } = true;

    /// <summary>Sort a download by itself once every check passes.</summary>
    public bool SortWhenReady { get; set; }

    /// <summary>Path of the destination alias that downloads are looked up for; null for the first one.</summary>
    [StringLength(1000)]
    public string? Destination { get; set; }

    /// <summary>Leave a movie that is already in the library to the user.</summary>
    public bool OnlyMissingMovies { get; set; } = true;

    /// <summary>What "Delete the download afterwards" starts with, for every sort.</summary>
    public bool DeleteAfterSorting { get; set; }

    /// <summary>Indexers whose downloads are neither sorted nor deleted unattended, because they have to keep seeding.</summary>
    public List<string> ExcludedIndexers { get; set; } = [];

    /// <summary>The trackers whose torrents keep seeding after sorting. The library then gets copies of their files.</summary>
    public List<SeedRule> SeedRules { get; set; } = [];
}

/// <summary>How long torrents of a tracker keep seeding. With a ratio and days, whichever is reached first.</summary>
public sealed record SeedRule
{
    /// <summary>The indexer's name as Prowlarr has it, or the tracker's host.</summary>
    public string Tracker { get; set; } = "";

    public double? Ratio { get; set; }

    public int? Days { get; set; }
}

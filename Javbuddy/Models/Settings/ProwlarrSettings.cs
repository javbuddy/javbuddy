using System.ComponentModel.DataAnnotations;
using Javbuddy.Services.Infrastructure;

namespace Javbuddy.Models;

/// <summary>Single-row settings for connecting to a Prowlarr instance.</summary>
public sealed class ProwlarrSettings : IHasConnectionUrls
{
    public int Id { get; set; }

    [StringLength(500)]
    public string? BaseUrl { get; set; }

    [StringLength(500)]
    public string? ExternalUrl { get; set; }

    [StringLength(200)]
    public string? ApiKey { get; set; }

    /// <summary>Search for releases of the wanted movies in the background. Off by default: it uses the indexers' limits.</summary>
    public bool SearchWantedMovies { get; set; }

    /// <summary>How long after one run of that search the next one starts.</summary>
    [Range(1, 168)]
    public int SearchIntervalHours { get; set; } = 1;

    /// <summary>The most movies one run searches on their own; with 0 it only reads the newest releases.</summary>
    [Range(0, 100)]
    public int SearchesPerRun { get; set; } = 10;

    /// <summary>The seeders a release needs to count as available.</summary>
    [Range(1, 1000, ErrorMessage = "Minimum seeders must be a number from 1 to 1000.")]
    public int MinimumSeeders { get; set; } = 1;

    /// <summary>The Prowlarr indexers that search uses, by name; all of them when empty.</summary>
    public List<string> SearchIndexers { get; set; } = [];

    /// <summary>How often a movie is searched again while nothing is found.</summary>
    public WantedSearchAgain SearchAgain { get; set; } = WantedSearchAgain.LessOften;
}

/// <summary>How often the search for wanted movies searches a movie again while nothing is found.</summary>
public enum WantedSearchAgain
{
    /// <summary>Daily for two weeks, then weekly, and monthly after about three months.</summary>
    LessOften,
    Daily,
    Weekly,
    Monthly,
}

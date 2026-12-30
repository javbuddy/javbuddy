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
}

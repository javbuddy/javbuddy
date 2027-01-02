using Javbuddy.Services.Common;

namespace Javbuddy.Services.Prowlarr;

/// <summary>Finds a wanted movie's releases among many: the ones with the movie's code (<see cref="ReleaseTitle"/>) and enough
/// seeders. A text search also returns other movies. Each title's code is worked out once, however many movies are looked up.</summary>
public sealed class WantedReleaseMatcher
{
    private readonly List<ReleaseResourceDto> seeded;
    private readonly ILookup<string?, ReleaseResourceDto> byKey;

    public WantedReleaseMatcher(IEnumerable<ReleaseResourceDto> releases, int minimumSeeders = 1)
    {
        seeded = [.. releases.Where(r => r.Seeders >= minimumSeeders)];
        byKey = seeded.ToLookup(r => ReleaseTitle.GetKey(r.Title));
    }

    public IReadOnlyList<ReleaseResourceDto> For(string code) =>
        ReleaseFileRules.GetMovieKey(code) is { } key ? [.. byKey[key]] : [.. seeded.Where(r => ReleaseTitle.Contains(r.Title, code))];
}

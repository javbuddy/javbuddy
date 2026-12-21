using Javbuddy.Services.Actors;
using NSubstitute;

namespace Javbuddy.Tests.TestSupport;

/// <summary>The Actors list's filtering, sorting and facets as they were before they moved into SQL: over every actor's
/// card, in memory. The reference <c>ActorListQueries</c> is compared with, and what the Actors page's component tests
/// run their fake <see cref="IActorService"/> on. Kept as it was, apart from a final <c>Id</c> tie-break so an order is
/// deterministic.</summary>
public static class LegacyActorList
{
    public static bool MatchesCard(ActorCardModel actor, string term)
    {
        var search = term.Trim();
        return actor.DisplayName.Contains(search, StringComparison.OrdinalIgnoreCase)
            || (actor.JapaneseNameKanji != null && actor.JapaneseNameKanji.Contains(search, StringComparison.OrdinalIgnoreCase))
            || (actor.JapaneseNameKana != null && actor.JapaneseNameKana.Contains(search, StringComparison.OrdinalIgnoreCase))
            || (actor.Aliases != null && actor.Aliases.Any(al => al.Contains(search, StringComparison.OrdinalIgnoreCase)));
    }

    public static IReadOnlyList<string> AvailableCupSizes(IEnumerable<ActorCardModel> actors)
    {
        var list = new HashSet<string>(ActorPhysicalAttributesHelper.StandardCupSizes, StringComparer.OrdinalIgnoreCase);
        foreach (var a in actors)
        {
            if (!string.IsNullOrWhiteSpace(a.CupSize))
            {
                list.Add(a.CupSize.Trim().ToUpperInvariant());
            }
        }
        return list.OrderBy(c => c.Length).ThenBy(c => c).ToList();
    }

    public static (int Min, int Max)? HeightBounds(IEnumerable<ActorCardModel> actors)
    {
        var heights = actors.Where(a => a.HeightCm.HasValue).Select(a => a.HeightCm!.Value).ToList();
        return heights.Count == 0 ? null : (heights.Min(), heights.Max());
    }

    /// <summary>What <c>GetActorListFacetsAsync</c> answers, over the full list.</summary>
    public static ActorListFacets Facets(IReadOnlyCollection<ActorCardModel> all, bool includeUnidentified)
    {
        var pool = includeUnidentified ? all.ToList() : all.Where(a => !a.IsPlaceholder).ToList();
        return new ActorListFacets(
            all.Count, all.Count(a => !a.IsPlaceholder),
            pool.Count(a => !a.HasImage), pool.Count(a => !a.HasMetadata), pool.Count(a => a.MovieCount == 0), pool.Count(a => a.MissingCount > 0),
            HeightBounds(pool), AvailableCupSizes(pool));
    }

    public static List<ActorCardModel> Apply(IEnumerable<ActorCardModel> actors, ActorListQuery q)
    {
        var query = actors;

        if (!q.ShowUnidentified) query = query.Where(a => !a.IsPlaceholder);
        if (!string.IsNullOrWhiteSpace(q.Text))
        {
            var search = q.Text;
            query = query.Where(a => MatchesCard(a, search));
        }

        if (q.Movies == ActorMovieFilter.HasMovies) query = query.Where(a => a.MovieCount > 0);
        else if (q.Movies == ActorMovieFilter.NoMovies) query = query.Where(a => a.MovieCount == 0);

        if (q.Photo == ActorPhotoFilter.HasPhoto) query = query.Where(a => a.HasImage);
        else if (q.Photo == ActorPhotoFilter.MissingPhoto) query = query.Where(a => !a.HasImage);

        if (q.Images == ActorImageFilter.HasImages) query = query.Where(a => a.ImageCount > 0);
        else if (q.Images == ActorImageFilter.NoImages) query = query.Where(a => a.ImageCount == 0);

        if (q.ContentTypes.Count > 0) query = query.Where(a => q.ContentTypes.Any(type => a.CountOf(type) > 0));
        if (q.ExcludedContentTypes.Count > 0) query = query.Where(a => !q.ExcludedContentTypes.Any(type => a.CountOf(type) > 0));

        if (q.JellyfinLinkedOnly) query = query.Where(a => a.HasJellyfin);
        if (q.FavoritesOnly) query = query.Where(a => a.IsFavorite);

        if (q.Status == ActorStatusFilter.ActiveOnly) query = query.Where(a => !a.IsRetired);
        else if (q.Status == ActorStatusFilter.RetiredOnly) query = query.Where(a => a.IsRetired);

        if (q.Transgender == ActorTransgenderFilter.TransgenderOnly) query = query.Where(a => a.IsTransgender);
        else if (q.Transgender == ActorTransgenderFilter.Exclude) query = query.Where(a => !a.IsTransgender);

        if (q.NoMetadataOnly) query = query.Where(a => !a.HasMetadata);
        if (q.MissingMoviesOnly) query = query.Where(a => a.MissingCount > 0);

        if (q.CupSizes.Count > 0)
        {
            var cups = new HashSet<string>(q.CupSizes, StringComparer.OrdinalIgnoreCase);
            query = query.Where(a => a.CupSize != null && cups.Contains(a.CupSize));
        }

        if (q.HeightMin is { } min && q.HeightMax is { } max)
        {
            query = query.Where(a => a.HeightCm.HasValue && a.HeightCm.Value >= min && a.HeightCm.Value <= max);
        }

        var ordered = (q.SortField, q.SortDescending) switch
        {
            ("name", false) => query.OrderBy(a => a.DisplayName),
            ("name", true) => query.OrderByDescending(a => a.DisplayName),
            ("movie_count", false) => query.OrderBy(a => a.MovieCount).ThenBy(a => a.DisplayName),
            ("movie_count", true) => query.OrderByDescending(a => a.MovieCount).ThenBy(a => a.DisplayName),
            ("image_count", false) => query.OrderBy(a => a.ImageCount).ThenBy(a => a.DisplayName),
            ("image_count", true) => query.OrderByDescending(a => a.ImageCount).ThenBy(a => a.DisplayName),
            ("recent", false) => query.OrderBy(a => a.CreatedAt).ThenBy(a => a.DisplayName),
            ("recent", true) => query.OrderByDescending(a => a.CreatedAt).ThenBy(a => a.DisplayName),
            ("favorites", false) => query.OrderBy(a => a.IsFavorite).ThenBy(a => a.DisplayName),
            ("favorites", true) => query.OrderByDescending(a => a.IsFavorite).ThenBy(a => a.DisplayName),
            ("height", false) => query.OrderBy(a => !a.HeightCm.HasValue).ThenBy(a => a.HeightCm).ThenBy(a => a.DisplayName),
            ("height", true) => query.OrderBy(a => !a.HeightCm.HasValue).ThenByDescending(a => a.HeightCm).ThenBy(a => a.DisplayName),
            ("age", false) => query.OrderBy(a => !a.Age.HasValue).ThenBy(a => a.Age).ThenBy(a => a.DisplayName),
            ("age", true) => query.OrderBy(a => !a.Age.HasValue).ThenByDescending(a => a.Age).ThenBy(a => a.DisplayName),
            ("censored", false) => query.OrderBy(a => a.CensoredCount).ThenBy(a => a.DisplayName),
            ("censored", true) => query.OrderByDescending(a => a.CensoredCount).ThenBy(a => a.DisplayName),
            ("uncensored", false) => query.OrderBy(a => a.UncensoredCount).ThenBy(a => a.DisplayName),
            ("uncensored", true) => query.OrderByDescending(a => a.UncensoredCount).ThenBy(a => a.DisplayName),
            ("decensored", false) => query.OrderBy(a => a.DecensoredCount).ThenBy(a => a.DisplayName),
            ("decensored", true) => query.OrderByDescending(a => a.DecensoredCount).ThenBy(a => a.DisplayName),
            ("owned", false) => query.OrderBy(a => a.OwnedCount).ThenBy(a => a.DisplayName),
            ("owned", true) => query.OrderByDescending(a => a.OwnedCount).ThenBy(a => a.DisplayName),
            ("missing", false) => query.OrderBy(a => a.MissingCount).ThenBy(a => a.DisplayName),
            ("missing", true) => query.OrderByDescending(a => a.MissingCount).ThenBy(a => a.DisplayName),
            ("cup_size", false) => query.OrderBy(a => a.CupSize is null).ThenBy(a => CupSizeRank(a)).ThenBy(a => a.DisplayName),
            ("cup_size", true) => query.OrderBy(a => a.CupSize is null).ThenByDescending(a => CupSizeRank(a)).ThenBy(a => a.DisplayName),
            _ => query.OrderBy(a => a.DisplayName)
        };
        return [.. ordered.ThenBy(a => a.Id)];
    }

    // Cup sizes aren't limited to a single letter, so plain alphabetical order would sort "AA" before "B": by length, then value.
    private static (int Length, string Value) CupSizeRank(ActorCardModel a) =>
        a.CupSize is null ? (0, "") : (a.CupSize.Length, a.CupSize);

    /// <summary>Makes <paramref name="service"/> answer the list's reads from <paramref name="cards"/> the old way, in memory.</summary>
    public static void Serve(IActorService service, IReadOnlyList<ActorCardModel> cards)
    {
        service.GetActorListFacetsAsync(Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(call => Facets([.. cards], call.ArgAt<bool>(0)));
        service.GetActorListPageAsync(Arg.Any<ActorListQuery>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var matches = Apply(cards, call.ArgAt<ActorListQuery>(0));
                return new ActorCardPage([.. matches.Skip(call.ArgAt<int>(1)).Take(call.ArgAt<int>(2))], matches.Count);
            });
    }
}

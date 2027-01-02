using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.LocalLibrary;
using Javbuddy.Services.Playback;
using Javbuddy.Services.Trickplay;

namespace Javbuddy.Services.Movies;

/// <summary>The Filter menu's predicates shared by the Movies grid (translated to SQL) and Actor
/// Detail (applied in memory to the actor's movies via AsQueryable), so both pages give the same
/// results for the same Filter menu choices. In memory, the movies need
/// MovieTags → Tag → ParentTag and Scenes loaded.</summary>
public static class MovieFilterPredicates
{
    /// <summary>Boundaries by width (height varies with aspect ratio, e.g. vertical/VR video); HD deliberately
    /// spans both 720p and 1080p as one bucket, matching the README's filter spec. Multi-select: a movie matches
    /// if its width falls in ANY of the checked buckets.</summary>
    public static IQueryable<Movie> WhereResolutions(IQueryable<Movie> query, IReadOnlyCollection<MovieResolutionFilterOption>? resolutions)
    {
        if (resolutions is not { Count: > 0 }) return query;

        var sd = resolutions.Contains(MovieResolutionFilterOption.Sd);
        var hd = resolutions.Contains(MovieResolutionFilterOption.Hd);
        var fourK = resolutions.Contains(MovieResolutionFilterOption.FourK);
        var eightK = resolutions.Contains(MovieResolutionFilterOption.EightK);
        return query.Where(m =>
            (sd && m.MediaWidth < 1280) ||
            (hd && m.MediaWidth >= 1280 && m.MediaWidth < 3840) ||
            (fourK && m.MediaWidth >= 3840 && m.MediaWidth < 7680) ||
            (eightK && m.MediaWidth >= 7680));
    }

    public static IQueryable<Movie> WhereScanTypes(IQueryable<Movie> query, IReadOnlyCollection<MovieScanTypeFilterOption>? scanTypes)
    {
        if (scanTypes is not { Count: > 0 }) return query;

        var progressive = scanTypes.Contains(MovieScanTypeFilterOption.Progressive);
        var interlaced = scanTypes.Contains(MovieScanTypeFilterOption.Interlaced);
        return query.Where(m =>
            (progressive && m.MediaScanType != null && m.MediaScanType.Trim().ToLower() == "progressive") ||
            (interlaced && m.MediaScanType != null && m.MediaScanType.Trim().ToLower() != "progressive"));
    }

    /// <summary>A movie matches when its content type is any of the selected ones.</summary>
    public static IQueryable<Movie> WhereContentTypes(IQueryable<Movie> query, IReadOnlyCollection<MovieContentType>? contentTypes) =>
        contentTypes is { Count: > 0 } ? query.Where(m => contentTypes.Contains(m.ContentType)) : query;

    /// <summary>A movie matches when its content type is none of the excluded ones.</summary>
    public static IQueryable<Movie> WhereNotContentTypes(IQueryable<Movie> query, IReadOnlyCollection<MovieContentType>? excluded) =>
        excluded is { Count: > 0 } ? query.Where(m => !excluded.Contains(m.ContentType)) : query;

    /// <summary>A movie matches when its files are in any of the selected libraries (root folders).</summary>
    public static IQueryable<Movie> WhereLibraries(IQueryable<Movie> query, IReadOnlyCollection<string>? libraries) =>
        libraries is { Count: > 0 } ? query.Where(m => m.LocalRootPath != null && libraries.Contains(m.LocalRootPath)) : query;

    /// <summary>In no excluded library; a movie in none, such as a Wanted one, stays.</summary>
    public static IQueryable<Movie> WhereNotLibraries(IQueryable<Movie> query, IReadOnlyCollection<string>? excluded) =>
        excluded is { Count: > 0 } ? query.Where(m => m.LocalRootPath == null || !excluded.Contains(m.LocalRootPath)) : query;

    public static IQueryable<Movie> WhereCodecs(IQueryable<Movie> query, IReadOnlyCollection<string>? codecs) =>
        codecs is { Count: > 0 } ? query.Where(m => m.MediaVideoCodec != null && codecs.Contains(m.MediaVideoCodec)) : query;

    /// <summary>A movie matches when its primary version has any of the selected VR / 3D formats, or with
    /// <see cref="VrFormat.Flat"/> selected, when it has a video without one. The <see cref="MovieFeatureFilterOption.Vr"/>
    /// feature is the same group's "any format", so it widens the selection here instead of narrowing it in <see cref="WhereFeatures"/>.</summary>
    public static IQueryable<Movie> WhereVrFormats(IQueryable<Movie> query, IReadOnlyCollection<string>? formats, IReadOnlyCollection<MovieFeatureFilterOption>? features)
    {
        var any = features?.Contains(MovieFeatureFilterOption.Vr) == true;
        var selected = formats ?? [];
        if (!any && selected.Count == 0) return query;

        var flat = selected.Contains(VrFormat.Flat);
        return query.Where(m =>
            (m.VrType != null && (any || selected.Contains(m.VrType))) ||
            (flat && m.VrType == null && m.LocalFileSizeBytes != null));
    }

    /// <summary>A movie matches when its studio is any of the selected ones: the whole name, ignoring case.</summary>
    public static IQueryable<Movie> WhereStudios(IQueryable<Movie> query, IReadOnlyCollection<string>? studios)
    {
        if (studios is not { Count: > 0 }) return query;
        if (IsInMemory(query))
        {
            var names = studios.ToHashSet(StringComparer.OrdinalIgnoreCase);
            return query.Where(m => m.MetaStudio != null && names.Contains(m.MetaStudio));
        }
        return query.Where(m => m.MetaStudio != null && studios.Contains(DbText.NoCase(m.MetaStudio)));
    }

    /// <summary>No excluded studio, matched as <see cref="WhereStudios"/> matches them; a movie without one stays.</summary>
    public static IQueryable<Movie> WhereNotStudios(IQueryable<Movie> query, IReadOnlyCollection<string>? excluded)
    {
        if (excluded is not { Count: > 0 }) return query;
        if (IsInMemory(query))
        {
            var names = excluded.ToHashSet(StringComparer.OrdinalIgnoreCase);
            return query.Where(m => m.MetaStudio == null || !names.Contains(m.MetaStudio));
        }
        return query.Where(m => m.MetaStudio == null || !excluded.Contains(DbText.NoCase(m.MetaStudio)));
    }

    // DbText only works inside an EF query.
    private static bool IsInMemory(IQueryable<Movie> query) => query.Provider is EnumerableQuery;

    /// <summary>Actress cup size / measurements / age for a movie: one linked actress must meet every
    /// criterion set. Age is her age on the movie's release date, or on <paramref name="today"/> when it has none.
    /// Cup size is the one she had on the release date, see <see cref="Javbuddy.Models.ActorCupSizePeriod"/>.</summary>
    public static IQueryable<Movie> WhereActorAttributes(IQueryable<Movie> query, ActorAttributeSelection selection, DateOnly today)
    {
        if (selection.IsEmpty) return query;

        var cups = selection.CupSizes.Count > 0 ? selection.CupSizes.Select(c => c.Trim().ToUpperInvariant()).ToList() : null;
        var (hMin, hMax) = (selection.Height.Min, selection.Height.Max);
        var (bMin, bMax) = (selection.Bust.Min, selection.Bust.Max);
        var (wMin, wMax) = (selection.Waist.Min, selection.Waist.Max);
        var (pMin, pMax) = (selection.Hips.Min, selection.Hips.Max);
        var hasAge = selection.Age.IsSet;
        var (ageLo, ageHi) = (selection.Age.Min ?? int.MinValue, selection.Age.Max ?? int.MaxValue);
        var todayDate = today.ToDateTime(TimeOnly.MinValue);
        var onlyTransgender = selection.Transgender == TransgenderFilter.Only;

        // Exclude is about the whole cast, not one actress: no linked actress is transgender.
        if (selection.Transgender == TransgenderFilter.Exclude)
        {
            query = query.Where(m => !m.MovieActors.Any(ma => ma.Actor.IsTransgender));
        }

        // Nothing but Exclude set: the cast check above is all there is, and a movie without cast must stay.
        if (selection.PerActressCriteria().IsEmpty) return query;

        return query.Where(m => m.MovieActors.Any(ma =>
            (!onlyTransgender || ma.Actor.IsTransgender) &&
            // The latest cup size period starting on or before the release, else the regular cup size.
            // Never "" in cups, so the ?? "" just keeps the in-memory evaluation null-safe.
            (cups == null || cups.Contains((ma.Actor.CupSizePeriods
                .Where(p => m.MetaReleaseDate != null && p.EffectiveFrom <= m.MetaReleaseDate)
                .OrderByDescending(p => p.EffectiveFrom)
                .Select(p => p.CupSize)
                .FirstOrDefault() ?? ma.Actor.CupSize ?? "").Trim().ToUpper())) &&
            (hMin == null || (ma.Actor.HeightCm != null && ma.Actor.HeightCm >= hMin)) &&
            (hMax == null || (ma.Actor.HeightCm != null && ma.Actor.HeightCm <= hMax)) &&
            (bMin == null || (ma.Actor.Bust != null && ma.Actor.Bust >= bMin)) &&
            (bMax == null || (ma.Actor.Bust != null && ma.Actor.Bust <= bMax)) &&
            (wMin == null || (ma.Actor.Waist != null && ma.Actor.Waist >= wMin)) &&
            (wMax == null || (ma.Actor.Waist != null && ma.Actor.Waist <= wMax)) &&
            (pMin == null || (ma.Actor.Hips != null && ma.Actor.Hips >= pMin)) &&
            (pMax == null || (ma.Actor.Hips != null && ma.Actor.Hips <= pMax)) &&
            (!hasAge || (ma.Actor.BirthDate != null &&
                ((m.MetaReleaseDate ?? todayDate).Year - ma.Actor.BirthDate.Value.Year - (((m.MetaReleaseDate ?? todayDate).Month < ma.Actor.BirthDate.Value.Month || ((m.MetaReleaseDate ?? todayDate).Month == ma.Actor.BirthDate.Value.Month && (m.MetaReleaseDate ?? todayDate).Day < ma.Actor.BirthDate.Value.Day)) ? 1 : 0)) >= ageLo &&
                ((m.MetaReleaseDate ?? todayDate).Year - ma.Actor.BirthDate.Value.Year - (((m.MetaReleaseDate ?? todayDate).Month < ma.Actor.BirthDate.Value.Month || ((m.MetaReleaseDate ?? todayDate).Month == ma.Actor.BirthDate.Value.Month && (m.MetaReleaseDate ?? todayDate).Day < ma.Actor.BirthDate.Value.Day)) ? 1 : 0)) <= ageHi))));
    }

    /// <summary>The actor-level criteria of <see cref="WhereActorAttributes(IQueryable{Movie}, ActorAttributeSelection, DateOnly)"/>
    /// except Cup Size and Age, which need the movie's release date (the scene wall adds them per scene).</summary>
    public static IQueryable<Actor> WhereActors(IQueryable<Actor> actors, ActorAttributeSelection selection)
    {
        if (!selection.Height.IsSet && !selection.Bust.IsSet && !selection.Waist.IsSet && !selection.Hips.IsSet && selection.Transgender != TransgenderFilter.Only) return actors;

        var (hMin, hMax) = (selection.Height.Min, selection.Height.Max);
        var (bMin, bMax) = (selection.Bust.Min, selection.Bust.Max);
        var (wMin, wMax) = (selection.Waist.Min, selection.Waist.Max);
        var (pMin, pMax) = (selection.Hips.Min, selection.Hips.Max);

        var onlyTransgender = selection.Transgender == TransgenderFilter.Only;

        return actors.Where(a =>
            (!onlyTransgender || a.IsTransgender) &&
            (hMin == null || (a.HeightCm != null && a.HeightCm >= hMin)) &&
            (hMax == null || (a.HeightCm != null && a.HeightCm <= hMax)) &&
            (bMin == null || (a.Bust != null && a.Bust >= bMin)) &&
            (bMax == null || (a.Bust != null && a.Bust <= bMax)) &&
            (wMin == null || (a.Waist != null && a.Waist >= wMin)) &&
            (wMax == null || (a.Waist != null && a.Waist <= wMax)) &&
            (pMin == null || (a.Hips != null && a.Hips >= pMin)) &&
            (pMax == null || (a.Hips != null && a.Hips <= pMax)));
    }

    /// <summary>OR within the NFO drift group, like Scan Type and Resolution.</summary>
    public static IQueryable<Movie> WhereNfoDriftKinds(IQueryable<Movie> query, IReadOnlyCollection<NfoDriftKind>? kinds) =>
        kinds is { Count: > 0 } ? query.Where(m => kinds.Contains(m.NfoDriftKind)) : query;

    /// <summary>Matched via the canonical Tags/MovieTags relation, not a MetaGenres substring check.
    /// Supports hierarchy rollup: a parent tag matches movies tagged with any of its
    /// subtags, and "Parent##Subtag" or the bare subtag name matches directly. A movie matches any
    /// selected genre, or with <paramref name="matchAll"/> every one of them.</summary>
    public static IQueryable<Movie> WhereGenres(IQueryable<Movie> query, IReadOnlyCollection<string>? genres, bool matchAll = false)
    {
        if (genres is not { Count: > 0 }) return query;

        if (matchAll)
        {
            foreach (var genre in genres) query = WhereGenres(query, [genre]);
            return query;
        }

        var (directNames, parentNames) = GenreNames(genres);
        return query.Where(m => m.MovieTags.Any(mt =>
            directNames.Contains(mt.Tag.Name) ||
            (mt.Tag.ParentTag != null && parentNames.Contains(mt.Tag.ParentTag.Name))));
    }

    /// <summary>None of the excluded genres, matched as <see cref="WhereGenres"/> matches them (a parent excludes its subtags).</summary>
    public static IQueryable<Movie> WhereNotGenres(IQueryable<Movie> query, IReadOnlyCollection<string>? excluded)
    {
        if (excluded is not { Count: > 0 }) return query;

        var (directNames, parentNames) = GenreNames(excluded);
        return query.Where(m => !m.MovieTags.Any(mt =>
            directNames.Contains(mt.Tag.Name) ||
            (mt.Tag.ParentTag != null && parentNames.Contains(mt.Tag.ParentTag.Name))));
    }

    private static (HashSet<string> DirectNames, HashSet<string> ParentNames) GenreNames(IReadOnlyCollection<string> genres)
    {
        var directNames = new HashSet<string>(genres, StringComparer.OrdinalIgnoreCase);
        var parentNames = new HashSet<string>(genres, StringComparer.OrdinalIgnoreCase);
        foreach (var genre in genres)
        {
            if (genre.Contains(Tag.HierarchyDelimiter))
            {
                directNames.Add(genre.Split(Tag.HierarchyDelimiter, 2)[1]);
            }
        }
        return (directNames, parentNames);
    }

    /// <summary>Every selected Features option must hold (AND across the group), except
    /// <see cref="MovieFeatureFilterOption.Vr"/>, which <see cref="WhereVrFormats"/> applies.</summary>
    /// <param name="now">The current UTC time, for <see cref="MovieFeatureFilterOption.SnoozedInCleanup"/>.</param>
    /// <param name="trickplaySets">The stored trickplay sets, for <see cref="MovieFeatureFilterOption.HasTrickplay"/>.</param>
    public static IQueryable<Movie> WhereFeatures(IQueryable<Movie> query, IReadOnlyCollection<MovieFeatureFilterOption>? features, DateTime now, IQueryable<TrickplaySet>? trickplaySets = null)
    {
        if (features is not { Count: > 0 }) return query;

        if (features.Contains(MovieFeatureFilterOption.HasTrickplay) && trickplaySets is not null)
        {
            query = TrickplayStore.WhereStored(query, trickplaySets);
        }

        if (features.Contains(MovieFeatureFilterOption.HasSubtitles))
        {
            // MediaHasSubtitleFile is a sidecar file (the common case for this library);
            // MediaSubtitleCount is a track embedded in the video container itself (rare, but a
            // movie could have both or either) — "has subtitles" means checking both.
            query = query.Where(m => m.MediaHasSubtitleFile || (m.MediaSubtitleCount != null && m.MediaSubtitleCount > 0));
        }
        if (features.Contains(MovieFeatureFilterOption.HasTrailers))
        {
            query = query.Where(m => m.MediaHasTrailerFile);
        }
        if (features.Contains(MovieFeatureFilterOption.MultipleVersions))
        {
            query = query.Where(m => m.FileCount > 1);
        }
        if (features.Contains(MovieFeatureFilterOption.UnmatchedActors))
        {
            query = query.Where(m => m.HasUnmatchedActors);
        }
        if (features.Contains(MovieFeatureFilterOption.MissingCast))
        {
            // Gated on MetaFetchedAt so a movie that simply hasn't had metadata fetched yet
            // (MetaActresses null for an unrelated reason) doesn't count as "no cast".
            // An unidentified performer is cast too, just not one the metadata names.
            query = query.Where(m => m.MetaFetchedAt != null && (m.MetaActresses == null || m.MetaActresses == "")
                && !m.MovieActors.Any(ma => ma.Actor.PlaceholderMovieId != null));
        }
        if (features.Contains(MovieFeatureFilterOption.MetadataIncomplete))
        {
            query = query.Where(m => m.MetaSourceName == LocalLibraryMetadataMapper.GeneratedSourceName);
        }
        if (features.Contains(MovieFeatureFilterOption.HasFavoriteScene))
        {
            query = query.Where(m => m.Scenes.Any(s => s.IsFavorite));
        }
        if (features.Contains(MovieFeatureFilterOption.Favorites))
        {
            query = query.Where(m => m.IsFavorite);
        }
        if (features.Contains(MovieFeatureFilterOption.HasFavoriteActor))
        {
            query = query.Where(m => m.MovieActors.Any(ma => ma.Actor.IsFavorite));
        }
        if (features.Contains(MovieFeatureFilterOption.HasRetiredActor))
        {
            query = query.Where(m => m.MovieActors.Any(ma => ma.Actor.IsRetired));
        }
        if (features.Contains(MovieFeatureFilterOption.HasUnidentifiedActor))
        {
            query = query.Where(m => m.MovieActors.Any(ma => ma.Actor.PlaceholderMovieId != null));
        }
        if (features.Contains(MovieFeatureFilterOption.NeverWatched))
        {
            query = query.Where(m => !m.Playbacks.AsQueryable().Any(PlaybackRules.IsPlay));
        }
        if (features.Contains(MovieFeatureFilterOption.UnplayableInBrowser))
        {
            query = BrowserPlayback.WhereUnplayable(query);
        }
        if (features.Contains(MovieFeatureFilterOption.BlacklistedFromCleanup))
        {
            query = query.Where(m => m.CleanupBlacklisted);
        }
        if (features.Contains(MovieFeatureFilterOption.SnoozedInCleanup))
        {
            query = query.Where(m => m.CleanupSnoozedUntil > now);
        }
        return query;
    }

    /// <summary>Released on <paramref name="from"/> or later and on <paramref name="to"/> or earlier, both days included; either
    /// may be left out. A movie without a release date never matches.</summary>
    public static IQueryable<Movie> WhereReleased(IQueryable<Movie> query, DateOnly? from, DateOnly? to, bool withoutReleaseDateIndex = false)
    {
        if (from is null && to is null) return query;

        // A stored date can have a time of day, so the last day ends where the next one begins. The calendar's last has no next.
        DateTime? before = to is { } last && last < DateOnly.MaxValue ? last.AddDays(1).ToDateTime(TimeOnly.MinValue) : null;
        return WhereReleaseDate(query, from?.ToDateTime(TimeOnly.MinValue), before, withoutReleaseDateIndex);
    }

    private static IQueryable<Movie> WhereReleaseDate(IQueryable<Movie> query, DateTime? from, DateTime? before, bool withoutReleaseDateIndex) =>
        // An index only serves the bare column, hence the fallback, which never decides anything: undated movies are
        // out either way. The null check comes last there, as EF drops the fallback once it knows there is a date.
        withoutReleaseDateIndex
            ? query.Where(m => (from == null || (m.MetaReleaseDate ?? DateTime.MinValue) >= from)
                && (before == null || (m.MetaReleaseDate ?? DateTime.MinValue) < before) && m.MetaReleaseDate != null)
            : query.Where(m => m.MetaReleaseDate != null
                && (from == null || m.MetaReleaseDate >= from) && (before == null || m.MetaReleaseDate < before));

    /// <summary>Each set range must hold (AND across ranges); a movie without the value doesn't match a set range. Cast size
    /// counts the linked (tracked) actors, not unmatched names.</summary>
    public static IQueryable<Movie> WhereRanges(IQueryable<Movie> query, MovieRangeSelection? ranges, bool withoutReleaseDateIndex = false)
    {
        if (ranges is null || ranges.IsEmpty) return query;

        if (ranges.ReleaseYear.IsSet)
        {
            // Whole years as date bounds rather than .Year, so SQLite compares the stored date directly. DateTime ends with
            // 9999, so that year or a later one is no upper bound; a year before 1 has no movies.
            DateTime? from = ranges.ReleaseYear.Min is { } y0 ? new DateTime(Math.Clamp(y0, 1, DateTime.MaxValue.Year), 1, 1) : null;
            DateTime? before = ranges.ReleaseYear.Max is { } y1 && y1 < DateTime.MaxValue.Year ? new DateTime(Math.Max(y1, 0) + 1, 1, 1) : null;
            query = WhereReleaseDate(query, from, before, withoutReleaseDateIndex);
        }
        if (ranges.RuntimeMinutes.IsSet)
        {
            var (min, max) = (ranges.RuntimeMinutes.Min, ranges.RuntimeMinutes.Max);
            query = query.Where(m => m.MetaRuntimeMinutes != null
                && (min == null || m.MetaRuntimeMinutes >= min) && (max == null || m.MetaRuntimeMinutes <= max));
        }
        if (ranges.BitrateMbps.IsSet)
        {
            long? min = ranges.BitrateMbps.Min * 1000L;
            long? below = (ranges.BitrateMbps.Max + 1L) * 1000;
            query = query.Where(m => (m.MediaVideoBitRateKbps ?? m.MediaOverallBitRateKbps) != null
                && (min == null || (m.MediaVideoBitRateKbps ?? m.MediaOverallBitRateKbps) >= min)
                && (below == null || (m.MediaVideoBitRateKbps ?? m.MediaOverallBitRateKbps) < below));
        }
        if (ranges.FileSizeGb.IsSet)
        {
            long? min = ranges.FileSizeGb.Min * MovieRangeOptions.BytesPerGb;
            long? below = (ranges.FileSizeGb.Max + 1L) * MovieRangeOptions.BytesPerGb;
            query = query.Where(m => m.LocalFileSizeBytes != null
                && (min == null || m.LocalFileSizeBytes >= min) && (below == null || m.LocalFileSizeBytes < below));
        }
        if (ranges.CastSize.IsSet)
        {
            var (min, max) = (ranges.CastSize.Min, ranges.CastSize.Max);
            query = query.Where(m => (min == null || m.MovieActors.Count >= min) && (max == null || m.MovieActors.Count <= max));
        }
        return query;
    }

    /// <summary>A movie's scene, highlight and apex counts each within their range (AND across kinds). An open end is no limit.</summary>
    public static IQueryable<Movie> WhereCounts(IQueryable<Movie> query, MovieCountSelection? counts)
    {
        if (counts is null) return query;

        var (sMin, sMax) = (counts.Scenes.Min, counts.Scenes.Max);
        var (hMin, hMax) = (counts.Highlights.Min, counts.Highlights.Max);
        var (aMin, aMax) = (counts.Apexes.Min, counts.Apexes.Max);
        if (counts.Scenes.IsSet)
        {
            query = query.Where(m => (sMin == null || m.Scenes.Count >= sMin) && (sMax == null || m.Scenes.Count <= sMax));
        }
        if (counts.Highlights.IsSet)
        {
            query = query.Where(m => (hMin == null || m.Highlights.Count >= hMin) && (hMax == null || m.Highlights.Count <= hMax));
        }
        if (counts.Apexes.IsSet)
        {
            query = query.Where(m => (aMin == null || m.Apexes.Count >= aMin) && (aMax == null || m.Apexes.Count <= aMax));
        }
        return query;
    }

    /// <summary>Genre filter options from linked (tag, parent) name pairs. A subtag contributes
    /// its parent (for rollup filtering) and its compound "Parent##Subtag" path. The dedupe is
    /// case-insensitive because Tags.Name's NOCASE unique index only folds ASCII case.</summary>
    public static List<string> BuildGenreOptions(IEnumerable<(string Name, string? ParentName)> linkedTags)
    {
        var genreNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, parentName) in linkedTags)
        {
            if (parentName != null)
            {
                genreNames.Add(parentName);
                genreNames.Add($"{parentName}{Tag.HierarchyDelimiter}{name}");
            }
            else
            {
                genreNames.Add(name);
            }
        }
        // Grouped by parent, the parent first and its subtags after it, so the filter menu can nest them: ordering by the
        // whole string would slip "Hair colour" between "Hair" and "Hair##Short".
        return genreNames
            .OrderBy(g => g.Split(Tag.HierarchyDelimiter, 2)[0], StringComparer.OrdinalIgnoreCase)
            .ThenBy(g => g.Contains(Tag.HierarchyDelimiter))
            .ThenBy(g => g, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}

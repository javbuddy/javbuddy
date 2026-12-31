namespace Javbuddy.Services.Statistics.Wrapped;

/// <summary>What kind of viewer the year makes: the one whose limit is exceeded most, or an all-rounder.</summary>
public static class ViewerTypes
{
    public static WrappedViewer? Of(WrappedInput input, IReadOnlyList<WrappedRhythm.Session> sessions)
    {
        var plays = input.Playbacks.Where(p => p.IsPlay).ToList();
        if (plays.Count + input.Playbacks.Count(p => p.IsClipPlay) < WrappedLimits.PlaysForType) return null;

        var seen = input.Earlier.Where(p => p.IsPlay).Select(p => p.Code).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // A play of a movie that isn't added was one seen before.
        var firstTime = plays.Count(p => seen.Add(p.Code));
        var first = plays.Count == 0 ? 0 : (double)firstTime / plays.Count;
        var fan = input.ActorSeconds(input.Playbacks).FirstOrDefault();
        var average = input.Seconds / sessions.Count;

        // Too few movie plays say nothing about how often one is seen again.
        var enoughPlays = plays.Count >= WrappedLimits.PlaysForType / 2;
        (ViewerType Type, double Share, double Limit)[] types =
        [
            (ViewerType.NightOwl, WrappedRhythm.Night(WrappedRhythm.Hours(input.Playbacks)) / input.Seconds, 0.4),
            (ViewerType.Weekender, WrappedRhythm.Weekend(input.Playbacks) / input.Seconds, 0.5),
            (ViewerType.Rewatcher, enoughPlays ? 1 - first : 0, 0.4),
            // Without a history everything is a first time.
            (ViewerType.Explorer, enoughPlays && input.HasHistory ? first : 0, 0.7),
            (ViewerType.ClipLooper, input.Playbacks.Where(p => p.IsClip).Sum(p => p.Seconds) / input.Seconds, 0.4),
            (ViewerType.LoyalFan, (fan?.Value ?? 0) / input.Seconds, 0.25),
            (ViewerType.Marathoner, average, 2 * 3600),
        ];
        var ranked = types.OrderByDescending(t => t.Share / t.Limit).ToList();
        var best = ranked[0];
        if (best.Share < best.Limit) return new WrappedViewer(ViewerType.AllRounder, 0, null, null);
        var next = ranked[1];
        return new WrappedViewer(best.Type, best.Share, best.Type == ViewerType.LoyalFan ? fan!.Name : null, next.Share >= next.Limit * 0.9 ? next.Type : null);
    }
}

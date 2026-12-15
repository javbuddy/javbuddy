namespace Javbuddy.Services.Scenes;

/// <summary>Pure helpers for apexes: time validation, playback window, clip shifting and inherited actors — no I/O.</summary>
public static class ApexRanges
{
    /// <summary>Returns an error message, or null when the time is valid: finite, <c>≥ 0</c>, and
    /// <c>≤ duration</c> when the duration is known.</summary>
    public static string? ValidateTime(double seconds, double? durationSeconds)
    {
        if (!double.IsFinite(seconds)) return "The time must be a valid time.";
        if (seconds < 0) return "The time can't be negative.";
        if (durationSeconds is { } duration && seconds > duration) return "The time can't be past the end of the movie.";
        return null;
    }

    /// <summary>Default seconds playback starts before an apex when one is clicked, to see the lead-up,
    /// and runs on past it in its clip; Settings → UI can change both.</summary>
    public const double DefaultLeadInSeconds = 5;
    public const double DefaultTailSeconds = 5;

    /// <summary>Upper bound of a lead-in or tail, in seconds.</summary>
    public const double MaxWindowSeconds = 300;

    /// <summary>Returns an error message, or null when a lead-in/tail pair is valid: each
    /// finite and within [0, <see cref="MaxWindowSeconds"/>], and the tail at least a second so an apex's
    /// clip never ends where it starts. A null side is unset (the default applies) and always valid.</summary>
    public static string? ValidateWindow(double? leadInSeconds, double? tailSeconds)
    {
        if (leadInSeconds is { } lead && (!double.IsFinite(lead) || lead < 0 || lead > MaxWindowSeconds))
            return $"The lead-in must be between 0 and {MaxWindowSeconds:0} seconds.";
        if (tailSeconds is { } tail && (!double.IsFinite(tail) || tail < 1 || tail > MaxWindowSeconds))
            return $"The tail must be between 1 and {MaxWindowSeconds:0} seconds.";
        return null;
    }

    /// <summary>An apex's own lead-in and tail where set, else the defaults'.</summary>
    public static ApexWindow Resolve(double? ownLeadInSeconds, double? ownTailSeconds, ApexWindow defaults) =>
        new(ownLeadInSeconds ?? defaults.LeadInSeconds, ownTailSeconds ?? defaults.TailSeconds);

    /// <summary>The lead-in (or, with <paramref name="tail"/>, the tail) that puts an apex's playback edge at
    /// the playhead, to the millisecond; null when the playhead is on the wrong side of it.</summary>
    public static double? OffsetFromPlayhead(double apexSeconds, double playheadSeconds, bool tail)
    {
        var offset = Math.Round(tail ? playheadSeconds - apexSeconds : apexSeconds - playheadSeconds, 3);
        return offset >= 0 ? offset : null;
    }

    /// <summary>Where playback starts for an apex: its lead-in before it, but not before 0.</summary>
    public static double StartFor(double apexSeconds, double leadInSeconds) => Math.Max(apexSeconds - leadInSeconds, 0);

    /// <summary>Where playback starts for an apex, by its effective window.</summary>
    public static double StartFor(ApexItem apex) => StartFor(apex.Seconds, apex.Window.LeadInSeconds);

    /// <summary>The running time of playing every apex (or apex group) one after another (<see cref="ClipFor"/> by
    /// each one's effective window). Grouped overlapping apexes are merged and counted once; ungrouped overlapping
    /// apexes are still counted each time.</summary>
    public static double TotalClipSeconds(IEnumerable<ApexItem> apexes, double? durationSeconds) =>
        Group(apexes, durationSeconds).Sum(g => g.EndSeconds - g.StartSeconds);

    /// <summary>Partitions a movie's apexes into playback units by their stored grouping
    /// (<see cref="ApexItem.GroupLeaderId"/>, which <see cref="ApexGroupMaintenance"/> keeps in step with the
    /// overlaps): each unit is one <see cref="ApexGroup"/> spanning <see cref="MergedClip"/> of its members, in
    /// time order. Going by the stored leader rather than re-checking overlap keeps every view (the Scenes wall's
    /// SQL filters, its cards and playlist, Movie Detail, the editor and Clip Export) agreeing on the groups.</summary>
    public static IReadOnlyList<ApexGroup> Group(IEnumerable<ApexItem> apexes, double? durationSeconds) =>
        [.. apexes
            .OrderBy(a => a.Seconds).ThenBy(a => a.Id)
            .GroupBy(a => a.GroupLeaderId ?? a.Id)
            .Select(g =>
            {
                var members = g.ToList();
                var (start, end) = MergedClip(members.Select(m => (m.Seconds, m.Window)), durationSeconds);
                return new ApexGroup(g.Key, members, start, end);
            })];

    /// <summary>The one clip that plays a group of apexes: <c>[min(start), max(end)]</c> of their
    /// <see cref="ClipFor"/> clips. A single apex gives its own clip.</summary>
    public static (double Start, double End) MergedClip(IEnumerable<(double Seconds, ApexWindow Window)> apexes, double? durationSeconds)
    {
        var clips = apexes.Select(a => ClipFor(a.Seconds, a.Window, durationSeconds)).ToList();
        return (clips.Min(c => c.Start), clips.Max(c => c.End));
    }

    /// <summary>Whether an apex at <paramref name="apexSeconds"/> with <paramref name="window"/> overlaps the
    /// immediately preceding apex or group (as the others' opt-ins would form it) in movie time order, and so can
    /// opt into grouping with it. <paramref name="apexId"/> is the apex being edited (left out of the others and
    /// placed after any apex at the same time with a lower Id), or null for a new one, which goes after every
    /// apex at the same time.</summary>
    public static bool CanGroupWithPrevious(
        IEnumerable<ApexItem> apexes,
        double apexSeconds,
        ApexWindow window,
        double? durationSeconds,
        int? apexId = null)
    {
        // A new apex gets an Id above every existing one once saved, so it sorts after any at the same time.
        var candidateId = apexId ?? int.MaxValue;
        var inputs = apexes
            .Where(a => a.Id != apexId)
            .Select(a => new ApexGroupInput(a.Id, a.Seconds, a.Window, a.GroupWithPrevious))
            .Append(new ApexGroupInput(candidateId, apexSeconds, window, false));
        return ComputeGroupAssignments(inputs, durationSeconds).Single(a => a.Id == candidateId).OverlapsPrevious;
    }

    /// <summary><see cref="ComputeGroupAssignments(IEnumerable{ApexGroupInput}, double?)"/> for a movie's loaded apexes,
    /// by their opt-ins and effective windows.</summary>
    public static IReadOnlyList<ApexGroupAssignment> ComputeGroupAssignments(IEnumerable<ApexItem> apexes, double? durationSeconds) =>
        ComputeGroupAssignments(apexes.Select(a => new ApexGroupInput(a.Id, a.Seconds, a.Window, a.GroupWithPrevious)), durationSeconds);

    /// <summary>Works out the overlap groups for every apex of a movie, in time order: an apex joins the group
    /// before it when it opted in (<c>GroupWithPrevious</c>) and its clip starts at or before the group's end
    /// (chains extend the group's end). Leaders and singletons get <c>GroupLeaderId = null</c>, followers their
    /// leader's Id. <c>OverlapsPrevious</c> says whether it could join, opted in or not. An opt-in that doesn't
    /// overlap stays set (the caller keeps it) so the group forms again once the windows overlap.</summary>
    public static IReadOnlyList<ApexGroupAssignment> ComputeGroupAssignments(
        IEnumerable<ApexGroupInput> apexes,
        double? durationSeconds)
    {
        var result = new List<ApexGroupAssignment>();
        var leaderId = 0;
        var groupEnd = double.NegativeInfinity;
        foreach (var apex in apexes.OrderBy(a => a.Seconds).ThenBy(a => a.Id))
        {
            var (start, end) = ClipFor(apex.Seconds, apex.Window, durationSeconds);
            var overlaps = result.Count > 0 && start <= groupEnd;
            if (overlaps && apex.GroupWithPrevious)
            {
                groupEnd = Math.Max(groupEnd, end);
                result.Add(new ApexGroupAssignment(apex.Id, leaderId, overlaps));
            }
            else
            {
                leaderId = apex.Id;
                groupEnd = end;
                result.Add(new ApexGroupAssignment(apex.Id, null, overlaps));
            }
        }
        return result;
    }

    /// <summary>The clip the Scenes wall plays for an apex: from <see cref="StartFor(double, double)"/>
    /// to the window's tail after it, cut at the movie's end when that's known.</summary>
    public static (double Start, double End) ClipFor(double apexSeconds, ApexWindow window, double? durationSeconds)
    {
        var end = apexSeconds + window.TailSeconds;
        return (StartFor(apexSeconds, window.LeadInSeconds), durationSeconds is > 0 and var duration ? Math.Min(end, duration) : end);
    }

    /// <summary>Default and upper bound of the countdown length, in seconds.</summary>
    public const int DefaultCountdownSeconds = 10;
    public const int MaxCountdownSeconds = 60;

    /// <summary>The number the apex countdown shows at <paramref name="currentSeconds"/>: whole seconds left
    /// (rounded up) to the next apex ahead, when it's at most <paramref name="lengthSeconds"/> away; null
    /// when there's none, or the countdown is off (<paramref name="lengthSeconds"/> ≤ 0). An apex at or
    /// before the playhead has passed. ApexCountdown.razor.js mirrors this.</summary>
    public static int? CountdownFor(IEnumerable<double> apexSeconds, double currentSeconds, int lengthSeconds)
    {
        if (lengthSeconds <= 0) return null;
        double? next = null;
        foreach (var seconds in apexSeconds)
        {
            if (seconds > currentSeconds && (next is null || seconds < next)) next = seconds;
        }
        return next is { } apex && apex - currentSeconds <= lengthSeconds ? (int)Math.Ceiling(apex - currentSeconds) : null;
    }

    /// <summary>The apexes inside a clip of [start, end), shifted so the clip starts at 0, for the
    /// clip player's track.</summary>
    public static IReadOnlyList<ApexItem> WithinClip(IReadOnlyList<ApexItem> apexes, double startSeconds, double endSeconds) =>
        apexes.Where(a => a.Seconds >= startSeconds && a.Seconds < endSeconds)
            .Select(a => a with { Seconds = a.Seconds - startSeconds })
            .ToList();

    /// <summary>The apex whose tags a new apex at <paramref name="newSeconds"/> is offered:
    /// the latest one strictly before it, or — when none precedes it or the time isn't set — the most
    /// recently created one (highest id). Null when there are no apexes.</summary>
    public static ApexItem? PreviousFor(IReadOnlyList<ApexItem> apexes, double? newSeconds)
    {
        var before = newSeconds is { } seconds
            ? apexes.Where(a => a.Seconds < seconds).MaxBy(a => (a.Seconds, a.Id))
            : null;
        return before ?? apexes.MaxBy(a => a.Id);
    }

    /// <summary>Whether <paramref name="seconds"/> lies in a scene's effective range [start, end); a null
    /// end runs open-ended. Decides the scene an apex rolls its tags up to and inherits actors from.</summary>
    public static bool IsWithin(double startSeconds, double? endSeconds, double seconds) =>
        startSeconds <= seconds && (endSeconds is not { } end || seconds < end);
}

/// <summary>How long an apex plays before and after it: its lead-in and tail, in seconds.</summary>
public readonly record struct ApexWindow(double LeadInSeconds, double TailSeconds)
{
    public static ApexWindow Default { get; } = new(ApexRanges.DefaultLeadInSeconds, ApexRanges.DefaultTailSeconds);
}

/// <summary>Minimal projection of a movie's apex needed by
/// <see cref="ApexRanges.ComputeGroupAssignments(IEnumerable{ApexGroupInput}, double?)"/>.</summary>
public readonly record struct ApexGroupInput(int Id, double Seconds, ApexWindow Window, bool GroupWithPrevious);

/// <summary>An apex's place in its movie's overlap groups: its leader's Id (null for a leader or singleton, the
/// stored <c>MovieApex.GroupLeaderId</c>), and whether its clip overlaps the apex or group before it, so it can
/// opt in to grouping with it.</summary>
public readonly record struct ApexGroupAssignment(int Id, int? GroupLeaderId, bool OverlapsPrevious);

/// <summary>One playable apex unit: either a single apex, or two or more overlapping apexes opted into a group
/// and played as one continuous range <c>[StartSeconds, EndSeconds]</c>. Members are in time order, so the
/// first is the leader (the stored grouping always leads with the earliest apex).</summary>
public sealed record ApexGroup(int LeaderId, IReadOnlyList<ApexItem> Members, double StartSeconds, double EndSeconds)
{
    public ApexItem Leader => Members[0];

    public bool IsGroup => Members.Count > 1;

    public bool IsFavorite => Members.Any(m => m.IsFavorite);

    /// <summary>The effective actor names the unit's card shows: a single apex's own list as is, a group's
    /// distinct names across its members, ordered by name.</summary>
    public IReadOnlyList<string> CombinedActorNames => IsGroup
        ? [.. Members.SelectMany(m => m.EffectiveActors.Actors).Select(a => a.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n, StringComparer.OrdinalIgnoreCase)]
        : [.. Leader.EffectiveActors.Actors.Select(a => a.Name)];

    /// <summary>The effective actors (with ids) behind <see cref="CombinedActorNames"/>: a single apex's own list as
    /// is, a group's distinct actors across its members, ordered by name.</summary>
    public IReadOnlyList<SceneActorItem> CombinedActors => IsGroup
        ? [.. Members.SelectMany(m => m.EffectiveActors.Actors).DistinctBy(a => a.ActorId)
            .OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase)]
        : Leader.EffectiveActors.Actors;

    /// <summary>Where <see cref="CombinedActors"/> come from: a single apex's source; a group's when every member's
    /// is the same, else null.</summary>
    public ActorSource? CombinedActorsFrom =>
        Members.Select(m => m.EffectiveActors.Source).Distinct().ToList() is [var only] ? only : null;

    /// <summary>Distinct own tags across all members, ordered by name.</summary>
    public IReadOnlyList<SceneTagItem> CombinedTags => IsGroup
        ? [.. Members.SelectMany(m => m.Tags).DistinctBy(t => t.TagId).OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase)]
        : Leader.Tags;

    /// <summary>Title for a single apex (<see cref="ApexItem.DisplayLabel"/>) or a grouped unit
    /// (<see cref="FormatTitle"/>, e.g. <c>3 apexes · Mei — Creampie</c>). <paramref name="nameAllActors"/> names
    /// the actors even in a solo movie, as the Scenes wall does; otherwise a solo movie's label leaves them out.</summary>
    public string DisplayLabel(bool nameAllActors = false)
    {
        if (!IsGroup)
        {
            return nameAllActors ? (Leader with { CastCount = int.MaxValue }).DisplayLabel : Leader.DisplayLabel;
        }

        // Like ApexItem.DisplayLabel, a member without effective actors falls back to its own.
        var actors = Members
            .SelectMany(m => m.EffectiveActors.Actors.Count > 0 ? m.EffectiveActors.Actors : m.Actors)
            .Select(a => a.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return FormatTitle(Members.Count, nameAllActors ? actors : ActorTagLabel.ActorsToName(actors, Leader.CastCount),
            CombinedTags.Select(t => t.Name));
    }

    /// <summary>The title of an apex unit of <paramref name="count"/> apexes: the actor and tag names
    /// (<see cref="ActorTagLabel.Format"/>), prefixed with <c>N apexes · </c> for a group; "Apex" or
    /// "N apexes" when there are neither. Shared with the Scenes wall's playlist, which loads only names.</summary>
    public static string FormatTitle(int count, IEnumerable<string> actorNames, IEnumerable<string> tagNames)
    {
        var details = ActorTagLabel.Format(actorNames, tagNames);
        if (count <= 1) return details ?? "Apex";
        return details is null ? $"{count} apexes" : $"{count} apexes · {details}";
    }
}

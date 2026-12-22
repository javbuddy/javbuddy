using Javbuddy.Services.Scenes;

namespace Javbuddy.Components.Shared;

/// <summary>What the user does to a movie's clips in ClipEditor: the scene, highlight and apex add/edit forms with
/// their Now buttons and playhead shortcuts, the changes that apply at once, and deleting.</summary>
public sealed class ClipEditorActions(
    ClipEditorState state,
    ClipEditorPlayer player,
    IMovieSceneService sceneService,
    IMovieHighlightService highlightService,
    IMovieApexService apexService,
    IClipTagInheritanceService tagInheritance)
{
    /// <summary>The open forms, if any; each edits the clip whose id it holds, or adds one.</summary>
    public SceneFormModel? SceneForm { get; private set; }
    public HighlightFormModel? HighlightForm { get; private set; }
    public ApexFormModel? ApexForm { get; private set; }

    /// <summary>The scene, highlight or apex whose delete is waiting to be confirmed.</summary>
    public object? PendingDelete { get; set; }

    /// <summary>Closes the forms and the delete confirmation.</summary>
    public void Reset()
    {
        SceneForm = null;
        HighlightForm = null;
        ApexForm = null;
        PendingDelete = null;
    }

    // --- Scenes ---

    // Applied at once, like the scene's tags; none goes back to inheriting the cast.
    public Task SetSceneActorsAsync(int sceneId, SceneActorFormModel form) =>
        RunSceneAsync(() => sceneService.SetSceneActorsAsync(sceneId, form.ActorIds ?? []));

    public Task ToggleSceneFavoriteAsync(SceneItem scene) =>
        RunSceneAsync(async () =>
        {
            await sceneService.ToggleFavoriteAsync(scene.Id);
            return SceneOperationResult.Ok(scene.Id);
        });

    public Task SetHiddenFromOverviewAsync(int sceneId, bool hidden) =>
        RunSceneAsync(() => sceneService.SetHiddenFromOverviewAsync(sceneId, hidden));

    // A scene tag rolls up to the movie.
    public Task AddSceneTagAsync(int sceneId, int tagId) =>
        RunSceneAsync(() => sceneService.AddSceneTagAsync(sceneId, tagId), movieTagsMayChange: true);

    public Task RemoveSceneTagAsync(int sceneId, int tagId) =>
        RunSceneAsync(() => sceneService.RemoveSceneTagAsync(sceneId, tagId), movieTagsMayChange: true);

    // Applied at once, like the scene's tags; the stored inherited rows follow in the background.
    public Task ToggleSceneTagPropagatesAsync(int sceneId, SceneTagItem tag) =>
        RunSceneAsync(() => tagInheritance.SetSceneTagPropagatesDownAsync(sceneId, tag.TagId, !tag.PropagatesDown));

    /// <summary>Opts a saved clip out of an inherited tag, or back in. Applied at once, like actor tags, even
    /// with the clip's form open.</summary>
    public Task ToggleExcludedAsync(ClipKind kind, int clipId, InheritedTag tag) =>
        state.RunAsync(async () =>
        {
            var result = await tagInheritance.SetExcludedAsync(kind, clipId, tag.Tag.TagId, !tag.IsExcluded);
            return (result.Success, result.ErrorMessage, false);
        });

    public async Task StartAddSceneAsync()
    {
        state.Error = null;
        // The first scene starts at the beginning of the movie, not wherever the playhead happens to be.
        var time = state.Scenes.Count == 0 ? 0 : await player.CurrentTimeAsync();
        SceneForm = new SceneFormModel { Start = time is { } t ? SceneTimeFormat.FormatPrecise(t) : string.Empty };
    }

    public async Task StartEditSceneAsync(SceneItem scene)
    {
        state.Error = null;
        await state.ReloadCastAsync();
        SceneForm = new SceneFormModel
        {
            SceneId = scene.Id,
            Title = scene.Title ?? string.Empty,
            Start = SceneTimeFormat.FormatPrecise(scene.StartSeconds),
            End = scene.EndSeconds is { } end ? SceneTimeFormat.FormatPrecise(end) : string.Empty
        };
    }

    public async Task SetSceneTimeFromPlayerAsync(bool end)
    {
        if (SceneForm is null || await TimeFromPlayerAsync() is not { } text) return;
        if (end)
        {
            SceneForm.End = text;
        }
        else
        {
            SceneForm.Start = text;
        }
    }

    public void CancelSceneForm()
    {
        SceneForm = null;
        state.Error = null;
    }

    public async Task SaveSceneAsync()
    {
        if (SceneForm is not { } form || state.Busy) return;

        if (!SceneTimeFormat.TryParse(form.Start, out var start))
        {
            state.Error = "Enter the start as m:ss or h:mm:ss.";
            return;
        }
        double? end = null;
        if (!string.IsNullOrWhiteSpace(form.End))
        {
            if (!SceneTimeFormat.TryParse(form.End, out var parsedEnd))
            {
                state.Error = "Enter the end as m:ss or h:mm:ss, or leave it empty.";
                return;
            }
            end = parsedEnd;
        }

        await RunSceneAsync(() => form.SceneId is { } sceneId
            ? sceneService.UpdateSceneAsync(sceneId, start, end, form.Title)
            : sceneService.AddSceneAsync(state.MovieId, start, end, form.Title),
            closeForm: () => SceneForm = null);
    }

    /// <summary>m: a new, untitled scene starting at the player's current time (0:00 for the movie's first scene).</summary>
    public Task AddSceneAtAsync(double seconds) =>
        RunSceneAsync(() => sceneService.AddSceneAsync(state.MovieId, state.Scenes.Count == 0 ? 0 : player.Clamp(seconds), null, null));

    /// <summary>Shift+M: ends the scene the playhead is in (the last one starting before it) here.</summary>
    public Task EndSceneAtAsync(double seconds)
    {
        var time = player.Clamp(seconds);
        var current = state.Scenes.LastOrDefault(s => s.StartSeconds < time);
        if (current is null)
        {
            state.Error = $"No scene starts before {SceneTimeFormat.Format(time)}.";
            return Task.CompletedTask;
        }
        return RunSceneAsync(() => sceneService.UpdateSceneAsync(current.Id, current.StartSeconds, time, current.Title));
    }

    // --- Highlights ---

    public async Task StartAddHighlightAsync()
    {
        state.Error = null;
        await state.ReloadCastAsync();
        var time = await player.CurrentTimeAsync();
        HighlightForm = new HighlightFormModel { Start = time is { } t ? SceneTimeFormat.FormatPrecise(t) : string.Empty };
    }

    public async Task StartEditHighlightAsync(HighlightItem highlight)
    {
        state.Error = null;
        await state.ReloadCastAsync();
        HighlightForm = new HighlightFormModel
        {
            HighlightId = highlight.Id,
            Title = highlight.Title ?? string.Empty,
            Start = SceneTimeFormat.FormatPrecise(highlight.StartSeconds),
            End = SceneTimeFormat.FormatPrecise(highlight.EndSeconds),
            Tags = [.. highlight.Tags],
            // Inheriting until it has actors of its own.
            ActorIds = highlight.Actors.Count > 0 ? [.. highlight.Actors.Select(a => a.ActorId)] : null
        };
    }

    public async Task SetHighlightTimeFromPlayerAsync(bool end)
    {
        if (HighlightForm is null || await TimeFromPlayerAsync() is not { } text) return;
        if (end)
        {
            HighlightForm.End = text;
        }
        else
        {
            HighlightForm.Start = text;
        }
    }

    public void CancelHighlightForm()
    {
        HighlightForm = null;
        state.Error = null;
    }

    public async Task SaveHighlightAsync()
    {
        if (HighlightForm is not { } form || state.Busy) return;

        if (!SceneTimeFormat.TryParse(form.Start, out var start))
        {
            state.Error = "Enter the start as m:ss or h:mm:ss.";
            return;
        }
        if (!SceneTimeFormat.TryParse(form.End, out var end))
        {
            state.Error = "Enter the end as m:ss or h:mm:ss.";
            return;
        }

        var tagIds = form.Tags.Select(t => t.TagId).ToList();
        var propagatingTagIds = form.Tags.Where(t => t.PropagatesDown).Select(t => t.TagId).ToList();
        // None of its own: it inherits; an update clears to that with an empty list.
        var actorIds = form.ActorIds?.ToList() ?? [];
        await state.RunAsync(async () =>
        {
            var result = form.HighlightId is { } highlightId
                ? await highlightService.UpdateHighlightAsync(highlightId, start, end, form.Title, tagIds, actorIds, propagatingTagIds)
                : await highlightService.AddHighlightAsync(state.MovieId, start, end, form.Title, tagIds, actorIds, propagatingTagIds);
            return (result.Success, result.ErrorMessage, result.MovieTagsChanged);
        }, closeForm: () => HighlightForm = null);
    }

    public Task ToggleHighlightFavoriteAsync(HighlightItem highlight) =>
        state.RunAsync(async () =>
        {
            await highlightService.ToggleFavoriteAsync(highlight.Id);
            return (true, null, false);
        });

    /// <summary>h: starts a highlight at the player's current time — the add form opens with it as
    /// the start (or the open add form's start moves there), in progress until Shift+H ends it.</summary>
    public void StartHighlightAt(double seconds)
    {
        if (HighlightForm is { HighlightId: not null })
        {
            state.Error = "Save or cancel the highlight being edited first.";
        }
        else
        {
            state.Error = null;
            var start = SceneTimeFormat.FormatPrecise(player.Clamp(seconds));
            if (HighlightForm is null)
            {
                HighlightForm = new HighlightFormModel { Start = start };
            }
            else
            {
                HighlightForm.Start = start;
            }
        }
    }

    /// <summary>Shift+H: ends the in-progress highlight (the open add form) at the player's current
    /// time and saves it.</summary>
    public async Task EndHighlightAtAsync(double seconds)
    {
        if (HighlightForm is not { HighlightId: null } adding)
        {
            state.Error = "Press H to start a highlight first.";
            return;
        }

        adding.End = SceneTimeFormat.FormatPrecise(player.Clamp(seconds));
        await SaveHighlightAsync();
    }

    // --- Apexes ---

    public async Task StartAddApexAsync()
    {
        state.Error = null;
        await state.ReloadCastAsync();
        var time = await player.CurrentTimeAsync();
        ApexForm = new ApexFormModel { Time = time is { } t ? SceneTimeFormat.FormatPrecise(t) : string.Empty };
    }

    public async Task StartEditApexAsync(ApexItem apex)
    {
        state.Error = null;
        await state.ReloadCastAsync();
        ApexForm = new ApexFormModel
        {
            ApexId = apex.Id,
            Time = SceneTimeFormat.FormatPrecise(apex.Seconds),
            LeadIn = ApexWindowText.Format(apex.OwnLeadInSeconds),
            Tail = ApexWindowText.Format(apex.OwnTailSeconds),
            GroupWithPrevious = apex.GroupWithPrevious,
            Tags = [.. apex.Tags],
            ActorIds = apex.Actors.Count > 0 ? [.. apex.Actors.Select(a => a.ActorId)] : null
        };
    }

    public async Task SetApexTimeFromPlayerAsync()
    {
        if (ApexForm is not null && await TimeFromPlayerAsync() is { } text) ApexForm.Time = text;
    }

    /// <summary>A lead-in/tail Now button: the playhead's distance before (lead-in) or after
    /// (tail) the form's apex time.</summary>
    public async Task SetApexWindowFromPlayerAsync(bool tail)
    {
        if (ApexForm is not { } form) return;
        if (!SceneTimeFormat.TryParse(form.Time, out var apexSeconds))
        {
            state.Error = "Enter the apex's time first.";
            return;
        }
        if (await player.CurrentTimeAsync() is not { } playhead)
        {
            state.Error = "Start playback to use the player's time.";
            return;
        }
        if (ApexRanges.OffsetFromPlayhead(apexSeconds, playhead, tail) is not { } offset)
        {
            state.Error = tail ? "Move the player after the apex to set its tail." : "Move the player before the apex to set its lead-in.";
            return;
        }

        state.Error = null;
        if (tail) form.Tail = ApexWindowText.Format(offset);
        else form.LeadIn = ApexWindowText.Format(offset);
    }

    public void CancelApexForm()
    {
        ApexForm = null;
        state.Error = null;
    }

    public async Task SaveApexAsync()
    {
        if (ApexForm is not { } form || state.Busy) return;

        if (!SceneTimeFormat.TryParse(form.Time, out var seconds))
        {
            state.Error = "Enter the time as m:ss or h:mm:ss.";
            return;
        }
        if (!ApexWindowText.TryParse(form.LeadIn, out var leadIn) || !ApexWindowText.TryParse(form.Tail, out var tail))
        {
            state.Error = "Enter the lead-in and tail as seconds, or leave them blank.";
            return;
        }

        var tagIds = form.Tags.Select(t => t.TagId).ToList();
        var actorIds = form.ActorIds?.ToList() ?? [];
        var window = new ApexWindowOverride(leadIn, tail);
        await state.RunAsync(async () =>
        {
            var result = form.ApexId is { } apexId
                ? await apexService.UpdateApexAsync(apexId, seconds, tagIds, actorIds, window, form.GroupWithPrevious)
                : await apexService.AddApexAsync(state.MovieId, seconds, tagIds, actorIds, window, form.GroupWithPrevious);
            return (result.Success, result.ErrorMessage, result.MovieTagsChanged);
        }, closeForm: () => ApexForm = null);
    }

    public Task ToggleApexGroupAsync(ApexItem apex) =>
        state.RunAsync(async () =>
        {
            var result = await apexService.SetGroupWithPreviousAsync(apex.Id, !apex.GroupWithPrevious);
            return (result.Success, result.ErrorMessage, false);
        });

    public Task ToggleApexFavoriteAsync(ApexItem apex) =>
        state.RunAsync(async () =>
        {
            await apexService.ToggleFavoriteAsync(apex.Id);
            return (true, null, false);
        });

    /// <summary>a: opens the Mark apex form at the player's current time with the previous
    /// apex's tags and its own actors — without any, the new apex inherits.
    /// Pressing it again while adding moves the time; ignored while an existing apex is being edited.</summary>
    public void StartApexAt(double seconds)
    {
        if (ApexForm is { ApexId: not null })
        {
            state.Error = "Save or cancel the apex being edited first.";
        }
        else
        {
            state.Error = null;
            var time = player.Clamp(seconds);
            if (ApexForm is null)
            {
                var previous = ApexRanges.PreviousFor(state.Apexes, time);
                ApexForm = new ApexFormModel
                {
                    Time = SceneTimeFormat.FormatPrecise(time),
                    Tags = previous is null ? [] : [.. previous.Tags],
                    ActorIds = previous is { Actors.Count: > 0 } ? [.. previous.Actors.Select(a => a.ActorId)] : null
                };
            }
            else
            {
                ApexForm.Time = SceneTimeFormat.FormatPrecise(time);
            }
        }
    }

    /// <summary>Shift+A: closes the apex being added — sets its tail so the window ends at the player's
    /// current time, and saves it. Needs the Mark apex form opened with A first, and the playhead after the apex.</summary>
    public async Task EndApexAtAsync(double seconds)
    {
        if (ApexForm is not { ApexId: null } adding)
        {
            state.Error = "Press A to start an apex first.";
            return;
        }
        if (!SceneTimeFormat.TryParse(adding.Time, out var apexSeconds)
            || ApexRanges.OffsetFromPlayhead(apexSeconds, player.Clamp(seconds), true) is not { } offset)
        {
            state.Error = "Move the player after the apex to set its tail.";
            return;
        }

        state.Error = null;
        adding.Tail = ApexWindowText.Format(offset);
        await SaveApexAsync();
    }

    // --- Deleting ---

    public async Task ConfirmDeleteAsync()
    {
        switch (PendingDelete)
        {
            // A scene's tag links go with it.
            case SceneItem scene:
                await RunSceneAsync(() => sceneService.DeleteSceneAsync(scene.Id), movieTagsMayChange: true,
                    closeForm: SceneForm?.SceneId == scene.Id ? () => SceneForm = null : null);
                break;
            case HighlightItem highlight:
                await state.RunAsync(async () =>
                {
                    var result = await highlightService.DeleteHighlightAsync(highlight.Id);
                    return (result.Success, result.ErrorMessage, result.MovieTagsChanged);
                }, closeForm: HighlightForm?.HighlightId == highlight.Id ? () => HighlightForm = null : null);
                break;
            case ApexItem apex:
                await state.RunAsync(async () =>
                {
                    var result = await apexService.DeleteApexAsync(apex.Id);
                    return (result.Success, result.ErrorMessage, result.MovieTagsChanged);
                }, closeForm: ApexForm?.ApexId == apex.Id ? () => ApexForm = null : null);
                break;
        }
        PendingDelete = null;
    }

    public void CancelDelete()
    {
        if (!state.Busy) PendingDelete = null;
    }

    // --- Helpers ---

    private Task RunSceneAsync(Func<Task<SceneOperationResult>> operation, bool movieTagsMayChange = false, Action? closeForm = null) =>
        state.RunAsync(async () =>
        {
            var result = await operation();
            return (result.Success, result.ErrorMessage, movieTagsMayChange);
        }, closeForm);

    /// <summary>The player's time formatted for a form, or null (with an error shown) when it isn't playing.</summary>
    private async Task<string?> TimeFromPlayerAsync()
    {
        var time = await player.CurrentTimeAsync();
        if (time is null)
        {
            state.Error = "Start playback to use the player's time.";
            return null;
        }

        state.Error = null;
        return SceneTimeFormat.FormatPrecise(time.Value);
    }
}

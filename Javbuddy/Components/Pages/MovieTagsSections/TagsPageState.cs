using Javbuddy.Components.Shared;
using Javbuddy.Services.Tags;

namespace Javbuddy.Components.Pages.MovieTagsSections;

/// <summary>What the Tags page's panels share: the loaded lists (the rail counts them too), the status line, the busy
/// flag, and the renaming and confirming that the tag and the actor-tag table both do. The page creates and owns it
/// (not in DI); what only one panel uses, like its search box or its add form, lives in that panel.
///
/// Not thread-safe: every member is called on the page's render context.</summary>
public sealed class TagsPageState(
    ITagService tagService,
    ITagRuleService tagRuleService,
    IActorTagService actorTagService,
    TagLibraryPassLauncher passLauncher,
    ILogger logger,
    Action renderPage) : IDisposable
{
    public enum PendingAction { Delete, Ignore, MakeActorTag }

    private bool disposed;

    /// <summary>The tag catalog: every non-actor tag, with its counts. Null until it is first loaded; each refresh
    /// replaces the list, which is how the tag panel knows to filter and sort it again.</summary>
    public IReadOnlyList<TagListItem>? AllTags { get; private set; }

    public IReadOnlyList<ActorTagListItem> ActorTags { get; private set; } = [];

    public IReadOnlyList<TagReplacementRuleItem>? Rules { get; private set; }

    public IReadOnlyList<IgnoredTagItem>? IgnoredTags { get; private set; }

    public bool AutoIgnoreNonLatin { get; private set; }

    /// <summary>Until the first load is done the counts and lists are slots, not 0 and "No tags found"
    /// (docs/ui-guidelines.md, "Loading states").</summary>
    public bool Loaded { get; private set; }

    /// <summary>A library pass or an add is running: the buttons that start one are disabled.</summary>
    public bool Busy { get; set; }

    public string? StatusMessage { get; private set; }

    public bool StatusIsError { get; private set; }

    public int? RenamingTagId { get; private set; }

    public string RenameValue { get; set; } = "";

    /// <summary>The row asking "are you sure?", and what a Yes does.</summary>
    public (int? TagId, string? Label, PendingAction Action) PendingConfirm { get; private set; }

    public void Dispose() => disposed = true;

    public async Task LoadAsync()
    {
        await RefreshAllTagsAsync();
        await LoadRulesAsync();
        await LoadIgnoredAsync();
        await LoadActorTagsAsync();
        AutoIgnoreNonLatin = await tagRuleService.GetAutoIgnoreNonLatinAsync();
        Loaded = true;
    }

    /// <summary>Everything <see cref="LoadAsync"/> loads, as the page hands it from the prerender to the interactive
    /// render.</summary>
    public sealed record FirstScreen(
        List<TagListItem> AllTags, List<ActorTagListItem> ActorTags, List<TagReplacementRuleItem> Rules, List<IgnoredTagItem> IgnoredTags,
        bool AutoIgnoreNonLatin);

    /// <summary>What to hand over; only once <see cref="Loaded"/>.</summary>
    public FirstScreen ToFirstScreen() => new([.. AllTags ?? []], [.. ActorTags], [.. Rules ?? []], [.. IgnoredTags ?? []], AutoIgnoreNonLatin);

    /// <summary>Takes the prerender's data instead of loading it again.</summary>
    public void Apply(FirstScreen screen)
    {
        AllTags = screen.AllTags;
        ActorTags = screen.ActorTags;
        Rules = screen.Rules;
        IgnoredTags = screen.IgnoredTags;
        AutoIgnoreNonLatin = screen.AutoIgnoreNonLatin;
        Loaded = true;
    }

    /// <summary>One query for the whole catalog, refreshed whenever it could have changed (a rename, merge, approve,
    /// create, discovery...). The tag table, the rail's counts and the bulk merge all read from it, and searching or
    /// re-sorting never comes back here.</summary>
    public async Task RefreshAllTagsAsync() =>
        AllTags = (await tagService.GetTagsAsync()).ToList(); // always a new list, see AllTags

    public async Task LoadActorTagsAsync() => ActorTags = await actorTagService.GetActorTagsAsync();

    public async Task LoadRulesAsync() => Rules = await tagRuleService.GetReplacementRulesAsync();

    public async Task LoadIgnoredAsync() => IgnoredTags = await tagRuleService.GetIgnoredTagsAsync();

    /// <summary>Runs a tag action; a failure shows in the status line instead of ending the circuit. Renders the whole
    /// page as Blazor does around an event handler (once when the action first waits, once when it ends): the status
    /// line and the rail's counts are outside the panel whose button was clicked.</summary>
    public async Task RunAsync(Func<Task> action, string failureMessage)
    {
        var run = UiGuard.RunAsync(action, logger, error => { if (error is not null) SetStatus(error, true); }, failureMessage);
        if (!run.IsCompleted) renderPage();
        await run;
        renderPage();
    }

    public void SetStatus(string message, bool isError)
    {
        StatusMessage = message;
        StatusIsError = isError;
    }

    public void ClearStatus() => StatusMessage = null;

    /// <summary>Runs a pass over the library as a background job, so leaving the page doesn't cancel it; this waits for
    /// it only to report the result here. Null when it was refused or failed (the status says which).</summary>
    public async Task<int?> RunPassAsync(TagLibraryPass pass)
    {
        var job = passLauncher.TryQueue(pass);
        if (job is null)
        {
            SetStatus("A tag pass over the library is already running.", true);
            return null;
        }

        Busy = true;
        try
        {
            var count = await job;
            return disposed ? null : count;
        }
        catch (Exception ex)
        {
            if (!disposed) SetStatus($"{TagLibraryPassLauncher.ActivityName(pass)} failed: {ex.Message}", true);
            return null;
        }
        finally
        {
            Busy = false;
        }
    }

    public Task SetAutoIgnoreNonLatinAsync(bool enabled) => RunAsync(async () =>
    {
        AutoIgnoreNonLatin = enabled;
        await tagRuleService.SetAutoIgnoreNonLatinAsync(enabled);
    }, "Could not save the setting");

    public void StartRename(int tagId, string name)
    {
        RenamingTagId = tagId;
        RenameValue = name;
    }

    public void CancelRename()
    {
        RenamingTagId = null;
        RenameValue = "";
    }

    public Task ConfirmRenameAsync(int tagId) => RunAsync(async () =>
    {
        var result = await tagService.RenameAsync(tagId, RenameValue);
        CancelRename();
        SetStatus(result.Success ? "Tag renamed." : result.ErrorMessage ?? "Failed to rename tag.", !result.Success);
        await RefreshAllTagsAsync();
        await LoadActorTagsAsync();
    }, "Could not rename the tag");

    public void RequestDelete(int tagId, string tagName) =>
        PendingConfirm = (tagId, $"Delete \"{tagName}\" from all movies?", PendingAction.Delete);

    public void RequestIgnore(int tagId, string tagName) =>
        PendingConfirm = (tagId, $"Ignore \"{tagName}\" and strip it from all movies?", PendingAction.Ignore);

    public void RequestMakeActorTag(TagListItem tag) =>
        PendingConfirm = (tag.Id, tag.MovieCount > 0
            ? $"Make \"{tag.Name}\" an actor tag and remove it from {tag.MovieCount} {(tag.MovieCount == 1 ? "movie's" : "movies'")} genres?"
            : $"Make \"{tag.Name}\" an actor tag?", PendingAction.MakeActorTag);

    public void CancelPending() => PendingConfirm = (null, null, default);

    public Task ConfirmPendingAsync() => RunAsync(async () =>
    {
        if (PendingConfirm.TagId is not int tagId) return;
        var action = PendingConfirm.Action;
        CancelPending();

        if (action == PendingAction.Delete)
        {
            var result = await tagService.DeleteAsync(tagId);
            SetStatus(result.Success ? "Tag deleted." : result.ErrorMessage ?? "Failed to delete tag.", !result.Success);
        }
        else if (action == PendingAction.MakeActorTag)
        {
            var result = await actorTagService.SetIsActorTagAsync(tagId, true);
            SetStatus(result.Success ? "The tag is an actor tag now." : result.ErrorMessage ?? "Failed to change the tag.", !result.Success);
        }
        else
        {
            var result = await tagService.IgnoreAsync(tagId);
            SetStatus(result.Success ? "Tag ignored." : result.ErrorMessage ?? "Failed to ignore tag.", !result.Success);
            await LoadIgnoredAsync();
        }

        await RefreshAllTagsAsync();
        await LoadActorTagsAsync();
    }, "Could not change the tag");
}

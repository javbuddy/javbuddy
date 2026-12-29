using Javbuddy.Components.Shared;
using Javbuddy.Services.Common;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.Time.Testing;

namespace Javbuddy.Tests.Components.Shared;

public class MergeCandidatePickerTests
{
    private sealed record Candidate(string Name, bool IsSuggested = false);

    private readonly FakeTimeProvider time = new();
    private readonly ListLogger<MergeCandidatePickerTests> logger = new();
    private readonly List<string> queries = [];
    private readonly Dictionary<string, Task<IReadOnlyList<Candidate>>> answers = [];
    private readonly MergeCandidatePicker<Candidate> picker;
    private bool hasSource = true;
    private string? error;

    public MergeCandidatePickerTests() => picker = new(() => hasSource, (query, _) =>
    {
        queries.Add(query);
        return answers.GetValueOrDefault(query) ?? Answer(new Candidate(query));
    }, candidate => candidate.IsSuggested, time);

    private static Task<IReadOnlyList<Candidate>> Answer(params Candidate[] candidates) => Task.FromResult<IReadOnlyList<Candidate>>(candidates);

    private Task TypeAsync(string? text) => picker.SearchAsync(text, logger, e => error = e, "Could not search");

    /// <summary>Types the text and waits out the pause that starts its search.</summary>
    private Task SearchAsync(string? text)
    {
        var search = TypeAsync(text);
        time.Advance(Debouncer.DefaultDelay);
        return search;
    }

    [Fact]
    public async Task Load_PicksASuggestedFirstCandidate_ButKeepsAPickAlreadyMade()
    {
        answers[""] = Answer(new("suggested", true), new("other"));
        Assert.True(picker.Pending);

        await picker.LoadAsync();
        Assert.False(picker.Pending);
        Assert.Equal("suggested", picker.Selected?.Name);

        picker.Selected = picker.Candidates[1];
        await picker.LoadAsync();
        Assert.Equal("other", picker.Selected.Name);
    }

    [Fact]
    public async Task Load_PicksNothing_WhenTheFirstCandidateIsNotSuggested()
    {
        answers[""] = Answer(new("first"), new("suggested", true));

        await picker.LoadAsync();

        Assert.Null(picker.Selected);
    }

    [Fact]
    public async Task Load_WithoutASource_DoesNothing()
    {
        hasSource = false;

        await picker.LoadAsync();

        Assert.Empty(queries);
        Assert.Equal(0, picker.Version);
        Assert.True(picker.Pending);
    }

    [Fact]
    public async Task ASupersededLoad_ChangesNothing_WhetherItAnswersOrFails()
    {
        TaskCompletionSource<IReadOnlyList<Candidate>> older = new(), failing = new(), newest = new();
        answers[""] = older.Task;
        var first = picker.LoadAsync();
        answers[""] = failing.Task;
        var second = picker.LoadAsync();
        answers[""] = newest.Task;
        var third = picker.LoadAsync();

        older.SetResult([new("older", true)]);
        await first;
        failing.SetException(new InvalidOperationException("failed"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => second);
        Assert.True(picker.Pending);
        Assert.False(picker.Loaded);
        Assert.Empty(picker.Candidates);
        Assert.Null(picker.Selected);

        newest.SetResult([new("newest")]);
        await third;
        Assert.False(picker.Pending);
        Assert.Equal("newest", Assert.Single(picker.Candidates).Name);
    }

    [Fact]
    public async Task Search_RunsOnceForQuickTyping_WithTheFinalText()
    {
        var typing = Task.WhenAll(TypeAsync("a"), TypeAsync("ab"), TypeAsync("abc"));
        time.Advance(Debouncer.DefaultDelay);
        await typing;

        Assert.Equal(["abc"], queries);
        Assert.Equal("abc", picker.Query);
        Assert.Equal("abc", Assert.Single(picker.Candidates).Name);
    }

    [Fact]
    public async Task Search_ThatFails_IsLoggedAndShown_AndTheNextOneClearsIt()
    {
        answers["bad"] = Task.FromException<IReadOnlyList<Candidate>>(new InvalidOperationException("database is locked"));

        await SearchAsync("bad");
        Assert.Equal("Could not search: database is locked", error);
        Assert.Single(logger.Entries);
        Assert.False(picker.Pending);

        await SearchAsync("good");
        Assert.Null(error);
    }

    [Fact]
    public async Task Reset_StartsOver_AndDropsAPendingSearch()
    {
        answers[""] = Answer(new Candidate("suggested", true));
        await picker.LoadAsync();
        var search = TypeAsync("typed");

        picker.Reset();
        // A search that wasn't cancelled would run now.
        time.Advance(Debouncer.DefaultDelay);
        await search;

        Assert.Equal([""], queries);
        Assert.Equal("", picker.Query);
        Assert.Empty(picker.Candidates);
        Assert.Null(picker.Selected);
        Assert.True(picker.Pending);

        picker.StopWaiting();
        Assert.False(picker.Pending);
    }

    [Fact]
    public async Task Dispose_CancelsAPendingSearch()
    {
        var search = TypeAsync("typed");

        picker.Dispose();
        // A search that wasn't cancelled would run now.
        time.Advance(Debouncer.DefaultDelay);
        await search;

        Assert.Empty(queries);
    }
}

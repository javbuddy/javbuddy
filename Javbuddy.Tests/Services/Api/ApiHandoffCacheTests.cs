using Javbuddy.Services.Api;
using Microsoft.Extensions.Time.Testing;

namespace Javbuddy.Tests.Services.Api;

public sealed class ApiHandoffCacheTests
{
    private sealed record Payload(string Value);

    private sealed record OtherPayload(string Value);

    private readonly FakeTimeProvider time = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));

    private ApiHandoffCache Cache() => new(time);

    [Fact]
    public void Add_ThenFind_ForTheSameOwner_ReturnsTheValue_AndAnOpaqueIdWithItsExpiry()
    {
        var cache = Cache();
        var payload = new Payload("scrape");

        var handoff = cache.Add(42, payload);

        Assert.Matches("^[0-9a-f]{32}$", handoff.Id);
        Assert.Equal(time.GetUtcNow() + ApiHandoffCache.Lifetime, handoff.ExpiresAt);
        Assert.Same(payload, cache.Find<Payload>(handoff.Id, 42));
        Assert.Same(payload, cache.Find<Payload>($" {handoff.Id.ToUpperInvariant()} ", 42));
    }

    [Fact]
    public void Claim_GivesTheValueToOneCallerOnly_AndRestoreMakesItClaimableAgain()
    {
        var cache = Cache();
        var payload = new Payload("scrape");
        var id = cache.Add(42, payload).Id;

        var claim = cache.Claim<Payload>(id, 42);
        var second = cache.Claim<Payload>(id, 42);

        Assert.Same(payload, claim?.Value);
        Assert.Null(second);
        Assert.Null(cache.Find<Payload>(id, 42));

        claim!.Restore();

        Assert.Same(payload, cache.Claim<Payload>(id, 42)?.Value);
    }

    [Fact]
    public void FindClaim_TellsHowAClaimStands_UntilTheEntryWouldHaveExpired()
    {
        var cache = Cache();
        var id = cache.Add(42, new Payload("x")).Id;
        var restored = cache.Add(42, new Payload("y")).Id;

        Assert.Null(cache.FindClaim<Payload>(id));
        var claim = cache.Claim<Payload>(id, 42)!;
        Assert.Equal(HandoffClaimState.Running, cache.FindClaim<Payload>(id));
        claim.End(HandoffClaimState.Unknown);
        Assert.Equal(HandoffClaimState.Unknown, cache.FindClaim<Payload>(id));
        claim.End(HandoffClaimState.Used);
        cache.Claim<Payload>(restored, 42)!.Restore();
        // A new search for the movie drops its other ids, not what is known about this one.
        cache.Replace<Payload>(42, [new Payload("z")]);

        Assert.Equal(HandoffClaimState.Used, cache.FindClaim<Payload>($" {id.ToUpperInvariant()} "));
        Assert.Null(cache.FindClaim<OtherPayload>(id));
        Assert.Null(cache.FindClaim<Payload>(restored));
        Assert.Null(cache.FindClaim<Payload>("0123456789abcdef"));
        Assert.Null(cache.FindClaim<Payload>(" "));

        time.Advance(ApiHandoffCache.Lifetime + TimeSpan.FromSeconds(1));
        Assert.Null(cache.FindClaim<Payload>(id));
    }

    [Fact]
    public void Claim_OfAnotherOwnersOrExpiredEntry_FindsNothing_AndLeavesTheEntryAlone()
    {
        var cache = Cache();
        var id = cache.Add(42, new Payload("x")).Id;

        Assert.Null(cache.Claim<Payload>(id, 43));
        Assert.NotNull(cache.Find<Payload>(id, 42));

        time.Advance(ApiHandoffCache.Lifetime + TimeSpan.FromSeconds(1));
        Assert.Null(cache.Claim<Payload>(id, 42));
    }

    [Fact]
    public async Task Claim_UnderContention_GivesExactlyOneCallerTheValue()
    {
        var cache = Cache();
        var id = cache.Add(1, new Payload("x")).Id;

        var claims = await Task.WhenAll(Enumerable.Range(0, 32).Select(_ => Task.Run(() => cache.Claim<Payload>(id, 1))));

        Assert.Single(claims, c => c is not null);
    }

    [Fact]
    public void Add_GivesEachValueItsOwnId()
    {
        var cache = Cache();

        Assert.NotEqual(cache.Add(1, new Payload("a")).Id, cache.Add(1, new Payload("a")).Id);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("0123456789abcdef0123456789abcdef")]
    public void Find_UnknownId_IsNull(string? id)
    {
        var cache = Cache();
        cache.Add(1, new Payload("a"));

        Assert.Null(cache.Find<Payload>(id, 1));
    }

    [Fact]
    public void Find_AnotherOwnersId_IsNull_AndLeavesItForItsOwner()
    {
        var cache = Cache();
        var handoff = cache.Add(1, new Payload("a"));

        Assert.Null(cache.Find<Payload>(handoff.Id, 2));
        Assert.NotNull(cache.Find<Payload>(handoff.Id, 1));
    }

    [Fact]
    public void Find_AsAnotherType_IsNull()
    {
        var cache = Cache();
        var handoff = cache.Add(1, new Payload("a"));

        Assert.Null(cache.Find<OtherPayload>(handoff.Id, 1));
    }

    [Fact]
    public void Find_AfterTheLifetime_IsNull()
    {
        var cache = Cache();
        var handoff = cache.Add(1, new Payload("a"));

        time.Advance(ApiHandoffCache.Lifetime - TimeSpan.FromSeconds(1));
        Assert.NotNull(cache.Find<Payload>(handoff.Id, 1));

        time.Advance(TimeSpan.FromSeconds(1));
        Assert.Null(cache.Find<Payload>(handoff.Id, 1));
    }

    [Fact]
    public void FindOwner_GivesTheOwnerOfALiveEntryOfThatType_ElseNull()
    {
        var cache = Cache();
        var handoff = cache.Add(42, new Payload("scrape"));

        Assert.Equal(42, cache.FindOwner<Payload>(handoff.Id));
        Assert.Equal(42, cache.FindOwner<Payload>($" {handoff.Id.ToUpperInvariant()} "));
        Assert.Null(cache.FindOwner<OtherPayload>(handoff.Id));
        Assert.Null(cache.FindOwner<Payload>("0123456789abcdef0123456789abcdef"));
        Assert.Null(cache.FindOwner<Payload>(null));
        Assert.Null(cache.FindOwner<Payload>(" "));

        time.Advance(ApiHandoffCache.Lifetime);

        Assert.Null(cache.FindOwner<Payload>(handoff.Id));
    }

    [Fact]
    public void Remove_ForgetsTheEntry_OnlyForItsType()
    {
        var cache = Cache();
        var handoff = cache.Add(42, new Payload("release"));

        cache.Remove<OtherPayload>(handoff.Id);
        Assert.NotNull(cache.Find<Payload>(handoff.Id, 42));

        cache.Remove<Payload>($" {handoff.Id.ToUpperInvariant()} ");
        cache.Remove<Payload>(null);

        Assert.Null(cache.Find<Payload>(handoff.Id, 42));
    }

    // API-5 (#293): a script searching over and over must not grow the memory without bound.
    [Fact]
    public void Replace_DropsTheOwnersEarlierEntriesOfThatType_Only()
    {
        var cache = Cache();
        var earlier = cache.Replace(1, [new Payload("old a"), new Payload("old b")]);
        var otherOwner = cache.Replace(2, [new Payload("theirs")]);
        var otherType = cache.Add(1, new OtherPayload("scrape"));

        var replaced = cache.Replace(1, [new Payload("new a"), new Payload("new b")]);

        Assert.Equal(["new a", "new b"], replaced.Select(h => cache.Find<Payload>(h.Id, 1)?.Value));
        Assert.All(earlier, h => Assert.Null(cache.Find<Payload>(h.Id, 1)));
        Assert.NotNull(cache.Find<Payload>(otherOwner[0].Id, 2));
        Assert.NotNull(cache.Find<OtherPayload>(otherType.Id, 1));

        Assert.Empty(cache.Replace<Payload>(1, []));
        Assert.Null(cache.Find<Payload>(replaced[0].Id, 1));
    }

    [Fact]
    public void Add_OverTheCap_DropsTheOldestOfThatTypeFirst()
    {
        var cache = Cache();
        var otherType = cache.Add(1, new OtherPayload("scrape"));
        var ids = Enumerable.Range(0, ApiHandoffCache.MaxEntries + 2).Select(i => cache.Add(i, new Payload("x")).Id).ToList();

        Assert.Null(cache.Find<Payload>(ids[0], 0));
        Assert.Null(cache.Find<Payload>(ids[1], 1));
        Assert.NotNull(cache.Find<Payload>(ids[2], 2));
        Assert.NotNull(cache.Find<Payload>(ids[^1], ids.Count - 1));
        Assert.NotNull(cache.Find<OtherPayload>(otherType.Id, 1));
    }

    [Fact]
    public void Replace_WithMoreThanTheCap_KeepsTheFirstValues()
    {
        var cache = Cache();

        var handoffs = cache.Replace(1, [.. Enumerable.Range(0, ApiHandoffCache.MaxEntries + 1).Select(i => new Payload($"{i}"))]);

        Assert.Equal("0", cache.Find<Payload>(handoffs[0].Id, 1)?.Value);
        Assert.Null(cache.Find<Payload>(handoffs[^1].Id, 1));
    }

    [Fact]
    public void Add_LetsGoOfExpiredEntries()
    {
        var cache = Cache();
        var expired = AddUnreferenced(cache);
        time.Advance(ApiHandoffCache.Lifetime);

        cache.Add(2, new OtherPayload("y"));

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(expired.IsAlive);
        GC.KeepAlive(cache);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference AddUnreferenced(ApiHandoffCache cache)
    {
        var payload = new Payload("x");
        cache.Add(1, payload);
        return new WeakReference(payload);
    }
}

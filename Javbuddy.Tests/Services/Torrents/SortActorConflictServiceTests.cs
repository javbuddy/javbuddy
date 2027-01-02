using Javbuddy.Models;
using Javbuddy.Services.Common;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Torrents;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace Javbuddy.Tests.Services.Torrents;

public sealed class SortActorConflictServiceTests : IDisposable
{
    private readonly TestDbContextFactory factory = new();
    private readonly IJavinizerClient javinizer = Substitute.For<IJavinizerClient>();
    private readonly List<ActressConflictDto> open = [];
    private readonly List<(long Id, string Resolution, int? Target)> resolved = [];

    public SortActorConflictServiceTests()
    {
        javinizer.GetActressConflictsAsync("abc00123", Arg.Any<CancellationToken>()).Returns(_ => new JavinizerActressConflictsResult(true, [.. open], null));
        javinizer.SearchActressesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new JavinizerActressSearchResult(true, [], null));
        javinizer.ResolveActressConflictAsync(Arg.Any<long>(), Arg.Any<string>(), Arg.Any<int?>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            resolved.Add((call.ArgAt<long>(0), call.ArgAt<string>(1), call.ArgAt<int?>(2)));
            open.RemoveAll(c => c.Id == call.ArgAt<long>(0));
            return OperationResult.Ok();
        });
    }

    public void Dispose() => factory.Dispose();

    private Task<IReadOnlyList<SortActorConflict>> SettleAsync(bool excluded = false) =>
        new SortActorConflictService(javinizer, factory, NullLogger<SortActorConflictService>.Instance).SettleAsync(new BatchJobResponseDto
        {
            Results = new() { ["r"] = new() { ResultId = "r", FilePath = "/dl/a.mp4", Movie = new() { Id = "ABC-123", Code = "abc00123" } } },
            Excluded = new() { ["r"] = excluded }
        });

    private static ActressConflictDto Conflict(string field, string scraped, string known, ActressViewDto? current = null) => new()
    {
        Id = 5,
        Field = field,
        ReportedValue = scraped,
        CanonicalValue = known,
        CurrentActressId = current?.Id ?? 0,
        CurrentActress = current,
        AllowedResolutions = [JavinizerConflictResolution.KeepKnown, JavinizerConflictResolution.UseScraped, JavinizerConflictResolution.Reassign,
            .. field == JavinizerConflictField.Name ? new[] { JavinizerConflictResolution.AddAlias } : []]
    };

    private Task AddActorsAsync() => factory.AddRangeAsync(
        new Actor { FirstName = "Yua", LastName = "Mikami", JapaneseNameKanji = "三上悠亜", Aliases = { new ActorAlias { Name = "Momona Kito" } } },
        new Actor { FirstName = "Yui", LastName = "Hatano" },
        new Actor { FirstName = "Aoi", LastName = "Twin" },
        new Actor { FirstName = "Rin", LastName = "Other", Aliases = { new ActorAlias { Name = "Twin Aoi" } } });

    [Theory]
    [InlineData("Momona Kito", "Mikami Yua", JavinizerConflictResolution.AddAlias)]
    [InlineData("Yua Mikami", "三上 悠亜", JavinizerConflictResolution.AddAlias)]
    [InlineData("Hatano Yui", "Nobody Known", JavinizerConflictResolution.UseScraped)]
    [InlineData("Hatano Yui", "Mikami Yua", null)]  // two different actors
    [InlineData("Somebody New", "Mikami Yua", null)]
    [InlineData("Twin Aoi", "Nobody Known", null)]  // several actors have the name
    [InlineData("Hatano Yui", "Twin Aoi", null)]
    public async Task Name_IsSettledOnlyWhenTheTrackedActorsAreClear(string scraped, string known, string? expected)
    {
        await AddActorsAsync();
        open.Add(Conflict(JavinizerConflictField.Name, scraped, known));

        var left = await SettleAsync();

        if (expected is null)
        {
            Assert.Empty(resolved);
            var conflict = Assert.Single(left);
            Assert.Equal((scraped, known, "ABC-123", false), (conflict.ScrapedName, conflict.KnownName, conflict.MovieId, conflict.IsIdentity));
        }
        else
        {
            Assert.Equal([(5, expected, null)], resolved);
            Assert.Empty(left);
        }
    }

    [Theory]
    [InlineData("Nobody One", "Sample A", SamePersonAnswer.Alias)]
    [InlineData("Sample B", "Sample A", SamePersonAnswer.Merge)]
    [InlineData("Nobody One", "Nobody Two", SamePersonAnswer.InWebUi)]
    [InlineData("Nobody One", "Sample Shared", SamePersonAnswer.InWebUi)]  // several actors have the name
    [InlineData("Sample Shared", "Sample A", SamePersonAnswer.InWebUi)]
    [InlineData("Nobody One", "Sample A", SamePersonAnswer.InWebUi, JavinizerConflictResolution.UseScraped)]
    public async Task Name_LeftOpen_SaysWhatWouldSettleIt(string scraped, string known, SamePersonAnswer expected, string allowed = JavinizerConflictResolution.AddAlias)
    {
        await factory.AddRangeAsync(
            new Actor { FirstName = "Sample A" },
            new Actor { FirstName = "Sample B" },
            new Actor { FirstName = "Sample C", Aliases = { new ActorAlias { Name = "Sample Shared" } } },
            new Actor { FirstName = "Sample D", Aliases = { new ActorAlias { Name = "Sample Shared" } } });
        var conflict = Conflict(JavinizerConflictField.Name, scraped, known);
        conflict.AllowedResolutions = [allowed];
        open.Add(conflict);

        Assert.Equal(expected, Assert.Single(await SettleAsync()).Answer);
        Assert.Empty(resolved);
    }

    [Fact]
    public async Task Name_AliasRefused_KeepsTheKnownNameInstead()
    {
        await AddActorsAsync();
        open.Add(Conflict(JavinizerConflictField.Name, "Momona Kito", "Mikami Yua"));
        javinizer.ResolveActressConflictAsync(5, JavinizerConflictResolution.AddAlias, null, Arg.Any<CancellationToken>()).Returns(OperationResult.Fail("owned by another"));

        Assert.Empty(await SettleAsync());
        Assert.Equal([(5, JavinizerConflictResolution.KeepKnown, null)], resolved);
    }

    [Fact]
    public async Task Photo_KeepsTheKnownOne()
    {
        open.Add(Conflict(JavinizerConflictField.Photo, "https://a/1.jpg", "https://a/2.jpg"));

        Assert.Empty(await SettleAsync());
        Assert.Equal([(5, JavinizerConflictResolution.KeepKnown, null)], resolved);
    }

    [Fact]
    public async Task Identity_WithADmmId_IsConfirmedWhenJavbuddyKnowsTheName()
    {
        await AddActorsAsync();
        open.Add(Conflict(JavinizerConflictField.Identity, "Hatano Yui", "Hatano Yui", new() { Id = 40, DmmId = 1234 }));

        Assert.Empty(await SettleAsync());
        Assert.Equal([(5, JavinizerConflictResolution.UseScraped, null)], resolved);
    }

    [Fact]
    public async Task Identity_WithoutADmmId_GoesToTheVerifiedActressOfTheSameActor()
    {
        await AddActorsAsync();
        open.Add(Conflict(JavinizerConflictField.Identity, "Hatano Yui", "Hatano Yui", new() { Id = 40 }));
        javinizer.SearchActressesAsync("Hatano Yui", Arg.Any<CancellationToken>()).Returns(new JavinizerActressSearchResult(true,
        [
            new() { Id = 9, FirstName = "Yui", LastName = "Hatano", Verified = false },
            new() { Id = 10, FirstName = "Yua", LastName = "Mikami", Verified = true },
            new() { Id = 12, FirstName = "Yui", LastName = "Hatano", Verified = true },
            new() { Id = 11, FirstName = "Yui", LastName = "Hatano", Verified = true },
        ], null));

        Assert.Empty(await SettleAsync());
        Assert.Equal([(5, JavinizerConflictResolution.Reassign, 11)], resolved);
    }

    [Theory]
    [InlineData("Somebody New", 1234)]
    [InlineData("Hatano Yui", 0)] // known, but javinizer-go has nobody to give the credit to
    public async Task Identity_IsLeftToTheUserOtherwise(string scraped, int dmmId)
    {
        await AddActorsAsync();
        open.Add(Conflict(JavinizerConflictField.Identity, scraped, scraped, new() { Id = 40, DmmId = dmmId }));

        Assert.True(Assert.Single(await SettleAsync()).IsIdentity);
        Assert.Empty(resolved);
    }

    [Fact]
    public async Task ExcludedMovies_AreLeftAlone()
    {
        open.Add(Conflict(JavinizerConflictField.Photo, "a", "b"));

        Assert.Empty(await SettleAsync(excluded: true));
        Assert.Empty(resolved);
    }

    [Fact]
    public async Task UnreadableConflicts_DontFail()
    {
        javinizer.GetActressConflictsAsync("abc00123", Arg.Any<CancellationToken>()).Returns(new JavinizerActressConflictsResult(false, null, "404"));

        Assert.Empty(await SettleAsync());
    }
}

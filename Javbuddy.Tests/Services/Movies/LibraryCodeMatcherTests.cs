using Javbuddy.Models;
using Javbuddy.Services.Movies;
using Javbuddy.Services.R18Dev;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.Time.Testing;

namespace Javbuddy.Tests.Services.Movies;

public class LibraryCodeMatcherTests
{
    private static TrackedMovieRef Tracked(int id, string code, MovieStatus status = MovieStatus.Got) => new(id, code, status);

    private static DeletedMovie Deleted(string code) => new()
    {
        Code = code,
        NormalizedCode = CodeNormalization.Normalize(code),
        CanonicalKey = CodeNormalization.GetCanonicalKey(code),
    };

    [Theory]
    [InlineData("ABP-123")]
    [InlineData("abp-123")]
    [InlineData("ABP123")]
    [InlineData(" abp 123 ")]
    public void Match_ExactNormalizedCode(string code)
    {
        var index = new LibraryCodeIndex([Tracked(1, "ABP-123")]);

        Assert.Equal(1, index.Match(code).Tracked?.Id);
    }

    [Theory]
    [InlineData("ABP-001")]
    [InlineData("118ABP-001")]
    [InlineData("ABP-0001")]
    [InlineData("ABP-1DOD")]
    public void Match_CanonicalKey_ToleratesZeroPaddingAndDistributorVariants(string code)
    {
        var index = new LibraryCodeIndex([Tracked(7, "ABP-1")]);

        var match = index.Match(code);

        Assert.Equal(7, match.Tracked?.Id);
        Assert.Equal("ABP-1", match.Tracked?.Code);
    }

    [Theory]
    [InlineData("1pondo-010120_001", "1pondo-010120_002")]
    [InlineData("heydouga-4017-123", "heydouga-4017-456")]
    [InlineData("tokyo-hot-n1234", "tokyo-hot-k1234")]
    public void Match_AnotherUncensoredReleaseIsNotTheTrackedOrDeletedMovie(string known, string sibling)
    {
        var none = new LibraryCodeIndex([Tracked(1, known)], [Deleted(known)]).Match(sibling);

        Assert.Null(none.Tracked);
        Assert.Null(none.Deleted);
        Assert.Equal(1, new LibraryCodeIndex([Tracked(1, known)]).Match(known.Replace('_', '-')).Tracked?.Id);
    }

    [Fact]
    public void Match_ExactCodeBeatsACanonicalSibling()
    {
        // Both share the canonical key ABP-1; the exact code picks its own movie, whichever comes first.
        var index = new LibraryCodeIndex([Tracked(1, "ABP-1"), Tracked(2, "ABP-001")]);

        Assert.Equal(2, index.Match("ABP-001").Tracked?.Id);
        Assert.Equal(1, index.Match("ABP-1").Tracked?.Id);
        Assert.Equal(1, index.Match("ABP-01").Tracked?.Id);
    }

    [Fact]
    public void Match_UntrackedCodeInDeleteHistory_IsDeleted_ExactOrCanonical()
    {
        var index = new LibraryCodeIndex(Array.Empty<TrackedMovieRef>(), [Deleted("MIDE-001")]);

        Assert.Equal("MIDE-001", index.Match("mide001").Deleted?.Code);
        Assert.Equal("MIDE-001", index.Match("MIDE-00001").Deleted?.Code);
        Assert.Null(index.Match("MIDE-002").Deleted);
    }

    [Fact]
    public void Match_TrackedMovieWinsOverDeleteHistory()
    {
        var index = new LibraryCodeIndex([Tracked(3, "MIDE-001")], [Deleted("MIDE-001")]);

        var match = index.Match("MIDE-001");

        Assert.Equal(3, match.Tracked?.Id);
        Assert.Null(match.Deleted);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("-")]
    public void Match_CodeWithNoKey_NeverMatches_EvenAMovieWithABlankCode(string? code)
    {
        var index = new LibraryCodeIndex([Tracked(1, ""), Tracked(2, " ")], [new DeletedMovie { Code = "", NormalizedCode = "", CanonicalKey = "" }]);

        var match = index.Match(code);

        Assert.Null(match.Tracked);
        Assert.Null(match.Deleted);
        Assert.Equal("", match.NormalizedCode);
    }

    [Fact]
    public void Match_UnknownCode_IsNeitherTrackedNorDeleted()
    {
        var index = new LibraryCodeIndex([Tracked(1, "ABP-123")], [Deleted("MIDE-001")]);

        var match = index.Match("SSIS-999");

        Assert.Null(match.Tracked);
        Assert.Null(match.Deleted);
        Assert.Equal("SSIS999", match.NormalizedCode);
        Assert.Equal("SSIS-999", match.CanonicalKey);
    }

    [Fact]
    public async Task MatchAsync_ReadsTheLibrarySnapshot_WithIds_InInputOrder()
    {
        using var factory = new TestDbContextFactory();
        var got = new Movie { Code = "ABP-1", Status = MovieStatus.Got };
        await factory.AddRangeAsync(got, new Movie { Code = "SSIS-100", Status = MovieStatus.Missing }, Deleted("MIDE-001"));
        var gotId = got.Id;
        using var cache = TestServices.R18DevLibrarySnapshotCache(factory, new FakeTimeProvider());
        var matcher = new LibraryCodeMatcher(cache);

        var matches = await matcher.MatchAsync(["118ABP-001", "nonsense", "SSIS100", "MIDE-1", "ABP-1"]);
        var single = await matcher.MatchAsync("abp-0001");

        Assert.Equal(gotId, matches[0].Tracked?.Id);
        Assert.Equal("ABP-1", matches[0].Tracked?.Code);
        Assert.Null(matches[1].Tracked);
        Assert.Equal(MovieStatus.Missing, matches[2].Tracked?.Status);
        Assert.Equal("MIDE-001", matches[3].Deleted?.Code);
        Assert.Equal(gotId, matches[4].Tracked?.Id);
        Assert.Equal(gotId, single.Tracked?.Id);
    }

    [Fact]
    public void Snapshot_SharesOneIndexAcrossCalls()
    {
        var snapshot = new R18DevLibrarySnapshot([Tracked(1, "ABP-1")], []);

        Assert.Same(snapshot.Index, snapshot.Index);
        Assert.Equal(1, snapshot.Index.Match("ABP-001").Tracked?.Id);
    }
}

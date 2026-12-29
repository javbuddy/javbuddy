using Javbuddy.Components.Pages.ActorMissingSections;
using Javbuddy.Services.R18Dev;

namespace Javbuddy.Tests.Components.Pages.ActorMissingSections;

public class ActorMissingFilterStateTests
{
    private static R18DevReleaseRow Row(string code, string status = "missing", string title = "Title", string? maker = null, int? year = 2026,
        int actresses = 1, bool compilation = false, string? canonicalKey = null) =>
        new(new R18DevFilmographyEntry(code, title, null, year is { } y ? new DateOnly(y, 1, 1) : null, null, maker, ActressCount: actresses, IsCompilation: compilation),
            status, status, "", canonicalKey ?? code);

    private static IEnumerable<string> Codes(ActorMissingReleases releases) => releases.Rows.Select(r => r.Movie.DvdId);

    [Fact]
    public void AsThePageOpens_FourFiltersAreOn_AndItIsTheDefault()
    {
        var filter = new ActorMissingFilterState();

        Assert.Equal((4, true), (filter.ActiveFilterCount, filter.IsDefault));
        Assert.Equal((SortFieldOption.ReleaseDate, true), (filter.SortField, filter.SortDescending));
    }

    public static TheoryData<string, int> Changes => new()
    {
        { "status", 4 }, { "text", 4 }, { "maker", 5 }, { "year", 5 }, { "duplicates", 3 }, { "deleted", 3 },
        { "distributor", 3 }, { "compilations", 3 }, { "solo", 5 }, { "vr", 5 }, { "posters", 5 },
    };

    [Theory]
    [MemberData(nameof(Changes))]
    public void EachChange_IsNoLongerTheDefault_UntilReset(string change, int count)
    {
        var filter = new ActorMissingFilterState();
        switch (change)
        {
            case "status": filter.Status = StatusFilterOption.Got; break;
            case "text": filter.Text = "abc"; break;
            case "maker": filter.Makers.Add("Studio A"); break;
            case "year": filter.Years.Add("2026"); break;
            case "duplicates": filter.HideDuplicates = false; break;
            case "deleted": filter.HidePreviouslyDeleted = false; break;
            case "distributor": filter.HideDistributorReleases = false; break;
            case "compilations": filter.HideCompilations = false; break;
            case "solo": filter.SoloOnly = true; break;
            case "vr": filter.HideVr = true; break;
            case "posters": filter.OnlyWithPosters = true; break;
        }
        Assert.Equal((count, false), (filter.ActiveFilterCount, filter.IsDefault));

        filter.Reset();

        Assert.Equal((4, true), (filter.ActiveFilterCount, filter.IsDefault));
    }

    [Fact]
    public void Reset_KeepsTheSort()
    {
        var filter = new ActorMissingFilterState();
        filter.SelectSort(SortFieldOption.Title);

        filter.Reset();

        Assert.Equal((SortFieldOption.Title, false), (filter.SortField, filter.SortDescending));
    }

    [Fact]
    public void SelectSort_TurnsTheSameFieldAround_AndStartsAnotherInItsOwnDirection()
    {
        var filter = new ActorMissingFilterState();

        filter.SelectSort(SortFieldOption.ReleaseDate);
        Assert.False(filter.SortDescending);
        filter.SelectSort(SortFieldOption.Code);
        Assert.False(filter.SortDescending);
        filter.SelectSort(SortFieldOption.Code);
        Assert.True(filter.SortDescending);
        filter.SelectSort(SortFieldOption.ReleaseDate);
        Assert.Equal((SortFieldOption.ReleaseDate, true), (filter.SortField, filter.SortDescending));
    }

    [Fact]
    public void Counts_LeaveOutOnlyTheStatusFilter_AndSayHowManyDeletedAreHidden()
    {
        var filter = new ActorMissingFilterState { Status = StatusFilterOption.Wanted };

        var shown = filter.Apply([Row("A-1"), Row("A-2", "wanted"), Row("A-3", "got"), Row("A-4", "deleted"), Row("A-5", compilation: true)]);

        Assert.Equal(["A-2"], Codes(shown));
        Assert.Equal((3, 1, 1, 1, 1), (shown.TotalCount, shown.UntrackedCount, shown.WantedCount, shown.GotCount, shown.DeletedCount));

        filter.HidePreviouslyDeleted = false;
        filter.Status = null;
        shown = filter.Apply([Row("A-1"), Row("A-4", "deleted")]);
        Assert.Equal((2, 1, 1), (shown.TotalCount, shown.UntrackedCount, shown.DeletedCount));
    }

    [Fact]
    public void Duplicates_AreCountedOnlyWhileHidden()
    {
        R18DevReleaseRow[] rows = [Row("ABC-1", canonicalKey: "ABC-1"), Row("ABC-001", canonicalKey: "ABC-1")];
        var filter = new ActorMissingFilterState();

        var hidden = filter.Apply(rows);
        filter.HideDuplicates = false;
        var all = filter.Apply(rows);

        Assert.Equal((1, 1), (hidden.Rows.Count, hidden.DuplicateCount));
        Assert.Equal((2, 0), (all.Rows.Count, all.DuplicateCount));
    }

    [Fact]
    public void MakerYearAndText_Combine()
    {
        var filter = new ActorMissingFilterState { Text = " BATH " };
        filter.Makers.Add("studio a");
        filter.Years.Add("2026");

        var shown = filter.Apply([
            Row("A-1", title: "Bath", maker: "Studio A"),
            Row("BATH-2", maker: "Studio A"),
            Row("A-3", maker: "Studio A"),
            Row("A-4", title: "Bath", maker: "Studio B"),
            Row("A-5", title: "Bath"),
            Row("A-6", title: "Bath", maker: "Studio A", year: 2025),
            Row("A-7", title: "Bath", maker: "Studio A", year: null),
        ]);

        Assert.Equal(["A-1", "BATH-2"], Codes(shown));
    }

    [Fact]
    public void UndatedReleases_SortLastInBothDirections()
    {
        R18DevReleaseRow[] rows = [Row("A-1", year: null), Row("A-2", year: 2025), Row("A-3", year: 2026)];
        var filter = new ActorMissingFilterState();

        Assert.Equal(["A-3", "A-2", "A-1"], Codes(filter.Apply(rows)));
        filter.SelectSort(SortFieldOption.ReleaseDate);
        Assert.Equal(["A-2", "A-3", "A-1"], Codes(filter.Apply(rows)));
    }
}

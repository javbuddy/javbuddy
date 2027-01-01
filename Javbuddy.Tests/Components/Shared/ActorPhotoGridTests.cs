using System.Globalization;
using Bunit;
using Javbuddy.Components.Shared;
using Javbuddy.Services.Actors;

namespace Javbuddy.Tests.Components.Shared;

/// <summary>What <c>ActorPhotosTests</c> doesn't reach: the grid without headings, cut short or with something below it.</summary>
public class ActorPhotoGridTests : BunitContext
{
    private const double Row = 224;

    public ActorPhotoGridTests() => JSInterop.Mode = JSRuntimeMode.Loose;

    private static IReadOnlyList<ActorPhotoGroup> Squares(int count, int firstId = 1) =>
        [new(null, [.. Enumerable.Range(firstId, count).Select(id => new ActorPhotoSummary(id, null, DateTime.UnixEpoch))])];

    private IRenderedComponent<ActorPhotoGrid> RenderGrid(IReadOnlyList<ActorPhotoGroup>? groups, int? maxRows = null, object? listKey = null) =>
        Render<ActorPhotoGrid>(p => p
            .Add(x => x.Groups, groups)
            .Add(x => x.MaxRows, maxRows)
            .Add(x => x.ListKey, listKey)
            .Add(x => x.Alt, (_, index) => $"Photo {index + 1}"));

    // 900px fit four squares a row, 1124px five.
    private static Task<double> MeasureAsync(IRenderedComponent<ActorPhotoGrid> cut, double width = 900, double top = 0) =>
        cut.InvokeAsync(() => cut.Instance.OnLayoutMetricsChanged(width, 0, 0, 220, top, 900, null));

    private static double TotalHeight(IRenderedComponent<ActorPhotoGrid> cut) =>
        double.Parse(cut.Find(".actor-photos-timeline").GetAttribute("data-total-height")!, CultureInfo.InvariantCulture);

    private static int FirstId(IRenderedComponent<ActorPhotoGrid> cut) =>
        int.Parse(cut.Find(".actor-photo-tile-img").GetAttribute("data-src")!.Split('/')[2], CultureInfo.InvariantCulture);

    [Fact]
    public void WithoutPhotosYet_ShowsAnEmptySection_AndDoesNotStartTheScript()
    {
        var cut = RenderGrid(null);

        Assert.Equal("true", cut.Find(".actor-photos-timeline").GetAttribute("aria-busy"));
        Assert.DoesNotContain(JSInterop.Invocations, i => i.Identifier == "import");

        cut.Render(p => p.Add(x => x.Groups, Squares(3)));
        Assert.Equal(3, cut.FindAll(".actor-photo-tile").Count);
        Assert.Contains(JSInterop.Invocations, i => i.Identifier == "import");
    }

    [Fact]
    public async Task AltText_CountsThePhotosLeftOut()
    {
        var cut = RenderGrid(Squares(4000));
        Assert.Empty(cut.FindAll("h2"));
        await MeasureAsync(cut);

        await cut.InvokeAsync(() => cut.Instance.SetViewport(
            int.Parse(cut.Find(".actor-photos-timeline").GetAttribute("data-generation")!, CultureInfo.InvariantCulture), 500 * Row, 900));

        Assert.True(FirstId(cut) > 1000);
        Assert.Equal($"Photo {FirstId(cut)}", cut.Find(".actor-photo-tile-img").GetAttribute("alt"));
    }

    // The movies below an actor's photos must not move away because the photos above them took more or fewer rows.
    [Theory]
    [InlineData(null)]
    [InlineData(5)]
    public async Task Resize_WithTheViewportPastTheGrid_KeepsItsDistanceToTheEnd(int? maxRows)
    {
        var cut = RenderGrid(Squares(4000), maxRows);
        await MeasureAsync(cut);
        var end = TotalHeight(cut);

        var top = await MeasureAsync(cut, 1124, end + 300);

        Assert.Equal(TotalHeight(cut) + 300, top, 3);
        Assert.Equal(maxRows is not null, TotalHeight(cut) == end);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ANewList_StaysWhereTheUserIs_UnlessItsKeyIsAnother(bool sameKey)
    {
        var cut = RenderGrid(Squares(4000), listKey: "all");
        await MeasureAsync(cut);
        await MeasureAsync(cut, top: 500 * Row);
        Assert.True(FirstId(cut) > 1000);

        cut.Render(p => p.Add(x => x.Groups, Squares(3999, 2)).Add(x => x.ListKey, sameKey ? "all" : "album"));

        Assert.Equal(sameKey, FirstId(cut) > 1000);
    }
}

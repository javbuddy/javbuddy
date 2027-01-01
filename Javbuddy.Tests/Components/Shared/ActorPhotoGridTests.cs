using System.Globalization;
using Bunit;
using Javbuddy.Components.Shared;
using Javbuddy.Services.Actors;
using Microsoft.AspNetCore.Http;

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

    [Fact]
    public void WithAnInitialView_TheFirstRenderHasTheWholeHeight_AndTheRowsLeft()
    {
        var cut = Render<ActorPhotoGrid>(p => p
            .Add(x => x.Groups, Squares(4000))
            .Add(x => x.InitialView, new ActorPhotoGridView(new(900, 0, 0, 220), 500 * Row, 900))
            .Add(x => x.Alt, (_, index) => $"Photo {index + 1}"));

        Assert.Equal(1000 * Row, TotalHeight(cut), 3);
        // A page opened at its top has photos there too, until the browser has said where it is.
        Assert.Equal(20, cut.FindAll(".actor-photos-top-rows .actor-photo-tile").Count);
        Assert.Equal(1, FirstId(cut));
        var rows = cut.FindAll(".actor-photos-timeline-section .actor-photo-tile-img");
        Assert.InRange(rows.Count, 10, 200);
        Assert.Contains(rows, img => img.GetAttribute("data-src") == "/actor-photo/2001/thumb");
        Assert.Equal("900:0:0:220", cut.Find(".actor-photos-timeline").GetAttribute("data-metrics"));

        cut.InvokeAsync(() => cut.Instance.SetViewport(1, 0, 900));
        Assert.Empty(cut.FindAll(".actor-photos-top-rows"));
        Assert.Equal(1, FirstId(cut));
    }

    [Fact]
    public void AnUnusableInitialView_IsIgnored()
    {
        var cut = Render<ActorPhotoGrid>(p => p
            .Add(x => x.Groups, Squares(4000))
            .Add(x => x.InitialView, new ActorPhotoGridView(new(0, 0, 0, 220), 500, 900))
            .Add(x => x.Alt, (_, index) => $"Photo {index + 1}"));

        Assert.Equal(1, FirstId(cut));
        Assert.Null(cut.Find(".actor-photos-timeline").GetAttribute("data-metrics"));
    }

    [Theory]
    [InlineData("7:900:0:0.5:220:-12.25:800", true)]
    [InlineData("7:900:0:0.5:0:-12.25:800", false)]
    [InlineData("7:900:0:0.5:220:1e308:800", false)]
    [InlineData("7:900:0:0.5:220:-12.25", false)]
    [InlineData("7:900:0:0.5:220:NaN:800", false)]
    [InlineData("7:900:0:0.5:220:x:800", false)]
    [InlineData("7", false)]
    [InlineData("", false)]
    public void TheSavedView_IsReadUnlessItCantBeOne(string cookie, bool isRead)
    {
        var http = new DefaultHttpContext();
        http.Request.Headers.Cookie = $"view={cookie}";

        var view = ActorPhotoGridView.Read(new HttpContextAccessor { HttpContext = http }, "view");

        Assert.Equal(isRead ? ("7", new ActorPhotoGridView(new(900, 0, 0.5, 220), -12.25, 800)) : null, view);
    }
}

using Javbuddy.Models;
using Javbuddy.Services.Movies;
using Javbuddy.Services.SceneMedia;
using Javbuddy.Services.Trickplay;
using Javbuddy.Tests.TestSupport;

namespace Javbuddy.Tests.Services.SceneMedia;

public class ClipMediaSourceTests
{
    private static MovieFile File(int id, string name, bool primary = false, double? duration = 60) =>
        new() { Id = id, FileName = name, IsPrimary = primary, DurationSeconds = duration, Width = 1920, Height = 1080 };

    [Fact]
    public void From_TakesThePrimaryVersion_KeyedByItsTrickplayIdentity()
    {
        var source = ClipMediaSource.From([File(1, "a.mp4"), File(2, "b.mp4", primary: true)]);

        Assert.Equal(2, source.FileId);
        Assert.True(source.MultipleVersions);
        Assert.Equal(TrickplayIdentity.For("b.mp4", 60, 1920, 1080, EyeCrop.None), source.Identity);
        Assert.Equal($"{TrickplayIdentity.ForFileName("b.mp4")}:{source.Identity}", source.Key);
    }

    [Fact]
    public void Matches_OnlyItsOwnKey_AndUnrecordedRowsOnlyWithOneVersion()
    {
        var single = ClipMediaSource.From([File(1, "a.mp4")]);
        var multiple = ClipMediaSource.From([File(1, "a.mp4", primary: true), File(2, "b.mp4")]);
        var other = ClipMediaSource.From([File(2, "b.mp4")]);

        Assert.True(single.Matches(single.Key));
        Assert.False(single.Matches(other.Key));
        Assert.True(single.Matches(null));
        Assert.False(multiple.Matches(null));
        Assert.True(default(ClipMediaSource).Matches(null));
    }

    [Fact]
    public void Key_OfAnUnprobedFile_StillTellsFilesApart()
    {
        var a = ClipMediaSource.From([File(1, "a.mp4", duration: null)]);
        var b = ClipMediaSource.From([File(2, "b.mp4", duration: null)]);

        Assert.NotNull(a.Key);
        Assert.NotEqual(a.Key, b.Key);
    }

    [Fact]
    public void Matches_SurvivesAFirstOrFailedProbe_ButNotOtherContent()
    {
        var unprobed = ClipMediaSource.From([File(1, "a.mp4", duration: null)]);
        var probed = ClipMediaSource.From([File(1, "a.mp4")]);
        var replaced = ClipMediaSource.From([File(1, "a.mp4", duration: 90)]);

        Assert.True(probed.Matches(unprobed.Key));
        Assert.True(unprobed.Matches(probed.Key));
        Assert.False(replaced.Matches(probed.Key));
        Assert.True(probed.Key!.Length <= 64);
    }

    private static ClipMediaSource Source(string? vrType, double? duration = 60) =>
        ClipMediaSource.From([new MovieFile { Id = 1, FileName = "a.mp4", IsPrimary = true, DurationSeconds = duration, Width = duration is null ? null : 4096, Height = duration is null ? null : 4096, VrType = vrType }]);

    [Theory]
    [InlineData(60.0)]
    [InlineData(null)]
    public void AnEyeTheShapeDoesNotTell_OutdatesRowsThatDoNotSayWhatTheyShow(double? duration)
    {
        var (flat, topBottom) = (Source(null, duration), Source("VR360 TB", duration));

        Assert.True(flat.Matches(null));
        Assert.True(flat.Matches(flat.Key));
        Assert.True(flat.Matches(flat.NameKey));
        Assert.False(topBottom.Matches(null));
        Assert.False(topBottom.Matches(topBottom.NameKey));
        Assert.True(topBottom.Matches(topBottom.Key));
        Assert.False(topBottom.Matches(flat.Key));
        Assert.False(flat.Matches(topBottom.Key));
        Assert.True(topBottom.Key!.Length <= 64);
        Assert.True(flat.IsReplacedBy(topBottom));
        Assert.True(topBottom.IsReplacedBy(flat));
        Assert.False(topBottom.IsReplacedBy(Source("VR180 TB", duration)));
    }

    [Fact]
    public void AFirstProbe_KeepsRowsThatNameTheirEye()
    {
        var (unprobed, probed) = (Source("VR360 TB", duration: null), Source("VR360 TB"));

        Assert.True(probed.Matches(unprobed.Key));
        Assert.True(unprobed.Matches(probed.Key));
        Assert.False(unprobed.IsReplacedBy(probed));
        Assert.True(unprobed.ShowsSameEyeAs(probed));
        Assert.False(Source(null, duration: null).ShowsSameEyeAs(probed));
    }

    [Fact]
    public async Task LoadAsync_TellsTheEyeAsTheWholeEntityDoes()
    {
        using var factory = new TestDbContextFactory();
        var movie = new Movie { Code = "ABC-123" };
        movie.MovieFiles.Add(new MovieFile { FileName = "a.mp4", IsPrimary = true, DurationSeconds = 60, Width = 1920, Height = 800, VrTypePinned = true });
        movie.MovieFiles.Add(new MovieFile { FileName = "b.mp4", DurationSeconds = 60, Width = 4096, Height = 4096, VrType = "VR360 TB" });
        await factory.AddAsync(movie);

        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal(ClipMediaSource.From(movie.MovieFiles), await ClipMediaSource.LoadAsync(db, movie.Id));
        foreach (var file in movie.MovieFiles) file.IsPrimary = !file.IsPrimary;
        await using (var save = await factory.CreateDbContextAsync())
        {
            save.UpdateRange(movie.MovieFiles);
            await save.SaveChangesAsync();
        }
        var loaded = await ClipMediaSource.LoadAsync(db, movie.Id);
        Assert.Equal("VR360 TB", loaded.VrType);
        Assert.Equal(ClipMediaSource.From(movie.MovieFiles), loaded);
    }

    [Theory]
    [InlineData("a.mp4", 60.0, "b.mp4", 60.0, true)]    // another file
    [InlineData("a.mp4", 60.0, "a.mp4", 90.0, true)]    // other content
    [InlineData("a.mp4", 60.0, "A.mp4", 60.0, false)]
    [InlineData("a.mp4", null, "a.mp4", 60.0, false)]   // probed for the first time
    public void IsReplacedBy(string before, double? beforeDuration, string after, double? afterDuration, bool expected) =>
        Assert.Equal(expected, ClipMediaSource.From([File(1, before, duration: beforeDuration)])
            .IsReplacedBy(ClipMediaSource.From([File(1, after, duration: afterDuration)])));
}

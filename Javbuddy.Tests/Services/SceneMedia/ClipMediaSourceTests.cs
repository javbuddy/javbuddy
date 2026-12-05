using Javbuddy.Models;
using Javbuddy.Services.SceneMedia;
using Javbuddy.Services.Scenes;
using Javbuddy.Services.Trickplay;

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
        Assert.Equal(TrickplayIdentity.For("b.mp4", 60, 1920, 1080), source.Identity);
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

    [Fact]
    public void CardVersions_WithoutAMediaService_StillRequireTheRowsFile()
    {
        var source = ClipMediaSource.From([File(1, "a.mp4", primary: true), File(2, "b.mp4")]);
        var row = new CachedImage { Index = 5, Variant = "thumb", SceneStartMs = 1000, SceneEndMs = 2000, SourceIdentity = source.Key };
        var versions = new ClipMediaVersions(new[] { row }.ToLookup(c => (c.Index, c.Variant)), null, null);

        Assert.NotNull(versions.Of(5, "thumb", new SceneMediaWindow(1000, 2000, source)));
        Assert.Null(versions.Of(5, "thumb", new SceneMediaWindow(1000, 2000, ClipMediaSource.From([File(2, "b.mp4")]))));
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

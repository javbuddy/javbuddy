using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Torrents.SortWizard;

namespace Javbuddy.Tests.Services.Torrents.SortWizard;

public sealed class SortSelectionTests
{
    private readonly SortSelection selection = new();

    private static FileInfoDto Video(string name, long size = 1000, string? code = "ABCD-123") =>
        new() { Name = name, Path = $"/dl/{name}", Size = size, Matched = code is not null, MovieId = code };

    private void Suggest(params FileInfoDto[] files)
    {
        selection.AddScanned(files);
        selection.Suggest(_ => true);
    }

    private static IEnumerable<string?> Names(SelectedMovie movie) => movie.Files.Select(f => f.Name);

    [Fact]
    public void AnAdMatchedByItsFolder_IsLeftOut_AndNothingIsOpen()
    {
        Suggest(Video("ad.mp4", 1_900_000), Video("ABCD-123.mp4", 2_900_000_000), new FileInfoDto { Name = "read.txt", Path = "/dl/read.txt" });

        Assert.Equal(["ABCD-123.mp4"], Names(Assert.Single(selection.Movies)));
        Assert.Equal(["ad.mp4"], selection.LeftOut.Select(f => f.Name));
        Assert.True(selection.IsClear);
    }

    [Fact]
    public void NumberedParts_AreMergedInTheirOrder()
    {
        Suggest(Video("ABCD-123-2.mp4"), Video("ABCD-123-10.mp4"), Video("ABCD-123-1.mp4"));
        Assert.Null(Assert.Single(selection.Movies).Merge);

        selection.Set("/dl/ABCD-123-10.mp4", false);

        var movie = Assert.Single(selection.Movies);
        Assert.Equal((true, "ABCD-123"), (movie.Merge, movie.ChapterName));
        Assert.Equal(["ABCD-123-1.mp4", "ABCD-123-2.mp4"], Names(movie));
        Assert.True(selection.IsClear);
        Assert.Equal("ABCD-123", Assert.Single(selection.ToPlan()).ChapterName);
    }

    [Fact]
    public void AMerge_IsNamedAfterTheDownloadedMovie_HoweverTheFilesWriteIt()
    {
        selection.DownloadCode = "ABCD-123";
        Suggest(Video("abcd00123_1_8k.mp4", code: "ABCD00123"), Video("abcd00123_2_8k.mp4", code: "ABCD00123"));

        Assert.Equal("ABCD-123", Assert.Single(selection.Movies).ChapterName);
        // The scanned code, so the name can follow what the lookup finds.
        Assert.Equal("ABCD00123", Assert.Single(selection.ToPlan()).ChapterName);

        selection.SetChapterName("ABCD00123", "DEMO-305");
        Assert.Equal("DEMO-305", Assert.Single(selection.ToPlan()).ChapterName);

        selection.DownloadCode = "WXYZ-001";
        selection.Forget();
        Suggest(Video("abcd00123_1_8k.mp4", code: "ABCD00123"), Video("abcd00123_2_8k.mp4", code: "ABCD00123"));
        Assert.Equal("ABCD00123", Assert.Single(selection.Movies).ChapterName);
    }

    [Fact]
    public void AVideoTheLibraryDoesntRecognize_StaysSelected_ButIsLeftToTheUser()
    {
        Suggest(Video("ABCD-123.flv"));

        Assert.Equal(["ABCD-123.flv"], Names(Assert.Single(selection.Movies)));
        Assert.NotNull(selection.LibraryWarning);
        Assert.False(selection.IsClear);
    }

    [Fact]
    public void PartsTheLibraryDoesntRecognize_AreFineOnceMerged()
    {
        Suggest(Video("ABCD-123-1.m2ts"), Video("ABCD-123-2.m2ts"));

        Assert.True(Assert.Single(selection.Movies).Merge);
        Assert.Null(selection.LibraryWarning);
        Assert.True(selection.IsClear);
    }

    [Fact]
    public void TwoVersions_AskWhetherTheyBelongTogether()
    {
        Suggest(Video("ABCD-123.mp4"), Video("ABCD-123-4k.mp4"));
        Assert.Null(Assert.Single(selection.Movies).Merge);
        Assert.False(selection.IsClear);

        selection.SetMerge("ABCD-123", false);

        Assert.False(Assert.Single(selection.Movies).Merge);
        Assert.Null(Assert.Single(selection.ToPlan()).ChapterName);
    }

    [Fact]
    public void WhatCantBeMerged_StaysSeparate()
    {
        selection.MergeUnavailableReason = "no ffmpeg";
        Suggest(Video("ABCD-123-1.mp4"), Video("ABCD-123-2.mp4"));

        Assert.False(Assert.Single(selection.Movies).Merge);
        Assert.False(selection.IsClear);
    }

    [Fact]
    public void PartsNextToTheirMergedVideo_AreLeftOut()
    {
        Suggest(Video("ABCD-123-1.mp4", 1000), Video("ABCD-123-2.mp4", 2000), Video("ABCD-123.mp4", 3010));

        Assert.Equal(["ABCD-123.mp4"], Names(Assert.Single(selection.Movies)));
    }

    [Fact]
    public void APack_HasOneEntryPerMovie_WhateverTheCase()
    {
        Suggest(Video("EFGH-456.mp4", code: "EFGH-456"), Video("ABCD-123-A.mp4", code: "abcd-123"), Video("ABCD-123-B.mp4"));

        Assert.Equal(["ABCD-123", "EFGH-456"], selection.Movies.Select(m => m.Code));
        Assert.True(selection.Movies[0].Merge);
        Assert.True(selection.IsClear);
    }

    [Fact]
    public void WithoutAnyCode_EveryVideoIsSuggested_AndNeedsOne()
    {
        Suggest(Video("movie.mp4", code: null));
        Assert.Null(Assert.Single(selection.Movies).Code);
        Assert.False(selection.IsClear);

        selection.SetCode(["/dl/movie.mp4"], " efgh-456 ");

        var plan = Assert.Single(selection.ToPlan());
        Assert.Equal(("EFGH-456", true), (plan.Code, plan.CodeIsUsers));
        Assert.True(selection.IsClear);
    }

    [Fact]
    public void Move_SetsTheOrder_AndIgnoresWhatDoesntFit()
    {
        Suggest(Video("ABCD-123-1.mp4"), Video("ABCD-123-2.mp4"), Video("ABCD-123-3.mp4"));

        selection.Move("/dl/ABCD-123-1.mp4", -1);
        selection.Move("/dl/ABCD-123-3.mp4", -1);

        Assert.Equal(["ABCD-123-1.mp4", "ABCD-123-3.mp4", "ABCD-123-2.mp4"], Names(selection.Movies[0]));

        selection.Clear();
        selection.Suggest(_ => true);
        Assert.Equal(["ABCD-123-1.mp4", "ABCD-123-2.mp4", "ABCD-123-3.mp4"], Names(selection.Movies[0]));
    }

    [Fact]
    public void AnUnclearVideo_KeepsTheDownloadFromBeingLookedUpUnasked()
    {
        Suggest(Video("ABCD-123.mp4", 2_900_000_000), Video("ABCD-123-bonus.mp4", 90_000_000));

        Assert.Equal(["ABCD-123.mp4"], Names(Assert.Single(selection.Movies)));
        Assert.False(selection.IsClear);
    }

    [Fact]
    public void ALargeVideoWithoutACode_NextToAMovie_IsLeftOutOnlyByTheUser()
    {
        Suggest(Video("ABCD-123.mp4", 2_900_000_000), Video("extra.mp4", 2_000_000_000, code: null));

        Assert.Equal(["ABCD-123.mp4"], Names(Assert.Single(selection.Movies)));
        Assert.False(selection.IsClear);
    }
}

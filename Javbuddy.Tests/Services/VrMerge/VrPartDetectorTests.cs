using Javbuddy.Services.VrMerge;

namespace Javbuddy.Tests.Services.VrMerge;

public class VrPartDetectorTests
{
    // The real devr-041 release folder: 3 real
    // VR parts, a 19 MB spam mp4 with an unrelated Japanese filename, and 3 ad-shortcut .url files.
    private static readonly VrFileEntry Part1 = new(@"D:\scratch\torrent\javbuddy\devr-041\masex.tv@h_1711devr00041_1_8k.mp4", "masex.tv@h_1711devr00041_1_8k.mp4", 1_524_289_600);
    private static readonly VrFileEntry Part2 = new(@"D:\scratch\torrent\javbuddy\devr-041\masex.tv@h_1711devr00041_2_8k.mp4", "masex.tv@h_1711devr00041_2_8k.mp4", 2_532_052_096);
    private static readonly VrFileEntry Part3 = new(@"D:\scratch\torrent\javbuddy\devr-041\masex.tv@h_1711devr00041_3_8k.mp4", "masex.tv@h_1711devr00041_3_8k.mp4", 3_269_696_752);
    private static readonly VrFileEntry SpamFile = new(@"D:\scratch\torrent\javbuddy\devr-041\三上悠亚想要跟你决胜负.mp4", "三上悠亚想要跟你决胜负.mp4", 20_188_289);
    private static readonly VrFileEntry AdShortcut1 = new(@"D:\scratch\torrent\javbuddy\devr-041\ad1.url", "ad1.url", 176);
    private static readonly VrFileEntry AdShortcut2 = new(@"D:\scratch\torrent\javbuddy\devr-041\ad2.url", "ad2.url", 175);

    [Fact]
    public void DetectParts_RealDevr041Folder_RejectsSpamAndShortcuts_OrdersByPartNumber()
    {
        var files = new[] { Part2, SpamFile, Part3, AdShortcut1, Part1, AdShortcut2 };

        var result = VrPartDetector.DetectParts(files);

        Assert.Equal([Part1, Part2, Part3], result);
    }

    [Fact]
    public void DetectParts_FewerThanTwoVideoFiles_ReturnsEmpty()
    {
        var result = VrPartDetector.DetectParts([Part1, AdShortcut1, AdShortcut2]);

        Assert.Empty(result);
    }

    [Fact]
    public void DetectParts_UnrelatedVideoFilesWithNoCommonPrefix_ReturnsEmpty()
    {
        var unrelatedA = new VrFileEntry(@"C:\a\movie-one.mp4", "movie-one.mp4", 1_000_000_000);
        var unrelatedB = new VrFileEntry(@"C:\a\another-file.mp4", "another-file.mp4", 1_000_000_000);

        var result = VrPartDetector.DetectParts([unrelatedA, unrelatedB]);

        Assert.Empty(result);
    }

    [Fact]
    public void DetectParts_MixedExtensionsAtSimilarSize_KeepsOnlyDominantExtensionOfLargestFile()
    {
        var mp4Part1 = new VrFileEntry(@"C:\r\release_1.mp4", "release_1.mp4", 1_000_000_000);
        var mp4Part2 = new VrFileEntry(@"C:\r\release_2.mp4", "release_2.mp4", 1_100_000_000);
        var mkvStray = new VrFileEntry(@"C:\r\release_3.mkv", "release_3.mkv", 1_050_000_000);

        var result = VrPartDetector.DetectParts([mp4Part1, mkvStray, mp4Part2]);

        Assert.Equal([mp4Part1, mp4Part2], result);
    }

    [Fact]
    public void DetectParts_DifferentMovies_AreNotParts()
    {
        Assert.Empty(VrPartDetector.DetectParts([Entry("ABCD-041.mp4", 5_000), Entry("ABCD-077.mp4", 5_000)]));
    }

    [Fact]
    public void DetectParts_Pack_ReturnsThePartsOfOneMovie()
    {
        VrFileEntry[] files = [Entry("ABCD-041_1.mp4", 4_000), Entry("ABCD-041_2.mp4", 4_000), Entry("ABCD-077_1.mp4", 5_000), Entry("ABCD-077_2.mp4", 3_000), Entry("ABCD-099.mp4", 6_000)];

        Assert.Equal(["ABCD-077_1.mp4", "ABCD-077_2.mp4"], VrPartDetector.DetectParts(files).Select(f => f.Name));
    }

    [Fact]
    public void DetectParts_ShortLastPart_IsKept()
    {
        VrFileEntry[] files = [Entry("ABCD-041_1.mp4", 9_000), Entry("ABCD-041_2.mp4", 8_000), Entry("ABCD-041_3.mp4", 2_000)];

        Assert.Equal(files, VrPartDetector.DetectParts(files));
    }

    [Fact]
    public void DetectParts_SeveralAdsNextToOneMovie_AreNotParts()
    {
        Assert.Empty(VrPartDetector.DetectParts([Entry("ad_1.mp4", 2), Entry("ad_2.mp4", 2), Entry("ABCD-041.mp4", 5_000)]));
    }

    [Theory]
    [InlineData("abcd00041-01.mp4", "abcd00041-02.mp4")]
    [InlineData("movie part-01.mp4", "movie part-02.mp4")]
    [InlineData("ABCD-041A.mp4", "ABCD-041B.mp4")]
    public void DetectParts_PartNumberIsNotTakenForAMovieCode(string first, string second)
    {
        Assert.Equal([first, second], VrPartDetector.DetectParts([Entry(second, 5_000), Entry(first, 5_000)]).Select(f => f.Name));
    }

    private static VrFileEntry Entry(string name, long size) => new($"/dl/{name}", name, size);

    [Theory]
    [InlineData(0, "DEVR-041-A")]
    [InlineData(1, "DEVR-041-B")]
    [InlineData(25, "DEVR-041-Z")]
    [InlineData(26, "DEVR-041-27")]
    [InlineData(30, "DEVR-041-31")]
    public void ChapterTitle_UsesLettersThenPartNumbers(int index, string expected)
    {
        Assert.Equal(expected, VrPartDetector.ChapterTitle("DEVR-041", index));
    }

    [Fact]
    public void BuildFfMetadata_ProducesCumulativeMicrosecondBoundaries()
    {
        var parts = new List<(string Title, long DurationMicroseconds)>
        {
            ("DEVR-041-A", 1_140_399_067),
            ("DEVR-041-B", 1_978_432_067),
            ("DEVR-041-C", 1_737_599_933),
        };

        var result = VrPartDetector.BuildFfMetadata(parts);

        Assert.Equal(
            ";FFMETADATA1\n" +
            "[CHAPTER]\nTIMEBASE=1/1000000\nSTART=0\nEND=1140399067\ntitle=DEVR-041-A\n" +
            "[CHAPTER]\nTIMEBASE=1/1000000\nSTART=1140399067\nEND=3118831134\ntitle=DEVR-041-B\n" +
            "[CHAPTER]\nTIMEBASE=1/1000000\nSTART=3118831134\nEND=4856431067\ntitle=DEVR-041-C\n",
            result);
    }

    [Fact]
    public void BuildFfMetadata_EscapesSpecialCharactersInTitle()
    {
        var parts = new List<(string Title, long DurationMicroseconds)> { ("A=B;C#D\\E", 1_000_000) };

        var result = VrPartDetector.BuildFfMetadata(parts);

        Assert.Contains(@"title=A\=B\;C\#D\\E", result);
    }

    [Fact]
    public void BuildConcatList_EscapesSingleQuotes()
    {
        var result = VrPartDetector.BuildConcatList([@"D:\it's a file.mp4", @"D:\plain.mp4"]);

        Assert.Equal(
            "file 'D:\\it'\\''s a file.mp4'\n" +
            "file 'D:\\plain.mp4'\n",
            result);
    }

    [Fact]
    public void DetectParts_FullWidthDigits_SortByValue()
    {
        var parts = new[] { "作品_１０.mp4", "作品_2.mp4", "作品_１.mp4" }.Select(n => new VrFileEntry("/d/" + n, n, 1000)).ToList();

        Assert.Equal(["作品_１.mp4", "作品_2.mp4", "作品_１０.mp4"], VrPartDetector.DetectParts(parts).Select(p => p.Name));
    }

    [Fact]
    public void DetectParts_DigitRunsTooLongForALong_SortByValue()
    {
        var run = new string('9', 24);
        var parts = new[] { $"a_{run}9_2.mp4", $"a_{run}9_1.mp4", $"a_{run}8_3.mp4", "a_0000000000000000000000000000007_4.mp4" }
            .Select(n => new VrFileEntry("/d/" + n, n, 1000)).ToList();

        Assert.Equal(["a_0000000000000000000000000000007_4.mp4", $"a_{run}8_3.mp4", $"a_{run}9_1.mp4", $"a_{run}9_2.mp4"],
            VrPartDetector.DetectParts(parts).Select(p => p.Name));
    }

    [Theory]
    [InlineData("/d/a.mp4'\nfile '/etc/passwd")]
    [InlineData("/d/a\rb.mp4")]
    [InlineData("/d/a\0b.mp4")]
    public void BuildConcatList_RefusesAControlCharacter(string path)
    {
        Assert.Throws<ArgumentException>(() => VrPartDetector.BuildConcatList(["/d/ok.mp4", path]));
    }

    [Theory]
    [InlineData("x-2.mp4|x-1.mp4", "x-1.mp4|x-2.mp4")]
    [InlineData("x_02_8k.mp4|x_01_8k.mp4|x_10_8k.mp4", null)]
    [InlineData("x-cd10.mp4|x-cd1.mp4|x-cd2.mp4|x-cd3.mp4|x-cd4.mp4|x-cd5.mp4|x-cd6.mp4|x-cd7.mp4|x-cd8.mp4|x-cd9.mp4",
        "x-cd1.mp4|x-cd2.mp4|x-cd3.mp4|x-cd4.mp4|x-cd5.mp4|x-cd6.mp4|x-cd7.mp4|x-cd8.mp4|x-cd9.mp4|x-cd10.mp4")]
    [InlineData("x-1.mp4|x-0.mp4", "x-0.mp4|x-1.mp4")]
    [InlineData("ABCD-123B.mp4|abcd-123a.mp4", "abcd-123a.mp4|ABCD-123B.mp4")]
    [InlineData("ABCD-123B8K.mp4|ABCD-123A8K.mp4", "ABCD-123A8K.mp4|ABCD-123B8K.mp4")]
    [InlineData("ABCD-123.mp4|ABCD-124.mp4", null)]
    [InlineData("x-2.mp4|x-3.mp4", null)]
    [InlineData("x-1.mp4|x-1.mkv", null)]
    [InlineData("ABCD-123.mp4|ABCD-123-4k.mp4", null)]
    [InlineData("ABCD-123.mp4|ABCD-123-2.mp4", null)]
    [InlineData("x-1.mp4", null)]
    public void OrderNumberedParts_OnlyTakesNamesThatCountUp(string names, string? expected)
    {
        var parts = VrPartDetector.OrderNumberedParts([.. names.Split('|').Select(n => new VrFileEntry("/d/" + n, n, 1000))]);

        Assert.Equal(expected?.Split('|'), parts?.Select(p => p.Name));
    }

    [Theory]
    [InlineData(1000, 2000, 3010, true)]
    [InlineData(1000, 2000, 2500, false)]
    [InlineData(1000, 1000, 1000, false)]
    public void FindMergedVideo_IsAsLargeAsTheOthersTogether(long first, long second, long third, bool found)
    {
        var merged = new VrFileEntry("/d/c", "c", third);

        Assert.Equal(found ? merged : null, VrPartDetector.FindMergedVideo([new("/d/a", "a", first), new("/d/b", "b", second), merged]));
        Assert.Null(VrPartDetector.FindMergedVideo([new("/d/a", "a", 5), new("/d/b", "b", 5)]));
    }
}

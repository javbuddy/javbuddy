using Javbuddy.Services.Movies;

namespace Javbuddy.Tests.Services.Movies;

public class UncensoredCodeExtractionTests
{
    [Theory]
    [InlineData("cospuri-449", "cospuri-449")]
    [InlineData("carib-010120-001", "carib-010120-001")]
    [InlineData("1pondo-010120_001", "1pondo-010120_001")]
    [InlineData("[HD] 10musume-010120_001.mp4", "10musume-010120_001")]
    [InlineData("pacopacomama-010120_001 1080p", "pacopacomama-010120_001")]
    [InlineData("tokyo-hot-n1234", "tokyo-hot-n1234")]
    [InlineData("10musume-010120-01", "10musume-010120-01")]
    [InlineData("heydouga-4017-123 [1080p]", "heydouga-4017-123")]
    [InlineData("heydouga-4017-PPV123", "heydouga-4017-PPV123")]
    [InlineData("SSNI-081 [1080p]", "SSNI-081")]
    public void ExtractMovieCode_keeps_the_full_uncensored_studio_code(string text, string expected)
    {
        Assert.Equal(expected, CodeNormalization.ExtractMovieCode(text));
    }

    [Theory]
    [InlineData("hhd800.com@ABCD-123", "ABCD-123")]
    [InlineData("[hhd800.com]ABCD-123-C.mp4", "ABCD-123")]
    [InlineData("2024-01-05 ABCD-123", "ABCD-123")]
    [InlineData("[2024-01-05] ABCD-123 - Title", "ABCD-123")]
    [InlineData("2024-01-05-ABCD-123", "ABCD-123")]
    [InlineData("ABCD-123 (2024-01-05)", "ABCD-123")]
    [InlineData("Holiday 2024-01-05", null)]
    [InlineData("ABCD-123.mp4", "ABCD-123")]
    [InlineData("ABCD123.ts", "ABCD123")]
    public void ExtractMovieCode_SkipsASiteNameOrDateInFrontOfTheCode(string text, string? expected)
    {
        Assert.Equal(expected, CodeNormalization.ExtractMovieCode(text));
    }

    [Theory]
    [InlineData("x265 FHD-1080 LUMW-212.mkv", "LUMW-212")]
    [InlineData("HEVC_1080 uhd2160 LUMW-212", "LUMW-212")]
    [InlineData("[HD-720]LUMW212", "LUMW212")]
    [InlineData("AVC-264-LUMW-212", "LUMW-212")]
    [InlineData("HD-1080-60 LUMW-212", "LUMW-212")] // what is left of the label isn't a code either
    [InlineData("x264-1080 H265_2160 LUMW-212", "LUMW-212")]
    [InlineData("SD 480 H 264 LUMW-212", "LUMW-212")]
    [InlineData("LUMW-212 FHD-1080", "LUMW-212")]
    [InlineData("holiday FHD-1440.mp4", null)]
    [InlineData("SD540", null)]
    [InlineData("HD-123", "HD-123")]
    [InlineData("HD-1081", "HD-1081")]
    [InlineData("SD-072", "SD-072")]
    [InlineData("HD720480", "HD720480")]
    [InlineData("UHDV-1080", "UHDV-1080")]
    [InlineData("LUMW-1080", "LUMW-1080")]
    public void ExtractMovieCode_SkipsAQualityLabel(string text, string? expected)
    {
        Assert.Equal(expected, CodeNormalization.ExtractMovieCode(text));
    }

    [Theory]
    [InlineData("FHD-1080 LUMW-212", "LUMW-212")]
    [InlineData("LUMW-212 [FHD-1080]", "LUMW-212")]
    [InlineData("HD-720 [Studio] - Title", "HD-720")]
    [InlineData("HD-720", "HD-720")]
    [InlineData("holiday", null)]
    [InlineData(null, null)]
    public void ExtractFolderCode_TakesAQualityLabelOnlyWhenTheNameHasNothingElse(string? folderName, string? expected)
    {
        Assert.Equal(expected, CodeNormalization.ExtractFolderCode(folderName));
    }

    [Theory]
    [InlineData("carib-010120-001", true)]
    [InlineData("1pondo-010120_001", true)]
    [InlineData("tokyo-hot-n1234", true)]
    [InlineData("  heyzo-prefix-carib-010120-001", false)]
    [InlineData("carib-010120-001 [1080p]", false)]
    [InlineData("cospuri-449", false)]
    [InlineData("SSNI-081", false)]
    [InlineData("PACO-123", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsUncensoredStudioCode_OnlyTrueForAWholeDateCodedStudioCode(string? code, bool expected)
    {
        Assert.Equal(expected, CodeNormalization.IsUncensoredStudioCode(code));
    }

    [Theory]
    [InlineData("carib-010120-001", Javbuddy.Models.MovieContentType.Uncensored)]
    [InlineData("SSNI-081", Javbuddy.Models.MovieContentType.Censored)]
    public void ContentTypeFor_DefaultsToCensoredAndDetectsDateCodedUncensoredCodes(string code, Javbuddy.Models.MovieContentType expected)
    {
        Assert.Equal(expected, MovieAddService.ContentTypeFor(code));
    }
}

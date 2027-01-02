using System.Diagnostics;
using System.Globalization;
using Javbuddy.Services.Prowlarr;
using Xunit.Abstractions;

namespace Javbuddy.Tests.Services.Prowlarr;

public class ReleaseTitleTests(ITestOutputHelper output)
{
    // The movie's own code in any form is given in the movie's.
    [Theory]
    [InlineData("LUMW-233", "LUMW-233 Silver Library 1080p", "LUMW-233", true)]
    [InlineData("LUMW-233", "[FHD] lumw00233", "LUMW-233", true)]
    [InlineData("LUMW-233", "site.com@h_1711lumw00233_4k.mp4", "LUMW-233", true)]
    [InlineData("LUMW-233", "LUMW 233 Silver Library", "LUMW-233", true)]
    [InlineData("LUMW-233", "118LUMW-233", "LUMW-233", true)]
    [InlineData("LUMW-233", "TKLUMW-233", "LUMW-233", true)]
    [InlineData("LUMW-233", "LUMW-233C", "LUMW-233", true)]
    [InlineData("AB-12", "uncut ab-12 1080p", "AB-12", true)]
    [InlineData("T28-585", "t28-585 title", "T28-585", true)]
    [InlineData("FC2-PPV-1234567", "FC2 PPV 1234567 title", "FC2-PPV-1234567", true)]
    [InlineData("carib-010120-001", "Carib-010120-001 title", "carib-010120-001", true)]
    [InlineData("carib-010120-001", "Caribbeancom 010120-001 title", "carib-010120-001", true)]
    // Another movie's.
    [InlineData("LUMW-233", "LUMW-212 Silver Library", "LUMW-212", false)]
    [InlineData("LUMW-233", "lumw00212.mp4", "LUMW-212", false)]
    [InlineData("LUMW-233", "LUMW 212 Silver Library", "LUMW-212", false)]
    [InlineData("LUMW-233", "LUMW-2330", "LUMW-2330", false)]
    [InlineData("LUMW-233", "PCRN-041_4K", "PCRN-041", false)]
    [InlineData("LUMW-233", "h_1711pcrn00041", "PCRN-041", false)]
    [InlineData("LUMW-233", "FC2 PPV 1234567 title", "FC2-PPV-1234567", false)]
    [InlineData("LUMW-233", "1pondo-010120_001", "1pondo-010120_001", false)]
    [InlineData("T28-585", "T28-586", "T28-586", false)]
    [InlineData("AB-12", "AB-123", "AB-123", false)]
    [InlineData("carib-010120-001", "carib-010120-002", "carib-010120-002", false)]
    [InlineData("carib-010120-001", "Caribbeancom 010120-002", "Caribbeancom-010120-002", false)]
    // A quality label beside the code isn't one.
    [InlineData("LUMW-233", "[FHD-1080] LUMW-233", "LUMW-233", true)]
    [InlineData("LUMW-233", "HEVC-265 LUMW-233", "LUMW-233", true)]
    [InlineData("LUMW-233", "x265 FHD-1080 LUMW-212", "LUMW-212", false)]
    [InlineData("LUMW-233", "HEVC265 UHD2160 LUMW-212 4K", "LUMW-212", false)]
    [InlineData("VR-180", "VR-180 title", "VR-180", true)]
    // Of several codes the first one counts, as for the search for wanted movies.
    [InlineData("LUMW-233", "LUMW-233 + PCRN-176", "LUMW-233", true)]
    [InlineData("LUMW-233", "PCRN-176 like LUMW-233", "PCRN-176", false)]
    [InlineData("LUMW-233", "LUMW-201~LUMW-250 pack", "LUMW-201", false)]
    // No code.
    [InlineData("LUMW-233", "Silver Library 1080p", null, null)]
    [InlineData("LUMW-233", "Silver Library WEB-DL 1080p", null, null)]
    [InlineData("LUMW-233", "Silver Library WEB-1080p", null, null)]
    [InlineData("LUMW-233", "Silver Library BDRip720p HEVC265_10bit", null, null)]
    [InlineData("LUMW-233", "Silver Library VR180 8K part-01 2024-05-01", null, null)]
    [InlineData("LUMW-233", "FHD Pack 701-800", null, null)]
    [InlineData("LUMW-233", " ", null, null)]
    [InlineData("LUMW-233", null, null, null)]
    // Two digits are enough for the movie's own series.
    [InlineData("AB-12", "AB-13 title 1080p", "AB-13", false)]
    [InlineData("AB-12", "part-01 AB-13", "AB-13", false)]
    [InlineData("AB-12", "AB-13_4K WEB-1080p", "AB-13", false)]
    [InlineData("AB-12", "ab12 title", "AB-12", true)]
    [InlineData("AB-12", "title part-01", null, null)]
    [InlineData("AB-12", "title ab 13", null, null)]
    [InlineData("AB-12", "CD-13 title", null, null)]
    public void ReadCode_GivesTheCode_AndWhetherItIsTheMovies(string movieCode, string? title, string? code, bool? isMovie) =>
        Assert.Equal((code, isMovie), ReleaseTitle.ReadCode(title, movieCode));

    /// <summary>Codes that only name one movie whole, as in <c>CodeNormalizationTests</c>.</summary>
    [Theory]
    [InlineData("10musume-010120_01", "10musume-010120_02")]
    [InlineData("10mu-010120-01", "10mu-010120-02")]
    [InlineData("1pon-010120_001", "1pon-010120_002")]
    [InlineData("1pondo-010120_001", "1pondo-010120_002")]
    [InlineData("caribpr-010120_001", "caribpr-010120_002")]
    [InlineData("caribbeancompr-010120_001", "caribbeancompr-010120_002")]
    [InlineData("caribpr-010120-001", "carib-010120-001")]
    [InlineData("paco-010120_001", "1pon-010120_001")]
    [InlineData("heydouga-4017-123", "heydouga-4018-123")]
    [InlineData("tokyo-hot-n1234", "tokyo-hot-k1234")]
    [InlineData("TH101-000-123456", "TH101-000-654321")]
    [InlineData("mesubuta-200101_123_01", "mesubuta-200101_456_01")]
    [InlineData("mesubuta-200101_123_01", "mesubuta-200101_123_02")]
    [InlineData("1000giri-130101-ABC", "1000giri-130101-XYZ")]
    [InlineData("H4610-ORI1234", "H0930-ORI1234")]
    [InlineData("H4610-ORI1234", "H4610-TK1234")]
    [InlineData("010120-001-CARIB", "010120-002-CARIB")]
    [InlineData("010120_001-1PON", "010120_001-10MU")]
    [InlineData("010120-001", "010120-002")]
    [InlineData("010120-001", "010120_001")]
    public void ReadCode_OfACodeThatCountsWhole_TellsItFromOneThatDiffersInAPart(string a, string b)
    {
        foreach (var (movie, other) in new[] { (a, b), (b, a) })
        {
            string[] forms = ["{0}", "{0} title 1080p", "[site] {0}-1080p", "{0}.mp4"];
            Assert.All(forms, form => Assert.Equal((movie, true), ReleaseTitle.ReadCode(string.Format(CultureInfo.InvariantCulture, form, movie), movie)));
            Assert.All(forms, form =>
            {
                var (code, isMovie) = ReleaseTitle.ReadCode(string.Format(CultureInfo.InvariantCulture, form, other), movie);
                Assert.False(isMovie);
                // A "-1080p" behind a name ("1000giri-130101-XYZ") can't be told from it.
                Assert.StartsWith(other, code);
            });
        }
    }

    // The ways titles write such a code.
    [Theory]
    [InlineData("carib-010120-001", "010120-001 title", true)]
    [InlineData("carib-010120-001", "010120_001 title", false)]
    [InlineData("1pondo-010120_001", "010120_001 title", true)]
    [InlineData("1pondo-010120_001", "010120-001 title", false)]
    [InlineData("1pondo-010120_001", "[1Pondo] 010120_001 title", true)]
    [InlineData("1pondo-010120_001", "1pon-010120_001-FHD", true)]
    [InlineData("1pondo-010120_001", "1PONDO 010120-001", true)]
    [InlineData("1pondo-010120_001", "Paco 010120_001", false)]
    [InlineData("carib-010120-001", "Caribbeancom-010120-001", true)]
    [InlineData("carib-010120-001", "010120-001-CARIB-1080p", true)]
    [InlineData("carib-010120-001", "010120-001-uncensored", true)]
    [InlineData("carib-010120-001", "010120-001-1PON", false)]
    [InlineData("carib-010120-001", "uncut-carib-010120-001", true)]
    [InlineData("010120-001", "Caribbeancom-010120-001 title", true)]
    [InlineData("010120-001", "uncut-010120-001", true)]
    [InlineData("10musume-010120_01", "10musume 010120_01 title", true)]
    [InlineData("H4610-ORI1234", "h4610 ori1234 title", true)]
    [InlineData("H4610-ORI1234", "[H4610] ORI1234", true)]
    [InlineData("H4610-ORI1234", "H4610ori1234", true)]
    [InlineData("H4610-ORI1234", "H0930 ori1234", false)]
    [InlineData("heydouga-4017-123", "Heydouga 4017-PPV123", true)]
    [InlineData("mesubuta-200101_123_01", "Mesubuta 200101-123-01", true)]
    [InlineData("carib-010120-001", "LUMW-212 title", false)]
    [InlineData("carib-010120-001", "Silver Library 1080p", null)]
    [InlineData("1000giri-130101-ABC", "1000giri-130101-ABC-uncensored", true)]
    [InlineData("1000giri-130101-ABC", "1000giri-130101-ABCD-uncensored", false)]
    // Only a part of the code, or in a form that isn't known.
    [InlineData("heydouga-4017-123", "Heydouga 4017 PPV123 title", null)]
    [InlineData("heydouga-4017-123", "Heydouga 4017 123 title", null)]
    [InlineData("heydouga-4017-123", "heydouga-4017-12 title", false)]
    [InlineData("heydouga-4017-123", "Heydouga 4018 123 title", false)]
    [InlineData("carib-010120-001", "Carib 010120 001 title", null)]
    [InlineData("mesubuta-200101_123_01", "Mesubuta 200101 123 01", null)]
    [InlineData("TH101-000-123456", "TH101 000 123456", null)]
    [InlineData("H4610-ORI1234", "ori1234 title", null)]
    [InlineData("H4610-ORI1234", "H4610.com ori1234 title", null)]
    public void ReadCode_KnowsTheWaysTitlesWriteACodeThatCountsWhole(string movieCode, string title, bool? isMovie)
    {
        var (code, result) = ReleaseTitle.ReadCode(title, movieCode);

        Assert.Equal((isMovie, isMovie is null), (result, code is null));
    }

    // An ordinary movie's title isn't taken for the code of a studio with dates.
    [Theory]
    [InlineData("LUMW-233", "LUMW-233 200101-123", "LUMW-233", true)]
    [InlineData("LUMW-233", "LUMW-212 200101-123", "LUMW-212", false)]
    [InlineData("LUMW-233", "10musume-010120_01 title", "10musume-010120_01", false)]
    public void ReadCode_OfAnOrdinaryMovie_ReadsTheOthersWhole(string movieCode, string title, string code, bool isMovie) =>
        Assert.Equal((code, isMovie), ReleaseTitle.ReadCode(title, movieCode));

    /// <summary>Titles come from indexers, so only the start of a very long one is read.</summary>
    [Theory]
    [InlineData("FC2PPV", "1")]
    [InlineData("", "1")]
    [InlineData("", "a")]
    [InlineData("", "a-")]
    [InlineData("", "010120-001-")]
    [InlineData("", "ab 1")]
    [InlineData("carib", " ")]
    [InlineData("4K", "-1")]
    public void AVeryLongTitle_IsReadQuickly(string start, string repeated)
    {
        var title = start + string.Concat(Enumerable.Repeat(repeated, 200_000));
        Read();
        var watch = Stopwatch.StartNew();

        Read();

        output.WriteLine($"{watch.Elapsed.TotalMilliseconds} ms");
        Assert.InRange(watch.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(5));

        void Read()
        {
            foreach (var movie in new[] { "LUMW-233", "carib-010120-001", "FC2-PPV-1234567" }) ReleaseTitle.ReadCode(title, movie);
            ReleaseTitle.ReadResolution(title);
        }
    }

    [Theory]
    [InlineData("LUMW-233 2160p", 2160)]
    [InlineData("LUMW-233 [4K]", 2160)]
    [InlineData("LUMW-233_4k60fps", 2160)]
    [InlineData("LUMW-233.UHD.x265", 2160)]
    [InlineData("LUMW-233 1080P", 1080)]
    [InlineData("LUMW-233 1080p60", 1080)]
    [InlineData("LUMW-233 WEBRip1080p", 1080)]
    [InlineData("LUMW-233 1920x1080p", 1080)]
    [InlineData("[FHD] LUMW-233", 1080)]
    [InlineData("[FHD-1080] LUMW-233", 1080)]
    [InlineData("FHD1080 LUMW-233", 1080)]
    [InlineData("LUMW-233 720p", 720)]
    [InlineData("LUMW-233-480p", 480)]
    [InlineData("LUMW-233 1080pHEVC", 1080)]
    [InlineData("LUMW-233 4K-120fps", 2160)]
    [InlineData("LUMW-233 4Kx265", 2160)]
    [InlineData("LUMW-233 8K downscaled 2160p", 2160)]
    // A number says more than a label, and the first number counts.
    [InlineData("LUMW-233 4K Remaster 1080p", 1080)]
    [InlineData("LUMW-233 1080p 720p", 1080)]
    // Named by no resolution this tells apart.
    [InlineData("LUMW-233 HD", null)]
    [InlineData("LUMW-233 SD", null)]
    [InlineData("LUMW-233 QHD", null)]
    [InlineData("LUMW-233 8K", null)]
    [InlineData("LUMW-233 4320p", null)]
    [InlineData("LUMW-233 8K UHD", null)]
    [InlineData("LUMW-233 UHD 8K 4320p", null)]
    [InlineData("LUMW-233 UHD 8KVR", null)]
    [InlineData("LUMW-233 1440p", null)]
    [InlineData("LUMW-233 540p", null)]
    [InlineData("LUMW-233 1080i", null)]
    [InlineData("LUMW-233 2160", null)]
    [InlineData("LUMW-233 1080", null)]
    [InlineData("LUMW-233 3840x2160", null)]
    [InlineData("LUMW-233 11080p", null)]
    // A part of a code or a word.
    [InlineData("LUMW-1080", null)]
    [InlineData("FHD-123", null)]
    [InlineData("UHD123", null)]
    [InlineData("4K-123", null)]
    [InlineData("AFHD-233", null)]
    [InlineData("LUMW-1234K", null)]
    [InlineData("4KIDS", null)]
    [InlineData(null, null)]
    public void ReadResolution_KnowsFourAndTheirLabels(string? title, int? expected) =>
        Assert.Equal(expected, ReleaseTitle.ReadResolution(title));
}

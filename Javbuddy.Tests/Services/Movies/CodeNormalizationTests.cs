using Javbuddy.Services.Movies;

namespace Javbuddy.Tests.Services.Movies;

public class CodeNormalizationTests
{
    [Theory]
    [InlineData("sivr-505", "SIVR505")]
    [InlineData("SIVR-505", "SIVR505")]
    [InlineData(" SIVR 505 ", "SIVR505")]
    [InlineData(null, "")]
    [InlineData("", "")]
    [InlineData("   ", "")]
    public void Normalize_UppercasesAndStripsHyphensAndWhitespace(string? input, string expected)
    {
        Assert.Equal(expected, CodeNormalization.Normalize(input));
    }

    [Fact]
    public void GetCanonicalKey_PlainHyphenatedCode_IsUnchanged()
    {
        Assert.Equal("OFJE-600", CodeNormalization.GetCanonicalKey("OFJE-600"));
    }

    [Theory]
    [InlineData("9OFJE-600")]
    [InlineData("OFJE-600DOD")]
    [InlineData("OFJE-600BOD")]
    [InlineData("OFJE600")]
    public void GetCanonicalKey_DistributorVariants_CanonicalizeToTheBaseCode(string variant)
    {
        Assert.Equal("OFJE-600", CodeNormalization.GetCanonicalKey(variant));
    }

    [Fact]
    public void GetCanonicalKey_AlphanumericMakerCode_InsertsHyphen()
    {
        Assert.Equal("T28-585", CodeNormalization.GetCanonicalKey("T28-585"));
        Assert.Equal("T28-585", CodeNormalization.GetCanonicalKey("T28585"));
    }

    [Fact]
    public void GetCanonicalKey_RedundantZeroPadding_IsStripped()
    {
        Assert.Equal(CodeNormalization.GetCanonicalKey("ARMD-710"), CodeNormalization.GetCanonicalKey("ARMD-000710"));
    }

    [Fact]
    public void GetCanonicalKey_UnhyphenatedCode_MatchesHyphenatedForm()
    {
        Assert.Equal(CodeNormalization.GetCanonicalKey("REBD-173"), CodeNormalization.GetCanonicalKey("REBD173"));
        Assert.Equal(CodeNormalization.GetCanonicalKey("DSTH-7014"), CodeNormalization.GetCanonicalKey("DSTH7014"));
    }

    [Theory]
    [InlineData("carib-010120-001", "carib-010120-002")]
    [InlineData("caribbeancom-010120-001", "caribbeancom-010120-002")]
    [InlineData("caribpr-010120_001", "caribpr-010120_002")]
    [InlineData("1pondo-010120_001", "1pondo-010120_002")]
    [InlineData("paco-010120_001", "paco-010120_002")]
    [InlineData("pacopacomama-010120_001", "pacopacomama-010120_002")]
    [InlineData("10musume-010120_01", "10musume-010120_02")]
    [InlineData("10mu-010120-01", "10mu-010120-02")]
    [InlineData("muramura-010120_001", "muramura-010120_002")]
    [InlineData("heydouga-4017-123", "heydouga-4017-456")]
    [InlineData("heydouga-4017-123", "heydouga-4018-123")]
    [InlineData("tokyo-hot-n1234", "tokyo-hot-k1234")]
    // A retailer's suffix doesn't bring the short key back.
    [InlineData("carib-010120-001-HD", "carib-010120-002-HD")]
    // A name the extraction doesn't know, and the studio at the end.
    [InlineData("caribbeancompr-010120_001", "caribbeancompr-010120_002")]
    [InlineData("010120-001-CARIB", "010120-002-CARIB")]
    [InlineData("010120-001-CARIB", "010220-001-CARIB")]
    [InlineData("010120_001-1PON", "010120_001-10MU")]
    // Without a studio, the separator names it.
    [InlineData("010120-001", "010120_001")]
    [InlineData("010120-001", "010120-002")]
    [InlineData("H4610-ORI1234", "H0930-ORI1234")]
    [InlineData("C0930-KI200101", "H0930-KI200101")]
    [InlineData("H4610-ORI1234", "H4610-TK1234")]
    [InlineData("H4610ori1234", "H0930ori1234")]
    [InlineData("heydouga-4017-ppv123", "heydouga-4017-456")]
    [InlineData("carib-010120-001-FHD", "carib-010120-002-FHD")]
    [InlineData("010120-001-CARIB-FHD", "010220-001-CARIB-FHD")]
    [InlineData("010120-001-2", "010120_001-2")]
    [InlineData("mesubuta-200101_123_01", "mesubuta-200101_124_01")]
    [InlineData("1000giri-130101-abc", "1000giri-130101-xyz")]
    [InlineData("1000giri-130101-re", "1000giri-130101-ex")]
    [InlineData("th101-000-123456", "th101-000-123457")]
    public void GetCanonicalKey_DifferentUncensoredMovies_HaveDifferentKeys(string a, string b)
    {
        Assert.NotEqual(CodeNormalization.GetCanonicalKey(a), CodeNormalization.GetCanonicalKey(b));
    }

    [Theory]
    [InlineData("1pondo-010120_001", "1PONDO-010120-001")]
    [InlineData(" Carib-010120-001 ", "CARIB-010120-001")]
    [InlineData("carib-010120-001-4K", "CARIB-010120-001")]
    [InlineData("heydouga_4017_123", "HEYDOUGA-4017-123")]
    [InlineData("heydouga-4017-ppv123", "HEYDOUGA-4017-123")]
    [InlineData("heydouga-4017-PPV-123", "HEYDOUGA-4017-123")]
    [InlineData("carib-010120-001-FHD", "CARIB-010120-001")]
    [InlineData("carib-010120-001-1080p", "CARIB-010120-001")]
    [InlineData("carib-010120-001-CD1", "CARIB-010120-001")]
    [InlineData("carib-010120-001-2", "CARIB-010120-001")]
    [InlineData("tokyo-hot-n1234-1080p", "TOKYO-HOT-N1234")]
    [InlineData("caribbeancompr-010120_001-FHD", "CARIBBEANCOMPR-010120-001")]
    [InlineData("010120_001-1080p", "010120_001")]
    [InlineData("010120-001-CARIB-FHD", "010120-001-CARIB")]
    [InlineData("mesubuta-200101_123_01", "MESUBUTA-200101-123-01")]
    [InlineData("1000giri-130101_abc", "1000GIRI-130101-ABC")]
    [InlineData("th101-000-123456", "TH101-000-123456")]
    [InlineData("H4610ori1234", "H4610-ORI1234")]
    [InlineData("tokyo_hot_n1234", "TOKYO-HOT-N1234")]
    [InlineData("caribbeancompr-010120_001", "CARIBBEANCOMPR-010120-001")]
    [InlineData("010120_001-1pon", "010120-001-1PON")]
    [InlineData("010120_001", "010120_001")]
    [InlineData("h4610_ori1234", "H4610-ORI1234")]
    [InlineData("H4610-ORI-1234", "H4610-ORI1234")]
    // Not one of them: still a distributor's prefix, and padding.
    [InlineData("h_1711ABCD-041", "ABCD-41")]
    [InlineData("ABCD-000123", "ABCD-123")]
    [InlineData("ABCD-010120-01", "ABCD-10120")]
    [InlineData("FC2-PPV-1234567", "FC2-1234567")]
    public void GetCanonicalKey_UncensoredCode_KeepsAllItsParts(string code, string key)
    {
        Assert.Equal(key, CodeNormalization.GetCanonicalKey(code));
    }

    [Fact]
    public void GetCanonicalKey_BlankInput_ReturnsEmpty()
    {
        Assert.Equal("", CodeNormalization.GetCanonicalKey(null));
        Assert.Equal("", CodeNormalization.GetCanonicalKey(""));
    }

    [Fact]
    public void ScoreDvdIdForCanonical_PrefersPlainHyphenatedOverDistributorPrefixed()
    {
        var plain = CodeNormalization.ScoreDvdIdForCanonical("OFJE-600");
        var withDigitPrefix = CodeNormalization.ScoreDvdIdForCanonical("9OFJE-600");

        Assert.True(plain > withDigitPrefix);
    }

    [Fact]
    public void ScoreDvdIdForCanonical_PrefersPlainOverDistributorSuffix()
    {
        var plain = CodeNormalization.ScoreDvdIdForCanonical("OFJE-600");
        var withSuffix = CodeNormalization.ScoreDvdIdForCanonical("OFJE-600DOD");

        Assert.True(plain > withSuffix);
    }

    [Fact]
    public void ScoreDvdIdForCanonical_PosterAndTitle_IncreaseScore()
    {
        var bare = CodeNormalization.ScoreDvdIdForCanonical("OFJE-600");
        var withPosterAndTitle = CodeNormalization.ScoreDvdIdForCanonical("OFJE-600", hasPoster: true, hasTitle: true);

        Assert.True(withPosterAndTitle > bare);
    }

    [Fact]
    public void ScoreDvdIdForCanonical_BlankInput_ReturnsZero()
    {
        Assert.Equal(0, CodeNormalization.ScoreDvdIdForCanonical(""));
    }

    [Theory]
    [InlineData("9OFJE-600", true)]
    [InlineData("h_068OFJE-600", true)]
    [InlineData("h068OFJE600", true)]
    [InlineData("TKMIH-007", true)]
    [InlineData("OFJE-600DOD", true)]
    [InlineData("OFJE-600BOD", true)]
    [InlineData("OFJE-600", false)]
    [InlineData("SIVR-505", false)]
    public void IsDistributorRelease_DetectsKnownDistributorPatterns(string code, bool expected)
    {
        Assert.Equal(expected, CodeNormalization.IsDistributorRelease(code));
    }

    [Fact]
    public void IsDistributorRelease_BlankInput_ReturnsFalse()
    {
        Assert.False(CodeNormalization.IsDistributorRelease(null));
        Assert.False(CodeNormalization.IsDistributorRelease(""));
    }

    [Fact]
    public void GetZeroPaddingToleranceKey_SameCodeDifferentPadding_MatchesEachOther()
    {
        Assert.Equal(
            CodeNormalization.GetZeroPaddingToleranceKey("SAVR-1195"),
            CodeNormalization.GetZeroPaddingToleranceKey("SAVR-01195"));
    }

    [Theory]
    [InlineData("E2E-IMPORT-1")]
    [InlineData("E2E-001")]
    public void GetZeroPaddingToleranceKey_CodeWithDigitsInsideTheLetterPrefix_ReturnsNull(string code)
    {
        // Neither is a plain letters-then-digits code, so unlike CodeNormalization.GetCanonicalKey
        // (which strips both down to the same distributor-stripped key), this narrower key must
        // not treat them as comparable at all.
        Assert.Null(CodeNormalization.GetZeroPaddingToleranceKey(code));
    }

    [Theory]
    [InlineData("SIVR-505")]
    [InlineData(" sivr505 ")]
    [InlineData("SIVR-0505")]
    [InlineData("T28-585")]
    [InlineData("118ABW-001")]
    [InlineData("h_068OFJE-600")]
    [InlineData("OFJE-600DOD")]
    [InlineData("OFJE-600_4K")]
    [InlineData("IESP-049-F")]
    [InlineData("FC2-PPV-1234567")]
    [InlineData("FC2-1234567")]
    [InlineData("KIN8-1234")]
    [InlineData("abc2-123")]
    [InlineData("ABC2_123-4K")]
    [InlineData("3AB2-123")]
    [InlineData("010120_001")]
    [InlineData("carib-010120-001")]
    [InlineData("010120-001-CARIB")]
    [InlineData("heydouga-4017-123")]
    [InlineData("H4610-ORI1234")]
    [InlineData("tokyo-hot-n1234")]
    [InlineData("1000GIRI-130101-ABC")]
    public void LooksLikeCode_AWholeCode_IsTrue(string text) => Assert.True(CodeNormalization.LooksLikeCode(text));

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    [InlineData("-")]
    [InlineData("SIVR")]
    [InlineData("SIVR-")]
    [InlineData("SIVR-5")]
    [InlineData("505")]
    [InlineData("2024")]
    [InlineData("summer 2024")]
    [InlineData("hello world")]
    [InlineData("ABC2-1")]
    [InlineData("ABC2")]
    [InlineData("2024-01-05")]
    [InlineData("2024-01")]
    [InlineData("20240105")]
    [InlineData("the 100 best")]
    [InlineData("ひみつ2")]
    public void LooksLikeCode_AnythingElse_IsFalse(string? text) => Assert.False(CodeNormalization.LooksLikeCode(text));

    [Fact]
    public void GetZeroPaddingToleranceKey_BlankInput_ReturnsNull()
    {
        Assert.Null(CodeNormalization.GetZeroPaddingToleranceKey(null));
        Assert.Null(CodeNormalization.GetZeroPaddingToleranceKey(""));
    }

    [Theory]
    // Plain: one hyphen, and only a number without one loses its zero-padding.
    [InlineData("HRBP-511", "HRBP-511")]
    [InlineData(" hrbp-511 ", "HRBP-511")]
    [InlineData("hrbp511", "HRBP-511")]
    [InlineData("hrbp00511", "HRBP-511")]
    [InlineData("hrbp00011", "HRBP-011")]
    [InlineData("hrbp01195", "HRBP-1195")]
    [InlineData("hrbp11", "HRBP-11")]
    [InlineData("hrbp00000", "HRBP-000")]
    [InlineData("hrbp-00511", "HRBP-00511")]
    [InlineData("pbd123", "PBD-123")]
    [InlineData("cospuri-449", "COSPURI-449")]
    // A distributor's prefix, a retailer's suffix and a maker's number stay.
    [InlineData("118abw-001", "118ABW-001")]
    [InlineData("118abw00001", "118ABW00001")]
    [InlineData("h_068ofje-600", "H_068OFJE-600")]
    [InlineData("tkmih-007", "TKMIH-007")]
    [InlineData("3dsvr-0123", "3DSVR-0123")]
    [InlineData("ofje-600dod", "OFJE-600DOD")]
    [InlineData("ofje-600_4k", "OFJE-600_4K")]
    [InlineData("iesp-049-f", "IESP-049-F")]
    [InlineData("t28-585", "T28-585")]
    [InlineData("t28585", "T28585")]
    [InlineData("s2mbd-012", "S2MBD-012")]
    [InlineData("n1234", "N1234")]
    [InlineData("fc2-ppv-1234567", "FC2-PPV-1234567")]
    [InlineData("fc2ppv1234567", "FC2PPV1234567")]
    [InlineData("fc2-1234567", "FC2-1234567")]
    // A date or a studio's name: as given.
    [InlineData(" carib-010120-001 ", "carib-010120-001")]
    [InlineData("1pondo-010120_001", "1pondo-010120_001")]
    [InlineData("10musume-010120_01", "10musume-010120_01")]
    [InlineData("caribbeancompr-010120_001", "caribbeancompr-010120_001")]
    [InlineData("carib-010120-001-4k", "carib-010120-001-4k")]
    [InlineData("010120-001", "010120-001")]
    [InlineData("010120_001", "010120_001")]
    [InlineData("010120-001-carib", "010120-001-carib")]
    [InlineData("heydouga-4017-ppv123", "heydouga-4017-ppv123")]
    [InlineData("tokyo-hot-n1234", "tokyo-hot-n1234")]
    [InlineData("h4610-ori1234", "h4610-ori1234")]
    [InlineData("C0930-ki200101", "C0930-ki200101")]
    [InlineData("mesubuta-200101_123_01", "mesubuta-200101_123_01")]
    [InlineData("1000giri-130101-abc", "1000giri-130101-abc")]
    [InlineData("th101-000-123456", "th101-000-123456")]
    // No code at all, which only the Add New page takes.
    [InlineData("hello world", "HELLO WORLD")]
    public void ToStandardForm_IsOneFormOfTheSameCode(string code, string expected)
    {
        var standard = CodeNormalization.ToStandardForm(code);

        Assert.Equal(expected, standard);
        Assert.Equal(standard, CodeNormalization.ToStandardForm(standard));
        // The library goes on matching the code as it was given.
        Assert.Equal(CodeNormalization.GetCanonicalKey(code), CodeNormalization.GetCanonicalKey(standard));
    }

    /// <summary>What list_client_torrents suggests, take_over_torrent must take.</summary>
    [Theory]
    [InlineData("[site.com] ABCD-123 1080p")]
    [InlineData("hhd800.com@abcd123.mp4")]
    [InlineData("ABCD-00123-C")]
    [InlineData("118ABCD-123 [FHD]")]
    [InlineData("KIN8-1234 uncensored")]
    [InlineData("ABC2-123.mp4")]
    [InlineData("T28-585")]
    [InlineData("AB12-12345")]
    [InlineData("FC2-PPV-1234567 HD")]
    [InlineData("carib-010120-001 1080p")]
    [InlineData("1pondo_010120_001")]
    [InlineData("10musume-010120-01")]
    [InlineData("010120-001 1080p")]
    [InlineData("010120_001-1pon")]
    [InlineData("heydouga-4017-PPV123")]
    [InlineData("tokyo-hot-n1234")]
    public void LooksLikeCode_TakesWhatExtractMovieCodeFinds(string name)
    {
        var code = CodeNormalization.ExtractMovieCode(name);

        Assert.NotNull(code);
        Assert.True(CodeNormalization.LooksLikeCode(code), code);
    }
}

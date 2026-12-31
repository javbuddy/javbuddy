using Javbuddy.Models;
using Javbuddy.Services.DeoVr;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Playback;

namespace Javbuddy.Tests.Services.DeoVr;

/// <summary>A DeoVR group's FilterJson is a stored format: these pin its property and enum names, so renaming a
/// <see cref="MovieGridFilter"/> property or a filter enum member fails here instead of silently emptying saved groups.</summary>
public class DeoVrGroupFilterTests
{
    private static readonly MovieGridFilter FullFilter = new(
        Status: MovieStatus.Got,
        Libraries: ["Main", "Other"],
        Resolutions: [MovieResolutionFilterOption.FourK],
        ScanTypes: [MovieScanTypeFilterOption.Progressive],
        Codecs: ["hevc"],
        Studios: ["S1"],
        Genres: ["Drama"],
        Features: [MovieFeatureFilterOption.Favorites, MovieFeatureFilterOption.Vr],
        Text: "abc",
        CodePrefix: "MIDV",
        NfoDriftKinds: [NfoDriftKind.ExternalEdit],
        ActorAttributes: new ActorAttributeSelection { CupSizes = ["C"], Height = new IntRange(150, 170), Transgender = TransgenderFilter.Exclude },
        ActorIds: [1],
        ActorTagIds: [2],
        MatchAllGenres: true,
        MatchAllActorTags: true,
        Counts: new MovieCountSelection { Scenes = new IntRange(1, null) },
        Ranges: new MovieRangeSelection { ReleaseYear = new IntRange(2020, 2024) },
        ExcludedStudios: ["S2"],
        ExcludedGenres: ["Comedy"],
        ExcludedActorIds: [3],
        ExcludedActorTagIds: [4],
        ContentTypes: [MovieContentType.Uncensored],
        ExcludedContentTypes: [MovieContentType.Censored],
        Watched: new WatchedSelection { Plays = new IntRange(2, null), Last = LastWatchedFilter.PastMonth },
        VrFormats: ["VR180 SBS", "Flat"],
        ExcludedLibraries: ["Third"]);

    private const string FullFilterJson =
        """{"v":2,"Status":"Got","Libraries":["Main","Other"],"Resolutions":["FourK"],"ScanTypes":["Progressive"],"Codecs":["hevc"],"Studios":["S1"],"Genres":["Drama"],"Features":["Favorites","Vr"],"Text":"abc","CodePrefix":"MIDV","NfoDriftKinds":["ExternalEdit"],"ActorAttributes":{"CupSizes":["C"],"Height":{"Min":150,"Max":170},"Bust":{"Min":null,"Max":null},"Waist":{"Min":null,"Max":null},"Hips":{"Min":null,"Max":null},"Age":{"Min":null,"Max":null},"Transgender":"Exclude"},"ActorIds":[1],"ActorTagIds":[2],"MatchAllGenres":true,"MatchAllActorTags":true,"Counts":{"Scenes":{"Min":1,"Max":null},"Highlights":{"Min":null,"Max":null},"Apexes":{"Min":null,"Max":null}},"Ranges":{"ReleaseYear":{"Min":2020,"Max":2024},"RuntimeMinutes":{"Min":null,"Max":null},"BitrateMbps":{"Min":null,"Max":null},"FileSizeGb":{"Min":null,"Max":null},"CastSize":{"Min":null,"Max":null}},"ExcludedStudios":["S2"],"ExcludedGenres":["Comedy"],"ExcludedActorIds":[3],"ExcludedActorTagIds":[4],"ContentTypes":["Uncensored"],"ExcludedContentTypes":["Censored"],"NonFavoritesOnly":false,"Watched":{"Plays":{"Min":2,"Max":null},"Time":{"Min":null,"Max":null},"Last":"PastMonth"},"VrFormats":["VR180 SBS","Flat"],"ExcludedLibraries":["Third"]}""";

    [Fact]
    public void Serialize_WritesTheVersionedFormat_WithStableNames() =>
        Assert.Equal(FullFilterJson, DeoVrGroupFilter.Serialize(FullFilter));

    [Fact]
    public void TheStoredFormat_RoundTrips()
    {
        var read = DeoVrGroupFilter.Deserialize(FullFilterJson);

        Assert.Equal(FullFilterJson, DeoVrGroupFilter.Serialize(read));
        Assert.Equal(MovieStatus.Got, read.Status);
        Assert.Equal([MovieFeatureFilterOption.Favorites, MovieFeatureFilterOption.Vr], read.Features!);
        Assert.True(read.ActorAttributes!.SameAs(FullFilter.ActorAttributes!));
    }

    [Fact]
    public void AGroupSavedBeforeTheFormatWasVersioned_StillReads()
    {
        // What 0.16 stored: the same shape without "v".
        const string unversioned =
            """{"Status":"Got","Library":null,"Resolutions":["Hd"],"ScanTypes":null,"Codecs":null,"Studios":["S1"],"Genres":null,"Features":["HasFavoriteScene"],"Text":null,"CodePrefix":null,"NfoDriftKinds":null,"ActorAttributes":null,"ActorIds":[7],"ActorTagIds":null,"MatchAllGenres":false,"MatchAllActorTags":false,"Counts":null,"Ranges":null,"ExcludedStudios":null,"ExcludedGenres":null,"ExcludedActorIds":null,"ExcludedActorTagIds":null,"ContentTypes":null,"ExcludedContentTypes":null}""";

        var read = DeoVrGroupFilter.Deserialize(unversioned);

        Assert.Equal(MovieStatus.Got, read.Status);
        Assert.Equal([MovieResolutionFilterOption.Hd], read.Resolutions!);
        Assert.Equal(["S1"], read.Studios!);
        Assert.Equal([MovieFeatureFilterOption.HasFavoriteScene], read.Features!);
        Assert.Equal([7], read.ActorIds!);
    }

    [Theory]
    [InlineData("""{"v":1,"Library":"Main","Studios":["S1"]}""", "Main")]
    [InlineData("""{"Library":"Main","Studios":["S1"]}""", "Main")]
    [InlineData("""{"v":1,"Library":null,"Studios":["S1"]}""", null)]
    public void AVersion1GroupWithOneLibrary_KeepsIt(string json, string? library)
    {
        var read = DeoVrGroupFilter.Deserialize(json);

        Assert.Equal(library, read.Libraries?.Single());
        Assert.Equal(["S1"], read.Studios!);
    }

    [Fact]
    public void AnUnversionedGroupWithHasScenes_ReadsAsAtLeastOneScene()
    {
        var read = DeoVrGroupFilter.Deserialize("""{"Features":["HasScenes","Favorites"]}""");

        Assert.Equal([MovieFeatureFilterOption.Favorites], read.Features!);
        Assert.Equal(new IntRange(1, null), read.Counts!.Scenes);
    }

    [Fact]
    public void AGroupWithTheRemovedBrokenBFrames_KeepsItsOtherFilters()
    {
        var read = DeoVrGroupFilter.Deserialize("""{"v":1,"Studios":["S1"],"Features":["BrokenBFrames","Favorites"]}""");

        Assert.Equal([MovieFeatureFilterOption.Favorites], read.Features!);
        Assert.Equal(["S1"], read.Studios!);
        Assert.Null(read.Counts);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("""{"v":1,"Features":["NoSuchFeature"]}""")]
    public void AnUnreadableFilter_GivesNoFilter(string json) =>
        Assert.Equal(new MovieGridFilter(), DeoVrGroupFilter.Deserialize(json));

    // The enum members are stored by name in FilterJson (and as integers in the Movies view-state cookie), so
    // a rename, removal or reorder of any of them is a stored-format change.
    [Fact]
    public void TheFilterEnumNames_AreStable()
    {
        Assert.Equal(["Sd", "Hd", "FourK", "EightK"], Enum.GetNames<MovieResolutionFilterOption>());
        Assert.Equal(["Progressive", "Interlaced"], Enum.GetNames<MovieScanTypeFilterOption>());
        Assert.Equal(
            ["HasSubtitles", "HasTrailers", "MultipleVersions", "LegacyNfoConflict", "UnmatchedActors", "MissingCast", "BrokenBFrames",
             "Favorites", "LegacyNfoDriftJavbuddyChanged", "LegacyNfoDriftExternalEdit", "LegacyNfoDriftBothChanged", "HasFavoriteScene",
             "HasScenes", "Vr", "HasFavoriteActor", "HasRetiredActor", "MetadataIncomplete", "HasUnidentifiedActor", "HasTrickplay", "NeverWatched", "UnplayableInBrowser",
             "BlacklistedFromCleanup", "SnoozedInCleanup"],
            Enum.GetNames<MovieFeatureFilterOption>());
        Assert.Equal(["None", "JavbuddyChanged", "ExternalEdit", "BothChanged", "Unreadable"], Enum.GetNames<NfoDriftKind>());
        Assert.Equal(["Missing", "Got"], Enum.GetNames<MovieStatus>());
        Assert.Equal(["Censored", "Uncensored", "Decensored"], Enum.GetNames<MovieContentType>());
        Assert.Equal(["Any", "Only", "Exclude"], Enum.GetNames<TransgenderFilter>());
    }
}

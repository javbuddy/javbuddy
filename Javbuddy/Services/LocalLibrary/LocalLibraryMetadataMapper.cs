using Javbuddy.Models;
using Javbuddy.Services.MediaInfo;
using Javbuddy.Services.Movies;

namespace Javbuddy.Services.LocalLibrary;

public static class LocalLibraryMetadataMapper
{
    /// <summary>MetaSourceName of a movie whose folder has no .nfo: it has no descriptive metadata yet, which is
    /// what the "Metadata incomplete" filter looks for. Saving the metadata editor writes an .nfo and moves it to "Local".</summary>
    public const string GeneratedSourceName = "Generated";

    public const string LocalSourceName = "Local";

    public static void Apply(Movie movie, LocalMovieMetadata metadata, DateTime now)
    {
        ApplyDescriptiveMetadata(movie, metadata, now);

        movie.LocalRootPath = metadata.LocalRootPath;
        movie.LocalGroupFolder = metadata.LocalGroupFolder;
        movie.LocalFileSizeBytes = metadata.VideoFileSizeBytes;
        movie.MediaVideoFileName = metadata.VideoFileName;
        movie.MediaHasSubtitleFile = metadata.HasSubtitleFile;
        movie.MediaHasTrailerFile = metadata.HasTrailerFile;

        ApplyMediaProbe(movie, metadata.MediaProbe, now);
    }

    /// <summary>For a newly added movie whose .nfo has no runtime: takes the runtime in minutes from the probed video
    /// duration. Never overwrites a runtime that is already set, and does nothing for a folder without an .nfo — a filled
    /// runtime would make the placeholder count as existing metadata (<see cref="HasExistingMetadata"/>) and keep an
    /// .nfo added later from being imported. The same goes for an .nfo that couldn't be read.</summary>
    public static void FillMissingRuntimeFromMedia(Movie movie, LocalMovieMetadata metadata)
    {
        if (metadata.HasNfoMetadata && movie.MetaRuntimeMinutes is null && movie.MediaDurationSeconds is > 0)
        {
            movie.MetaRuntimeMinutes = RuntimeMinutes(movie.MediaDurationSeconds.Value);
        }
    }

    /// <summary>A video's length as a runtime: whole minutes, and at least one.</summary>
    public static int RuntimeMinutes(double seconds) => Math.Max(1, (int)Math.Round(seconds / 60));

    /// <summary>Whether the movie already holds descriptive metadata that a rescan must not replace: any descriptive field
    /// (MetaGenres mirrors the movie's tags), or a source other than "Local"/"Generated". A "Local" or "Generated"
    /// movie with none of that is a placeholder (what a folder without an .nfo, or with an unreadable one, was imported as), so an .nfo found
    /// later may fill it in.</summary>
    public static bool HasExistingMetadata(Movie movie) =>
        new[]
        {
            movie.MetaTitle, movie.MetaOriginalTitle, movie.MetaDescription, movie.MetaStudio, movie.MetaLabel,
            movie.MetaSeries, movie.MetaDirector, movie.MetaActresses, movie.MetaGenres,
        }.Any(value => !string.IsNullOrWhiteSpace(value))
        || movie.MetaReleaseDate is not null
        || movie.MetaRuntimeMinutes is not null
        || (!string.IsNullOrWhiteSpace(movie.MetaSourceName)
            && movie.MetaSourceName is not (LocalSourceName or GeneratedSourceName));

    /// <summary>Just the javinizer-go-adjacent Meta* fields (title, plot, actresses, ...) — split
    /// out so RefreshFolderStateAsync's .nfo step can apply an .nfo's descriptive content without touching
    /// LocalFileSizeBytes/MediaHasSubtitleFile/the Media* probe block: that step has no fresh values for
    /// them (the subtitle flag is set by its own step, and nothing is probed, unlike in the full local scan
    /// that Apply above runs as part of).</summary>
    public static void ApplyDescriptiveMetadata(Movie movie, LocalMovieMetadata metadata, DateTime now)
    {
        // A folder without an .nfo has nothing to say: never let it blank out metadata that came from elsewhere
        // (an edit whose .nfo couldn't be written, a scrape).
        if (metadata.IsGenerated && HasExistingMetadata(movie))
        {
            return;
        }

        // Neither has an .nfo that couldn't be read. A movie with nothing stored becomes the "Local" placeholder that takes
        // the .nfo as soon as it can be read.
        if (metadata.NfoReadError is not null)
        {
            if (!HasExistingMetadata(movie))
            {
                movie.MetaSourceName = LocalSourceName;
                movie.MetaFetchedAt = now;
            }
            return;
        }

        movie.MetaTitle = metadata.Title;
        movie.MetaOriginalTitle = metadata.OriginalTitle;
        movie.MetaDescription = metadata.Plot;
        movie.MetaReleaseDate = metadata.ReleaseDate;
        movie.MetaDirector = metadata.Director;
        movie.MetaStudio = metadata.Studio;
        movie.MetaLabel = metadata.Label;
        movie.MetaSeries = metadata.SeriesName;
        movie.MetaRatingScore = metadata.RatingScore;
        movie.MetaRatingVotes = metadata.RatingVotes;
        movie.MetaRuntimeMinutes = metadata.RuntimeMinutes;
        movie.MetaActresses = metadata.Actresses.Count > 0 ? string.Join(", ", metadata.Actresses) : null;
        movie.MetaGenres = metadata.Genres.Count > 0 ? string.Join(", ", metadata.Genres) : null;

        // These hold the *remote* fallback URL only — pages always request images through the
        // /image-cache/{code}/{role}/{variant} endpoint (built from movie.Code), which prefers a
        // local library file and only redirects to these remote URLs when no local file exists.
        // A single stored string can't represent both a thumb and a full variant, so unlike the
        // old /local-media scheme these are never a local path.
        movie.MetaCoverUrl = metadata.PosterFallbackUrl;
        movie.MetaBackdropUrl = metadata.FanartFallbackUrl;

        movie.MetaSourceName = metadata.IsGenerated ? GeneratedSourceName : LocalSourceName;
        movie.MetaFetchedAt = now;
        movie.NfoImportedLastWriteUtc = metadata.NfoLastWriteUtc;
        movie.NfoImportedSize = metadata.NfoSize;
    }

    /// <summary>Applies just the MediaInfo technical fields, independent of the rest of Apply's
    /// javinizer-go-adjacent Meta* fields above. Split out so LibraryRescanTask can rescan
    /// technical info for an existing library without also overwriting descriptive metadata that
    /// might currently be sourced from javinizer-go with whatever a local .nfo happens to contain
    /// — that's only ever appropriate as a side effect of the user's own explicit "Local" refresh,
    /// which still goes through Apply above.</summary>
    public static void ApplyMediaProbe(Movie movie, MediaProbeResult? probe, DateTime now)
    {
        if (probe is not { Skipped: false }) return;

        movie.MediaContainerFormat = probe.ContainerFormat;
        movie.MediaContainerFormatProfile = probe.ContainerFormatProfile;
        movie.MediaContainerCodecId = probe.ContainerCodecId;
        movie.MediaContainerCodecIdCompatible = probe.ContainerCodecIdCompatible;
        movie.MediaWritingApplication = probe.WritingApplication;
        movie.MediaDurationSeconds = probe.DurationSeconds;
        movie.MediaOverallBitRateKbps = probe.OverallBitRateKbps;
        movie.MediaVideoStreamId = probe.VideoStreamId;
        movie.MediaVideoCodec = probe.VideoCodec;
        movie.MediaVideoFormatInfo = probe.VideoFormatInfo;
        movie.MediaVideoProfile = probe.VideoProfile;
        movie.MediaVideoFormatSettings = probe.VideoFormatSettings;
        movie.MediaVideoCodecId = probe.VideoCodecId;
        movie.MediaVideoCodecIdInfo = probe.VideoCodecIdInfo;
        movie.MediaWidth = probe.Width;
        movie.MediaHeight = probe.Height;
        movie.MediaAspectRatio = probe.AspectRatio;
        movie.MediaFrameRate = probe.FrameRate;
        movie.MediaFrameRateMode = probe.FrameRateMode;
        movie.MediaFrameRateMin = probe.FrameRateMin;
        movie.MediaFrameRateMax = probe.FrameRateMax;
        movie.MediaVideoBitRateKbps = probe.VideoBitRateKbps;
        movie.MediaColorSpace = probe.ColorSpace;
        movie.MediaChromaSubsampling = probe.ChromaSubsampling;
        movie.MediaBitDepth = probe.BitDepth;
        movie.MediaScanType = probe.ScanType;
        movie.MediaBitsPerPixelFrame = probe.BitsPerPixelFrame;
        movie.MediaVideoStreamSizeBytes = probe.VideoStreamSizeBytes;
        movie.MediaWritingLibrary = probe.WritingLibrary;
        movie.MediaEncodingSettings = probe.EncodingSettings;
        movie.MediaColorRange = probe.ColorRange;
        movie.MediaColorPrimaries = probe.ColorPrimaries;
        movie.MediaTransferCharacteristics = probe.TransferCharacteristics;
        movie.MediaMatrixCoefficients = probe.MatrixCoefficients;
        movie.MediaCodecConfigurationBox = probe.CodecConfigurationBox;
        movie.MediaAudioStreamId = probe.AudioStreamId;
        movie.MediaAudioCodec = probe.AudioCodec;
        movie.MediaAudioFormatInfo = probe.AudioFormatInfo;
        movie.MediaAudioFormatSettings = probe.AudioFormatSettings;
        movie.MediaAudioCodecId = probe.AudioCodecId;
        movie.MediaAudioBitRateMode = probe.AudioBitRateMode;
        movie.MediaAudioBitRateKbps = probe.AudioBitRateKbps;
        movie.MediaAudioChannels = probe.AudioChannels;
        movie.MediaAudioChannelLayout = probe.AudioChannelLayout;
        movie.MediaAudioSamplingRateHz = probe.AudioSamplingRateHz;
        movie.MediaAudioFrameRate = probe.AudioFrameRate;
        movie.MediaAudioCompressionMode = probe.AudioCompressionMode;
        movie.MediaAudioStreamSizeBytes = probe.AudioStreamSizeBytes;
        movie.MediaAudioDefault = probe.AudioDefault;
        movie.MediaAudioAlternateGroup = probe.AudioAlternateGroup;
        movie.MediaSubtitleCount = probe.SubtitleCount;
        movie.MediaScannedAt = now;
        movie.MediaScanError = probe.Success ? null : probe.ErrorMessage;
        // A real probe just ran against an actual video file — any earlier "no video file found"
        // warning no longer applies, regardless of whether this probe itself succeeded.
        movie.MediaScanWarning = null;
    }

    /// <summary>Resets every field this mapper ever writes from a local video file — LocalFileSizeBytes
    /// and the whole Media* block — back to "never scanned". Used by LibraryRescanTask when a
    /// previously-Got movie's local folder has disappeared: those fields describe a file that no
    /// longer exists, so keeping stale values around would be actively misleading. Deliberately
    /// leaves the javinizer-go-adjacent Meta* fields (title, plot, actresses, ...) untouched — that
    /// descriptive metadata isn't tied to the file's presence and stays useful for the movie once it
    /// reverts to Missing.</summary>
    public static void ClearLocalFileData(Movie movie)
    {
        movie.LocalRootPath = null;
        movie.LocalGroupFolder = null;
        movie.LocalFileSizeBytes = null;
        movie.MediaVideoFileName = null;
        movie.MediaHasSubtitleFile = false;
        movie.MediaHasTrailerFile = false;
        movie.MediaVideoFileLastWriteUtc = null;
        movie.MediaNfoLastWriteUtc = null;
        movie.NfoImportedLastWriteUtc = null;
        movie.NfoImportedSize = null;
        movie.MediaImagesSignature = null;
        movie.FileAddedAt = null;
        // When a file comes back, the Jellyfin link sync looks it up at once instead of waiting out an old back-off.
        movie.JellyfinRetryAt = null;

        movie.MediaContainerFormat = null;
        movie.MediaContainerFormatProfile = null;
        movie.MediaContainerCodecId = null;
        movie.MediaContainerCodecIdCompatible = null;
        movie.MediaWritingApplication = null;
        movie.MediaDurationSeconds = null;
        movie.MediaOverallBitRateKbps = null;
        movie.MediaVideoStreamId = null;
        movie.MediaVideoCodec = null;
        movie.MediaVideoFormatInfo = null;
        movie.MediaVideoProfile = null;
        movie.MediaVideoFormatSettings = null;
        movie.MediaVideoCodecId = null;
        movie.MediaVideoCodecIdInfo = null;
        movie.MediaWidth = null;
        movie.MediaHeight = null;
        movie.MediaAspectRatio = null;
        movie.MediaFrameRate = null;
        movie.MediaFrameRateMode = null;
        movie.MediaFrameRateMin = null;
        movie.MediaFrameRateMax = null;
        movie.MediaVideoBitRateKbps = null;
        movie.MediaColorSpace = null;
        movie.MediaChromaSubsampling = null;
        movie.MediaBitDepth = null;
        movie.MediaScanType = null;
        movie.MediaBitsPerPixelFrame = null;
        movie.MediaVideoStreamSizeBytes = null;
        movie.MediaWritingLibrary = null;
        movie.MediaEncodingSettings = null;
        movie.MediaColorRange = null;
        movie.MediaColorPrimaries = null;
        movie.MediaTransferCharacteristics = null;
        movie.MediaMatrixCoefficients = null;
        movie.MediaCodecConfigurationBox = null;
        movie.MediaAudioStreamId = null;
        movie.MediaAudioCodec = null;
        movie.MediaAudioFormatInfo = null;
        movie.MediaAudioFormatSettings = null;
        movie.MediaAudioCodecId = null;
        movie.MediaAudioBitRateMode = null;
        movie.MediaAudioBitRateKbps = null;
        movie.MediaAudioChannels = null;
        movie.MediaAudioChannelLayout = null;
        movie.MediaAudioSamplingRateHz = null;
        movie.MediaAudioFrameRate = null;
        movie.MediaAudioCompressionMode = null;
        movie.MediaAudioStreamSizeBytes = null;
        movie.MediaAudioDefault = null;
        movie.MediaAudioAlternateGroup = null;
        movie.MediaSubtitleCount = null;

        movie.MediaScannedAt = null;
        movie.MediaScanError = null;
        movie.MediaScanWarning = null;
        movie.FileCount = 0;
        movie.VrType = null;
    }

    /// <summary>Applies MediaInfo probe results directly to a MovieFile entity.</summary>
    public static void ApplyMediaProbe(MovieFile file, MediaProbeResult? probe, DateTime now)
    {
        if (probe is not { Skipped: false }) return;

        file.ContainerFormat = probe.ContainerFormat;
        file.ContainerFormatProfile = probe.ContainerFormatProfile;
        file.ContainerCodecId = probe.ContainerCodecId;
        file.ContainerCodecIdCompatible = probe.ContainerCodecIdCompatible;
        file.WritingApplication = probe.WritingApplication;
        file.DurationSeconds = probe.DurationSeconds;
        file.OverallBitRateKbps = probe.OverallBitRateKbps;
        file.VideoStreamId = probe.VideoStreamId;
        file.VideoCodec = probe.VideoCodec;
        file.VideoFormatInfo = probe.VideoFormatInfo;
        file.VideoProfile = probe.VideoProfile;
        file.VideoFormatSettings = probe.VideoFormatSettings;
        file.VideoCodecId = probe.VideoCodecId;
        file.VideoCodecIdInfo = probe.VideoCodecIdInfo;
        file.Width = probe.Width;
        file.Height = probe.Height;
        file.AspectRatio = probe.AspectRatio;
        file.FrameRate = probe.FrameRate;
        file.FrameRateMode = probe.FrameRateMode;
        file.FrameRateMin = probe.FrameRateMin;
        file.FrameRateMax = probe.FrameRateMax;
        file.VideoBitRateKbps = probe.VideoBitRateKbps;
        file.ColorSpace = probe.ColorSpace;
        file.ChromaSubsampling = probe.ChromaSubsampling;
        file.BitDepth = probe.BitDepth;
        file.ScanType = probe.ScanType;
        file.BitsPerPixelFrame = probe.BitsPerPixelFrame;
        file.VideoStreamSizeBytes = probe.VideoStreamSizeBytes;
        file.WritingLibrary = probe.WritingLibrary;
        file.EncodingSettings = probe.EncodingSettings;
        file.ColorRange = probe.ColorRange;
        file.ColorPrimaries = probe.ColorPrimaries;
        file.TransferCharacteristics = probe.TransferCharacteristics;
        file.MatrixCoefficients = probe.MatrixCoefficients;
        file.CodecConfigurationBox = probe.CodecConfigurationBox;
        file.AudioStreamId = probe.AudioStreamId;
        file.AudioCodec = probe.AudioCodec;
        file.AudioFormatInfo = probe.AudioFormatInfo;
        file.AudioFormatSettings = probe.AudioFormatSettings;
        file.AudioCodecId = probe.AudioCodecId;
        file.AudioBitRateMode = probe.AudioBitRateMode;
        file.AudioBitRateKbps = probe.AudioBitRateKbps;
        file.AudioChannels = probe.AudioChannels;
        file.AudioChannelLayout = probe.AudioChannelLayout;
        file.AudioSamplingRateHz = probe.AudioSamplingRateHz;
        file.AudioFrameRate = probe.AudioFrameRate;
        file.AudioCompressionMode = probe.AudioCompressionMode;
        file.AudioStreamSizeBytes = probe.AudioStreamSizeBytes;
        file.AudioDefault = probe.AudioDefault;
        file.AudioAlternateGroup = probe.AudioAlternateGroup;
        file.SubtitleCount = probe.SubtitleCount;
        file.MediaScannedAt = now;
        file.MediaScanError = probe.Success ? null : probe.ErrorMessage;

        if (probe.Success)
        {
            ApplyJasnaSettings(file, JasnaSettingsTag.Parse(probe.Comment));
            file.MediaProbeRevision = MediaInfoProber.ProbeRevision;
        }
    }

    /// <summary>Stores a file's Jasna settings tag (or clears it). The first tag ever found on a
    /// version makes it Decensored; after that its content type is left to the user
    /// (<see cref="MovieFile.JasnaContentTypeApplied"/>), so changing it by hand sticks across rescans.</summary>
    public static void ApplyJasnaSettings(MovieFile file, JasnaSettings? jasna)
    {
        if (jasna is not null && !file.JasnaContentTypeApplied)
        {
            file.ContentType = MovieContentType.Decensored;
            file.JasnaContentTypeApplied = true;
        }

        file.JasnaSettingsJson = jasna?.Json;
        file.JasnaVersion = jasna?.Version is { } version && version.Length > 32 ? version[..32] : jasna?.Version;
        file.JasnaRestoration = jasna?.Restoration is { } restoration && restoration.Length > 64 ? restoration[..64] : jasna?.Restoration;
    }

    /// <summary>Synchronizes primary version specs and aggregated counts/sizes onto Movie.</summary>
    /// <summary>Re-derives every unpinned version's VR / 3D format and version tag from its file
    /// name, frame shape and the movie's genres. No I/O, so a refresh that skips the
    /// probe still runs it. Returns whether anything changed.</summary>
    public static bool ApplyVrFormats(Movie movie)
    {
        var changed = false;
        foreach (var file in movie.MovieFiles)
        {
            var tag = MovieVersionParser.ExtractVersionTag(file.FileName, movie.Code);
            if (file.VersionTag != tag)
            {
                file.VersionTag = tag;
                changed = true;
            }
            if (file.VrTypePinned) continue;

            var vrType = VrFormat.Detect(file.FileName, movie.Code, file.Width, file.Height, movie.MetaGenres);
            if (file.VrType != vrType)
            {
                file.VrType = vrType;
                changed = true;
            }
        }

        var primaryVrType = movie.MovieFiles.FirstOrDefault(f => f.IsPrimary)?.VrType;
        if (movie.VrType != primaryVrType)
        {
            movie.VrType = primaryVrType;
            changed = true;
        }
        return changed;
    }

    public static void SyncPrimaryFileToMovie(Movie movie, MovieFile primaryFile, int fileCount, long totalFileSizeBytes, DateTime now)
    {
        movie.FileCount = fileCount;
        movie.LocalFileSizeBytes = totalFileSizeBytes;
        movie.MediaVideoFileName = primaryFile.FileName;
        movie.VrType = primaryFile.VrType;
        movie.ContentType = primaryFile.ContentType;
        movie.MediaVideoFileLastWriteUtc = primaryFile.LastWriteUtc;
        movie.FileAddedAt ??= primaryFile.FileAddedAt;

        movie.MediaContainerFormat = primaryFile.ContainerFormat;
        movie.MediaContainerFormatProfile = primaryFile.ContainerFormatProfile;
        movie.MediaContainerCodecId = primaryFile.ContainerCodecId;
        movie.MediaContainerCodecIdCompatible = primaryFile.ContainerCodecIdCompatible;
        movie.MediaWritingApplication = primaryFile.WritingApplication;
        movie.MediaDurationSeconds = primaryFile.DurationSeconds;
        movie.MediaOverallBitRateKbps = primaryFile.OverallBitRateKbps;
        movie.MediaVideoStreamId = primaryFile.VideoStreamId;
        movie.MediaVideoCodec = primaryFile.VideoCodec;
        movie.MediaVideoFormatInfo = primaryFile.VideoFormatInfo;
        movie.MediaVideoProfile = primaryFile.VideoProfile;
        movie.MediaVideoFormatSettings = primaryFile.VideoFormatSettings;
        movie.MediaVideoCodecId = primaryFile.VideoCodecId;
        movie.MediaVideoCodecIdInfo = primaryFile.VideoCodecIdInfo;
        movie.MediaWidth = primaryFile.Width;
        movie.MediaHeight = primaryFile.Height;
        movie.MediaAspectRatio = primaryFile.AspectRatio;
        movie.MediaFrameRate = primaryFile.FrameRate;
        movie.MediaFrameRateMode = primaryFile.FrameRateMode;
        movie.MediaFrameRateMin = primaryFile.FrameRateMin;
        movie.MediaFrameRateMax = primaryFile.FrameRateMax;
        movie.MediaVideoBitRateKbps = primaryFile.VideoBitRateKbps;
        movie.MediaColorSpace = primaryFile.ColorSpace;
        movie.MediaChromaSubsampling = primaryFile.ChromaSubsampling;
        movie.MediaBitDepth = primaryFile.BitDepth;
        movie.MediaScanType = primaryFile.ScanType;
        movie.MediaBitsPerPixelFrame = primaryFile.BitsPerPixelFrame;
        movie.MediaVideoStreamSizeBytes = primaryFile.VideoStreamSizeBytes;
        movie.MediaWritingLibrary = primaryFile.WritingLibrary;
        movie.MediaEncodingSettings = primaryFile.EncodingSettings;
        movie.MediaColorRange = primaryFile.ColorRange;
        movie.MediaColorPrimaries = primaryFile.ColorPrimaries;
        movie.MediaTransferCharacteristics = primaryFile.TransferCharacteristics;
        movie.MediaMatrixCoefficients = primaryFile.MatrixCoefficients;
        movie.MediaCodecConfigurationBox = primaryFile.CodecConfigurationBox;
        movie.MediaAudioStreamId = primaryFile.AudioStreamId;
        movie.MediaAudioCodec = primaryFile.AudioCodec;
        movie.MediaAudioFormatInfo = primaryFile.AudioFormatInfo;
        movie.MediaAudioFormatSettings = primaryFile.AudioFormatSettings;
        movie.MediaAudioCodecId = primaryFile.AudioCodecId;
        movie.MediaAudioBitRateMode = primaryFile.AudioBitRateMode;
        movie.MediaAudioBitRateKbps = primaryFile.AudioBitRateKbps;
        movie.MediaAudioChannels = primaryFile.AudioChannels;
        movie.MediaAudioChannelLayout = primaryFile.AudioChannelLayout;
        movie.MediaAudioSamplingRateHz = primaryFile.AudioSamplingRateHz;
        movie.MediaAudioFrameRate = primaryFile.AudioFrameRate;
        movie.MediaAudioCompressionMode = primaryFile.AudioCompressionMode;
        movie.MediaAudioStreamSizeBytes = primaryFile.AudioStreamSizeBytes;
        movie.MediaAudioDefault = primaryFile.AudioDefault;
        movie.MediaAudioAlternateGroup = primaryFile.AudioAlternateGroup;
        movie.MediaSubtitleCount = primaryFile.SubtitleCount;
        movie.MediaScannedAt = now;
        movie.MediaScanError = primaryFile.MediaScanError;
        movie.MediaScanWarning = null;
    }

    /// <summary>Copies technical media metadata from Movie to a MovieFile (used when backfilling legacy single-file movies).</summary>
    public static void CopyLegacyMovieToFile(Movie movie, MovieFile file)
    {
        file.ContainerFormat = movie.MediaContainerFormat;
        file.ContainerFormatProfile = movie.MediaContainerFormatProfile;
        file.ContainerCodecId = movie.MediaContainerCodecId;
        file.ContainerCodecIdCompatible = movie.MediaContainerCodecIdCompatible;
        file.WritingApplication = movie.MediaWritingApplication;
        file.DurationSeconds = movie.MediaDurationSeconds;
        file.OverallBitRateKbps = movie.MediaOverallBitRateKbps;
        file.VideoStreamId = movie.MediaVideoStreamId;
        file.VideoCodec = movie.MediaVideoCodec;
        file.VideoFormatInfo = movie.MediaVideoFormatInfo;
        file.VideoProfile = movie.MediaVideoProfile;
        file.VideoFormatSettings = movie.MediaVideoFormatSettings;
        file.VideoCodecId = movie.MediaVideoCodecId;
        file.VideoCodecIdInfo = movie.MediaVideoCodecIdInfo;
        file.Width = movie.MediaWidth;
        file.Height = movie.MediaHeight;
        file.AspectRatio = movie.MediaAspectRatio;
        file.FrameRate = movie.MediaFrameRate;
        file.FrameRateMode = movie.MediaFrameRateMode;
        file.FrameRateMin = movie.MediaFrameRateMin;
        file.FrameRateMax = movie.MediaFrameRateMax;
        file.VideoBitRateKbps = movie.MediaVideoBitRateKbps;
        file.ColorSpace = movie.MediaColorSpace;
        file.ChromaSubsampling = movie.MediaChromaSubsampling;
        file.BitDepth = movie.MediaBitDepth;
        file.ScanType = movie.MediaScanType;
        file.BitsPerPixelFrame = movie.MediaBitsPerPixelFrame;
        file.VideoStreamSizeBytes = movie.MediaVideoStreamSizeBytes;
        file.WritingLibrary = movie.MediaWritingLibrary;
        file.EncodingSettings = movie.MediaEncodingSettings;
        file.ColorRange = movie.MediaColorRange;
        file.ColorPrimaries = movie.MediaColorPrimaries;
        file.TransferCharacteristics = movie.MediaTransferCharacteristics;
        file.MatrixCoefficients = movie.MediaMatrixCoefficients;
        file.CodecConfigurationBox = movie.MediaCodecConfigurationBox;
        file.AudioStreamId = movie.MediaAudioStreamId;
        file.AudioCodec = movie.MediaAudioCodec;
        file.AudioFormatInfo = movie.MediaAudioFormatInfo;
        file.AudioFormatSettings = movie.MediaAudioFormatSettings;
        file.AudioCodecId = movie.MediaAudioCodecId;
        file.AudioBitRateMode = movie.MediaAudioBitRateMode;
        file.AudioBitRateKbps = movie.MediaAudioBitRateKbps;
        file.AudioChannels = movie.MediaAudioChannels;
        file.AudioChannelLayout = movie.MediaAudioChannelLayout;
        file.AudioSamplingRateHz = movie.MediaAudioSamplingRateHz;
        file.AudioFrameRate = movie.MediaAudioFrameRate;
        file.AudioCompressionMode = movie.MediaAudioCompressionMode;
        file.AudioStreamSizeBytes = movie.MediaAudioStreamSizeBytes;
        file.AudioDefault = movie.MediaAudioDefault;
        file.AudioAlternateGroup = movie.MediaAudioAlternateGroup;
        file.SubtitleCount = movie.MediaSubtitleCount;
        file.MediaScannedAt = movie.MediaScannedAt;
        file.MediaScanError = movie.MediaScanError;
    }
}

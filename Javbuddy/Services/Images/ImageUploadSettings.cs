using Javbuddy.Services.Infrastructure;

namespace Javbuddy.Services.Images;

/// <summary>Controls the maximum permitted file size and batch file limit for actor photo uploads and custom actor portrait uploads/imports.
/// Configured via ImageUpload:MaxSizeMb (default 20 MB) and ImageUpload:MaxBatchFiles (default 500). A video clip
/// uploaded to an actor photo gallery isn't held to the size limit.</summary>
public sealed record ImageUploadSettings(
    int MaxSizeMb = ImageUploadSettings.DefaultMaxSizeMb,
    int MaxBatchFiles = ImageUploadSettings.DefaultMaxBatchFiles)
{
    public const int DefaultMaxSizeMb = 20;
    public const int DefaultMaxBatchFiles = 500;

    public static ImageUploadSettings Default { get; } = new(DefaultMaxSizeMb, DefaultMaxBatchFiles);

    public long MaxSizeBytes => (long)MaxSizeMb * 1024L * 1024L;

    public static ImageUploadSettings FromConfiguration(IConfiguration configuration)
    {
        return new ImageUploadSettings(
            EnvConfig.GetInt(configuration, "ImageUpload:MaxSizeMb", minimum: 1) ?? DefaultMaxSizeMb,
            EnvConfig.GetInt(configuration, "ImageUpload:MaxBatchFiles", minimum: 1) ?? DefaultMaxBatchFiles);
    }
}

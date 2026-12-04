using Javbuddy.Services.Images;
using Microsoft.AspNetCore.Components.Forms;

namespace Javbuddy.Components.Shared;

/// <summary>The checks the multi-image upload modals run on a picked or dropped batch: at most the batch
/// limit, JPEG/PNG/WebP only, each within the size limit. Either every file is accepted or none is, with
/// the message to show. The actor photo gallery also allows GIFs and MP4/WebM clips (allowAnimated); a clip
/// has no size limit.</summary>
public static class ImageUploadPicker
{
    public static (List<IBrowserFile> Files, string? Error) Pick(InputFileChangeEventArgs e, ImageUploadSettings settings, string noun, bool allowAnimated = false)
    {
        IReadOnlyList<IBrowserFile> picked;
        try
        {
            picked = e.GetMultipleFiles(settings.MaxBatchFiles);
        }
        catch (InvalidOperationException)
        {
            return ([], $"You can select at most {settings.MaxBatchFiles} {noun} at a time.");
        }

        foreach (var file in picked)
        {
            var extension = Path.GetExtension(file.Name).ToLowerInvariant();
            if (allowAnimated && IsVideo(file.Name))
            {
                continue;
            }
            if (extension is not (".jpg" or ".jpeg" or ".png" or ".webp") && !(allowAnimated && extension == ".gif"))
            {
                return ([], allowAnimated
                    ? "Only JPEG, PNG, WebP and GIF images and MP4 or WebM clips are supported."
                    : "Only JPEG, PNG, and WebP images are supported.");
            }
            if (file.Size > settings.MaxSizeBytes)
            {
                return ([], $"Each image must be no larger than {settings.MaxSizeMb} MB.");
            }
        }
        return ([.. picked], null);
    }

    /// <summary>Whether a picked file is a video clip by its name, which is exempt from the image size limit
    /// (the service checks the actual bytes).</summary>
    public static bool IsVideo(string fileName) =>
        Path.GetExtension(fileName).ToLowerInvariant() is ".mp4" or ".m4v" or ".webm";
}

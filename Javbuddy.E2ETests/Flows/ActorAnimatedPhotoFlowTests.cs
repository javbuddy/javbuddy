using Javbuddy.E2ETests.Fixtures;
using Javbuddy.E2ETests.Support;
using Javbuddy.Models;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Javbuddy.E2ETests.Flows;

/// <summary>An animated GIF and a video clip uploaded to an actor's gallery stay animated: the tiles show a still
/// and play on hover, and the lightbox plays the clip. Only a real browser shows the clip decoding and the hover
/// script running (bUnit sees just the markup); the clip's poster comes from the real ffmpeg.</summary>
[Collection(E2ECollection.Name)]
public class ActorAnimatedPhotoFlowTests
{
    // A 4x2 two-frame GIF (made with ffmpeg).
    private static readonly byte[] AnimatedGif = Convert.FromBase64String(
        "R0lGODlhBAACAPcfMQAAACQAAEgAAGwAAJAAALQAANgAAPwAAAAkACQkAEgkAGwkAJAkALQkANgkAPwkAABIACRIAEhIAGxIAJBIALRIANhIAPxIAABsACRsAEhsAGxsAJBsALRsANhsAPxsAACQACSQAEiQAGyQAJCQALSQANiQAPyQAAC0ACS0AEi0AGy0AJC0ALS0ANi0APy0AADYACTYAEjYAGzYAJDYALTYANjYAPzYAAD8ACT8AEj8AGz8AJD8ALT8ANj8APz8AAAAVSQAVUgAVWwAVZAAVbQAVdgAVfwAVQAkVSQkVUgkVWwkVZAkVbQkVdgkVfwkVQBIVSRIVUhIVWxIVZBIVbRIVdhIVfxIVQBsVSRsVUhsVWxsVZBsVbRsVdhsVfxsVQCQVSSQVUiQVWyQVZCQVbSQVdiQVfyQVQC0VSS0VUi0VWy0VZC0VbS0Vdi0Vfy0VQDYVSTYVUjYVWzYVZDYVbTYVdjYVfzYVQD8VST8VUj8VWz8VZD8VbT8Vdj8Vfz8VQAAqiQAqkgAqmwAqpAAqrQAqtgAqvwAqgAkqiQkqkgkqmwkqpAkqrQkqtgkqvwkqgBIqiRIqkhIqmxIqpBIqrRIqthIqvxIqgBsqiRsqkhsqmxsqpBsqrRsqthsqvxsqgCQqiSQqkiQqmyQqpCQqrSQqtiQqvyQqgC0qiS0qki0qmy0qpC0qrS0qti0qvy0qgDYqiTYqkjYqmzYqpDYqrTYqtjYqvzYqgD8qiT8qkj8qmz8qpD8qrT8qtj8qvz8qgAA/yQA/0gA/2wA/5AA/7QA/9gA//wA/wAk/yQk/0gk/2wk/5Ak/7Qk/9gk//wk/wBI/yRI/0hI/2xI/5BI/7RI/9hI//xI/wBs/yRs/0hs/2xs/5Bs/7Rs/9hs//xs/wCQ/ySQ/0iQ/2yQ/5CQ/7SQ/9iQ//yQ/wC0/yS0/0i0/2y0/5C0/7S0/9i0//y0/wDY/yTY/0jY/2zY/5DY/7TY/9jY//zY/wD8/yT8/0j8/2z8/5D8/7T8/9j8//z8/yH/C05FVFNDQVBFMi4wAwEAAAAh+QQEMgAfACwAAAAABAACAAAIBwAPCBwoMCAAIfkEBTIAAAAsAAAAAAIAAgAACAcAASVLJi0gADs=");

    private readonly E2EFixture fixture;

    public ActorAnimatedPhotoFlowTests(E2EFixture fixture)
    {
        this.fixture = fixture;
        fixture.ResetFakes();
    }

    [Fact]
    public async Task UploadedGifAndClip_PlayOnHover_AndTheClipPlaysInTheLightbox()
    {
        const string displayName = "Animated Gallery";
        await using (var db = await fixture.DbFactory.CreateDbContextAsync())
        {
            db.Actors.Add(new Actor { FirstName = "Gallery", LastName = "Animated" });
            await db.SaveChangesAsync();
        }

        var gifPath = Path.Combine(Path.GetTempPath(), $"e2e-animated-{Guid.NewGuid():N}.gif");
        var clipPath = Path.Combine(Path.GetTempPath(), $"e2e-clip-{Guid.NewGuid():N}.webm");
        await File.WriteAllBytesAsync(gifPath, AnimatedGif);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "VrVideo", "sbs-fisheye.webm"), clipPath);

        var page = await fixture.NewPageAsync();
        try
        {
            await page.GotoInteractiveAsync($"/actors/{Uri.EscapeDataString(displayName)}");
            var addPhotos = page.Locator(".actor-photo-gallery").GetByRole(AriaRole.Button, new() { Name = "Add photos" });
            await addPhotos.WaitForInteractiveAsync();
            await addPhotos.ClickAsync();

            var modal = page.Locator(".modal-shell-panel");
            await modal.Locator("input[type='file']").SetInputFilesAsync([gifPath, clipPath]);
            await modal.GetByRole(AriaRole.Button, new() { Name = "Upload photos" }).ClickAsync();
            await Expect(modal).ToContainTextAsync("Uploaded 2 photos.");
            await modal.GetByRole(AriaRole.Button, new() { Name = "Done" }).ClickAsync();

            var videoTile = page.Locator(".actor-photo-tile", new() { Has = page.Locator(".animated-photo-live[data-animated-kind='video']") });
            var gifTile = page.Locator(".actor-photo-tile", new() { Has = page.Locator(".animated-photo-live[data-animated-kind='image']") });
            await Expect(videoTile.Locator(".animated-photo-badge")).ToBeVisibleAsync();
            await Expect(gifTile.Locator(".animated-photo-badge")).ToBeVisibleAsync();
            // The tiles show the still poster: nothing plays until hovered.
            await Expect(page.Locator(".animated-photo-live video, .animated-photo-live img")).ToHaveCountAsync(0);
            await page.WaitForSelectorAsync("body[data-animated-hover-bound]", new() { State = WaitForSelectorState.Attached });

            await videoTile.HoverAsync();
            await Expect(videoTile.Locator(".animated-photo-live video")).ToHaveAttributeAsync("src", new System.Text.RegularExpressions.Regex("/actor-photo/\\d+/original$"));
            await page.WaitForFunctionAsync(
                "() => { const v = document.querySelector('.animated-photo-live video'); return v && !v.error && v.readyState >= 2 && v.muted && !v.paused; }");

            await gifTile.HoverAsync();
            await Expect(videoTile.Locator(".animated-photo-live video")).ToHaveCountAsync(0);
            await page.WaitForFunctionAsync(
                "() => { const i = document.querySelector('.animated-photo-live img'); return i && i.complete && i.naturalWidth === 4; }");

            await videoTile.ClickAsync();
            var lightboxVideo = page.Locator(".gallery-lightbox video.gallery-image");
            await Expect(lightboxVideo).ToBeVisibleAsync();
            await page.WaitForFunctionAsync(
                "() => { const v = document.querySelector('.gallery-lightbox video'); return v && !v.error && v.readyState >= 2 && v.muted && v.loop && !v.paused; }");
            await Expect(page.Locator(".gallery-original-toggle")).ToHaveCountAsync(0);

            // The clip is served with range support, which Safari needs to play it.
            var src = await lightboxVideo.GetAttributeAsync("src");
            var ranged = await page.APIRequest.GetAsync(src!, new() { Headers = new Dictionary<string, string> { ["Range"] = "bytes=0-99" } });
            Assert.Equal(206, ranged.Status);
            Assert.Equal("video/webm", ranged.Headers["content-type"]);
            await Expect(page.Locator("#blazor-error-ui")).ToBeHiddenAsync();

            // The Photos page's tiles play the same way.
            await page.GotoInteractiveAsync("/actors/photos");
            await page.WaitForSelectorAsync("body[data-animated-hover-bound]", new() { State = WaitForSelectorState.Attached });
            var photosVideoTile = page.Locator(".actor-photo-tile", new() { Has = page.Locator(".animated-photo-live[data-animated-kind='video']") });
            await photosVideoTile.HoverAsync();
            await page.WaitForFunctionAsync(
                "() => { const v = document.querySelector('.animated-photo-live video'); return v && !v.error && v.readyState >= 2 && !v.paused; }");
            await Expect(page.Locator("#blazor-error-ui")).ToBeHiddenAsync();
        }
        finally
        {
            await page.CloseAsync();
            File.Delete(gifPath);
            File.Delete(clipPath);
        }
    }
}

using Bunit;
using Javbuddy.Components.Shared;
using Javbuddy.Services.Images;
using Javbuddy.Tests.TestSupport;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Javbuddy.Tests.Components.Shared;

public class ActorImageUploadModalTests : BunitContext
{
    public ActorImageUploadModalTests()
    {
        Services.AddSingleton(ImageUploadSettings.Default);
        JSInterop.AllowModalShell();
    }

    [Fact]
    public void ActorImageUploadModal_RendersHidden_WhenShowIsFalse()
    {
        var cacheService = Substitute.For<IActorImageCacheService>();
        Services.AddSingleton(cacheService);

        var cut = Render<ActorImageUploadModal>(p => p
            .Add(m => m.Show, false)
            .Add(m => m.ActorId, 1)
            .Add(m => m.ActorName, "Yua Mikami"));

        Assert.Empty(cut.FindAll(".modal-shell-backdrop"));
    }

    [Fact]
    public void ActorImageUploadModal_RendersDropzone_WhenShowIsTrue()
    {
        var cacheService = Substitute.For<IActorImageCacheService>();
        cacheService.HasCustomImageAsync(1, Arg.Any<CancellationToken>()).Returns(false);
        Services.AddSingleton(cacheService);

        var cut = Render<ActorImageUploadModal>(p => p
            .Add(m => m.Show, true)
            .Add(m => m.ActorId, 1)
            .Add(m => m.ActorName, "Yua Mikami"));

        Assert.NotNull(cut.Find(".modal-shell-backdrop"));
        Assert.Contains("Change Portrait — Yua Mikami", cut.Markup);
        Assert.NotNull(cut.Find(".upload-dropzone"));
        Assert.NotNull(cut.Find("input[type='file']"));
    }

    [Fact]
    public void ActorImageUploadModal_ShowsRevertButton_WhenActorHasCustomImage()
    {
        var cacheService = Substitute.For<IActorImageCacheService>();
        cacheService.HasCustomImageAsync(42, Arg.Any<CancellationToken>()).Returns(true);
        Services.AddSingleton(cacheService);

        var cut = Render<ActorImageUploadModal>(p => p
            .Add(m => m.Show, true)
            .Add(m => m.ActorId, 42)
            .Add(m => m.ActorName, "Karen Kaede"));

        Assert.Contains("Custom Portrait Active", cut.Markup);
        var revertBtn = cut.FindAll("button").FirstOrDefault(b => b.TextContent.Contains("Revert to Library Photo"));
        Assert.NotNull(revertBtn);
    }

    [Fact]
    public void ActorImageUploadModal_ChecksForACustomImage_OncePerOpening_NotOnEveryParameterSet()
    {
        var cacheService = Substitute.For<IActorImageCacheService>();
        cacheService.HasCustomImageAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(false);
        Services.AddSingleton(cacheService);

        var cut = Render<ActorImageUploadModal>(p => p
            .Add(m => m.Show, true)
            .Add(m => m.ActorId, 1)
            .Add(m => m.ActorName, "Yua Mikami"));

        // The host re-rendering while the modal is open re-sets its parameters.
        cut.Render(p => p.Add(m => m.ActorName, "Yua Mikami (edited)"));
        cut.Render(p => p.Add(m => m.ActorName, "Yua Mikami"));
        cacheService.Received(1).HasCustomImageAsync(1, Arg.Any<CancellationToken>());

        // Another actor while open, and a fresh opening after a close, each check again.
        cut.Render(p => p.Add(m => m.ActorId, 2));
        cacheService.Received(1).HasCustomImageAsync(2, Arg.Any<CancellationToken>());
        cut.Render(p => p.Add(m => m.Show, false));
        cut.Render(p => p.Add(m => m.Show, true));
        cacheService.Received(2).HasCustomImageAsync(2, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ActorImageUploadModal_CloseButton_TriggersOnClose()
    {
        var cacheService = Substitute.For<IActorImageCacheService>();
        Services.AddSingleton(cacheService);

        var closed = false;
        var cut = Render<ActorImageUploadModal>(p => p
            .Add(m => m.Show, true)
            .Add(m => m.ActorId, 1)
            .Add(m => m.ActorName, "Yua Mikami")
            .Add(m => m.OnClose, () => closed = true));

        var closeBtn = cut.Find("button.modal-shell-close-btn");
        await cut.InvokeAsync(() => closeBtn.Click());

        Assert.True(closed);
    }

    [Fact]
    public void ActorImageUploadModal_RendersUrlImportSection_WhenShowIsTrue()
    {
        var cacheService = Substitute.For<IActorImageCacheService>();
        cacheService.HasCustomImageAsync(1, Arg.Any<CancellationToken>()).Returns(false);
        Services.AddSingleton(cacheService);

        var cut = Render<ActorImageUploadModal>(p => p
            .Add(m => m.Show, true)
            .Add(m => m.ActorId, 1)
            .Add(m => m.ActorName, "Yua Mikami"));

        Assert.NotNull(cut.Find(".upload-divider"));
        Assert.NotNull(cut.Find(".upload-url-section"));
        Assert.NotNull(cut.Find("input[type='url']"));
        var fetchBtn = cut.Find("button.fetch-btn");
        Assert.NotNull(fetchBtn);
        Assert.True(fetchBtn.HasAttribute("disabled"));
    }

    [Fact]
    public void ActorImageUploadModal_UrlInput_EnablesFetchButton()
    {
        var cacheService = Substitute.For<IActorImageCacheService>();
        cacheService.HasCustomImageAsync(1, Arg.Any<CancellationToken>()).Returns(false);
        Services.AddSingleton(cacheService);

        var cut = Render<ActorImageUploadModal>(p => p
            .Add(m => m.Show, true)
            .Add(m => m.ActorId, 1)
            .Add(m => m.ActorName, "Yua Mikami"));

        var urlInput = cut.Find("input[type='url']");
        var fetchBtn = cut.Find("button.fetch-btn");
        Assert.True(fetchBtn.HasAttribute("disabled"));

        urlInput.Input("https://example.com/photo.jpg");
        fetchBtn = cut.Find("button.fetch-btn");
        Assert.False(fetchBtn.HasAttribute("disabled"));
    }

    [Fact]
    public async Task ActorImageUploadModal_FetchUrlFailure_DisplaysErrorMessage()
    {
        var cacheService = Substitute.For<IActorImageCacheService>();
        cacheService.HasCustomImageAsync(1, Arg.Any<CancellationToken>()).Returns(false);
        cacheService.DownloadImageFromUrlAsync("https://example.com/missing.jpg", Arg.Any<CancellationToken>())
            .Returns(new ActorImageDownloadResult(false, ErrorMessage: "Image not found at the specified URL (HTTP 404)."));
        Services.AddSingleton(cacheService);

        var cut = Render<ActorImageUploadModal>(p => p
            .Add(m => m.Show, true)
            .Add(m => m.ActorId, 1)
            .Add(m => m.ActorName, "Yua Mikami"));

        var urlInput = cut.Find("input[type='url']");
        urlInput.Input("https://example.com/missing.jpg");

        var fetchBtn = cut.Find("button.fetch-btn");
        await cut.InvokeAsync(() => fetchBtn.Click());

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Image not found at the specified URL (HTTP 404).", cut.Markup);
            Assert.NotNull(cut.Find(".upload-url-section"));
        });
    }

    [Fact]
    public async Task ActorImageUploadModal_FetchUrlSuccess_TransitionsToCropper()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        var fakeBytes = new byte[] { 1, 2, 3, 4 };
        var cacheService = Substitute.For<IActorImageCacheService>();
        cacheService.HasCustomImageAsync(1, Arg.Any<CancellationToken>()).Returns(false);
        cacheService.DownloadImageFromUrlAsync("https://example.com/photo.jpg", Arg.Any<CancellationToken>())
            .Returns(new ActorImageDownloadResult(true, Bytes: fakeBytes, ContentType: "image/jpeg"));
        Services.AddSingleton(cacheService);

        var cut = Render<ActorImageUploadModal>(p => p
            .Add(m => m.Show, true)
            .Add(m => m.ActorId, 1)
            .Add(m => m.ActorName, "Yua Mikami"));

        var urlInput = cut.Find("input[type='url']");
        urlInput.Input("https://example.com/photo.jpg");

        var fetchBtn = cut.Find("button.fetch-btn");
        await cut.InvokeAsync(() => fetchBtn.Click());

        cut.WaitForAssertion(() =>
        {
            Assert.Empty(cut.FindAll(".upload-dropzone"));
            Assert.Empty(cut.FindAll(".upload-url-section"));
            Assert.NotNull(cut.Find(".cropper-toolbar"));
            Assert.NotNull(cut.Find(".cropper-workspace"));
            Assert.Contains(cut.FindAll("button"), b => b.TextContent.Contains("Save Photo"));
            Assert.Contains(cut.FindAll("button"), b => b.TextContent.Contains("Upload Full (Skip Crop)"));
        });
    }

    [Fact]
    public async Task ActorImageUploadModal_PressingEnterInUrlInput_TriggersFetch()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        var fakeBytes = new byte[] { 1, 2, 3, 4 };
        var cacheService = Substitute.For<IActorImageCacheService>();
        cacheService.HasCustomImageAsync(1, Arg.Any<CancellationToken>()).Returns(false);
        cacheService.DownloadImageFromUrlAsync("https://example.com/enter.jpg", Arg.Any<CancellationToken>())
            .Returns(new ActorImageDownloadResult(true, Bytes: fakeBytes, ContentType: "image/png"));
        Services.AddSingleton(cacheService);

        var cut = Render<ActorImageUploadModal>(p => p
            .Add(m => m.Show, true)
            .Add(m => m.ActorId, 1)
            .Add(m => m.ActorName, "Yua Mikami"));

        var urlInput = cut.Find("input[type='url']");
        urlInput.Input("https://example.com/enter.jpg");
        await cut.InvokeAsync(() => urlInput.KeyDown(Key.Enter));

        cut.WaitForAssertion(() => Assert.NotNull(cut.Find(".cropper-workspace")));
        await cacheService.Received(1).DownloadImageFromUrlAsync("https://example.com/enter.jpg", Arg.Any<CancellationToken>());
    }

    [Fact]
    public void ActorImageUploadModal_RendersDefaultMaxSize_WhenNotConfigured()
    {
        var cacheService = Substitute.For<IActorImageCacheService>();
        cacheService.HasCustomImageAsync(1, Arg.Any<CancellationToken>()).Returns(false);
        Services.AddSingleton(cacheService);

        var cut = Render<ActorImageUploadModal>(p => p
            .Add(m => m.Show, true)
            .Add(m => m.ActorId, 1)
            .Add(m => m.ActorName, "Yua Mikami"));

        Assert.Contains("Supports JPEG, PNG, or WebP (up to 20 MB)", cut.Markup);
    }

    [Fact]
    public void ActorImageUploadModal_RendersCustomMaxSize_WhenConfigured()
    {
        var cacheService = Substitute.For<IActorImageCacheService>();
        cacheService.HasCustomImageAsync(1, Arg.Any<CancellationToken>()).Returns(false);
        Services.AddSingleton(cacheService);
        Services.AddSingleton(new ImageUploadSettings(50));

        var cut = Render<ActorImageUploadModal>(p => p
            .Add(m => m.Show, true)
            .Add(m => m.ActorId, 1)
            .Add(m => m.ActorName, "Yua Mikami"));

        Assert.Contains("Supports JPEG, PNG, or WebP (up to 50 MB)", cut.Markup);
    }

    [Fact]
    public async Task ActorImageUploadModal_FetchUrlSuccess_StreamsImageInsteadOfDataUrl()
    {
        var module = JSInterop.SetupModule("./Components/Shared/ActorImageUploadModal.razor.js");
        module.Mode = JSRuntimeMode.Loose;
        var fakeBytes = new byte[] { 1, 2, 3, 4 };
        var cacheService = Substitute.For<IActorImageCacheService>();
        cacheService.HasCustomImageAsync(1, Arg.Any<CancellationToken>()).Returns(false);
        cacheService.DownloadImageFromUrlAsync("https://example.com/photo.png", Arg.Any<CancellationToken>())
            .Returns(new ActorImageDownloadResult(true, Bytes: fakeBytes, ContentType: "image/png"));
        Services.AddSingleton(cacheService);

        var cut = Render<ActorImageUploadModal>(p => p
            .Add(m => m.Show, true)
            .Add(m => m.ActorId, 1)
            .Add(m => m.ActorName, "Yua Mikami"));

        cut.Find("input[type='url']").Input("https://example.com/photo.png");
        await cut.InvokeAsync(() => cut.Find("button.fetch-btn").Click());

        cut.WaitForAssertion(() => module.VerifyInvoke("initCropper"));
        Assert.Null(cut.Find(".cropper-viewport img").GetAttribute("src"));
        Assert.DoesNotContain("data:", cut.Markup);
        var invocation = module.VerifyInvoke("setImageSource");
        Assert.Equal("image/png", invocation.Arguments[2]);
    }

    [Fact]
    public async Task ActorImageUploadModal_SavePhoto_IsDisabledUntilTheCropperIsUp()
    {
        var module = JSInterop.SetupModule("./Components/Shared/ActorImageUploadModal.razor.js");
        module.Mode = JSRuntimeMode.Loose;
        var initCropper = module.SetupVoid("initCropper", _ => true);
        var cacheService = Substitute.For<IActorImageCacheService>();
        cacheService.HasCustomImageAsync(1, Arg.Any<CancellationToken>()).Returns(false);
        cacheService.DownloadImageFromUrlAsync("https://example.com/photo.png", Arg.Any<CancellationToken>())
            .Returns(new ActorImageDownloadResult(true, Bytes: [1, 2, 3, 4], ContentType: "image/png"));
        Services.AddSingleton(cacheService);

        var cut = Render<ActorImageUploadModal>(p => p
            .Add(m => m.Show, true)
            .Add(m => m.ActorId, 1)
            .Add(m => m.ActorName, "Yua Mikami"));

        cut.Find("input[type='url']").Input("https://example.com/photo.png");
        await cut.InvokeAsync(() => cut.Find("button.fetch-btn").Click());

        // Clicked now, Save Photo would have no crop rect to read.
        cut.WaitForAssertion(() => module.VerifyInvoke("initCropper"));
        Assert.True(SavePhotoButton(cut).HasAttribute("disabled"));

        initCropper.SetVoidResult();
        cut.WaitForAssertion(() => Assert.False(SavePhotoButton(cut).HasAttribute("disabled")));
    }

    private async Task<IRenderedComponent<ActorImageUploadModal>> RenderWithImageAsync(BunitJSModuleInterop module)
    {
        var cacheService = Substitute.For<IActorImageCacheService>();
        cacheService.HasCustomImageAsync(1, Arg.Any<CancellationToken>()).Returns(false);
        cacheService.DownloadImageFromUrlAsync("https://example.com/photo.png", Arg.Any<CancellationToken>())
            .Returns(new ActorImageDownloadResult(true, Bytes: [1, 2, 3, 4], ContentType: "image/png"));
        Services.AddSingleton(cacheService);

        var cut = Render<ActorImageUploadModal>(p => p
            .Add(m => m.Show, true)
            .Add(m => m.ActorId, 1)
            .Add(m => m.ActorName, "Yua Mikami"));
        cut.Find("input[type='url']").Input("https://example.com/photo.png");
        await cut.InvokeAsync(() => cut.Find("button.fetch-btn").Click());
        cut.WaitForAssertion(() => module.VerifyInvoke("initCropper"));
        return cut;
    }

    [Fact]
    public async Task ActorImageUploadModal_UsesTheSharedCropLayout_WithPortraitPreviewsKept()
    {
        var module = JSInterop.SetupModule("./Components/Shared/ActorImageUploadModal.razor.js");
        module.Mode = JSRuntimeMode.Loose;
        var cut = await RenderWithImageAsync(module);

        // Ratio group (short labels), zoom slider with a readout, and Reset sit in one toolbar under the image.
        Assert.Equal(["1:1", "2:3", "Free"], cut.FindAll(".ratio-group .btn-tool").Select(b => b.TextContent.Trim()));
        Assert.Equal("1.0×", cut.Find(".zoom-controls .slider-value").TextContent);
        Assert.Empty(cut.FindAll(".zoom-controls .btn-tool"));
        Assert.Contains(cut.FindAll(".cropper-toolbar > .btn-tool"), b => b.TextContent == "Reset");
        // The hint moved into the header, and the preview caption is gone, but both avatar previews stay.
        Assert.Contains("Scroll to zoom", cut.Find(".modal-shell-header-actions .info-tip").GetAttribute("data-tip"));
        Assert.Empty(cut.FindAll(".preview-title"));
        Assert.NotEmpty(cut.FindAll(".preview-circle-wrapper canvas"));
        Assert.NotEmpty(cut.FindAll(".preview-square-wrapper canvas"));
        // The portrait-only footer actions are untouched.
        Assert.Contains(cut.FindAll("button"), b => b.TextContent.Contains("Choose Different Image"));
        Assert.Contains(cut.FindAll("button"), b => b.TextContent.Contains("Upload Full (Skip Crop)"));
    }

    [Fact]
    public async Task ActorImageUploadModal_ShowsASpinnerUntilTheCropperIsUp()
    {
        var module = JSInterop.SetupModule("./Components/Shared/ActorImageUploadModal.razor.js");
        module.Mode = JSRuntimeMode.Loose;
        var initCropper = module.SetupVoid("initCropper", _ => true);
        var cut = await RenderWithImageAsync(module);

        Assert.NotNull(cut.Find(".cropper-busy .spinner-border"));
        Assert.Equal("Preparing image", cut.Find(".cropper-busy .visually-hidden").TextContent);

        initCropper.SetVoidResult();
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".cropper-busy")));
    }

    [Fact]
    public async Task ActorImageUploadModal_BindsTheZoomSliderAndReadoutToTheCropperInTheBrowser()
    {
        var module = JSInterop.SetupModule("./Components/Shared/ActorImageUploadModal.razor.js");
        module.Mode = JSRuntimeMode.Loose;
        var cut = await RenderWithImageAsync(module);

        // A drag or wheel zoom never reaches .NET: the script drives the slider and readout itself.
        cut.WaitForAssertion(() => module.VerifyInvoke("bindControls"));
        var args = module.Invocations.Single(i => i.Identifier == "bindControls").Arguments;
        Assert.Equal(4, args.Count);
        Assert.Null(args[2]);
        Assert.Null(args[3]);
        Assert.Equal("1.0×", cut.Find(".zoom-controls .slider-value").TextContent);
    }

    [Fact]
    public async Task ActorImageUploadModal_ImageDecodeFailure_ShowsAnError_AndKeepsSaveDisabled()
    {
        var module = JSInterop.SetupModule("./Components/Shared/ActorImageUploadModal.razor.js");
        module.Mode = JSRuntimeMode.Loose;
        var initCropper = module.SetupVoid("initCropper", _ => true);
        var cut = await RenderWithImageAsync(module);

        await cut.InvokeAsync(() => cut.Instance.OnImageError());

        Assert.Contains("could not be displayed", cut.Find(".alert-danger").TextContent);
        Assert.Empty(cut.FindAll(".cropper-busy"));
        Assert.True(SavePhotoButton(cut).HasAttribute("disabled"));
        initCropper.SetVoidResult();
    }

    [Fact]
    public async Task ActorImageUploadModal_ActorMergedMeanwhile_SaysThePhotoWasNotSaved()
    {
        var cut = await RenderWithImageAsync(SetUpCropperModule());

        await cut.InvokeAsync(() => cut.FindAll("button").Single(b => b.TextContent.Contains("Upload Full")).Click());

        cut.WaitForAssertion(() => Assert.Contains("deleted or merged", cut.Find(".alert-danger").TextContent));
        Assert.NotEmpty(cut.FindAll(".modal-shell-backdrop"));
    }

    private static AngleSharp.Dom.IElement SavePhotoButton(IRenderedComponent<ActorImageUploadModal> cut) =>
        cut.FindAll("button").Single(b => b.TextContent.Contains("Save Photo"));

    // Closing only hides the dialog: its script can still be starting when the image is gone (#598).
    [Theory]
    [InlineData("ActorImageUploadModal.razor.js")]
    [InlineData("setImageSource")]
    [InlineData("initCropper")]
    [InlineData("bindControls")]
    public async Task ClosingWhileTheCropperStarts_StopsThere(string held)
    {
        var js = new HeldJsRuntime(held);
        Services.AddSingleton<IJSRuntime>(js);
        Services.AddSingleton(Substitute.For<IActorImageCacheService>());
        var cut = Render<ActorImageUploadModal>(p => p.Add(x => x.Show, true).Add(x => x.ActorId, 1).Add(x => x.ActorName, "Yua Mikami")
            .Add(x => x.InitialImage, new ActorImageUploadModal.InitialImageSource([1, 2], "image/png")));
        cut.WaitForAssertion(() => Assert.Contains(js.Calls, c => c.EndsWith(held, StringComparison.Ordinal)));

        cut.Render(p => p.Add(x => x.Show, false));
        await cut.InvokeAsync(js.Answer);

        Assert.False(Renderer.UnhandledException.IsCompleted);
        Assert.DoesNotContain("setAspectRatio", js.Calls);
    }

    // Cancel works while the image is still being fetched. The answer then has no dialog to go to (#659).
    [Theory]
    [InlineData("url", false)]
    [InlineData("url", true)]
    [InlineData("file", false)]
    [InlineData("file", true)]
    [InlineData("custom image check", false)]
    public async Task ClosingWhileTheImageIsFetched_DropsTheLateAnswer(string held, bool fails)
    {
        var module = SetUpCropperModule();
        var answer = new TaskCompletionSource();
        var cacheService = Substitute.For<IActorImageCacheService>();
        cacheService.HasCustomImageAsync(1, Arg.Any<CancellationToken>())
            .Returns(_ => After(held == "custom image check" ? answer.Task : Task.CompletedTask, false));
        cacheService.DownloadImageFromUrlAsync("https://example.com/photo.png", Arg.Any<CancellationToken>())
            .Returns(_ => After(answer.Task, new ActorImageDownloadResult(true, Bytes: [1, 2, 3, 4], ContentType: "image/png")));
        Services.AddSingleton(cacheService);
        var cut = RenderHosted(held == "custom image check" ? new ActorImageUploadModal.InitialImageSource([1, 2], "image/png") : null);
        if (held == "url") StartUrlImport(cut, "https://example.com/photo.png");
        var reading = held == "file" ? StartReadingAFile(cut, answer.Task) : Task.CompletedTask;

        cut.FindAll(".modal-shell-footer button").Single(b => b.TextContent.Trim() == "Cancel").Click();
        Assert.Empty(cut.FindAll(".modal-shell-backdrop"));
        await cut.InvokeAsync(() => Answer(answer, fails));
        // The read ends off the dispatcher, so what it does with the answer may come later than the line above.
        await reading;

        Assert.False(Renderer.UnhandledException.IsCompleted);
        Assert.DoesNotContain(module.Invocations, i => i.Identifier == "setImageSource");

        // Nothing of it is left for the next opening.
        cut.Render(p => p.Add(x => x.Show, true).Add(x => x.InitialImage, null));
        Assert.NotEmpty(cut.FindAll(".upload-dropzone"));
        Assert.Empty(cut.FindAll(".alert-danger"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReopeningWhileTheFirstImageIsFetched_KeepsWaitingForTheSecond(bool firstFails)
    {
        var module = SetUpCropperModule();
        var first = new TaskCompletionSource();
        var second = new TaskCompletionSource();
        var cacheService = Substitute.For<IActorImageCacheService>();
        cacheService.DownloadImageFromUrlAsync("https://example.com/first.png", Arg.Any<CancellationToken>())
            .Returns(_ => After(first.Task, new ActorImageDownloadResult(true, Bytes: [1, 2], ContentType: "image/png")));
        cacheService.DownloadImageFromUrlAsync("https://example.com/second.webp", Arg.Any<CancellationToken>())
            .Returns(_ => After(second.Task, new ActorImageDownloadResult(true, Bytes: [3, 4], ContentType: "image/webp")));
        Services.AddSingleton(cacheService);
        var cut = RenderHosted();
        StartUrlImport(cut, "https://example.com/first.png");
        cut.Render(p => p.Add(x => x.Show, false));
        cut.Render(p => p.Add(x => x.Show, true).Add(x => x.ActorId, 2));
        StartUrlImport(cut, "https://example.com/second.webp");

        await cut.InvokeAsync(() => Answer(first, firstFails));

        // The dialog still counts as busy with the second import, so Esc and the backdrop don't close it.
        Assert.True(cut.FindComponent<ModalShell>().Instance.Busy);
        Assert.Empty(cut.FindAll(".alert-danger"));
        Assert.DoesNotContain(module.Invocations, i => i.Identifier == "setImageSource");

        await cut.InvokeAsync(second.SetResult);
        cut.WaitForAssertion(() => module.VerifyInvoke("initCropper"));
        Assert.Equal("image/webp", module.VerifyInvoke("setImageSource").Arguments[2]);
        Assert.False(cut.FindComponent<ModalShell>().Instance.Busy);
    }

    // The drop zone and the page can bring another image while a URL is imported. That removes the picker, which then
    // never reports the import's end, and a dialog still counted as busy ignores X, Esc and the backdrop.
    [Theory]
    [InlineData("file")]
    [InlineData("initial image")]
    public async Task AnotherImageDuringAUrlImport_ReplacesIt_AndTheDialogCanBeClosed(string other)
    {
        var module = SetUpCropperModule();
        var answer = new TaskCompletionSource();
        var cacheService = Substitute.For<IActorImageCacheService>();
        cacheService.DownloadImageFromUrlAsync("https://example.com/photo.webp", Arg.Any<CancellationToken>())
            .Returns(_ => After(answer.Task, new ActorImageDownloadResult(true, Bytes: [3, 4], ContentType: "image/webp")));
        Services.AddSingleton(cacheService);
        var cut = RenderHosted();
        StartUrlImport(cut, "https://example.com/photo.webp");
        Assert.True(cut.FindComponent<ModalShell>().Instance.Busy);

        if (other == "file") await StartReadingAFile(cut, Task.CompletedTask);
        else cut.Render(p => p.Add(x => x.InitialImage, new ActorImageUploadModal.InitialImageSource([1, 2], "image/png")));

        cut.WaitForAssertion(() => module.VerifyInvoke("initCropper"));
        Assert.False(cut.FindComponent<ModalShell>().Instance.Busy);

        // The import's own image comes too late to replace the one shown.
        await cut.InvokeAsync(answer.SetResult);
        Assert.Equal("image/png", module.VerifyInvoke("setImageSource").Arguments[2]);

        cut.Find("button.modal-shell-close-btn").Click();
        Assert.Empty(cut.FindAll(".modal-shell-backdrop"));
    }

    private BunitJSModuleInterop SetUpCropperModule()
    {
        var module = JSInterop.SetupModule("./Components/Shared/ActorImageUploadModal.razor.js");
        module.Mode = JSRuntimeMode.Loose;
        return module;
    }

    private static async Task<T> After<T>(Task gate, T value)
    {
        await gate;
        return value;
    }

    private static void Answer(TaskCompletionSource answer, bool fails)
    {
        if (fails) answer.SetException(new IOException("Too late."));
        else answer.SetResult();
    }

    /// <summary>The open dialog, hidden again when it asks to close, as its page does.</summary>
    private IRenderedComponent<ActorImageUploadModal> RenderHosted(ActorImageUploadModal.InitialImageSource? initialImage = null)
    {
        IRenderedComponent<ActorImageUploadModal>? cut = null;
        cut = Render<ActorImageUploadModal>(p => p
            .Add(x => x.Show, true)
            .Add(x => x.ActorId, 1)
            .Add(x => x.ActorName, "Yua Mikami")
            .Add(x => x.InitialImage, initialImage)
            .Add(x => x.OnClose, () => cut!.Render(q => q.Add(x => x.Show, false))));
        return cut;
    }

    private static void StartUrlImport(IRenderedComponent<ActorImageUploadModal> cut, string url)
    {
        cut.Find("input[type='url']").Input(url);
        cut.Find("button.fetch-btn").Click();
    }

    /// <summary>Picks a file whose upload from the browser only goes on after <paramref name="gate"/>.</summary>
    private static Task StartReadingAFile(IRenderedComponent<ActorImageUploadModal> cut, Task gate, byte[]? bytes = null)
    {
        var file = Substitute.For<IBrowserFile>();
        file.Name.Returns("photo.png");
        file.ContentType.Returns("image/png");
        file.Size.Returns(4);
        file.OpenReadStream(Arg.Any<long>(), Arg.Any<CancellationToken>()).Returns(new GatedStream(gate, bytes ?? [1, 2, 3, 4]));
        var input = cut.FindComponent<InputFile>().Instance;
        return cut.InvokeAsync(() => input.OnChange.InvokeAsync(new InputFileChangeEventArgs([file])));
    }

    private sealed class GatedStream(Task gate, byte[] bytes) : MemoryStream(bytes)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await gate;
            return await base.ReadAsync(buffer, cancellationToken);
        }
    }

    // It ended the page, with whatever wasn't saved in the form behind the dialog (#725).
    [Fact]
    public void AFailedCheckForACustomImage_IsShown_AndTheDialogStillWorks()
    {
        var cacheService = Substitute.For<IActorImageCacheService>();
        cacheService.HasCustomImageAsync(1, Arg.Any<CancellationToken>()).ThrowsAsync(new IOException("Busy."));
        Services.AddSingleton(cacheService);

        var cut = Render<ActorImageUploadModal>(p => p
            .Add(m => m.Show, true)
            .Add(m => m.ActorId, 1)
            .Add(m => m.ActorName, "Yua Mikami"));

        Assert.Equal("Could not check for a custom portrait: Busy.", cut.Find(".alert-danger").TextContent);
        Assert.NotNull(cut.Find(".upload-dropzone"));
        Assert.DoesNotContain("Custom Portrait Active", cut.Markup);
    }

    // The browser takes a moment to say what is cropped, and until it has the disabled button, another click gets through (#725).
    [Fact]
    public async Task ChoosingAnotherImageRightAfterSave_DoesNotChangeWhatIsSaved()
    {
        var cropRect = SetUpCropperModule().Setup<CropRectDto>("getCropRect");
        var cacheService = Substitute.For<IActorImageCacheService>();
        cacheService.SaveCustomImageAsync(default, default!, default, default).ReturnsForAnyArgs(("thumb.webp", "full.webp"));
        Services.AddSingleton(cacheService);
        var cut = RenderHosted(new ActorImageUploadModal.InitialImageSource([1, 2, 3, 4], "image/png"));
        cut.WaitForAssertion(() => Assert.False(SavePhotoButton(cut).HasAttribute("disabled")));

        SavePhotoButton(cut).Click();
        cut.FindAll("button").Single(b => b.TextContent.Contains("Choose Different Image")).Click();
        if (cut.FindComponents<InputFile>().Count > 0) await StartReadingAFile(cut, Task.CompletedTask, [5, 6, 7, 8]);
        await cut.InvokeAsync(() => cropRect.SetResult(new CropRectDto(0, 0, 1, 1)));

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".modal-shell-backdrop")));
        await cacheService.Received(1).SaveCustomImageAsync(
            1, Arg.Is<byte[]>(b => b.SequenceEqual(new byte[] { 1, 2, 3, 4 })), Arg.Any<NormalizedCropRect?>(), Arg.Any<CancellationToken>());
        await cacheService.ReceivedWithAnyArgs(1).SaveCustomImageAsync(default, default!, default, default);
    }

    [Fact]
    public async Task ASaveOvertakenByOpeningAnotherActor_SavesNothing_AndLeavesTheDialogOpen()
    {
        var cropRect = SetUpCropperModule().Setup<CropRectDto>("getCropRect");
        var cacheService = Substitute.For<IActorImageCacheService>();
        Services.AddSingleton(cacheService);
        var cut = RenderHosted(new ActorImageUploadModal.InitialImageSource([1, 2, 3, 4], "image/png"));
        cut.WaitForAssertion(() => Assert.False(SavePhotoButton(cut).HasAttribute("disabled")));

        SavePhotoButton(cut).Click();
        cut.Render(p => p.Add(x => x.Show, false));
        cut.Render(p => p.Add(x => x.Show, true).Add(x => x.ActorId, 2).Add(x => x.InitialImage, new ActorImageUploadModal.InitialImageSource([5, 6, 7, 8], "image/png")));
        await cut.InvokeAsync(() => cropRect.SetResult(new CropRectDto(0, 0, 1, 1)));

        cut.WaitForAssertion(() => Assert.False(SavePhotoButton(cut).HasAttribute("disabled")));
        await cacheService.DidNotReceiveWithAnyArgs().SaveCustomImageAsync(default, default!, default, default);
        Assert.NotEmpty(cut.FindAll(".modal-shell-backdrop"));
        Assert.Empty(cut.FindAll(".alert-danger"));
    }
}

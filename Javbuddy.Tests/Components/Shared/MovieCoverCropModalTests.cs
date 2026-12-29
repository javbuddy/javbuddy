using Bunit;
using Javbuddy.Components.Shared;
using Javbuddy.Services.Images;
using Javbuddy.Services.Movies;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Javbuddy.Tests.Components.Shared;

public class MovieCoverCropModalTests : BunitContext
{
    public MovieCoverCropModalTests()
    {
        Services.AddSingleton(ImageUploadSettings.Default);
        JSInterop.AllowModalShell();
    }

    [Fact]
    public void MovieCoverCropModal_RendersHidden_WhenShowIsFalse()
    {
        var cropService = Substitute.For<IMovieCoverCropService>();
        Services.AddSingleton(cropService);

        var cut = Render<MovieCoverCropModal>(p => p
            .Add(m => m.Show, false)
            .Add(m => m.Code, "IPX-535")
            .Add(m => m.Title, "Sample Title"));

        Assert.Empty(cut.FindAll(".modal-shell-backdrop"));
    }

    [Fact]
    public void MovieCoverCropModal_RendersWithTabs_WhenShowIsTrue()
    {
        var cropService = Substitute.For<IMovieCoverCropService>();
        cropService.GetCropSourcesAsync("IPX-535", Arg.Any<CancellationToken>()).Returns(new MovieCropSources(
            "IPX-535",
            "backdrop",
            new List<MovieCropSource>
            {
                new("backdrop", "Backdrop / Jacket", "/image-cache/IPX-535/fanart/full"),
                new("poster", "Current Poster", "/image-cache/IPX-535/poster/full")
            }));
        Services.AddSingleton(cropService);

        var cut = Render<MovieCoverCropModal>(p => p
            .Add(m => m.Show, true)
            .Add(m => m.Code, "IPX-535")
            .Add(m => m.Title, "Sample Title"));

        Assert.NotNull(cut.Find(".modal-shell-backdrop"));
        Assert.Contains("Crop Cover — Sample Title", cut.Markup);
        Assert.Contains("Backdrop / Jacket", cut.Markup);
        Assert.Contains("Current Poster", cut.Markup);
        Assert.NotEmpty(cut.FindAll("button[aria-label='Upload']"));
        Assert.Empty(cut.FindAll("button[aria-label='Import URL']"));
    }

    [Fact]
    public void MovieCoverCropModal_SourceStrip_UsesThumbnailsWithShortCaptions()
    {
        var cropService = Substitute.For<IMovieCoverCropService>();
        cropService.GetCropSourcesAsync("IPX-535", Arg.Any<CancellationToken>()).Returns(new MovieCropSources(
            "IPX-535",
            null,
            new List<MovieCropSource>
            {
                new("backdrop", "Backdrop / Jacket", "/image-cache/IPX-535/fanart/full", "/image-cache/IPX-535/fanart/thumb"),
                new("poster", "Current Poster", "/image-cache/IPX-535/poster/full"),
                new("extrafanart-0", "Gallery #1", "/image-cache/IPX-535/extrafanart/0/full"),
                new("extrafanart-1", "Gallery #2", "/image-cache/IPX-535/extrafanart/1/full"),
            }));
        Services.AddSingleton(cropService);

        var cut = Render<MovieCoverCropModal>(p => p
            .Add(m => m.Show, true)
            .Add(m => m.Code, "IPX-535"));

        var thumbs = cut.FindAll(".source-thumb");
        Assert.Equal(4, thumbs.Count);
        // The strip uses the small variant when there is one, and falls back to the full image otherwise.
        Assert.Equal("/image-cache/IPX-535/fanart/thumb", thumbs[0].QuerySelector("img")!.GetAttribute("src"));
        Assert.Equal("/image-cache/IPX-535/poster/full", thumbs[1].QuerySelector("img")!.GetAttribute("src"));
        // Backdrop and poster carry an icon instead of a caption; gallery images are numbered without a "Gallery" prefix.
        Assert.NotNull(thumbs[0].QuerySelector(".source-thumb-icon"));
        Assert.NotNull(thumbs[1].QuerySelector(".source-thumb-icon"));
        Assert.Equal("1", thumbs[2].QuerySelector("span")!.TextContent);
        Assert.Equal("2", thumbs[3].QuerySelector("span")!.TextContent);
        Assert.DoesNotContain("Gallery", cut.Find(".source-strip").TextContent);
    }

    [Fact]
    public void MovieCoverCropModal_UploadPanel_OffersFileAndUrlTogether()
    {
        var cropService = Substitute.For<IMovieCoverCropService>();
        cropService.GetCropSourcesAsync("IPX-535", Arg.Any<CancellationToken>()).Returns(new MovieCropSources(
            "IPX-535", null, new List<MovieCropSource>()));
        Services.AddSingleton(cropService);

        var cut = Render<MovieCoverCropModal>(p => p
            .Add(m => m.Show, true)
            .Add(m => m.Code, "IPX-535"));

        Assert.NotEmpty(cut.FindAll(".upload-dropzone input[type='file']"));
        Assert.NotEmpty(cut.FindAll("#cover-image-url-input"));
    }

    [Fact]
    public void MovieCoverCropModal_ClickingUploadWithAnImageLoaded_ShowsTheUploadOptionsAgain()
    {
        var module = SetUpCropperModule();
        var cut = RenderWithLoadedImage(module);
        Assert.Empty(cut.FindAll(".upload-dropzone"));

        // Upload is the active source after the first click; a second click must still bring the options back.
        cut.Find("button[aria-label='Upload']").Click();
        Assert.NotEmpty(cut.FindAll(".upload-dropzone"));
        Assert.Empty(cut.FindAll(".cropper-viewport"));

        cut.Find("button[aria-label='Upload']").Click();
        Assert.NotEmpty(cut.FindAll(".upload-dropzone"));
    }

    [Fact]
    public void MovieCoverCropModal_InfoHint_SitsInTheHeaderBesideTheCloseButton_OnceAnImageIsLoaded()
    {
        var module = SetUpCropperModule();
        var cropService = Substitute.For<IMovieCoverCropService>();
        cropService.GetCropSourcesAsync("IPX-535", Arg.Any<CancellationToken>()).Returns(new MovieCropSources(
            "IPX-535", null, new List<MovieCropSource>()));
        Services.AddSingleton(cropService);

        var cut = Render<MovieCoverCropModal>(p => p
            .Add(m => m.Show, true)
            .Add(m => m.Code, "IPX-535"));
        Assert.Empty(cut.FindAll(".info-tip"));

        cut.FindComponent<Microsoft.AspNetCore.Components.Forms.InputFile>().UploadFiles(InputFileContent.CreateFromBinary(new byte[] { 1, 2, 3 }, "cover.jpg", null, "image/jpeg"));

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".modal-shell-header-actions .info-tip")));
        Assert.Contains("Scroll to zoom", cut.Find(".info-tip").GetAttribute("data-tip"));
    }

    [Fact]
    public void MovieCoverCropModal_TriggersOnClose_WhenCloseButtonClicked()
    {
        var cropService = Substitute.For<IMovieCoverCropService>();
        cropService.GetCropSourcesAsync("IPX-535", Arg.Any<CancellationToken>()).Returns(new MovieCropSources(
            "IPX-535",
            null,
            new List<MovieCropSource>()));
        Services.AddSingleton(cropService);

        var closed = false;
        var cut = Render<MovieCoverCropModal>(p => p
            .Add(m => m.Show, true)
            .Add(m => m.Code, "IPX-535")
            .Add(m => m.OnClose, () => closed = true));

        var closeBtn = cut.Find(".modal-shell-close-btn");
        closeBtn.Click();

        Assert.True(closed);
    }

    [Theory]
    [InlineData(true, "Saving writes poster.jpg to the movie folder")]
    [InlineData(false, "kept in Javbuddy's own storage")]
    public void MovieCoverCropModal_ExplainsWhereTheCropIsSaved(bool hasLocalFolder, string expectedHint)
    {
        var module = SetUpCropperModule();
        var cropService = Substitute.For<IMovieCoverCropService>();
        cropService.GetCropSourcesAsync("IPX-535", Arg.Any<CancellationToken>()).Returns(new MovieCropSources(
            "IPX-535",
            "backdrop",
            new List<MovieCropSource> { new("backdrop", "Backdrop / Jacket", "/image-cache/IPX-535/fanart/full") },
            hasLocalFolder));
        cropService.GetSourceBytesAsync("IPX-535", "backdrop", Arg.Any<CancellationToken>()).Returns(new byte[] { 1, 2, 3, 4 });
        Services.AddSingleton(cropService);

        var cut = Render<MovieCoverCropModal>(p => p
            .Add(m => m.Show, true)
            .Add(m => m.Code, "IPX-535"));

        cut.WaitForAssertion(() => Assert.Contains(expectedHint, cut.Find(".crop-save-btn").GetAttribute("title")));
    }

    [Fact]
    public void MovieCoverCropModal_DefaultSource_StreamsImageInsteadOfDataUrl()
    {
        var module = SetUpCropperModule();
        var cut = RenderWithLoadedImage(module);
        Assert.Null(cut.Find(".cropper-viewport img").GetAttribute("src"));
        Assert.DoesNotContain("data:", cut.Markup);
        var invocation = module.VerifyInvoke("setImageSource");
        Assert.Equal("image/jpeg", invocation.Arguments[2]);
    }

    [Theory]
    [InlineData(".rotate-right-btn", true)]
    [InlineData(".rotate-left-btn", false)]
    public void MovieCoverCropModal_Rotate_ReloadsTheCropperWithTheRotatedImage(string button, bool clockwise)
    {
        var module = SetUpCropperModule();
        var rotated = new byte[] { 9, 9, 9 };
        var cropService = Substitute.For<IMovieCoverCropService>();
        cropService.RotateImageAsync(Arg.Any<byte[]>(), clockwise, Arg.Any<CancellationToken>()).Returns(rotated);

        var cut = RenderWithLoadedImage(module, cropService);

        cut.Find(button).Click();

        cut.WaitForAssertion(() => module.VerifyInvoke("initCropper", 2));
        cropService.Received(1).RotateImageAsync(
            Arg.Is<byte[]>(b => b.SequenceEqual(new byte[] { 1, 2, 3, 4 })), clockwise, Arg.Any<CancellationToken>());
        var contentTypes = module.Invocations.Where(i => i.Identifier == "setImageSource").Select(i => i.Arguments[2]).ToList();
        Assert.Equal(["image/jpeg", "image/png"], contentTypes);
    }

    [Fact]
    public void MovieCoverCropModal_Rotate_Failure_ShowsErrorAndKeepsTheImage()
    {
        var module = SetUpCropperModule();
        var cropService = Substitute.For<IMovieCoverCropService>();
        cropService.RotateImageAsync(Arg.Any<byte[]>(), Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns((byte[]?)null);

        var cut = RenderWithLoadedImage(module, cropService);

        cut.Find(".rotate-right-btn").Click();

        cut.WaitForAssertion(() => Assert.Contains("Could not rotate the image.", cut.Markup));
        Assert.NotEmpty(cut.FindAll(".crop-save-btn"));
    }

    [Fact]
    public void MovieCoverCropModal_Rotate_KeepsTheChosenAspectRatio_AndChainsRotations()
    {
        var module = SetUpCropperModule();
        var firstRotation = new byte[] { 7, 7 };
        var secondRotation = new byte[] { 8, 8 };
        var cropService = Substitute.For<IMovieCoverCropService>();
        cropService.RotateImageAsync(Arg.Is<byte[]>(b => b.SequenceEqual(new byte[] { 1, 2, 3, 4 })), true, Arg.Any<CancellationToken>()).Returns(firstRotation);
        cropService.RotateImageAsync(Arg.Is<byte[]>(b => b.SequenceEqual(firstRotation)), false, Arg.Any<CancellationToken>()).Returns(secondRotation);

        var cut = RenderWithLoadedImage(module, cropService);

        // Free-form (no ratio) must survive a rotation instead of snapping back to the DVD ratio.
        cut.FindAll(".ratio-group .btn-tool").Last().Click();
        cut.Find(".rotate-right-btn").Click();
        cut.WaitForAssertion(() => module.VerifyInvoke("initCropper", 2));
        cut.Find(".rotate-left-btn").Click();
        cut.WaitForAssertion(() => module.VerifyInvoke("initCropper", 3));

        cropService.Received(1).RotateImageAsync(
            Arg.Is<byte[]>(b => b.SequenceEqual(firstRotation)), false, Arg.Any<CancellationToken>());
        var lastRatioCall = module.Invocations.Last(i => i.Identifier == "setAspectRatio");
        Assert.Null(lastRatioCall.Arguments[0]);
        Assert.Contains("active", cut.FindAll(".ratio-group .btn-tool").Last().ClassList);
    }

    [Fact]
    public void MovieCoverCropModal_Rotate_KeepsTheAngleReadFromTheBrowser_AndResetClearsIt()
    {
        var module = SetUpCropperModule();
        module.Setup<double>("getRotation").SetResult(-3.5);
        var cropService = Substitute.For<IMovieCoverCropService>();
        cropService.RotateImageAsync(Arg.Any<byte[]>(), true, Arg.Any<CancellationToken>()).Returns(new byte[] { 9, 9 });

        var cut = RenderWithLoadedImage(module, cropService);

        // The straighten slider is driven in the browser; the angle set there is read back when the image turns.
        // A 90° turn reloads the cropper but keeps that angle, applied again after init.
        cut.Find(".rotate-right-btn").Click();
        cut.WaitForAssertion(() => module.VerifyInvoke("initCropper", 2));
        cut.WaitForAssertion(() => Assert.Equal(1, module.Invocations.Count(i => i.Identifier == "setRotation")));
        Assert.Equal(-3.5, module.Invocations.Last(i => i.Identifier == "setRotation").Arguments[0]);
        Assert.Equal(2, module.Invocations.Count(i => i.Identifier == "bindControls"));

        cut.FindAll(".cropper-toolbar > .btn-tool").Single(b => b.TextContent == "Reset").Click();

        // After the 90° turn, Reset reloads the original image, so the fine angle is cleared without a further setRotation.
        cut.WaitForAssertion(() => module.VerifyInvoke("initCropper", 3));
        Assert.Equal(1, module.Invocations.Count(i => i.Identifier == "setRotation"));
    }

    [Fact]
    public void MovieCoverCropModal_BindsTheSlidersAndReadoutsToTheCropperInTheBrowser()
    {
        var module = SetUpCropperModule();
        var cut = RenderWithLoadedImage(module);

        // The sliders have no server-side input handler (a drag never reaches .NET): the script gets the
        // zoom and straighten inputs plus their readouts, and fills them in itself.
        cut.WaitForAssertion(() => module.VerifyInvoke("bindControls"));
        Assert.Equal(4, module.Invocations.Single(i => i.Identifier == "bindControls").Arguments.Count);
        Assert.DoesNotContain(module.Invocations, i => i.Identifier is "setZoom" or "setRotation");
    }

    [Fact]
    public void MovieCoverCropModal_Toolbar_ShowsStraightenBeforeZoom_WithShortRatioLabelsAndIconRotateButtons()
    {
        var module = SetUpCropperModule();
        var cut = RenderWithLoadedImage(module);

        var toolbar = cut.Find(".cropper-toolbar");
        Assert.True(toolbar.InnerHtml.IndexOf("straighten-controls", StringComparison.Ordinal) < toolbar.InnerHtml.IndexOf("zoom-controls", StringComparison.Ordinal));
        Assert.Equal(["DVD", "2:3", "Free"], cut.FindAll(".ratio-group .btn-tool").Select(b => b.TextContent.Trim()));
        Assert.Equal("Rotate left", cut.Find(".rotate-left-btn").GetAttribute("aria-label"));
        Assert.Equal("", cut.Find(".rotate-left-btn").TextContent.Trim());
        Assert.Empty(cut.FindAll(".preview-title, .preview-hint"));
    }

    [Fact]
    public void MovieCoverCropModal_Reset_UndoesNinetyDegreeTurns_AndKeepsTheRatio()
    {
        var module = SetUpCropperModule();
        var cropService = Substitute.For<IMovieCoverCropService>();
        cropService.RotateImageAsync(Arg.Any<byte[]>(), true, Arg.Any<CancellationToken>()).Returns(new byte[] { 9, 9 });

        var cut = RenderWithLoadedImage(module, cropService);
        cut.FindAll(".ratio-group .btn-tool").Last().Click();
        cut.Find(".rotate-right-btn").Click();
        cut.WaitForAssertion(() => module.VerifyInvoke("initCropper", 2));

        cut.FindAll(".cropper-toolbar > .btn-tool").Single(b => b.TextContent == "Reset").Click();

        cut.WaitForAssertion(() => module.VerifyInvoke("initCropper", 3));
        var contentTypes = module.Invocations.Where(i => i.Identifier == "setImageSource").Select(i => i.Arguments[2]).ToList();
        Assert.Equal(["image/jpeg", "image/png", "image/jpeg"], contentTypes);
        Assert.Null(module.Invocations.Last(i => i.Identifier == "setAspectRatio").Arguments[0]);
    }

    [Fact]
    public void MovieCoverCropModal_Reset_WithoutTurns_ResetsZoomStraightenAndCropBoxOnly()
    {
        var module = SetUpCropperModule();
        var cut = RenderWithLoadedImage(module);

        cut.FindAll(".cropper-toolbar > .btn-tool").Single(b => b.TextContent == "Reset").Click();

        // The script resets the angle, zoom and crop box, and moves the sliders and readouts with them.
        Assert.Equal(0.0, module.Invocations.Single(i => i.Identifier == "setRotation").Arguments[0]);
        Assert.Equal(1.0, module.Invocations.Single(i => i.Identifier == "setZoom").Arguments[0]);
        module.VerifyInvoke("resetCrop");
        Assert.Equal(1, module.Invocations.Count(i => i.Identifier == "initCropper"));
    }

    [Fact]
    public void MovieCoverCropModal_Rotate_ShowsASpinnerOnlyOverlayWhileRotating()
    {
        var module = SetUpCropperModule();
        var gate = new TaskCompletionSource<byte[]?>();
        var cropService = Substitute.For<IMovieCoverCropService>();
        cropService.RotateImageAsync(Arg.Any<byte[]>(), true, Arg.Any<CancellationToken>()).Returns(_ => gate.Task);

        var cut = RenderWithLoadedImage(module, cropService);
        Assert.Empty(cut.FindAll(".cropper-busy"));

        cut.Find(".rotate-right-btn").Click();

        cut.WaitForAssertion(() =>
        {
            var busy = cut.Find(".cropper-busy");
            Assert.NotNull(busy.QuerySelector(".spinner-border"));
            // No visible text, only a screen-reader label.
            Assert.Equal("Rotating image", busy.QuerySelector(".visually-hidden")!.TextContent);
            Assert.Equal("", busy.TextContent.Replace("Rotating image", "").Trim());
        });

        gate.SetResult(new byte[] { 9, 9 });
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".cropper-busy")));
    }

    [Fact]
    public void MovieCoverCropModal_ActiveSourceIsExposedWithAriaPressed_AndClickingUploadDestroysTheCropper()
    {
        var module = SetUpCropperModule();
        var cut = RenderWithLoadedImage(module);
        Assert.Equal("true", cut.Find(".source-thumb").GetAttribute("aria-pressed"));
        Assert.Equal("false", cut.Find("button[aria-label='Upload']").GetAttribute("aria-pressed"));

        cut.Find("button[aria-label='Upload']").Click();

        Assert.Equal("true", cut.Find("button[aria-label='Upload']").GetAttribute("aria-pressed"));
        Assert.Equal("false", cut.Find(".source-thumb").GetAttribute("aria-pressed"));
        module.VerifyInvoke("destroyCropper");
    }

    [Fact]
    public async Task MovieCoverCropModal_ImageDecodeFailure_ShowsAnErrorInsteadOfABlankCropper()
    {
        var module = SetUpCropperModule();
        var cut = RenderWithLoadedImage(module);

        await cut.InvokeAsync(() => cut.Instance.OnImageError());

        Assert.Contains("could not be displayed", cut.Find(".alert-danger").TextContent);
        Assert.Empty(cut.FindAll(".cropper-busy"));
    }

    [Fact]
    public void MovieCoverCropModal_WhileAnImageIsPreparing_SaveRotateResetAndSourcesAreLocked()
    {
        var module = SetUpCropperModule();
        var cropService = Substitute.For<IMovieCoverCropService>();
        cropService.GetCropSourcesAsync("IPX-535", Arg.Any<CancellationToken>()).Returns(new MovieCropSources(
            "IPX-535",
            "backdrop",
            new List<MovieCropSource>
            {
                new("backdrop", "Backdrop / Jacket", "/image-cache/IPX-535/fanart/full"),
                new("poster", "Current Poster", "/image-cache/IPX-535/poster/full"),
            }));
        cropService.GetSourceBytesAsync("IPX-535", Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new byte[] { 1, 2, 3, 4 });
        Services.AddSingleton(cropService);
        var cut = Render<MovieCoverCropModal>(p => p
            .Add(m => m.Show, true)
            .Add(m => m.Code, "IPX-535"));
        cut.WaitForAssertion(() => module.VerifyInvoke("initCropper"));
        Assert.False(cut.Find(".crop-save-btn").HasAttribute("disabled"));

        // Hold the next image's setup open so the modal stays in its "preparing" state.
        var pending = module.SetupVoid("setImageSource", _ => true);
        cut.FindAll(".source-thumb").Last().Click();

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".cropper-busy")));
        Assert.True(cut.Find(".crop-save-btn").HasAttribute("disabled"));
        Assert.True(cut.Find(".rotate-right-btn").HasAttribute("disabled"));
        Assert.True(cut.Find(".straighten-slider").HasAttribute("disabled"));
        Assert.All(cut.FindAll(".source-thumb"), t => Assert.True(t.HasAttribute("disabled")));
        Assert.Equal("Preparing image", cut.Find(".cropper-busy .visually-hidden").TextContent);

        pending.SetVoidResult();

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".cropper-busy")));
        Assert.False(cut.Find(".crop-save-btn").HasAttribute("disabled"));
    }

    /// <summary>The modal's script, answering every call with a default unless the test sets one up.</summary>
    private BunitJSModuleInterop SetUpCropperModule()
    {
        var module = JSInterop.SetupModule("./Components/Shared/MovieCoverCropModal.razor.js");
        module.Mode = JSRuntimeMode.Loose;
        return module;
    }

    /// <summary>The modal with its one source, the backdrop, loaded into the cropper. A test that needs more of the crop
    /// service stubs it before passing it in.</summary>
    private IRenderedComponent<MovieCoverCropModal> RenderWithLoadedImage(BunitJSModuleInterop module, IMovieCoverCropService? cropService = null)
    {
        cropService ??= Substitute.For<IMovieCoverCropService>();
        cropService.GetCropSourcesAsync("IPX-535", Arg.Any<CancellationToken>()).Returns(new MovieCropSources(
            "IPX-535",
            "backdrop",
            new List<MovieCropSource> { new("backdrop", "Backdrop / Jacket", "/image-cache/IPX-535/fanart/full") }));
        cropService.GetSourceBytesAsync("IPX-535", "backdrop", Arg.Any<CancellationToken>()).Returns(new byte[] { 1, 2, 3, 4 });
        Services.AddSingleton(cropService);
        var cut = Render<MovieCoverCropModal>(p => p
            .Add(m => m.Show, true)
            .Add(m => m.Code, "IPX-535"));
        cut.WaitForAssertion(() => module.VerifyInvoke("initCropper"));
        return cut;
    }

    [Fact]
    public void MovieCoverCropModal_Save_PassesTheStraightenAngle_AndANewSourceResetsIt()
    {
        var module = SetUpCropperModule();
        module.Setup<CropRectDto>("getCropRect").SetResult(new CropRectDto(0.1, 0.2, 0.3, 0.4));
        // The angle the user set on the slider, which lives in the browser.
        module.Setup<double>("getRotation").SetResult(-12.3);
        var cropService = Substitute.For<IMovieCoverCropService>();
        cropService.RotateImageAsync(Arg.Any<byte[]>(), true, Arg.Any<CancellationToken>()).Returns(new byte[] { 9, 9 });
        cropService.GetCropSourcesAsync("IPX-535", Arg.Any<CancellationToken>()).Returns(new MovieCropSources(
            "IPX-535",
            "backdrop",
            new List<MovieCropSource>
            {
                new("backdrop", "Backdrop / Jacket", "/image-cache/IPX-535/fanart/full"),
                new("poster", "Current Poster", "/image-cache/IPX-535/poster/full"),
            }));
        cropService.GetSourceBytesAsync("IPX-535", Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new byte[] { 1, 2, 3, 4 });
        cropService.SaveCroppedCoverAsync(Arg.Any<string>(), Arg.Any<byte[]>(), Arg.Any<NormalizedCropRect>(), Arg.Any<double>(), Arg.Any<CancellationToken>())
            .Returns(new MovieCoverCropSaveResult(true, Message: "Saved."));
        Services.AddSingleton(cropService);

        var cut = Render<MovieCoverCropModal>(p => p
            .Add(m => m.Show, true)
            .Add(m => m.Code, "IPX-535"));
        cut.WaitForAssertion(() => module.VerifyInvoke("initCropper"));

        // The toolbar and Save stay disabled until the cropper is fully set up (after its last JS call), and a
        // click on a disabled button does nothing: each step waits for that before clicking.
        void WaitUntilIdle() => cut.WaitForAssertion(() => Assert.False(cut.Find(".crop-save-btn").HasAttribute("disabled")));

        // A 90° turn carries the angle read from the browser onto the reloaded cropper...
        WaitUntilIdle();
        cut.Find(".rotate-right-btn").Click();
        cut.WaitForAssertion(() => Assert.Equal(1, module.Invocations.Count(i => i.Identifier == "setRotation")));
        Assert.Equal(-12.3, module.Invocations.Last(i => i.Identifier == "setRotation").Arguments[0]);

        // ...but switching source reloads the image and clears the fine angle (no setRotation for the new cropper).
        WaitUntilIdle();
        cut.FindAll(".source-thumb").First(b => b.GetAttribute("title") == "Current Poster").Click();
        cut.WaitForAssertion(() => module.VerifyInvoke("initCropper", 3));
        cut.WaitForAssertion(() => Assert.Equal(3, module.Invocations.Count(i => i.Identifier == "bindControls")));
        WaitUntilIdle();
        Assert.Equal(1, module.Invocations.Count(i => i.Identifier == "setRotation"));

        // Save asks the browser for the angle.
        cut.Find(".crop-save-btn").Click();

        cut.WaitForAssertion(() => cropService.Received(1).SaveCroppedCoverAsync(
            "IPX-535",
            Arg.Any<byte[]>(),
            new NormalizedCropRect(0.1, 0.2, 0.3, 0.4),
            -12.3,
            Arg.Any<CancellationToken>()));
    }

    [Fact]
    public void MovieCoverCropModal_Save_BeforeTheImageIsLaidOut_SavesNothing()
    {
        var module = SetUpCropperModule();
        // The cropper session returns null until the image has loaded and has a crop box.
        module.Setup<CropRectDto>("getCropRect").SetResult(null!);
        var cut = RenderWithLoadedImage(module);
        var cropService = Services.GetRequiredService<IMovieCoverCropService>();

        cut.Find(".crop-save-btn").Click();

        cut.WaitForAssertion(() => Assert.Contains("still loading", cut.Markup));
        cropService.DidNotReceiveWithAnyArgs().SaveCroppedCoverAsync(default!, default!, default!, default, default);
    }

    // Closing only hides the dialog: its script can still be starting when the image is gone (#598).
    [Theory]
    [InlineData("MovieCoverCropModal.razor.js")]
    [InlineData("setImageSource")]
    [InlineData("initCropper")]
    [InlineData("bindControls")]
    public async Task ClosingWhileTheCropperStarts_StopsThere(string held)
    {
        var js = new HeldJsRuntime(held);
        Services.AddSingleton<IJSRuntime>(js);
        var cropService = Substitute.For<IMovieCoverCropService>();
        cropService.GetCropSourcesAsync("IPX-535", Arg.Any<CancellationToken>())
            .Returns(new MovieCropSources("IPX-535", "backdrop", [new MovieCropSource("backdrop", "Backdrop", "/full")]));
        cropService.GetSourceBytesAsync("IPX-535", "backdrop", Arg.Any<CancellationToken>()).Returns(new byte[] { 0xFF, 0xD8, 0xFF, 0x00 });
        Services.AddSingleton(cropService);
        var cut = Render<MovieCoverCropModal>(p => p.Add(x => x.Show, true).Add(x => x.Code, "IPX-535").Add(x => x.Title, "Sample Title"));
        cut.WaitForAssertion(() => Assert.Contains(js.Calls, c => c.EndsWith(held, StringComparison.Ordinal)));

        cut.Render(p => p.Add(x => x.Show, false));
        await cut.InvokeAsync(js.Answer);

        Assert.False(Renderer.UnhandledException.IsCompleted);
        Assert.DoesNotContain("setAspectRatio", js.Calls);
    }

    // Cancel works while the image is still being fetched. The answer then has no dialog to go to (#659).
    [Theory]
    [InlineData("sources", false)]
    [InlineData("sources", true)]
    [InlineData("bytes", false)]
    [InlineData("bytes", true)]
    [InlineData("url", false)]
    [InlineData("url", true)]
    public async Task ClosingWhileTheImageIsFetched_DropsTheLateAnswer(string held, bool fails)
    {
        var module = SetUpCropperModule();
        var answer = new TaskCompletionSource();
        var cropService = ServiceHolding(held, answer.Task);
        var cut = RenderHosted();
        if (held == "url") StartUrlImport(cut);

        cut.FindAll(".modal-shell-footer button").Single(b => b.TextContent.Trim() == "Cancel").Click();
        Assert.Empty(cut.FindAll(".modal-shell-backdrop"));
        await cut.InvokeAsync(() => Answer(answer, fails));

        Assert.False(Renderer.UnhandledException.IsCompleted);
        Assert.DoesNotContain(module.Invocations, i => i.Identifier == "setImageSource");

        // Nothing of it is left for the next opening, which here has no image of its own.
        cropService.GetCropSourcesAsync("IPX-535", Arg.Any<CancellationToken>()).Returns(new MovieCropSources("IPX-535", null, []));
        cut.Render(p => p.Add(x => x.Show, true));
        Assert.NotEmpty(cut.FindAll(".upload-dropzone"));
        Assert.Empty(cut.FindAll(".alert-danger"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReopeningWhileTheFirstImageIsFetched_ShowsOnlyTheSecondOnesImage(bool firstFails)
    {
        var module = SetUpCropperModule();
        var first = new TaskCompletionSource();
        var second = new TaskCompletionSource();
        var cropService = ServiceHolding("bytes", first.Task);
        cropService.GetCropSourcesAsync("IPX-536", Arg.Any<CancellationToken>())
            .Returns(new MovieCropSources("IPX-536", "backdrop", [new MovieCropSource("backdrop", "Backdrop", "/full")]));
        cropService.GetSourceBytesAsync("IPX-536", "backdrop", Arg.Any<CancellationToken>()).Returns(_ => After<byte[]?>(second.Task, [5, 6]));
        var cut = RenderHosted();
        cut.Render(p => p.Add(x => x.Show, false));
        cut.Render(p => p.Add(x => x.Show, true).Add(x => x.Code, "IPX-536"));

        await cut.InvokeAsync(() => Answer(first, firstFails));

        // The second opening is still waiting for its own image.
        Assert.Contains("Loading image...", cut.Markup);
        Assert.Empty(cut.FindAll(".alert-danger"));
        Assert.DoesNotContain(module.Invocations, i => i.Identifier == "setImageSource");

        await cut.InvokeAsync(second.SetResult);
        cut.WaitForAssertion(() => module.VerifyInvoke("initCropper"));
        Assert.Empty(cut.FindAll(".alert-danger"));
    }

    [Fact]
    public async Task PickingASourceWhileAUrlIsImported_KeepsTheSource()
    {
        var module = SetUpCropperModule();
        var answer = new TaskCompletionSource();
        ServiceHolding("url", answer.Task);
        var cut = RenderHosted();
        StartUrlImport(cut);

        cut.Find(".source-thumb").Click();
        cut.WaitForAssertion(() => module.VerifyInvoke("initCropper"));
        await cut.InvokeAsync(answer.SetResult);

        module.VerifyInvoke("setImageSource", 1);
        Assert.Equal("image/jpeg", module.Invocations.Single(i => i.Identifier == "setImageSource").Arguments[2]);
    }

    // The dialog can't be cancelled during a turn, but its page hides it when another movie is opened with Back.
    [Fact]
    public async Task HidingTheDialogDuringATurn_LeavesNoImageForTheNextMovie()
    {
        var module = SetUpCropperModule();
        var turned = new TaskCompletionSource<byte[]?>();
        var cropService = Substitute.For<IMovieCoverCropService>();
        cropService.RotateImageAsync(Arg.Any<byte[]>(), true, Arg.Any<CancellationToken>()).Returns(_ => turned.Task);
        cropService.GetCropSourcesAsync("IPX-536", Arg.Any<CancellationToken>()).Returns(new MovieCropSources("IPX-536", null, []));
        var cut = RenderWithLoadedImage(module, cropService);
        cut.WaitForAssertion(() => Assert.False(cut.Find(".rotate-right-btn").HasAttribute("disabled")));
        var turn = cut.Find(".rotate-right-btn").ClickAsync();

        cut.Render(p => p.Add(x => x.Show, false));
        turned.SetResult([9, 9]);
        await turn;
        cut.Render(p => p.Add(x => x.Show, true).Add(x => x.Code, "IPX-536"));

        Assert.NotEmpty(cut.FindAll(".upload-dropzone"));
        Assert.Empty(cut.FindAll(".crop-save-btn"));
    }

    /// <summary>A crop service that gives one of its answers only after <paramref name="gate"/>: the source list, the
    /// default source's bytes, or a PNG imported from a URL.</summary>
    private IMovieCoverCropService ServiceHolding(string held, Task gate)
    {
        var sources = new MovieCropSources("IPX-535", held == "url" ? null : "backdrop", [new MovieCropSource("backdrop", "Backdrop", "/full")]);
        var cropService = Substitute.For<IMovieCoverCropService>();
        cropService.GetCropSourcesAsync("IPX-535", Arg.Any<CancellationToken>())
            .Returns(_ => After(held == "sources" ? gate : Task.CompletedTask, sources));
        cropService.GetSourceBytesAsync("IPX-535", "backdrop", Arg.Any<CancellationToken>())
            .Returns(_ => After<byte[]?>(held == "bytes" ? gate : Task.CompletedTask, [1, 2, 3, 4]));
        cropService.DownloadImageFromUrlAsync("https://example.com/cover.png", Arg.Any<CancellationToken>())
            .Returns(_ => After(gate, new MovieCoverCropDownloadResult(true, [7, 8, 9], "image/png", null)));
        Services.AddSingleton(cropService);
        return cropService;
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
    private IRenderedComponent<MovieCoverCropModal> RenderHosted()
    {
        IRenderedComponent<MovieCoverCropModal>? cut = null;
        cut = Render<MovieCoverCropModal>(p => p
            .Add(x => x.Show, true)
            .Add(x => x.Code, "IPX-535")
            .Add(x => x.OnClose, () => cut!.Render(q => q.Add(x => x.Show, false))));
        return cut;
    }

    private static void StartUrlImport(IRenderedComponent<MovieCoverCropModal> cut)
    {
        cut.Find("input[type='url']").Input("https://example.com/cover.png");
        cut.Find("button.fetch-btn").Click();
    }

    [Theory]
    [InlineData("sources", "Error discovering image sources: Too late.")]
    [InlineData("bytes", "Error loading source image: Too late.")]
    [InlineData("url", "Error downloading image: Too late.")]
    public async Task AFetchThatFails_ShowsWhy_AndLogsTheException(string held, string expected)
    {
        var logger = new ListLogger<MovieCoverCropModal>();
        var pickerLogger = new ListLogger<ImageSourcePicker>();
        Services.AddSingleton<ILogger<MovieCoverCropModal>>(logger);
        Services.AddSingleton<ILogger<ImageSourcePicker>>(pickerLogger);
        SetUpCropperModule();
        var answer = new TaskCompletionSource();
        ServiceHolding(held, answer.Task);
        var cut = RenderHosted();
        if (held == "url") StartUrlImport(cut);

        await cut.InvokeAsync(() => Answer(answer, fails: true));

        cut.WaitForAssertion(() => Assert.Equal(expected, cut.Find(".alert-danger").TextContent));
        var entry = Assert.Single(held == "url" ? pickerLogger.Entries : logger.Entries);
        Assert.Equal(LogLevel.Error, entry.Level);
        Assert.IsType<IOException>(entry.Exception);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ASaveThatFails_IsLogged_ButNotOneCutOffByLeavingThePage(bool left)
    {
        var logger = new ListLogger<MovieCoverCropModal>();
        Services.AddSingleton<ILogger<MovieCoverCropModal>>(logger);
        var module = SetUpCropperModule();
        module.Setup<CropRectDto>("getCropRect").SetResult(new CropRectDto(0, 0, 10, 10));
        var cut = RenderWithLoadedImage(module);
        Services.GetRequiredService<IMovieCoverCropService>().SaveCroppedCoverAsync(default!, default!, default!, default, default)
            .ThrowsAsyncForAnyArgs(left ? new JSDisconnectedException("gone") : new IOException("disk full"));

        cut.Find(".crop-save-btn").Click();

        cut.WaitForAssertion(() => Assert.False(cut.Find(".crop-save-btn").HasAttribute("disabled")));
        if (left)
        {
            Assert.Empty(logger.Entries);
            Assert.Empty(cut.FindAll(".alert-danger"));
        }
        else
        {
            Assert.IsType<IOException>(Assert.Single(logger.Entries).Exception);
            Assert.Equal("Failed to save cover: disk full", cut.Find(".alert-danger").TextContent);
        }
    }

    // Save must never write a crop of the source shown before the one picked (#725).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PickingASourceThatFailsToLoad_LeavesNothingToSave_AndCanBeRetried(bool throws)
    {
        var module = SetUpCropperModule();
        module.Setup<CropRectDto>("getCropRect").SetResult(new CropRectDto(0, 0, 1, 1));
        var cropService = Substitute.For<IMovieCoverCropService>();
        cropService.GetCropSourcesAsync("IPX-535", Arg.Any<CancellationToken>()).Returns(new MovieCropSources(
            "IPX-535",
            "backdrop",
            new List<MovieCropSource>
            {
                new("backdrop", "Backdrop / Jacket", "/image-cache/IPX-535/fanart/full"),
                new("poster", "Current Poster", "/image-cache/IPX-535/poster/full"),
            }));
        byte[] posterBytes = [5, 6, 7, 8];
        cropService.GetSourceBytesAsync("IPX-535", "backdrop", Arg.Any<CancellationToken>()).Returns(new byte[] { 1, 2, 3, 4 });
        var attempts = 0;
        cropService.GetSourceBytesAsync("IPX-535", "poster", Arg.Any<CancellationToken>()).Returns(_ =>
            ++attempts > 1 ? Task.FromResult<byte[]?>(posterBytes)
            : throws ? Task.FromException<byte[]?>(new IOException("Unreadable."))
            : Task.FromResult<byte[]?>(null));
        cropService.SaveCroppedCoverAsync(default!, default!, default!, default, default).ReturnsForAnyArgs(new MovieCoverCropSaveResult(true, Message: "Saved."));
        Services.AddSingleton(cropService);
        var cut = Render<MovieCoverCropModal>(p => p.Add(m => m.Show, true).Add(m => m.Code, "IPX-535"));
        void WaitUntilSaveable() => cut.WaitForAssertion(() => Assert.False(cut.Find(".crop-save-btn").HasAttribute("disabled")));
        WaitUntilSaveable();

        cut.Find(".source-thumb[title='Current Poster']").Click();

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".alert-danger")));
        Assert.Equal("true", cut.Find(".source-thumb[title='Current Poster']").GetAttribute("aria-pressed"));
        Assert.Empty(cut.FindAll(".crop-save-btn:not([disabled])"));
        Assert.Empty(cut.FindAll(".cropper-viewport"));

        cut.Find(".source-thumb[title='Current Poster']").Click();
        WaitUntilSaveable();
        Assert.Empty(cut.FindAll(".alert-danger"));
        cut.Find(".crop-save-btn").Click();

        cut.WaitForAssertion(() => cropService.Received(1).SaveCroppedCoverAsync(
            "IPX-535", posterBytes, Arg.Any<NormalizedCropRect>(), Arg.Any<double>(), Arg.Any<CancellationToken>()));
        cropService.ReceivedWithAnyArgs(1).SaveCroppedCoverAsync(default!, default!, default!, default, default);
    }

    // The browser takes a moment to say what is cropped, and until it has the disabled buttons, another click gets through (#725).
    [Theory]
    [InlineData(".source-thumb[title='Current Poster']")]
    [InlineData(".source-add")]
    [InlineData(".rotate-right-btn")]
    public async Task AClickRightAfterSave_DoesNotChangeWhatIsSaved(string selector)
    {
        var module = SetUpCropperModule();
        var cropRect = module.Setup<CropRectDto>("getCropRect");
        var cropService = TwoSources();
        var cut = Render<MovieCoverCropModal>(p => p.Add(m => m.Show, true).Add(m => m.Code, "IPX-535"));
        cut.WaitForAssertion(() => Assert.False(cut.Find(".crop-save-btn").HasAttribute("disabled")));

        cut.Find(".crop-save-btn").Click();
        cut.Find(selector).Click();
        await cut.InvokeAsync(() => cropRect.SetResult(new CropRectDto(0, 0, 1, 1)));

        cut.WaitForAssertion(() => cropService.Received(1).SaveCroppedCoverAsync(
            "IPX-535", Arg.Is<byte[]>(b => b.SequenceEqual(new byte[] { 1, 2, 3, 4 })), Arg.Any<NormalizedCropRect>(), Arg.Any<double>(), Arg.Any<CancellationToken>()));
        await cropService.ReceivedWithAnyArgs(1).SaveCroppedCoverAsync(default!, default!, default!, default, default);
    }

    [Fact]
    public async Task ASaveOvertakenByOpeningAnotherMovie_SavesNothing_AndLeavesTheDialogOpen()
    {
        var module = SetUpCropperModule();
        var cropRect = module.Setup<CropRectDto>("getCropRect");
        var cropService = TwoSources();
        var closed = 0;
        var cut = Render<MovieCoverCropModal>(p => p.Add(m => m.Show, true).Add(m => m.Code, "IPX-535").Add(m => m.OnClose, () => closed++));
        cut.WaitForAssertion(() => Assert.False(cut.Find(".crop-save-btn").HasAttribute("disabled")));

        cut.Find(".crop-save-btn").Click();
        cut.Render(p => p.Add(m => m.Show, false));
        cut.Render(p => p.Add(m => m.Show, true).Add(m => m.Code, "IPX-536"));
        await cut.InvokeAsync(() => cropRect.SetResult(new CropRectDto(0, 0, 1, 1)));

        cut.WaitForAssertion(() => Assert.False(cut.Find(".crop-save-btn").HasAttribute("disabled")));
        await cropService.DidNotReceiveWithAnyArgs().SaveCroppedCoverAsync(default!, default!, default!, default, default);
        Assert.Equal(0, closed);
    }

    private IMovieCoverCropService TwoSources()
    {
        var cropService = Substitute.For<IMovieCoverCropService>();
        cropService.GetCropSourcesAsync(default!, default).ReturnsForAnyArgs(call => new MovieCropSources(
            call.Arg<string>(),
            "backdrop",
            [new("backdrop", "Backdrop / Jacket", "/fanart/full"), new("poster", "Current Poster", "/poster/full")]));
        cropService.GetSourceBytesAsync(Arg.Any<string>(), "backdrop", Arg.Any<CancellationToken>()).Returns(new byte[] { 1, 2, 3, 4 });
        cropService.GetSourceBytesAsync(Arg.Any<string>(), "poster", Arg.Any<CancellationToken>()).Returns(new byte[] { 5, 6, 7, 8 });
        cropService.RotateImageAsync(default!, default, default).ReturnsForAnyArgs(new byte[] { 9, 9 });
        cropService.SaveCroppedCoverAsync(default!, default!, default!, default, default).ReturnsForAnyArgs(new MovieCoverCropSaveResult(true, Message: "Saved."));
        Services.AddSingleton(cropService);
        return cropService;
    }
}

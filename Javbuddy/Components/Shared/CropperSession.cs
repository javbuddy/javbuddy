using Javbuddy.Services.Images;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace Javbuddy.Components.Shared;

// Every call is guarded, where the analyzer can't see it: by IgnoringGoneAsync, or by the dialog's own try block.
#pragma warning disable BL0016

/// <summary>The cropper script's normalized (0-1) crop rectangle.</summary>
public sealed record CropRectDto(double x, double y, double width, double height);

/// <summary>A crop dialog's cropper in the browser: the dialog's script module (one built on
/// <c>CropperViewport.razor.js</c>'s <c>createCropperSession</c>), its import, the calls into it and its release.
/// The calls that start a cropper, and the ones that read the crop box, let every failure through to the dialog's own
/// <c>try</c> block. The ones on a running cropper do nothing before the import and ignore a circuit that is gone
/// (<see cref="JSDisconnectedException"/>) and an <see cref="InvalidOperationException"/>, which includes a module
/// already released; nothing else, a <see cref="JSException"/> least of all.</summary>
/// <param name="path">The module's address, as <c>import</c> takes it.</param>
public sealed class CropperSession(string path) : IAsyncDisposable
{
    private IJSObjectReference? module;
    private IDisposable? hostRef;

    /// <summary>Whether the module has been imported, so there may be a cropper to read.</summary>
    public bool IsLoaded => module is not null;

    /// <summary>Imports the module, once. To start a cropper, call this, <see cref="SetImageAsync"/>,
    /// <see cref="InitAsync"/>, <see cref="BindControlsAsync"/> when there are sliders, then
    /// <see cref="StartAspectRatioAsync"/>, reading the element references for each call only when making it: a render
    /// meanwhile may have changed them.</summary>
    public async Task ImportAsync(IJSRuntime js) => module ??= await js.InvokeAsync<IJSObjectReference>("import", path);

    /// <summary>Streams the image to the browser as a blob URL, rather than rendering a base64 <c>data:</c> URL that keeps
    /// a multi-MB string in the render tree and SignalR frame, and names the dialog whose <c>[JSInvokable]
    /// OnImageError</c> the script calls when it can't be decoded.</summary>
    public async Task SetImageAsync<THost>(THost host, ElementReference image, byte[] bytes, string contentType) where THost : class
    {
        using var streamRef = new DotNetStreamReference(new MemoryStream(bytes, writable: false));
        await module!.InvokeVoidAsync("setImageSource", image, streamRef, contentType);
        hostRef ??= DotNetObjectReference.Create(host);
        await module!.InvokeVoidAsync("setHost", hostRef);
    }

    /// <summary>Starts a cropper on the viewport, in place of the one before, drawing into the dialog's preview canvases.</summary>
    public async Task InitAsync(CropperViewport viewport, params ElementReference[] previewCanvases) =>
        await module!.InvokeVoidAsync("initCropper", [viewport.Container, viewport.Image, .. previewCanvases]);

    /// <summary>Hands the toolbar's sliders and readouts to the script, which drives them in the browser.</summary>
    public async Task BindControlsAsync(ElementReference zoomInput, ElementReference zoomReadout,
        ElementReference? straightenInput = null, ElementReference? straightenReadout = null) =>
        await module!.InvokeVoidAsync("bindControls", zoomInput, zoomReadout, straightenInput, straightenReadout);

    /// <summary>Straightens the image of a cropper being started by this angle.</summary>
    public async Task StartRotationAsync(double degrees) => await module!.InvokeVoidAsync("setRotation", degrees);

    /// <summary>The aspect ratio of a cropper being started; null for a free crop box.</summary>
    public async Task StartAspectRatioAsync(double? ratio) => await module!.InvokeVoidAsync("setAspectRatio", ratio);

    /// <summary>The crop box, or null while the image is still loading.</summary>
    public async Task<NormalizedCropRect?> GetCropRectAsync() =>
        await module!.InvokeAsync<CropRectDto?>("getCropRect") is { } rect
            ? new NormalizedCropRect(rect.x, rect.y, rect.width, rect.height)
            : null;

    /// <summary>Changes the running cropper's aspect ratio; null for a free crop box.</summary>
    public Task SetAspectRatioAsync(double? ratio) => IgnoringGoneAsync(loaded => loaded.InvokeVoidAsync("setAspectRatio", ratio));

    /// <summary>Puts the zoom and the crop box back.</summary>
    /// <param name="straighten">Also the straighten angle, for a script that has one.</param>
    public Task ResetAsync(bool straighten = false) => IgnoringGoneAsync(async loaded =>
    {
        if (straighten) await loaded.InvokeVoidAsync("setRotation", 0.0);
        await loaded.InvokeVoidAsync("setZoom", 1.0);
        await loaded.InvokeVoidAsync("resetCrop");
    });

    /// <summary>The straighten angle set in the browser, or null when it can't be read.</summary>
    public async Task<double?> GetRotationAsync()
    {
        double? degrees = null;
        await IgnoringGoneAsync(async loaded => degrees = await loaded.InvokeAsync<double>("getRotation"));
        return degrees;
    }

    /// <summary>Removes the cropper and its image; the module stays for the next one.</summary>
    public Task DestroyAsync() => IgnoringGoneAsync(loaded => loaded.InvokeVoidAsync("destroyCropper"));

    /// <summary>Removes the cropper and releases the module, if it was imported.</summary>
    public async ValueTask DisposeAsync()
    {
        hostRef?.Dispose();
        await IgnoringGoneAsync(async loaded =>
        {
            await loaded.InvokeVoidAsync("destroyCropper");
            await loaded.DisposeAsync();
        });
    }

    private async Task IgnoringGoneAsync(Func<IJSObjectReference, ValueTask> call)
    {
        if (module is null) return;
        try
        {
            await call(module);
        }
        catch (JSDisconnectedException) { }
        catch (InvalidOperationException) { }
    }
}

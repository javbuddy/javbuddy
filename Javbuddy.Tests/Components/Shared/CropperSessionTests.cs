using Javbuddy.Components.Shared;
using Javbuddy.Services.Images;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Microsoft.JSInterop.Infrastructure;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Javbuddy.Tests.Components.Shared;

// The calls on the substitutes below only arrange and check; none reaches a browser.
#pragma warning disable BL0016

public class CropperSessionTests
{
    private const string Path = "./Components/Shared/Example.razor.js";
    private static readonly ElementReference Element = new("element");

    private readonly IJSRuntime js = Substitute.For<IJSRuntime>();
    private readonly IJSObjectReference module = Substitute.For<IJSObjectReference>();
    private readonly CropperSession cropper = new(Path);

    public CropperSessionTests() =>
        js.InvokeAsync<IJSObjectReference>("import", Arg.Any<object?[]?>()).Returns(new ValueTask<IJSObjectReference>(module));

    /// <summary>The script functions called so far, in order.</summary>
    private string[] Calls => [.. module.ReceivedCalls().Where(c => c.GetMethodInfo().Name == "InvokeAsync").Select(c => (string)c.GetArguments()[0]!)];

    private object?[] ArgumentsOf(string function) =>
        (object?[])module.ReceivedCalls().Last(c => c.GetArguments() is [string name, ..] && name == function).GetArguments()[1]!;

    private void CallsThrow(Exception exception)
    {
        module.InvokeAsync<IJSVoidResult>(Arg.Any<string>(), Arg.Any<object?[]?>()).ThrowsAsync(exception);
        module.InvokeAsync<double>(Arg.Any<string>(), Arg.Any<object?[]?>()).ThrowsAsync(exception);
        module.InvokeAsync<CropRectDto?>(Arg.Any<string>(), Arg.Any<object?[]?>()).ThrowsAsync(exception);
    }

    /// <summary>The calls a dialog makes to start a cropper.</summary>
    private Func<Task>[] StartingCalls =>
    [
        () => cropper.SetImageAsync(this, Element, [1], "image/png"),
        () => cropper.InitAsync(new CropperViewport(), Element),
        () => cropper.BindControlsAsync(Element, Element),
        () => cropper.StartRotationAsync(5),
        () => cropper.StartAspectRatioAsync(1),
    ];

    /// <summary>The calls on a running cropper.</summary>
    private Func<Task>[] RunningCalls =>
    [
        () => cropper.SetAspectRatioAsync(1),
        () => cropper.ResetAsync(straighten: true),
        () => cropper.GetRotationAsync(),
        () => cropper.DestroyAsync(),
    ];

    [Fact]
    public async Task Starting_ImportsOnce_AndCallsTheScriptInOrder_AlsoForTheNextImage()
    {
        for (var i = 0; i < 2; i++)
        {
            await cropper.ImportAsync(js);
            foreach (var call in StartingCalls) await call();
        }

        await js.Received(1).InvokeAsync<IJSObjectReference>("import", Arg.Is<object?[]?>(a => a!.SequenceEqual(new object?[] { Path })));
        string[] once = ["setImageSource", "setHost", "initCropper", "bindControls", "setRotation", "setAspectRatio"];
        Assert.Equal([.. once, .. once], Calls);
        Assert.Equal([Element, Element, null, null], ArgumentsOf("bindControls"));
        Assert.Equal(3, ArgumentsOf("initCropper").Length);
        Assert.Same(this, Assert.IsType<DotNetObjectReference<CropperSessionTests>>(ArgumentsOf("setHost")[0]).Value);
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(null)]
    public async Task AspectRatio_IsPassedAsItIs_NullForAFreeBox(double? ratio)
    {
        await cropper.ImportAsync(js);

        await cropper.StartAspectRatioAsync(ratio);
        Assert.Equal([ratio], ArgumentsOf("setAspectRatio"));
        module.ClearReceivedCalls();
        await cropper.SetAspectRatioAsync(ratio);
        Assert.Equal([ratio], ArgumentsOf("setAspectRatio"));
    }

    [Theory]
    [InlineData(false, "setZoom,resetCrop")]
    [InlineData(true, "setRotation,setZoom,resetCrop")]
    public async Task Reset_PutsTheAngleBackOnlyWhenAsked(bool straighten, string expected)
    {
        await cropper.ImportAsync(js);

        await cropper.ResetAsync(straighten);

        Assert.Equal(expected, string.Join(',', Calls));
    }

    [Fact]
    public async Task CropRectAndRotation_AreReadFromTheScript()
    {
        await cropper.ImportAsync(js);
        Assert.Null(await cropper.GetCropRectAsync());

        module.InvokeAsync<CropRectDto?>("getCropRect", Arg.Any<object?[]?>()).Returns(new CropRectDto(0.1, 0.2, 0.3, 0.4));
        module.InvokeAsync<double>("getRotation", Arg.Any<object?[]?>()).Returns(4.5);

        Assert.Equal(new NormalizedCropRect(0.1, 0.2, 0.3, 0.4), await cropper.GetCropRectAsync());
        Assert.Equal(4.5, await cropper.GetRotationAsync());
    }

    [Fact]
    public async Task BeforeTheImport_TheRunningCallsDoNothing()
    {
        Assert.False(cropper.IsLoaded);
        Assert.Null(await cropper.GetRotationAsync());
        foreach (var call in RunningCalls) await call();
        await cropper.DisposeAsync();

        Assert.Empty(js.ReceivedCalls());
        Assert.Empty(module.ReceivedCalls());
    }

    [Fact]
    public async Task Dispose_RemovesTheCropper_ThenReleasesTheModuleAndTheHost()
    {
        await cropper.ImportAsync(js);
        await cropper.SetImageAsync(this, Element, [1], "image/png");
        var host = (DotNetObjectReference<CropperSessionTests>)ArgumentsOf("setHost")[0]!;
        module.ClearReceivedCalls();

        await cropper.DisposeAsync();

        Received.InOrder(() =>
        {
            module.InvokeAsync<IJSVoidResult>("destroyCropper", Arg.Any<object?[]?>());
            module.DisposeAsync();
        });
        Assert.Throws<ObjectDisposedException>(() => host.Value);
    }

    /// <summary>A gone circuit, and what a released module throws when called (a dialog left while it still works).</summary>
    public static TheoryData<Exception> GoneFailures =>
        [new JSDisconnectedException("gone"), new ObjectDisposedException("module"), new InvalidOperationException()];

    [Theory]
    [MemberData(nameof(GoneFailures))]
    public async Task AGoneCircuitOrModule_IsIgnoredWhileRunning_ButNotWhenStartingOrReadingTheBox(Exception failure)
    {
        await cropper.ImportAsync(js);
        CallsThrow(failure);

        foreach (var call in RunningCalls) await call();
        Assert.Null(await cropper.GetRotationAsync());

        foreach (var call in StartingCalls) Assert.Same(failure, await Record.ExceptionAsync(call));
        Assert.Same(failure, await Record.ExceptionAsync(cropper.GetCropRectAsync));
        await cropper.DisposeAsync();
    }

    // A dialog left while its cropper starts: its next call ends the start like a gone circuit, which it ignores (#598).
    [Fact]
    public async Task AfterDisposal_StartingEndsAsWithAGoneCircuit()
    {
        await cropper.ImportAsync(js);
        await cropper.DisposeAsync();
        module.ClearReceivedCalls();

        foreach (var call in StartingCalls) await Assert.ThrowsAsync<JSDisconnectedException>(call);
        foreach (var call in RunningCalls) await call();

        Assert.Empty(module.ReceivedCalls());
    }

    public static TheoryData<Exception> OtherFailures => [new JSException("script error"), new TaskCanceledException()];

    [Theory]
    [MemberData(nameof(OtherFailures))]
    public async Task AnyOtherFailure_ReachesTheDialog(Exception failure)
    {
        await cropper.ImportAsync(js);
        CallsThrow(failure);

        foreach (var call in (Func<Task>[])[.. StartingCalls, .. RunningCalls, cropper.GetCropRectAsync, () => cropper.DisposeAsync().AsTask()])
        {
            Assert.Same(failure, await Record.ExceptionAsync(call));
        }
    }
}

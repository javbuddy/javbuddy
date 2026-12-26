using Javbuddy.Components.Shared;
using Microsoft.JSInterop;
using Microsoft.JSInterop.Infrastructure;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Javbuddy.Tests.Components.Shared;

// The calls on the substitutes below only arrange and check; none reaches a browser.
#pragma warning disable BL0016

public class JsModuleTests
{
    private const string Path = "./Components/Shared/Example.razor.js";

    private readonly IJSRuntime js = Substitute.For<IJSRuntime>();
    private readonly IJSObjectReference reference = Substitute.For<IJSObjectReference>();
    private readonly JsModule module = new(Path);

    public JsModuleTests() => ImportReturns(new ValueTask<IJSObjectReference>(reference));

    private void ImportReturns(ValueTask<IJSObjectReference> result) =>
        js.InvokeAsync<IJSObjectReference>("import", Arg.Any<object?[]?>()).Returns(result);

    private void CallThrows(Exception exception) =>
        reference.InvokeAsync<IJSVoidResult>(Arg.Any<string>(), Arg.Any<object?[]?>()).ThrowsAsync(exception);

    [Fact]
    public async Task InvokeVoid_ImportsOnce_AndPassesTheArguments()
    {
        await module.InvokeVoidAsync(js, "init", () => ["a", 1]);
        await module.InvokeVoidAsync(js, "update");

        await js.Received(1).InvokeAsync<IJSObjectReference>("import", Arg.Is<object?[]?>(a => a!.SequenceEqual(new object?[] { Path })));
        await reference.Received(1).InvokeAsync<IJSVoidResult>("init", Arg.Is<object?[]?>(a => a!.SequenceEqual(new object?[] { "a", 1 })));
        await reference.Received(1).InvokeAsync<IJSVoidResult>("update", Arg.Is<object?[]?>(a => a!.Length == 0));
    }

    [Fact]
    public async Task InvokeVoid_ReadsTheArgumentsAfterTheImport()
    {
        var import = new TaskCompletionSource<IJSObjectReference>();
        ImportReturns(new ValueTask<IJSObjectReference>(import.Task));
        var value = "before";

        var call = module.InvokeVoidAsync(js, "init", () => [value]);
        Assert.False(module.IsLoaded);
        value = "after";
        import.SetResult(reference);
        await call;

        Assert.True(module.IsLoaded);
        await reference.Received(1).InvokeAsync<IJSVoidResult>("init", Arg.Is<object?[]?>(a => (string?)a![0] == "after"));
    }

    [Fact]
    public async Task ADisconnectedCircuit_IsIgnoredByTheCalls_ButNotByImport()
    {
        ImportReturns(ValueTask.FromException<IJSObjectReference>(new JSDisconnectedException("gone")));

        await module.InvokeVoidAsync(js, "init");
        await Assert.ThrowsAsync<JSDisconnectedException>(() => module.ImportAsync(js));
        Assert.False(module.IsLoaded);

        ImportReturns(new ValueTask<IJSObjectReference>(reference));
        CallThrows(new JSDisconnectedException("gone"));

        await module.InvokeVoidAsync(js, "init");
        await module.InvokeVoidIfLoadedAsync("update");
        Assert.True(module.IsLoaded);
    }

    public static TheoryData<Exception> OtherFailures =>
        [new JSException("script error"), new TaskCanceledException(), new ObjectDisposedException("module"), new InvalidOperationException()];

    [Theory]
    [MemberData(nameof(OtherFailures))]
    public async Task AnyOtherFailure_ReachesTheCaller(Exception failure)
    {
        await module.ImportAsync(js);
        CallThrows(failure);

        Assert.Same(failure, await Record.ExceptionAsync(() => module.InvokeVoidAsync(js, "init")));
        Assert.Same(failure, await Record.ExceptionAsync(() => module.InvokeVoidIfLoadedAsync("update")));
        Assert.Same(failure, await Record.ExceptionAsync(() => module.DisposeAsync("dispose").AsTask()));
        await reference.DidNotReceive().DisposeAsync();
    }

    [Fact]
    public async Task BeforeTheImport_IfLoadedAndDispose_DoNothing()
    {
        await module.InvokeVoidIfLoadedAsync("update");
        await module.DisposeAsync();
        await module.DisposeAsync("dispose", "key");

        Assert.Empty(js.ReceivedCalls());
        Assert.Empty(reference.ReceivedCalls());
    }

    [Fact]
    public async Task Dispose_CallsTheTeardown_ThenReleasesTheModule()
    {
        await module.ImportAsync(js);

        await module.DisposeAsync("dispose", "key");

        Received.InOrder(() =>
        {
            reference.InvokeAsync<IJSVoidResult>("dispose", Arg.Is<object?[]?>(a => (string?)a![0] == "key"));
            reference.DisposeAsync();
        });
    }

    [Fact]
    public async Task Dispose_AfterTheCircuitIsGone_DoesNotThrow()
    {
        await module.ImportAsync(js);
        CallThrows(new JSDisconnectedException("gone"));
        reference.DisposeAsync().Returns(ValueTask.FromException(new JSDisconnectedException("gone")));

        await module.DisposeAsync("dispose", "key");
        await module.DisposeAsync();
    }
}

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
        // Released even though its teardown failed.
        await reference.Received(1).DisposeAsync();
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

    // The user can leave during any call, which disposes the owner before its next one (#598).
    [Fact]
    public async Task AfterDisposal_NoCallReachesTheModule()
    {
        var imported = await module.ImportAsync(js);
        await module.DisposeAsync("dispose");
        reference.ClearReceivedCalls();
        js.ClearReceivedCalls();

        await module.InvokeVoidAsync(js, "init");
        await module.InvokeVoidIfLoadedAsync("update");
        await module.BindAsync(js, "bind");
        await Assert.ThrowsAsync<JSDisconnectedException>(() => imported.InvokeVoidAsync("init").AsTask());
        await Assert.ThrowsAsync<JSDisconnectedException>(() => module.ImportAsync(js));

        Assert.Empty(reference.ReceivedCalls());
        Assert.Empty(js.ReceivedCalls());
    }

    [Fact]
    public async Task ACallWhileTheTeardownRuns_DoesNotReachTheModule()
    {
        await module.ImportAsync(js);
        var teardown = new TaskCompletionSource<IJSVoidResult>();
        reference.InvokeAsync<IJSVoidResult>("dispose", Arg.Any<object?[]?>()).Returns(new ValueTask<IJSVoidResult>(teardown.Task));

        var disposing = module.DisposeAsync("dispose").AsTask();
        await module.InvokeVoidAsync(js, "init");
        teardown.SetResult(null!);
        await disposing;

        await reference.DidNotReceive().InvokeAsync<IJSVoidResult>("init", Arg.Any<object?[]?>());
        await reference.Received(1).DisposeAsync();
    }

    [Fact]
    public async Task AnImportThatArrivesAfterDisposal_IsReleased()
    {
        var import = new TaskCompletionSource<IJSObjectReference>();
        ImportReturns(new ValueTask<IJSObjectReference>(import.Task));
        var call = module.InvokeVoidAsync(js, "init");

        await module.DisposeAsync("dispose");
        import.SetResult(reference);
        await call;

        await reference.Received(1).DisposeAsync();
        await reference.DidNotReceive().InvokeAsync<IJSVoidResult>(Arg.Any<string>(), Arg.Any<object?[]?>());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ABinding_IsRemovedOnDisposal_AlsoWhenItArrivesLater(bool late)
    {
        var binding = Substitute.For<IJSObjectReference>();
        var answer = new TaskCompletionSource<IJSObjectReference>();
        reference.InvokeAsync<IJSObjectReference>("bind", Arg.Is<object?[]?>(a => (string?)a![0] == "card"))
            .Returns(new ValueTask<IJSObjectReference>(answer.Task));
        var call = module.BindAsync(js, "bind", () => ["card"]);

        if (!late) answer.SetResult(binding);
        await binding.DidNotReceive().DisposeAsync();
        await module.DisposeAsync();
        if (late) answer.SetResult(binding);
        await call;

        Received.InOrder(() =>
        {
            binding.InvokeAsync<IJSVoidResult>("unbind", Arg.Any<object?[]?>());
            binding.DisposeAsync();
        });
        await reference.Received(1).DisposeAsync();
    }

    [Fact]
    public async Task ImportsAtTheSameTime_ShareOne_AndAFailedOneIsTriedAgain()
    {
        var import = new TaskCompletionSource<IJSObjectReference>();
        ImportReturns(new ValueTask<IJSObjectReference>(import.Task));
        var first = module.ImportAsync(js);
        var second = module.ImportAsync(js);
        import.SetException(new JSException("Failed to fetch dynamically imported module"));
        await Assert.ThrowsAsync<JSException>(() => first);
        await Assert.ThrowsAsync<JSException>(() => second);
        await js.Received(1).InvokeAsync<IJSObjectReference>("import", Arg.Any<object?[]?>());

        ImportReturns(new ValueTask<IJSObjectReference>(reference));
        await module.ImportAsync(js);
        Assert.True(module.IsLoaded);
    }
}

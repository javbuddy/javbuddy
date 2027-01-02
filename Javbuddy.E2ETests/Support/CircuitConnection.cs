using System.Text;
using Microsoft.Playwright;

namespace Javbuddy.E2ETests.Support;

/// <summary>Sits between a page and the server's SignalR socket, to lose the connection at a chosen moment, to slow
/// it down or to hold back what the server sends. Attach it before the page is opened.</summary>
public sealed class CircuitConnection
{
    private readonly List<(IWebSocketRoute Page, IWebSocketRoute Server)> sockets = [];
    private volatile int opened;
    private volatile bool down;
    private volatile bool dropReplies;
    private volatile Call? awaited;
    private volatile Call? lastReply;
    private volatile Call? firstHeld;
    private volatile TaskCompletionSource? hold;

    private sealed record Call(byte[] Method, TaskCompletionSource Sent);

    /// <summary>How many connections the page has opened.</summary>
    public int Opened => opened;

    /// <summary>Added to everything the server sends, without changing its order.</summary>
    public TimeSpan ReplyDelay { get; set; }

    public async Task AttachAsync(IPage page)
    {
        // Without a socket SignalR falls back to plain requests, so those are refused too.
        await page.RouteAsync(IsCircuit, route => down ? route.AbortAsync() : route.ContinueAsync());
        await page.RouteWebSocketAsync(IsCircuit, OnSocket);
    }

    private static bool IsCircuit(string url) => url.Contains("/_blazor", StringComparison.Ordinal);

    private void OnSocket(IWebSocketRoute socket)
    {
        if (down)
        {
            _ = socket.CloseAsync();
            return;
        }
        Interlocked.Increment(ref opened);
        var server = socket.ConnectToServer();
        lock (sockets) sockets.Add((socket, server));
        socket.OnMessage(frame =>
        {
            Forward(server, frame);
            if (awaited is { } call && frame.Binary is { } bytes && bytes.AsSpan().IndexOf(call.Method) >= 0) call.Sent.TrySetResult();
        });
        // One after the other, so a delay can't reorder them.
        var last = Task.CompletedTask;
        server.OnMessage(frame =>
        {
            if (lastReply is { } call && frame.Binary is { } bytes && bytes.AsSpan().IndexOf(call.Method) >= 0)
            {
                dropReplies = true;
                call.Sent.TrySetResult();
            }
            if (dropReplies) return;
            if (firstHeld is { } first && frame.Binary is { } sent && sent.AsSpan().IndexOf(first.Method) >= 0)
            {
                firstHeld = null;
                hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
                first.Sent.TrySetResult();
            }
            var held = hold?.Task ?? Task.CompletedTask;
            var delay = ReplyDelay;
            last = last.ContinueWith(async _ =>
            {
                await held;
                if (delay > TimeSpan.Zero) await Task.Delay(delay);
                Forward(socket, frame);
            }, TaskScheduler.Default).Unwrap();
        });
    }

    /// <summary>Loses everything the server sends from now on. The task completes once the page has called the
    /// [JSInvokable] <paramref name="method"/>, which therefore never gets its answer.</summary>
    public Task DropRepliesUntilSent(string method)
    {
        var call = new Call(Encoding.UTF8.GetBytes(method), new(TaskCreationOptions.RunContinuationsAsynchronously));
        awaited = call;
        dropReplies = true;
        return call.Sent.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    /// <summary>Loses everything the server sends from the first message containing <paramref name="text"/> on. The task
    /// completes once there was one.</summary>
    public Task DropRepliesFrom(string text)
    {
        var call = new Call(Encoding.UTF8.GetBytes(text), new(TaskCreationOptions.RunContinuationsAsynchronously));
        lastReply = call;
        return call.Sent.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    /// <summary>Holds back everything the server sends from its first call of the JS <paramref name="function"/> on, until
    /// <see cref="ReleaseReplies"/>. The task completes once the server has made that call.</summary>
    public Task HoldRepliesFromCall(string function)
    {
        // MessagePack puts a text's length in front of it, so "bind" doesn't match "bindEscape": in one byte up to 31, after
        // a byte of its own up to 255.
        byte[] length = function.Length <= 31 ? [(byte)(0xa0 | function.Length)] : [0xd9, checked((byte)function.Length)];
        var call = new Call([.. length, .. Encoding.UTF8.GetBytes(function)], new(TaskCreationOptions.RunContinuationsAsynchronously));
        firstHeld = call;
        return call.Sent.Task.WaitAsync(TimeSpan.FromSeconds(20));
    }

    /// <summary>Delivers what <see cref="HoldRepliesFromCall"/> held back, in its order.</summary>
    public void ReleaseReplies()
    {
        var held = hold;
        hold = null;
        held?.TrySetResult();
    }

    /// <summary>Closes the connection, and refuses new ones until <see cref="Restore"/>.</summary>
    public async Task CloseAsync()
    {
        down = true;
        (IWebSocketRoute Page, IWebSocketRoute Server)[] open;
        lock (sockets)
        {
            open = [.. sockets];
            sockets.Clear();
        }
        // Both sides, so the server notices the loss as well.
        foreach (var (socket, server) in open)
        {
            await server.CloseAsync();
            await socket.CloseAsync();
        }
    }

    public void Restore()
    {
        awaited = null;
        lastReply = null;
        dropReplies = false;
        down = false;
    }

    private static void Forward(IWebSocketRoute target, IWebSocketFrame frame)
    {
        if (frame.Text is { } text) target.Send(text);
        else target.Send(frame.Binary!);
    }
}

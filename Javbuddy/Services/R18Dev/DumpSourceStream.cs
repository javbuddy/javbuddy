namespace Javbuddy.Services.R18Dev;

/// <summary>The raw bytes of an r18.dev dump, as read from the network or a file: lets the importer look at the first
/// bytes before deciding how to decode them, gives up on a download that stops delivering data, and owns the HTTP
/// response the bytes come from.</summary>
/// <param name="inner">The download body or the file.</param>
/// <param name="idleTimeout">How long one async read may wait for data; null to wait as long as it takes. Only the
/// wait for bytes counts, not the time between reads, so a slow import can't trip it.</param>
/// <param name="owner">Disposed with the stream.</param>
internal sealed class DumpSourceStream(Stream inner, TimeSpan? idleTimeout = null, IDisposable? owner = null) : Stream
{
    private ReadOnlyMemory<byte> peeked;

    /// <summary>Whether the stream starts with the gzip magic bytes. Consumes nothing; call it before the first read.</summary>
    public async Task<bool> IsGzipAsync(CancellationToken ct)
    {
        var head = new byte[2];
        var count = await this.ReadAtLeastAsync(head, head.Length, throwOnEndOfStream: false, ct);
        peeked = head.AsMemory(0, count);
        return count == 2 && head[0] == 0x1F && head[1] == 0x8B;
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (!peeked.IsEmpty) return TakePeeked(buffer.Span);
        if (idleTimeout is not { } timeout) return await inner.ReadAsync(buffer, cancellationToken);

        using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        idle.CancelAfter(timeout);
        try
        {
            return await inner.ReadAsync(buffer, idle.Token);
        }
        catch (Exception ex) when (idle.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"the download stalled: no data received for {timeout.TotalSeconds:N0} seconds", ex);
        }
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override int Read(byte[] buffer, int offset, int count) =>
        peeked.IsEmpty ? inner.Read(buffer, offset, count) : TakePeeked(buffer.AsSpan(offset, count));

    private int TakePeeked(Span<byte> buffer)
    {
        var count = Math.Min(buffer.Length, peeked.Length);
        peeked.Span[..count].CopyTo(buffer);
        peeked = peeked[count..];
        return count;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            inner.Dispose();
            owner?.Dispose();
        }
        base.Dispose(disposing);
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

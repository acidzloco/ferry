namespace Ferry.Core.Ai;

/// <summary>A read-only view of a stream that reports its end (the client closed the pipe) once.</summary>
internal sealed class EndWatchStream(Stream inner, Action ended) : Stream
{
    private int _ended;

    private int Seen(int n)
    {
        if (n == 0 && Interlocked.Exchange(ref _ended, 1) == 0) ended();
        return n;
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
    {
        try { return Seen(await inner.ReadAsync(buffer, ct)); }
        catch (IOException) { Seen(0); throw; } // a broken pipe is an end too
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) => ReadAsync(buffer.AsMemory(offset, count), ct).AsTask();
    public override int Read(byte[] buffer, int offset, int count) => Seen(inner.Read(buffer, offset, count));
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing) inner.Dispose();
        base.Dispose(disposing);
    }
}

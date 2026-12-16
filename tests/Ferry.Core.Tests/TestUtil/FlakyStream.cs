namespace Ferry.Core.Tests.TestUtil;

/// <summary>Read stream that throws IOException once <paramref name="failAfter"/> bytes were read (simulated drop).</summary>
public sealed class FlakyStream(Stream inner, long failAfter) : Stream
{
    private long _read;
    public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
    public override long Length => inner.Length; public override long Position { get => _read; set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
    {
        if (_read >= failAfter) throw new IOException("Connection reset (simulated)");
        var n = await inner.ReadAsync(buffer[..(int)Math.Min(buffer.Length, failAfter - _read)], ct);
        _read += n;
        return n;
    }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    protected override void Dispose(bool disposing) { if (disposing) inner.Dispose(); base.Dispose(disposing); }
}

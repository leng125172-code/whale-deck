namespace WhaleDeck.Agent.Sites;

internal sealed class SiteTlsDuplexStream(Stream reader, Stream writer) : Stream
{
    private long received;
    private long sent;
    public override bool CanRead => true;
    public override bool CanWrite => true;
    public override bool CanSeek => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override int Read(byte[] buffer, int offset, int count)
    {
        var result = reader.Read(buffer, offset, count); CountRead(result); return result;
    }
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var result = await reader.ReadAsync(buffer, cancellationToken); CountRead(result); return result;
    }
    public override void Write(byte[] buffer, int offset, int count)
    { CountWrite(count); writer.Write(buffer, offset, count); }
    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    { CountWrite(buffer.Length); return writer.WriteAsync(buffer, cancellationToken); }
    public override void Flush() => writer.Flush();
    public override Task FlushAsync(CancellationToken cancellationToken) => writer.FlushAsync(cancellationToken);
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    private void CountRead(int count)
    { if (Interlocked.Add(ref received, count) > 2 * 1024 * 1024) throw new IOException("SITE_RUNTIME_TLS_TRANSPORT_BUDGET"); }
    private void CountWrite(int count)
    { if (Interlocked.Add(ref sent, count) > 65536) throw new IOException("SITE_RUNTIME_TLS_TRANSPORT_BUDGET"); }
}

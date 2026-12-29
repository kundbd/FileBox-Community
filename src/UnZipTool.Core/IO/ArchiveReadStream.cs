using System.IO;

namespace UnZipTool.Core.IO;

/// <summary>Keep cancellation and measured byte progress active inside blocking writer APIs.</summary>
internal sealed class ArchiveReadStream(Stream input, CancellationToken token, Action<long> bytesRead) : Stream
{
    private long _read;
    public override bool CanRead => input.CanRead;
    public override bool CanSeek => input.CanSeek;
    public override bool CanWrite => false;
    public override long Length => input.Length;
    public override long Position { get => input.Position; set => input.Position = value; }
    public override int Read(byte[] buffer, int offset, int count)
    {
        token.ThrowIfCancellationRequested();
        var received = input.Read(buffer, offset, count);
        token.ThrowIfCancellationRequested();
        _read += received;
        bytesRead(_read);
        return received;
    }
    public override int Read(Span<byte> buffer)
    {
        token.ThrowIfCancellationRequested();
        var received = input.Read(buffer);
        token.ThrowIfCancellationRequested();
        _read += received;
        bytesRead(_read);
        return received;
    }
    public override long Seek(long offset, SeekOrigin origin) => input.Seek(offset, origin);
    public override void Flush() => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    protected override void Dispose(bool disposing)
    {
        if (disposing) input.Dispose();
        base.Dispose(disposing);
    }
}

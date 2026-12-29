using System.IO;

namespace UnZipTool.Core.IO;

/// <summary>Replay a bounded detection prefix without seeking the compressed source.</summary>
internal sealed class PrefixReadStream(byte[] prefix, int count, Stream input) : Stream
{
    private int _position;
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override int Read(byte[] buffer, int offset, int requested) => Read(buffer.AsSpan(offset, requested));
    public override int Read(Span<byte> buffer)
    {
        if (_position < count)
        {
            var received = Math.Min(buffer.Length, count - _position);
            prefix.AsSpan(_position, received).CopyTo(buffer);
            _position += received;
            return received;
        }
        return input.Read(buffer);
    }
    public override void Flush() => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

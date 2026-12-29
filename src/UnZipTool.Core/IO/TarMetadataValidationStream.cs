using System.IO;

namespace UnZipTool.Core.IO;

/// <summary>Read-only framing check. Does not interpret paths or own the underlying stream.</summary>
internal sealed class TarMetadataValidationStream(Stream input) : Stream
{
    private readonly byte[] _header = new byte[512];
    private int _headerBytes, _padding;
    private long _position, _bodyBytes, _nextHeader, _dataStart, _dataEnd;
    private int _dataPadding;
    private bool _dataIsMetadata;
    private bool _metadata, _ended;
    private long _recordLength, _recordBytes, _recordLimit;
    private bool _value;
    private long _keyBytes;

    public override bool CanRead => true;
    public override bool CanSeek => input.CanSeek;
    public override bool CanWrite => false;
    public override long Length => input.Length;
    public override long Position { get => _position; set => Seek(value, SeekOrigin.Begin); }
    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
    public override int Read(Span<byte> buffer)
    {
        int count = input.Read(buffer);
        if (count == 0)
        {
            if (_headerBytes != 0 || _metadata && _bodyBytes != 0)
                throw Invalid();
            return 0;
        }
        Observe(buffer[..count]);
        return count;
    }

    private void Observe(ReadOnlySpan<byte> bytes)
    {
        while (!bytes.IsEmpty)
        {
            if (_ended) { _position += bytes.Length; return; }
            if (_bodyBytes > 0)
            {
                int count = (int)Math.Min(_bodyBytes, bytes.Length);
                if (_metadata)
                {
                    foreach (byte current in bytes[..count])
                    {
                        RecordByte(current);
                        _bodyBytes--;
                    }
                    if (_bodyBytes == 0 && _recordBytes != 0) throw Invalid();
                }
                else _bodyBytes -= count;
                _position += count;
                bytes = bytes[count..];
                continue;
            }
            if (_padding > 0)
            {
                int count = Math.Min(_padding, bytes.Length);
                _padding -= count; _position += count; bytes = bytes[count..];
                continue;
            }
            int received = Math.Min(512 - _headerBytes, bytes.Length);
            bytes[..received].CopyTo(_header.AsSpan(_headerBytes));
            _headerBytes += received; _position += received; bytes = bytes[received..];
            if (_headerBytes != 512) continue;
            _headerBytes = 0;
            if (_header.AsSpan().IndexOfAnyExcept((byte)0) < 0) { _ended = true; continue; }
            _bodyBytes = ReadSize(_header.AsSpan(124, 12));
            _padding = (int)((512 - _bodyBytes % 512) % 512);
            try { _nextHeader = checked(_position + _bodyBytes + _padding); }
            catch (OverflowException error) { throw Invalid(error); }
            _metadata = _header[156] is (byte)'x' or (byte)'g';
            // The framework materializes extended attributes; bound that allocation
            // before it reads the metadata body. Ordinary payloads are never capped here.
            if (_metadata && _bodyBytes > 8 * 1024 * 1024) throw Invalid();
            _dataStart = _position; _dataEnd = _nextHeader - _padding;
            _dataPadding = _padding; _dataIsMetadata = _metadata;
            _recordBytes = _recordLength = _keyBytes = 0; _value = false;
        }
    }

    private void RecordByte(byte current)
    {
        if (_recordBytes == 0) _recordLimit = _bodyBytes;
        _recordBytes++;
        if (!_value && _keyBytes == 0)
        {
            if (current is >= (byte)'0' and <= (byte)'9')
            {
                if (_recordBytes > 19 || _recordLength > (long.MaxValue - (current - '0')) / 10) throw Invalid();
                _recordLength = _recordLength * 10 + current - '0';
                return;
            }
            if (current != ' ' || _recordBytes == 1 || _recordLength < _recordBytes + 3 || _recordLength > _recordLimit) throw Invalid();
            _keyBytes = 1; // Prefix consumed; next bytes belong to the nonempty keyword.
            return;
        }
        if (_recordBytes == _recordLength)
        {
            if (current != '\n' || !_value) throw Invalid();
            _recordBytes = _recordLength = _keyBytes = 0; _value = false;
            return;
        }
        if (_recordBytes > _recordLength || current == 0 || !_value && current <= ' ') throw Invalid();
        if (!_value)
        {
            if (current == '=') { if (_keyBytes == 1) throw Invalid(); _value = true; }
            else _keyBytes++;
        }
    }

    private static long ReadSize(ReadOnlySpan<byte> field)
    {
        long result = 0;
        if ((field[0] & 0x80) != 0)
        {
            if ((field[0] & 0x40) != 0) throw Invalid(); // Negative base-256 size.
            result = field[0] & 0x7f;
            foreach (byte digit in field[1..])
            {
                if (result > (long.MaxValue - digit) / 256) throw Invalid();
                result = result * 256 + digit;
            }
            return result;
        }
        bool finished = false, seenDigit = false;
        foreach (byte digit in field)
        {
            if (digit is 0 or (byte)' ') { if (seenDigit) finished = true; continue; }
            if (finished || digit is < (byte)'0' or > (byte)'7' || result > (long.MaxValue - (digit - '0')) / 8) throw Invalid();
            result = result * 8 + digit - '0';
            seenDigit = true;
        }
        return result;
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        long target = origin switch { SeekOrigin.Begin => offset, SeekOrigin.Current => checked(_position + offset), _ => throw new NotSupportedException() };
        if (target == _position) return input.Seek(target, SeekOrigin.Begin);
        // TarReader's borrowed seekable substream may rewind within the current
        // ordinary payload. Metadata cannot be skipped or rewound unvalidated.
        if (CanSeek && !_dataIsMetadata && _headerBytes == 0 && target >= _dataStart && target <= _dataEnd)
        {
            _position = input.Seek(target, SeekOrigin.Begin);
            _bodyBytes = _dataEnd - target; _padding = _dataPadding; _metadata = false; _ended = false;
            return _position;
        }
        if (!CanSeek || _metadata && _bodyBytes != 0 || _headerBytes != 0 || target != _nextHeader) throw new IOException("TAR 游标超出条目边界。");
        _position = input.Seek(target, SeekOrigin.Begin);
        _bodyBytes = 0; _padding = 0; _metadata = false;
        return _position;
    }
    private static InvalidDataException Invalid(Exception? inner = null) => new("TAR/PAX 元数据长度或结构无效。", inner);
    public override void Flush() => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

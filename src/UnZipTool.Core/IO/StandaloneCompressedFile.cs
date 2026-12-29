using System.Buffers;
using System.Buffers.Binary;
using ICSharpCode.SharpZipLib.GZip;
using SharpCompress.Archives.Tar;
using SharpCompress.Common;
using SharpCompress.Providers;
using UnZipTool.Core.Exceptions;
using UnZipTool.Core.Formats;
using UnZipTool.Core.Models;

using System.IO;

namespace UnZipTool.Core.IO;

/// <summary>Single-file BZ2, XZ and gzip streams without a stored original filename.</summary>
internal static class StandaloneCompressedFile
{
    /// <summary>复合后缀（Path.GetExtension 只取最后一段，需整名判断）。</summary>
    private static readonly string[] CompressedTarSuffixes =
    [
        ".tar.gz", ".tgz", ".taz",
        ".tar.bz2", ".tbz", ".tbz2", ".tb2", ".tz2",
        ".tar.xz", ".txz"
    ];

    internal static bool IsCompressedTarName(string path)
    {
        // 必须先剥掉分卷号：pack.tar.gz.001 的扩展名是 .001，
        // 直接判断会落空，于是分卷 tar.gz 会走错分支（当成单条目 gzip 处理）而打不开
        var name = MultiVolumeStream.GetLogicalName(path).ToLowerInvariant();
        return CompressedTarSuffixes.Any(suffix => name.EndsWith(suffix, StringComparison.Ordinal));
    }

    // RFC 1952 section 2.3. Named gzip files keep the existing archive decoder,
    // which preserves stored names, timestamps and legacy character encodings.
    private static bool HasGzipName(string path)
    {
        using var input = ArchiveInput.OpenRead(path);
        Span<byte> header = stackalloc byte[10];
        input.ReadExactly(header);
        var flags = header[3];
        if ((flags & 0x08) == 0) return false; // FNAME absent
        if ((flags & 0x04) != 0) // FEXTRA precedes the optional name.
        {
            input.ReadExactly(header[..2]);
            input.Seek(BinaryPrimitives.ReadUInt16LittleEndian(header), SeekOrigin.Current);
        }
        int first = input.ReadByte();
        if (first < 0) throw new EndOfStreamException("GZip 文件头被截断。");
        return first != 0;
    }

    public static bool TryGetInfo(string path, bool measureLength, out ArchiveEntryInfo entry)
    {
        entry = null!;
        var token = ArchiveReadLimits.Token;
        token.ThrowIfCancellationRequested();
        var format = ArchiveFormatDetector.Detect(path);
        if (format is not (ArchiveFormat.GZip or ArchiveFormat.BZip2 or ArchiveFormat.Xz)) return false;
        try
        {
            if (format == ArchiveFormat.GZip)
            {
                if (IsCompressedTarName(path) || HasGzipName(path)) return false;
            }
            else
            {
                using var probe = OpenDecoder(path);
                if (TarArchive.IsTarFile(probe)) return false;
            }

            long size = 0;
            if (measureLength)
            {
                using var decoder = OpenDecoder(path);
                var buffer = ArrayPool<byte>.Shared.Rent(256 * 1024);
                try
                {
                    while (true)
                    {
                        token.ThrowIfCancellationRequested();
                        int count = decoder.Read(buffer, 0, buffer.Length);
                        if (count == 0) break;
                        ArchiveExpansionBudget.Current?.Consume(count);
                        size = checked(size + count);
                    }
                }
                finally { ArrayPool<byte>.Shared.Return(buffer); }
            }
            var logical = MultiVolumeStream.GetLogicalName(path);
            using var input = ArchiveInput.OpenRead(path);
            var name = Path.GetFileNameWithoutExtension(logical);
            if (string.IsNullOrWhiteSpace(name) || name is "." or "..") name = "payload";
            if (name.Equals(logical, StringComparison.OrdinalIgnoreCase)) name += ".out";
            entry = new ArchiveEntryInfo(name, size, input.Length, null);
            return true;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or SharpCompressException)
        { throw new CorruptedArchiveException(path, ex); }
    }

    public static void Write(string path, string destination, CancellationToken token, bool overwriteExisting,
        OutputApproval? approval = null)
    {
        var previous = approval?.Find(destination);
        try
        {
            ArchiveEntryWriter.WriteCheckedStream(() => OpenDecoder(path), destination, token,
                overwriteExisting && (approval is null || previous.HasValue), approved: previous);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or SharpCompressException)
        { throw new CorruptedArchiveException(path, ex); }
    }

    internal static Stream OpenDecoder(string path)
    {
        var input = ArchiveInput.OpenRead(path);
        try
        {
            var format = ArchiveFormatDetector.Detect(path);
            // Validate each gzip member's CRC and size, including concatenated members.
            Stream decoder = format == ArchiveFormat.GZip
                ? new GZipInputStream(input) { IsStreamOwner = false }
                : CompressionProviderRegistry.Default.CreateDecompressStream(
                    format == ArchiveFormat.BZip2 ? CompressionType.BZip2 : CompressionType.Xz, input);
            return new OwnedDecoder(input, decoder);
        }
        catch { input.Dispose(); throw; }
    }

    // XZ's provider deliberately leaves its source open; this operation owns both.
    private sealed class OwnedDecoder(Stream input, Stream decoder) : Stream
    {
        private bool _disposed;
        public override bool CanRead => !_disposed && decoder.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count)
        {
            try { return decoder.Read(buffer, offset, count); }
            catch (ICSharpCode.SharpZipLib.SharpZipBaseException error)
            {
                throw new InvalidDataException("GZip 内容不完整或校验失败。", error);
            }
        }
        public override int Read(Span<byte> buffer) => decoder is GZipInputStream ? base.Read(buffer) : decoder.Read(buffer);
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing && !_disposed)
            {
                _disposed = true;
                try { decoder.Dispose(); }
                finally { input.Dispose(); }
            }
            base.Dispose(disposing);
        }
    }
}

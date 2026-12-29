using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Threading;
using ICSharpCode.SharpZipLib.Checksum;
using UnZipTool.Core.Services;
using Xunit;

namespace UnZipTool.Tests;

/// <summary>
/// ArchiveEntryWriter.WriteStream 文件流缓冲策略真实反射调用回归测试。
/// 针对解压输入流短读（每次仅读取 1-97 字节）的缓冲与写入正确性进行全面覆盖：
/// 1. 预计大小 0 / 1 / 4096 / 65536 / 65537 / 300000 字节；
/// 2. 未知大小 -1；
/// 3. SHA-256、CRC-32 校验；
/// 4. 进度严格单调递增且最终等于文件大小；
/// 5. 时间戳正确写入，且释放文件句柄；
/// 6. 无 pending 临时文件残留；
/// 7. 短读中抛异常、取消、CRC 错误时保护已有目标文件不受破坏并清理 pending。
/// </summary>
public sealed class EngineShortReadTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "filebox-shortread-" + Guid.NewGuid().ToString("N"));

    public EngineShortReadTests() => Directory.CreateDirectory(_root);

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(4096)]
    [InlineData(65536)]
    [InlineData(65537)]
    [InlineData(300000)]
    public void WriteStream_ShortReadWithCyclingChunkSize_VerifiesShaCrcProgressTimestampAndNoPending(int size)
    {
        var payload = CreateDeterministicPayload(size, seed: 1000 + size);
        var expectedSha = ComputeBytesSha256(payload);
        var expectedCrc = ComputeCrc32(payload);
        var modified = new DateTime(2024, 7, 20, 15, 30, 45, DateTimeKind.Utc);
        var target = Path.Combine(_root, $"test_cycling_{size}.bin");

        var progressReports = new List<long>();

        InvokeWriteStream(
            openInput: () => new ShortReadStream(payload, idx => (idx % 97) + 1),
            destination: target,
            token: CancellationToken.None,
            expectedSize: size,
            modifiedTime: modified,
            expectedCrc: expectedCrc,
            bytesCopied: progressReports.Add);

        AssertOutputIntegrity(target, payload, expectedSha, modified, size, progressReports);
    }

    [Theory]
    [InlineData(1, 1)]      // 1 字节数据，单字节短读
    [InlineData(4096, 1)]   // 4KB 数据，严格单字节短读
    [InlineData(65536, 97)] // 64KB (FileStream 缓冲区界限)，严格 97 字节短读
    [InlineData(65537, 97)] // 64KB+1 字节，严格 97 字节短读
    public void WriteStream_ShortReadWithFixedBoundaryChunkSize_Succeeds(int size, int fixedChunkSize)
    {
        var payload = CreateDeterministicPayload(size, seed: 2000 + size);
        var expectedSha = ComputeBytesSha256(payload);
        var expectedCrc = ComputeCrc32(payload);
        var modified = new DateTime(2024, 8, 1, 9, 0, 0, DateTimeKind.Utc);
        var target = Path.Combine(_root, $"test_fixed_{size}_{fixedChunkSize}.bin");

        var progressReports = new List<long>();

        InvokeWriteStream(
            openInput: () => new ShortReadStream(payload, _ => fixedChunkSize),
            destination: target,
            token: CancellationToken.None,
            expectedSize: size,
            modifiedTime: modified,
            expectedCrc: expectedCrc,
            bytesCopied: progressReports.Add);

        AssertOutputIntegrity(target, payload, expectedSha, modified, size, progressReports);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(4096)]
    [InlineData(65536)]
    [InlineData(65537)]
    [InlineData(300000)]
    public void WriteStream_ShortReadWithUnknownExpectedSizeMinusOne_Succeeds(int size)
    {
        var payload = CreateDeterministicPayload(size, seed: 3000 + size);
        var expectedSha = ComputeBytesSha256(payload);
        var expectedCrc = ComputeCrc32(payload);
        var modified = new DateTime(2024, 9, 10, 18, 19, 20, DateTimeKind.Utc);
        var target = Path.Combine(_root, $"test_unknown_size_{size}.bin");

        var progressReports = new List<long>();

        InvokeWriteStream(
            openInput: () => new ShortReadStream(payload, idx => (idx % 97) + 1),
            destination: target,
            token: CancellationToken.None,
            expectedSize: -1,
            modifiedTime: modified,
            expectedCrc: expectedCrc,
            bytesCopied: progressReports.Add);

        AssertOutputIntegrity(target, payload, expectedSha, modified, size, progressReports);
    }

    [Fact]
    public void WriteStream_ShortReadMidstreamIOException_PreservesExistingTargetAndCleansPending()
    {
        var target = Path.Combine(_root, "protected_target_io.bin");
        var existingContent = "EXISTING_PRESERVED_TARGET_CONTENT_BEFORE_IO_FAILURE"u8.ToArray();
        File.WriteAllBytes(target, existingContent);
        var originalTime = new DateTime(2021, 5, 10, 8, 30, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(target, originalTime);
        var originalSha = ComputeBytesSha256(existingContent);

        var newPayload = CreateDeterministicPayload(4096, seed: 4001);

        var ex = Assert.Throws<IOException>(() =>
            InvokeWriteStream(
                openInput: () => new ThrowingShortReadStream(newPayload, throwAfterBytes: 150),
                destination: target,
                token: CancellationToken.None,
                expectedSize: newPayload.Length,
                modifiedTime: new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc)));

        Assert.Contains("Simulated short read stream failure", ex.Message);
        AssertPreservedTarget(target, existingContent, originalSha, originalTime);
    }

    [Fact]
    public void WriteStream_ShortReadMidstreamCancellation_PreservesExistingTargetAndCleansPending()
    {
        var target = Path.Combine(_root, "protected_target_cancel.bin");
        var existingContent = "EXISTING_PRESERVED_TARGET_CONTENT_BEFORE_CANCEL"u8.ToArray();
        File.WriteAllBytes(target, existingContent);
        var originalTime = new DateTime(2021, 6, 12, 10, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(target, originalTime);
        var originalSha = ComputeBytesSha256(existingContent);

        var newPayload = CreateDeterministicPayload(4096, seed: 4002);
        using var cts = new CancellationTokenSource();

        Assert.ThrowsAny<OperationCanceledException>(() =>
            InvokeWriteStream(
                openInput: () => new CancellingShortReadStream(newPayload, cancelAfterBytes: 150, cts),
                destination: target,
                token: cts.Token,
                expectedSize: newPayload.Length,
                modifiedTime: new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc)));

        AssertPreservedTarget(target, existingContent, originalSha, originalTime);
    }

    [Fact]
    public void WriteStream_ShortReadCrcMismatch_PreservesExistingTargetAndCleansPending()
    {
        var target = Path.Combine(_root, "protected_target_crc.bin");
        var existingContent = "EXISTING_PRESERVED_TARGET_CONTENT_BEFORE_CRC_FAILURE"u8.ToArray();
        File.WriteAllBytes(target, existingContent);
        var originalTime = new DateTime(2021, 7, 14, 11, 15, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(target, originalTime);
        var originalSha = ComputeBytesSha256(existingContent);

        var newPayload = CreateDeterministicPayload(4096, seed: 4003);
        var actualCrc = ComputeCrc32(newPayload);
        var mismatchedCrc = actualCrc ^ 0xDEADBEEFu;

        var ex = Assert.Throws<IOException>(() =>
            InvokeWriteStream(
                openInput: () => new ShortReadStream(newPayload, idx => (idx % 97) + 1),
                destination: target,
                token: CancellationToken.None,
                expectedSize: newPayload.Length,
                modifiedTime: new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                expectedCrc: mismatchedCrc));

        Assert.Contains("校验失败", ex.Message);
        AssertPreservedTarget(target, existingContent, originalSha, originalTime);
    }

    [Fact]
    public void WriteStream_ShortReadDeclaredSizeMismatch_PreservesExistingTargetAndCleansPending()
    {
        var target = Path.Combine(_root, "protected_target_size_mismatch.bin");
        var existingContent = "EXISTING_PRESERVED_TARGET_CONTENT_BEFORE_SIZE_MISMATCH"u8.ToArray();
        File.WriteAllBytes(target, existingContent);
        var originalTime = new DateTime(2021, 8, 1, 12, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(target, originalTime);
        var originalSha = ComputeBytesSha256(existingContent);

        var actualPayload = CreateDeterministicPayload(2000, seed: 5001);

        var ex = Assert.Throws<IOException>(() =>
            InvokeWriteStream(
                openInput: () => new ShortReadStream(actualPayload, idx => (idx % 97) + 1),
                destination: target,
                token: CancellationToken.None,
                expectedSize: 4096,
                modifiedTime: new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc)));

        Assert.Contains("不符", ex.Message);
        AssertPreservedTarget(target, existingContent, originalSha, originalTime);
    }

    private void AssertOutputIntegrity(
        string target,
        byte[] payload,
        string expectedSha,
        DateTime modifiedTime,
        int size,
        List<long> progressReports)
    {
        Assert.True(File.Exists(target), "目标文件必须成功写出。");
        Assert.Equal(size, new FileInfo(target).Length);
        Assert.Equal(expectedSha, ComputeSha256(target));

        // 时间戳断言
        Assert.InRange(Math.Abs((File.GetLastWriteTimeUtc(target) - modifiedTime.ToUniversalTime()).TotalSeconds), 0, 2);

        // 验证文件句柄已释放（可以独占方式重新打开）
        using (var reopened = new FileStream(target, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Equal(size, reopened.Length);
        }

        // 无 pending 临时文件残留
        Assert.Empty(Directory.GetFiles(_root, ".filebox-pending-*", SearchOption.AllDirectories));

        // 进度断言：单调递增，且最终等于大小
        if (size == 0)
        {
            Assert.Empty(progressReports);
        }
        else
        {
            Assert.NotEmpty(progressReports);
            Assert.Equal(size, progressReports[^1]);
            for (int i = 1; i < progressReports.Count; i++)
            {
                Assert.True(progressReports[i] > progressReports[i - 1],
                    $"进度必须严格单调递增。索引 {i}: {progressReports[i]} <= {progressReports[i - 1]}");
            }
            Assert.All(progressReports, p => Assert.True(p > 0 && p <= size));
        }
    }

    private void AssertPreservedTarget(string target, byte[] expectedBytes, string expectedSha, DateTime originalTime)
    {
        Assert.True(File.Exists(target), "预存目标文件必须依然存在。");
        Assert.Equal(expectedSha, ComputeSha256(target));
        Assert.Equal(expectedBytes, File.ReadAllBytes(target));
        Assert.InRange(Math.Abs((File.GetLastWriteTimeUtc(target) - originalTime.ToUniversalTime()).TotalSeconds), 0, 2);
        Assert.Empty(Directory.GetFiles(_root, ".filebox-pending-*", SearchOption.AllDirectories));
    }

    private static void InvokeWriteStream(
        Func<Stream> openInput,
        string destination,
        CancellationToken token = default,
        long expectedSize = -1,
        DateTime? modifiedTime = null,
        uint? expectedCrc = null,
        Action<long>? bytesCopied = null)
    {
        var writerType = typeof(ArchiveService).Assembly.GetType("UnZipTool.Core.IO.ArchiveEntryWriter")
            ?? throw new InvalidOperationException("未找到 ArchiveEntryWriter 内部类型。");
        var method = writerType.GetMethod(
            "WriteStream",
            BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public,
            null,
            new[]
            {
                typeof(Func<Stream>),
                typeof(string),
                typeof(CancellationToken),
                typeof(long),
                typeof(DateTime?),
                typeof(uint?),
                typeof(Action<long>)
            },
            null) ?? throw new InvalidOperationException("未找到 ArchiveEntryWriter.WriteStream 方法。");

        try
        {
            method.Invoke(null, new object?[]
            {
                openInput,
                destination,
                token,
                expectedSize,
                modifiedTime,
                expectedCrc,
                bytesCopied
            });
        }
        catch (TargetInvocationException tie) when (tie.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(tie.InnerException).Throw();
        }
    }

    private static byte[] CreateDeterministicPayload(int size, int seed)
    {
        if (size == 0) return [];
        var bytes = new byte[size];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }

    private static uint ComputeCrc32(byte[] data)
    {
        var crc = new Crc32();
        if (data.Length > 0)
            crc.Update(new ArraySegment<byte>(data));
        return unchecked((uint)crc.Value);
    }

    private static string ComputeSha256(string filePath)
    {
        using var stream = File.OpenRead(filePath);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    private static string ComputeBytesSha256(byte[] data)
        => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    public void Dispose()
    {
        var fullRoot = Path.GetFullPath(_root);
        var tempPrefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())) + Path.DirectorySeparatorChar;
        if (!fullRoot.StartsWith(tempPrefix, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException();
        if (Directory.Exists(fullRoot)) Directory.Delete(fullRoot, recursive: true);
    }

    private sealed class ShortReadStream : Stream
    {
        private readonly byte[] _data;
        private readonly Func<int, int> _chunkSizeSelector;
        private int _position;
        private int _readIndex;

        public ShortReadStream(byte[] data, Func<int, int>? chunkSizeSelector = null)
        {
            _data = data;
            _chunkSizeSelector = chunkSizeSelector ?? (idx => (idx % 97) + 1);
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => _data.Length;
        public override long Position
        {
            get => _position;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            ArgumentNullException.ThrowIfNull(buffer);
            if (_position >= _data.Length)
                return 0;

            int chunkSize = _chunkSizeSelector(_readIndex++);
            chunkSize = Math.Clamp(chunkSize, 1, 97);

            int remaining = _data.Length - _position;
            int toRead = Math.Min(count, Math.Min(remaining, chunkSize));
            Array.Copy(_data, _position, buffer, offset, toRead);
            _position += toRead;
            return toRead;
        }

        public override int Read(Span<byte> destination)
        {
            if (_position >= _data.Length)
                return 0;

            int chunkSize = _chunkSizeSelector(_readIndex++);
            chunkSize = Math.Clamp(chunkSize, 1, 97);

            int remaining = _data.Length - _position;
            int toRead = Math.Min(destination.Length, Math.Min(remaining, chunkSize));
            _data.AsSpan(_position, toRead).CopyTo(destination);
            _position += toRead;
            return toRead;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class ThrowingShortReadStream : Stream
    {
        private readonly byte[] _data;
        private readonly int _throwAfterBytes;
        private int _position;
        private int _readIndex;

        public ThrowingShortReadStream(byte[] data, int throwAfterBytes)
        {
            _data = data;
            _throwAfterBytes = throwAfterBytes;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => _data.Length;
        public override long Position
        {
            get => _position;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            ArgumentNullException.ThrowIfNull(buffer);
            if (_position >= _throwAfterBytes)
                throw new IOException("Simulated short read stream failure.");

            int chunkSize = (_readIndex++ % 97) + 1;
            int allowed = Math.Min(chunkSize, _throwAfterBytes - _position);
            int toRead = Math.Min(count, Math.Min(_data.Length - _position, allowed));
            Array.Copy(_data, _position, buffer, offset, toRead);
            _position += toRead;
            return toRead;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class CancellingShortReadStream : Stream
    {
        private readonly byte[] _data;
        private readonly int _cancelAfterBytes;
        private readonly CancellationTokenSource _cts;
        private int _position;
        private int _readIndex;

        public CancellingShortReadStream(byte[] data, int cancelAfterBytes, CancellationTokenSource cts)
        {
            _data = data;
            _cancelAfterBytes = cancelAfterBytes;
            _cts = cts;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => _data.Length;
        public override long Position
        {
            get => _position;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            ArgumentNullException.ThrowIfNull(buffer);
            if (_position >= _cancelAfterBytes)
            {
                _cts.Cancel();
                _cts.Token.ThrowIfCancellationRequested();
            }

            int chunkSize = (_readIndex++ % 97) + 1;
            int allowed = Math.Min(chunkSize, _cancelAfterBytes - _position);
            int toRead = Math.Min(count, Math.Min(_data.Length - _position, allowed));
            Array.Copy(_data, _position, buffer, offset, toRead);
            _position += toRead;
            return toRead;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

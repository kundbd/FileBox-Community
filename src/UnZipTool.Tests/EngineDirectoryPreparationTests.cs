using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnZipTool.Core.Exceptions;
using UnZipTool.Core.Services;
using Xunit;

namespace UnZipTool.Tests;

/// <summary>
/// 目标输出目录准备与防护回归测试套件。
/// 验证目标：
/// 1. 多个文件共用已有输出子目录，校验所有文件 SHA，原目录保留的非冲突文件不变，无 pending 残留；
/// 2. 首个文件完成的同步 progress 回调删除已输出文件及空子目录，验证后续文件正确重新创建目录（不缓存 Directory.Exists）；
/// 3. Windows NTFS 上首文件完成后替换子目录为指向外部的 junction（cmd /c mklink /J），后续文件被拒绝，outside 哨兵不变且无新写入；
/// 4. 已有普通文件占据目标父目录时拒绝且哨兵不变，确保 Directory.Exists=false 不会默默吞异常；
/// 5. 取消 / 损坏正文校验失败情况下保留已有目标并清理 pending，支持真实 internal WriteStream 反射注入中途抛异常的流。
/// </summary>
public sealed class EngineDirectoryPreparationTests : IDisposable
{
    private readonly string _root;
    private readonly string _outsideDir;
    private readonly string _sentinelFile;
    private readonly string _sentinelHash;
    private readonly List<string> _createdJunctions = new();
    private readonly ArchiveService _archiveService = new();

    public EngineDirectoryPreparationTests()
    {
        var tempPath = Path.GetFullPath(Path.GetTempPath());
        _root = Path.Combine(tempPath, "uzt-dirprep-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);

        _outsideDir = Path.Combine(_root, "outside");
        Directory.CreateDirectory(_outsideDir);

        _sentinelFile = Path.Combine(_outsideDir, "sentinel.txt");
        File.WriteAllText(_sentinelFile, "OUTSIDE_GUARD_" + Guid.NewGuid().ToString("N"), Encoding.UTF8);
        _sentinelHash = ComputeSha256(_sentinelFile);
    }

    public void Dispose()
    {
        for (var i = _createdJunctions.Count - 1; i >= 0; i--)
        {
            var junction = _createdJunctions[i];
            try
            {
                if (Path.Exists(junction))
                {
                    var resolvedLink = Path.GetFullPath(junction);
                    var ownedPrefix = Path.GetFullPath(_root) + Path.DirectorySeparatorChar;
                    if (!resolvedLink.StartsWith(ownedPrefix, StringComparison.OrdinalIgnoreCase) ||
                        (File.GetAttributes(resolvedLink) & FileAttributes.ReparsePoint) == 0)
                    {
                        throw new InvalidOperationException("拒绝清理非测试所有的目录链接。");
                    }
                    Directory.Delete(resolvedLink, recursive: false);
                    Assert.Equal(_sentinelHash, ComputeSha256(_sentinelFile));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 忽略非关键清理异常
            }
        }

        try
        {
            var fullRoot = Path.GetFullPath(_root);
            var tempPath = Path.GetFullPath(Path.GetTempPath());
            if (fullRoot.StartsWith(tempPath, StringComparison.OrdinalIgnoreCase) &&
                fullRoot.Length > tempPath.Length &&
                Directory.Exists(fullRoot))
            {
                Directory.Delete(fullRoot, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 临时目录清理失败不影响主测试结论
        }
    }

    // ────────────────────────────── 1. 多个文件共用已有输出子目录 ──────────────────────────────

    [Fact]
    public async Task Extract_MultipleEntriesSharingExistingSubdirectory_ExtractsAllFilesAndPreservesNonConflicting()
    {
        var destDir = Path.Combine(_root, "case1_dest");
        Directory.CreateDirectory(destDir);

        var sharedSub = Path.Combine(destDir, "shared_sub");
        Directory.CreateDirectory(sharedSub);

        var preservedFile = Path.Combine(sharedSub, "preserved_unrelated.txt");
        var preservedContent = "PRESERVED_ORIGINAL_CONTENT_" + Guid.NewGuid();
        File.WriteAllText(preservedFile, preservedContent, Encoding.UTF8);
        var preservedHash = ComputeSha256(preservedFile);

        var payload1 = new byte[16 * 1024];
        Random.Shared.NextBytes(payload1);
        var expectedSha1 = ComputeBytesSha256(payload1);

        var payload2 = "TEXT_DOCUMENT_SHARED_SUB_2_" + Guid.NewGuid();
        var expectedSha2 = ComputeBytesSha256(Encoding.UTF8.GetBytes(payload2));

        var payload3 = "NESTED_TEXT_SHARED_SUB_3_" + Guid.NewGuid();
        var expectedSha3 = ComputeBytesSha256(Encoding.UTF8.GetBytes(payload3));

        var zipPath = CreateZipBytes("case1_shared.zip",
            ("shared_sub/doc1.bin", payload1),
            ("shared_sub/doc2.txt", Encoding.UTF8.GetBytes(payload2)),
            ("shared_sub/nested/doc3.txt", Encoding.UTF8.GetBytes(payload3)));

        var reports = new List<double>();
        var progress = new InlineProgress(reports.Add);

        await _archiveService.ExtractToDirectoryAsync(zipPath, destDir, progress);

        var doc1Path = Path.Combine(sharedSub, "doc1.bin");
        var doc2Path = Path.Combine(sharedSub, "doc2.txt");
        var doc3Path = Path.Combine(sharedSub, "nested", "doc3.txt");

        Assert.True(File.Exists(doc1Path), "doc1.bin 必须成功写出。");
        Assert.Equal(expectedSha1, ComputeSha256(doc1Path));

        Assert.True(File.Exists(doc2Path), "doc2.txt 必须成功写出。");
        Assert.Equal(expectedSha2, ComputeSha256(doc2Path));

        Assert.True(File.Exists(doc3Path), "doc3.txt 必须成功写出。");
        Assert.Equal(expectedSha3, ComputeSha256(doc3Path));

        Assert.True(File.Exists(preservedFile), "预存非冲突文件必须保留。");
        Assert.Equal(preservedHash, ComputeSha256(preservedFile));

        Assert.Empty(Directory.GetFiles(destDir, ".filebox-pending-*", SearchOption.AllDirectories));
        Assert.NotEmpty(reports);
        Assert.Equal(100.0, reports[^1]);
    }

    // ────────────────────────────── 2. 进度回调删除子目录并验证后续条目重新创建 ──────────────────────────────

    [Fact]
    public async Task Extract_ProgressCallbackDeletesFirstFileAndDirectory_SubsequentFileRecreatesDirectory()
    {
        var destDir = Path.Combine(_root, "case2_dest");
        Directory.CreateDirectory(destDir);

        var firstContent = "CASE2_FIRST_PAYLOAD_" + Guid.NewGuid();
        var secondContent = "CASE2_SECOND_PAYLOAD_" + Guid.NewGuid();
        var expectedSecondSha = ComputeBytesSha256(Encoding.UTF8.GetBytes(secondContent));

        var zipPath = CreateZipStrings("case2_recreate.zip",
            ("dyn_sub/first.txt", firstContent),
            ("dyn_sub/second.txt", secondContent));

        var firstPath = Path.Combine(destDir, "dyn_sub", "first.txt");
        var secondPath = Path.Combine(destDir, "dyn_sub", "second.txt");
        var subDir = Path.Combine(destDir, "dyn_sub");

        var deletionOccurred = false;
        var secondFileExistedDuringDeletion = false;
        var lockObj = new object();

        var progress = new InlineProgress(value =>
        {
            lock (lockObj)
            {
                if (File.Exists(firstPath) && !deletionOccurred)
                {
                    // 确认后续文件此时尚未开始写入
                    secondFileExistedDuringDeletion = File.Exists(secondPath);

                    // 删除首个文件
                    File.Delete(firstPath);

                    // 非递归删除空子目录（若此时已有后续文件或残留导致非空，则会抛出 IOException）
                    Directory.Delete(subDir, recursive: false);

                    Assert.False(Directory.Exists(subDir), "子目录必须已被完全删除。");
                    deletionOccurred = true;
                }
            }
        });

        await _archiveService.ExtractToDirectoryAsync(zipPath, destDir, progress);

        Assert.True(deletionOccurred, "必须确保在进度回调中成功触发了首文件与目录的删除。");
        Assert.False(secondFileExistedDuringDeletion, "删除发生时第二文件尚未写入。");
        Assert.False(File.Exists(firstPath), "首文件已被删除，不应重新出现。");
        Assert.True(Directory.Exists(subDir), "后续文件到来时必须重新创建子目录（不能缓存 Directory.Exists 导致未创建）。");
        Assert.True(File.Exists(secondPath), "后续文件必须成功落盘。");
        Assert.Equal(expectedSecondSha, ComputeSha256(secondPath));
        Assert.Empty(Directory.GetFiles(destDir, ".filebox-pending-*", SearchOption.AllDirectories));
    }

    // ────────────────────────────── 3. 进度回调替换子目录为 Junction 并拦截 ──────────────────────────────

    [Fact]
    public async Task Extract_ProgressCallbackSwapsSubdirectoryToJunction_SubsequentEntryRejectedAndOutsideSentinelUnchanged()
    {
        if (!OperatingSystem.IsWindows())
            Assert.Fail("动态 Junction 回归必须在 Windows 上真实执行，不能假报通过。");

        var destDir = Path.Combine(_root, "case3_dest");
        Directory.CreateDirectory(destDir);

        var firstContent = "CASE3_FIRST_" + Guid.NewGuid();
        var secondContent = "CASE3_SECOND_ESCAPE_ATTEMPT";
        var zipPath = CreateZipStrings("case3_junction.zip",
            ("junc_sub/file1.txt", firstContent),
            ("junc_sub/file2.txt", secondContent));

        var file1Path = Path.Combine(destDir, "junc_sub", "file1.txt");
        var subDir = Path.Combine(destDir, "junc_sub");
        var outsideEscapePath = Path.Combine(_outsideDir, "file2.txt");

        var junctionSwapped = false;
        var lockObj = new object();

        var progress = new InlineProgress(value =>
        {
            lock (lockObj)
            {
                if (File.Exists(file1Path) && !junctionSwapped)
                {
                    File.Delete(file1Path);
                    Directory.Delete(subDir, recursive: false);
                    CreateJunction(subDir, _outsideDir);
                    junctionSwapped = true;
                }
            }
        });

        var ex = await Assert.ThrowsAsync<CorruptedArchiveException>(() =>
            _archiveService.ExtractToDirectoryAsync(zipPath, destDir, progress));

        Assert.True(junctionSwapped, "Junction 替换必须在进度回调中成功触发。");
        Assert.NotNull(ex.InnerException);
        var ioEx = Assert.IsType<IOException>(ex.InnerException);
        Assert.Contains("目录链接", ioEx.Message);

        Assert.Equal(_sentinelHash, ComputeSha256(_sentinelFile));
        Assert.False(File.Exists(outsideEscapePath), "外部目录绝不能被写入任何 payload。");
        Assert.Single(Directory.GetFiles(_outsideDir));
        Assert.Empty(Directory.GetFiles(destDir, ".filebox-pending-*", SearchOption.AllDirectories));
        Assert.Empty(Directory.GetFiles(_outsideDir, ".filebox-pending-*", SearchOption.AllDirectories));
    }

    // ────────────────────────────── 4. 已有普通文件占据目标父目录时拒绝 ──────────────────────────────

    [Fact]
    public async Task Extract_RegularFileOccupiesParentDirectory_RejectsAndSentinelUnchanged()
    {
        var destDir = Path.Combine(_root, "case4_dest");
        Directory.CreateDirectory(destDir);

        var occupiedPath = Path.Combine(destDir, "occupied_folder");
        var sentinelContent = "CASE4_OCCUPIED_FILE_SENTINEL_" + Guid.NewGuid();
        File.WriteAllText(occupiedPath, sentinelContent, Encoding.UTF8);
        var sentinelHash = ComputeSha256(occupiedPath);

        Assert.True(File.Exists(occupiedPath), "普通文件必须已存在。");
        Assert.False(Directory.Exists(occupiedPath), "普通文件不能是目录。");

        var zipPath = CreateZipStrings("case4_occupied.zip",
            ("occupied_folder/child.txt", "CHILD_CONTENT_PAYLOAD"));
        var originalZipHash = ComputeSha256(zipPath);

        // This is a local path conflict. The archive itself remains valid.
        var ex = await Assert.ThrowsAsync<ArchiveDestinationConflictException>(() =>
            _archiveService.ExtractToDirectoryAsync(zipPath, destDir));

        Assert.Equal(occupiedPath, ex.DestinationPath);
        Assert.Contains(occupiedPath, ex.Message);
        Assert.Equal(originalZipHash, ComputeSha256(zipPath));
        Assert.Equal("occupied_folder/child.txt", Assert.Single(_archiveService.OpenArchive(zipPath)).FileName);

        Assert.True(File.Exists(occupiedPath), "被占位的普通文件必须依然存在。");
        Assert.False(Directory.Exists(occupiedPath), "被占位的普通文件不能被转为目录。");
        Assert.Equal(sentinelHash, ComputeSha256(occupiedPath));
        Assert.False(File.Exists(Path.Combine(destDir, "occupied_folder", "child.txt")));
        Assert.Empty(Directory.GetFiles(destDir, ".filebox-pending-*", SearchOption.AllDirectories));
    }

    [Fact]
    public void WriteStream_WhenRegularFileOccupiesParentDirectory_ThrowsIOExceptionAndSentinelUnchanged()
    {
        var destDir = Path.Combine(_root, "case4_direct");
        Directory.CreateDirectory(destDir);

        var occupiedPath = Path.Combine(destDir, "occupied_direct");
        var sentinelContent = "CASE4_DIRECT_SENTINEL_" + Guid.NewGuid();
        File.WriteAllText(occupiedPath, sentinelContent, Encoding.UTF8);
        var sentinelHash = ComputeSha256(occupiedPath);

        Assert.True(File.Exists(occupiedPath));
        Assert.False(Directory.Exists(occupiedPath));

        var targetFile = Path.Combine(occupiedPath, "child_direct.txt");
        var payload = new byte[] { 1, 2, 3, 4, 5 };

        var ex = Assert.Throws<IOException>(() =>
            InvokeWriteStream(
                openInput: () => new MemoryStream(payload),
                destination: targetFile,
                expectedSize: payload.Length));

        Assert.True(File.Exists(occupiedPath), "占位普通文件必须保留。");
        Assert.False(Directory.Exists(occupiedPath), "普通文件不能被转为目录。");
        Assert.Equal(sentinelHash, ComputeSha256(occupiedPath));
        Assert.Empty(Directory.GetFiles(destDir, ".filebox-pending-*", SearchOption.AllDirectories));
    }

    // ────────────────────────────── 5. 校验失败/异常中断保留已有目标并清理 pending ──────────────────────────────

    [Fact]
    public void WriteStream_MidstreamIOException_PreservesExistingTargetAndCleansPending_ReusedDirectory()
    {
        var reusedDir = Path.Combine(_root, "case5_reused_io");
        Directory.CreateDirectory(reusedDir);

        var targetFile = Path.Combine(reusedDir, "target.txt");
        var originalTargetBytes = Encoding.UTF8.GetBytes("PRE_EXISTING_TARGET_DATA_IO_TEST");
        File.WriteAllBytes(targetFile, originalTargetBytes);
        var originalTargetSha = ComputeSha256(targetFile);

        var siblingFile = Path.Combine(reusedDir, "sibling.txt");
        var originalSiblingBytes = Encoding.UTF8.GetBytes("PRE_EXISTING_SIBLING_DATA");
        File.WriteAllBytes(siblingFile, originalSiblingBytes);
        var originalSiblingSha = ComputeSha256(siblingFile);

        var payload = new byte[1024];
        Random.Shared.NextBytes(payload);

        var ex = Assert.Throws<IOException>(() =>
            InvokeWriteStream(
                openInput: () => new ThrowingMidwayStream(payload, throwAfterBytes: 256),
                destination: targetFile,
                expectedSize: payload.Length));

        Assert.Contains("Simulated midstream I/O failure", ex.Message);

        Assert.True(File.Exists(targetFile), "预存目标文件必须保留。");
        Assert.Equal(originalTargetSha, ComputeSha256(targetFile));

        Assert.True(File.Exists(siblingFile), "目录内非冲突文件必须保留。");
        Assert.Equal(originalSiblingSha, ComputeSha256(siblingFile));

        Assert.Empty(Directory.GetFiles(reusedDir, ".filebox-pending-*", SearchOption.AllDirectories));
    }

    [Fact]
    public void WriteStream_CancellationMidstream_PreservesExistingTargetAndCleansPending_ReusedDirectory()
    {
        var reusedDir = Path.Combine(_root, "case5_reused_cancel");
        Directory.CreateDirectory(reusedDir);

        var targetFile = Path.Combine(reusedDir, "target.txt");
        var originalTargetBytes = Encoding.UTF8.GetBytes("PRE_EXISTING_TARGET_DATA_CANCEL_TEST");
        File.WriteAllBytes(targetFile, originalTargetBytes);
        var originalTargetSha = ComputeSha256(targetFile);

        var payload = new byte[1024];
        Random.Shared.NextBytes(payload);

        using var cts = new CancellationTokenSource();

        Assert.ThrowsAny<OperationCanceledException>(() =>
            InvokeWriteStream(
                openInput: () => new CancellingMidwayStream(payload, cancelAfterBytes: 256, cts),
                destination: targetFile,
                token: cts.Token,
                expectedSize: payload.Length));

        Assert.True(File.Exists(targetFile), "取消后目标文件必须保留原始状态。");
        Assert.Equal(originalTargetSha, ComputeSha256(targetFile));

        Assert.Empty(Directory.GetFiles(reusedDir, ".filebox-pending-*", SearchOption.AllDirectories));
    }

    [Fact]
    public void WriteStream_CrcMismatch_PreservesExistingTargetAndCleansPending_ReusedDirectory()
    {
        var reusedDir = Path.Combine(_root, "case5_reused_crc");
        Directory.CreateDirectory(reusedDir);

        var targetFile = Path.Combine(reusedDir, "target.txt");
        var originalTargetBytes = Encoding.UTF8.GetBytes("PRE_EXISTING_TARGET_DATA_CRC_TEST");
        File.WriteAllBytes(targetFile, originalTargetBytes);
        var originalTargetSha = ComputeSha256(targetFile);

        var payload = Encoding.UTF8.GetBytes("NEW_PAYLOAD_WITH_CRC_MISMATCH");

        var ex = Assert.Throws<IOException>(() =>
            InvokeWriteStream(
                openInput: () => new MemoryStream(payload),
                destination: targetFile,
                expectedSize: payload.Length,
                expectedCrc: 0x12345678));

        Assert.Contains("校验失败", ex.Message);

        Assert.True(File.Exists(targetFile), "CRC校验失败后目标文件必须保留原始状态。");
        Assert.Equal(originalTargetSha, ComputeSha256(targetFile));

        Assert.Empty(Directory.GetFiles(reusedDir, ".filebox-pending-*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Extract_CorruptedCrcPayloadInSharedDirectory_PreservesExistingTargetAndCleansPending()
    {
        var destDir = Path.Combine(_root, "case5_shared_corrupted");
        Directory.CreateDirectory(destDir);

        var sharedSub = Path.Combine(destDir, "shared_folder");
        Directory.CreateDirectory(sharedSub);

        var targetFile = Path.Combine(sharedSub, "target_doc.txt");
        var originalTargetContent = "PRE_EXISTING_TARGET_DOC_BEFORE_CORRUPT_TEST_" + Guid.NewGuid();
        File.WriteAllText(targetFile, originalTargetContent, Encoding.UTF8);
        var originalTargetHash = ComputeSha256(targetFile);

        var siblingFile = Path.Combine(sharedSub, "non_conflicting_sibling.txt");
        var originalSiblingContent = "PRE_EXISTING_NON_CONFLICTING_SIBLING_" + Guid.NewGuid();
        File.WriteAllText(siblingFile, originalSiblingContent, Encoding.UTF8);
        var originalSiblingHash = ComputeSha256(siblingFile);

        var corruptedZip = CreateCorruptedZip("corrupted_shared.zip",
            "shared_folder/target_doc.txt",
            Encoding.UTF8.GetBytes("NEW_CORRUPTED_PAYLOAD_DATA_THAT_SHOULD_FAIL_CRC"));

        var ex = await Assert.ThrowsAsync<CorruptedArchiveException>(() =>
            _archiveService.ExtractToDirectoryAsync(corruptedZip, destDir));

        Assert.True(File.Exists(targetFile), "CRC 损坏解压失败后预存目标文件必须依然存在。");
        Assert.Equal(originalTargetHash, ComputeSha256(targetFile));

        Assert.True(File.Exists(siblingFile), "共用目录下非冲突文件必须保留。");
        Assert.Equal(originalSiblingHash, ComputeSha256(siblingFile));

        Assert.Empty(Directory.GetFiles(destDir, ".filebox-pending-*", SearchOption.AllDirectories));
    }

    // ────────────────────────────── 辅助类型与方法 ──────────────────────────────

    private sealed class InlineProgress(Action<double> callback) : IProgress<double>
    {
        public void Report(double value) => callback(value);
    }

    private sealed class ThrowingMidwayStream : MemoryStream
    {
        private readonly int _throwAfterBytes;
        private int _totalRead;

        public ThrowingMidwayStream(byte[] data, int throwAfterBytes) : base(data, writable: false)
        {
            _throwAfterBytes = throwAfterBytes;
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_totalRead >= _throwAfterBytes)
                throw new IOException("Simulated midstream I/O failure during decompression.");

            var allowed = Math.Min(count, _throwAfterBytes - _totalRead);
            var read = base.Read(buffer, offset, allowed);
            _totalRead += read;
            return read;
        }
    }

    private sealed class CancellingMidwayStream : MemoryStream
    {
        private readonly int _cancelAfterBytes;
        private readonly CancellationTokenSource _cts;
        private int _totalRead;

        public CancellingMidwayStream(byte[] data, int cancelAfterBytes, CancellationTokenSource cts)
            : base(data, writable: false)
        {
            _cancelAfterBytes = cancelAfterBytes;
            _cts = cts;
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_totalRead >= _cancelAfterBytes)
            {
                _cts.Cancel();
                _cts.Token.ThrowIfCancellationRequested();
            }

            var allowed = Math.Min(count, _cancelAfterBytes - _totalRead);
            var read = base.Read(buffer, offset, allowed);
            _totalRead += read;
            return read;
        }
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

    private void CreateJunction(string linkPath, string targetPath)
    {
        if (!OperatingSystem.IsWindows())
            Assert.Fail("Junction 回归测试为 Windows NTFS 限定覆盖。");

        var psi = new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/c mklink /J \"{linkPath}\" \"{targetPath}\"",
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException("无法启动 cmd.exe 子进程。");

        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();

        if (!process.WaitForExit(30000))
        {
            process.Kill();
            throw new InvalidOperationException("创建 Junction 命令超时 (>30s)。");
        }

        var stdout = stdoutTask.GetAwaiter().GetResult();
        var stderr = stderrTask.GetAwaiter().GetResult();
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"创建 Junction 失败 (ExitCode={process.ExitCode}): {stderr}\n{stdout}");

        _createdJunctions.Add(linkPath);

        if (!Directory.Exists(linkPath))
            Assert.Fail($"cmd.exe 执行成功但 Junction 未生成: {linkPath}");

        Assert.True((File.GetAttributes(linkPath) & FileAttributes.ReparsePoint) != 0,
            "创建的目录链接必须具有 ReparsePoint 属性。");
    }

    private string CreateZipBytes(string fileName, params (string entryKey, byte[] content)[] entries)
    {
        var path = Path.Combine(_root, fileName);
        using var fs = File.Create(path);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        foreach (var (key, content) in entries)
        {
            var entry = zip.CreateEntry(key, CompressionLevel.Optimal);
            using var entryStream = entry.Open();
            entryStream.Write(content);
        }
        return path;
    }

    private string CreateZipStrings(string fileName, params (string entryKey, string content)[] entries)
    {
        var path = Path.Combine(_root, fileName);
        using var fs = File.Create(path);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        foreach (var (key, content) in entries)
        {
            var entry = zip.CreateEntry(key, CompressionLevel.Optimal);
            using var entryStream = entry.Open();
            entryStream.Write(Encoding.UTF8.GetBytes(content));
        }
        return path;
    }

    private string CreateCorruptedZip(string fileName, string entryKey, byte[] payload)
    {
        var path = Path.Combine(_root, fileName);
        using (var fs = File.Create(path))
        using (var archive = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            var entry = archive.CreateEntry(entryKey, CompressionLevel.NoCompression);
            using var s = entry.Open();
            s.Write(payload);
        }

        var zipBytes = File.ReadAllBytes(path);
        Assert.True(zipBytes.Length >= 30, "ZIP 长度不足 30 字节固定头");
        var nameLength = BinaryPrimitives.ReadUInt16LittleEndian(zipBytes.AsSpan(26, 2));
        var extraLength = BinaryPrimitives.ReadUInt16LittleEndian(zipBytes.AsSpan(28, 2));
        var dataOffset = 30 + nameLength + extraLength;
        Assert.True(dataOffset < zipBytes.Length, "数据偏移超出文件长度");

        zipBytes[dataOffset] ^= 0xAA;
        File.WriteAllBytes(path, zipBytes);
        return path;
    }

    private static string ComputeSha256(string filePath)
    {
        using var stream = File.OpenRead(filePath);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    private static string ComputeBytesSha256(byte[] data)
        => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
}

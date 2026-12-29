using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using UnZipTool.Core.Exceptions;
using UnZipTool.Core.Models;
using UnZipTool.Core.Services;
using Xunit;

namespace UnZipTool.Tests;

/// <summary>
/// 归档完整性与损坏输入的恢复测试。
///
/// 核心原则：
/// 1. 纯确定性小语料（&lt; 1MB），真实接口调用，杜绝假测试与异常吞没；
/// 2. 独立 GUID 临时根目录，仅清理自身资源；
/// 3. 严格断言损坏包原子拒绝、截断中央目录回退恢复、GZ 各档位与空文件标准兼容；
/// </summary>
public sealed class EngineIntegrityRegressionTests : IDisposable
{
    private readonly string _root;
    private readonly ArchiveService _archiveService = new();
    private readonly ArchiveCreateService _createService = new();
    private readonly ZipRecoveryService _recoveryService = new();

    public EngineIntegrityRegressionTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "uzt-integ-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 独立临时根目录清理异常不遮蔽主测试结论
        }
    }

    // ──────────────────────── 1. 损坏正文拒绝与原子性保护 ────────────────────────

    [Fact]
    public async Task Extract_CorruptedPayloadWithoutCrcChange_RejectsAndPreservesPreExistingTarget()
    {
        var zipPath = Path.Combine(_root, "corrupted_payload.zip");
        const string entryName = "target_document.txt";
        var originalData = Encoding.UTF8.GetBytes("DeterministicPayloadForIntegrityCheck_1234567890_ABCDEF");

        // 步骤 1：创建 Stored（无压缩）ZIP
        using (var fs = File.Create(zipPath))
        using (var archive = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            var entry = archive.CreateEntry(entryName, CompressionLevel.NoCompression);
            using var entryStream = entry.Open();
            entryStream.Write(originalData);
        }

        // 精确解析本地头：30 字节固定头 + 变长文件名 + 变长扩展字段，定位实际 data 偏移
        var zipBytes = File.ReadAllBytes(zipPath);
        Assert.True(zipBytes.Length >= 30, "ZIP 长度不足 30 字节固定头");
        var localHeaderSig = BinaryPrimitives.ReadUInt32LittleEndian(zipBytes.AsSpan(0, 4));
        Assert.Equal(0x04034b50u, localHeaderSig);
        Assert.Equal((ushort)0, BinaryPrimitives.ReadUInt16LittleEndian(zipBytes.AsSpan(8, 2)));

        var nameLength = BinaryPrimitives.ReadUInt16LittleEndian(zipBytes.AsSpan(26, 2));
        var extraLength = BinaryPrimitives.ReadUInt16LittleEndian(zipBytes.AsSpan(28, 2));
        var dataOffset = 30 + nameLength + extraLength;
        Assert.True(dataOffset < zipBytes.Length, "数据偏移超出文件长度");

        // 将正文第一个字节翻转，不修改 CRC 与中央目录
        zipBytes[dataOffset] ^= 0xAA;
        File.WriteAllBytes(zipPath, zipBytes);

        // 准备目标目录与预存文件
        var extractDir = Path.Combine(_root, "dest_corrupt_test");
        Directory.CreateDirectory(extractDir);
        var targetFile = Path.Combine(extractDir, entryName);
        var preExistingContent = Encoding.UTF8.GetBytes("PreExistingOriginalContent_MustNotBeOverwrittenOrCorrupted!");
        File.WriteAllBytes(targetFile, preExistingContent);

        // 真实解压必须拒绝损坏包
        await Assert.ThrowsAsync<CorruptedArchiveException>(() => _archiveService.ExtractToDirectoryAsync(zipPath, extractDir));

        // 必须保留预存目标文件的原始内容，且不得留下半写或临时输出
        Assert.True(File.Exists(targetFile), "预存在目标文件必须仍存在");
        var actualBytes = File.ReadAllBytes(targetFile);
        Assert.Equal(preExistingContent, actualBytes);

        var extractedFiles = Directory.GetFiles(extractDir, "*", SearchOption.AllDirectories);
        Assert.Single(extractedFiles);
        Assert.Equal(targetFile, extractedFiles[0]);
    }

    // ──────────────────────── 2. 中央目录截断尽力恢复 ────────────────────────

    [Fact]
    public async Task Recover_TruncatedCentralDirectory_RecoversFilesViaLocalHeaders()
    {
        var zipPath = Path.Combine(_root, "truncated_central_dir.zip");
        const string entryName = "salvaged_document.txt";
        var expectedBytes = Encoding.UTF8.GetBytes("DeterministicRecoveryPayload_9876543210_ICSharpCodeFallback");

        using (var fs = File.Create(zipPath))
        using (var archive = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
            using var entryStream = entry.Open();
            entryStream.Write(expectedBytes);
        }

        // 截掉完整中央目录（0x02014b50）及后续 EOCD，但保留完整本地正文
        var zipBytes = File.ReadAllBytes(zipPath);
        var cdOffset = -1;
        for (var i = 0; i <= zipBytes.Length - 4; i++)
        {
            if (zipBytes[i] == 0x50 && zipBytes[i + 1] == 0x4B && zipBytes[i + 2] == 0x01 && zipBytes[i + 3] == 0x02)
            {
                cdOffset = i;
                break;
            }
        }
        Assert.True(cdOffset > 0, "未在普通 ZIP 中检索到中央目录签名");
        File.WriteAllBytes(zipPath, zipBytes[..cdOffset]);

        // 恢复至全新尚不存在的目录
        var destDir = Path.Combine(_root, "recovery_output_" + Guid.NewGuid().ToString("N"));
        ZipRecoveryResult result = await _recoveryService.RecoverAsync(zipPath, destDir);

        // 校验既有公开接口字段与状态
        Assert.True(result.UsedLocalHeaders, "截掉中央目录后必须标记 UsedLocalHeaders 为 true");
        Assert.Equal(1, result.Files);
        Assert.Equal(expectedBytes.Length, result.Bytes);
        // The missing terminal header is still reported even though the complete local entry was recovered.
        var issue = Assert.Single(result.Issues);
        Assert.Contains("EOF in header", issue.Reason);
        Assert.False(string.IsNullOrWhiteSpace(result.Describe()));

        // 校验恢复文件落盘与哈希一致性
        var recoveredFile = Path.Combine(destDir, entryName);
        Assert.True(File.Exists(recoveredFile), "恢复的文件未成功落盘");
        var actualBytes = File.ReadAllBytes(recoveredFile);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(expectedBytes)), Convert.ToHexString(SHA256.HashData(actualBytes)));

        // 校验恢复报告文件
        var reportFile = Path.Combine(destDir, "recovery-report.json");
        Assert.True(File.Exists(reportFile), "recovery-report.json 未生成");
        var reportJson = File.ReadAllText(reportFile);
        Assert.Contains("\"UsedLocalHeaders\": true", reportJson);
    }

    // ──────────────────────── 3. GZ 三档位与 Unicode / 时间往返 ────────────────────────

    [Theory]
    [InlineData(ArchiveCompressionLevel.Fast)]
    [InlineData(ArchiveCompressionLevel.Normal)]
    [InlineData(ArchiveCompressionLevel.Maximum)]
    public async Task Gz_CompressionLevels_PreservesBasenameShaAndUtcTimestamp(ArchiveCompressionLevel level)
    {
        var corpusDir = Path.Combine(_root, "corpus_gz_" + level);
        Directory.CreateDirectory(corpusDir);

        // 中文 Unicode 原始文件名与固定 UTC 修改时间
        const string unicodeName = "测试文档_Unicode编码_档案.txt";
        var sourceFile = Path.Combine(corpusDir, unicodeName);
        var sourceBytes = Encoding.UTF8.GetBytes($"Deterministic Gz Payload for {level}: 0123456789_中文测试内容\n");
        File.WriteAllBytes(sourceFile, sourceBytes);

        var fixedUtc = new DateTime(2025, 8, 18, 10, 20, 30, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(sourceFile, fixedUtc);

        var archivePath = Path.Combine(_root, $"bundle_{level}.gz");
        var createResult = await _createService.CreateAsync(new ArchiveCreateOptions(
            [sourceFile],
            archivePath,
            Format: ArchiveWriteFormat.Gz,
            Level: level));

        Assert.True(File.Exists(archivePath), "GZ 压缩包未生成");
        Assert.Equal(1, createResult.EntryCount);

        var extractDir = Path.Combine(_root, $"extract_gz_{level}");
        await _archiveService.ExtractToDirectoryAsync(archivePath, extractDir);

        // 精确验证 basename、字节 SHA256 与时间戳（容许 Gzip 头部秒级精度 1 秒误差）
        var extractedFile = Path.Combine(extractDir, unicodeName);
        Assert.True(File.Exists(extractedFile), $"解压后未还原精确 basename 文件: {unicodeName}");

        var expectedHash = Convert.ToHexString(SHA256.HashData(sourceBytes));
        var actualHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(extractedFile)));
        Assert.Equal(expectedHash, actualHash);

        var actualUtc = File.GetLastWriteTimeUtc(extractedFile);
        var diffSeconds = Math.Abs((actualUtc - fixedUtc).TotalSeconds);
        Assert.True(diffSeconds <= 1.0, $"GZ 时间还原偏差超过 1 秒容差: 期望 {fixedUtc:O}, 实际 {actualUtc:O}");

        // 使用 .NET 自带 GZipStream 独立解码，验证国际标准兼容性
        using (var fs = File.OpenRead(archivePath))
        using (var gz = new GZipStream(fs, CompressionMode.Decompress))
        using (var ms = new MemoryStream())
        {
            await gz.CopyToAsync(ms);
            var standardHash = Convert.ToHexString(SHA256.HashData(ms.ToArray()));
            Assert.Equal(expectedHash, standardHash);
        }
    }

    // ──────────────────────── 4. GZ 0 字节空文件还原 ────────────────────────

    [Fact]
    public async Task Gz_EmptyFile_RestoresOriginalBasenameAndZeroBytes()
    {
        var corpusDir = Path.Combine(_root, "corpus_gz_empty");
        Directory.CreateDirectory(corpusDir);

        const string emptyFileName = "空文档_ZeroByte_测试.dat";
        var sourceFile = Path.Combine(corpusDir, emptyFileName);
        File.WriteAllBytes(sourceFile, []);

        var archivePath = Path.Combine(_root, "empty_archive.gz");
        var createResult = await _createService.CreateAsync(new ArchiveCreateOptions(
            [sourceFile],
            archivePath,
            Format: ArchiveWriteFormat.Gz));

        Assert.True(File.Exists(archivePath), "GZ 空文件归档未生成");
        Assert.Equal(1, createResult.EntryCount);

        var extractDir = Path.Combine(_root, "extract_gz_empty");
        await _archiveService.ExtractToDirectoryAsync(archivePath, extractDir);

        var extractedFile = Path.Combine(extractDir, emptyFileName);
        Assert.True(File.Exists(extractedFile), $"解压后未还原原始空文件名: {emptyFileName}");
        var fileInfo = new FileInfo(extractedFile);
        Assert.Equal(0, fileInfo.Length);
        Assert.Empty(File.ReadAllBytes(extractedFile));

        // .NET GZipStream 独立解码验证
        using (var fs = File.OpenRead(archivePath))
        using (var gz = new GZipStream(fs, CompressionMode.Decompress))
        using (var ms = new MemoryStream())
        {
            await gz.CopyToAsync(ms);
            Assert.Equal(0, ms.Length);
        }
    }
}

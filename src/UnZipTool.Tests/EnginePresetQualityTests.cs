using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using UnZipTool.Core.Models;
using UnZipTool.Core.Services;
using Xunit;

namespace UnZipTool.Tests;

/// <summary>
/// 引擎预设质量与往返保真测试。
/// 验证 5 种格式/加密预设在 Fast/Normal/Maximum 三档下的往返解压保真度。
/// </summary>
public sealed class EnginePresetQualityTests
{
    private const string UnicodeBasename = "预设质量测试_Unicode档案_样本.bin";
    private static readonly DateTime FixedUtcTime = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(ArchiveWriteFormat.Zip, ArchiveCompressionLevel.Fast, false)]
    [InlineData(ArchiveWriteFormat.Zip, ArchiveCompressionLevel.Normal, false)]
    [InlineData(ArchiveWriteFormat.Zip, ArchiveCompressionLevel.Maximum, false)]
    [InlineData(ArchiveWriteFormat.Gz, ArchiveCompressionLevel.Fast, false)]
    [InlineData(ArchiveWriteFormat.Gz, ArchiveCompressionLevel.Normal, false)]
    [InlineData(ArchiveWriteFormat.Gz, ArchiveCompressionLevel.Maximum, false)]
    [InlineData(ArchiveWriteFormat.TarGz, ArchiveCompressionLevel.Fast, false)]
    [InlineData(ArchiveWriteFormat.TarGz, ArchiveCompressionLevel.Normal, false)]
    [InlineData(ArchiveWriteFormat.TarGz, ArchiveCompressionLevel.Maximum, false)]
    [InlineData(ArchiveWriteFormat.TarBz2, ArchiveCompressionLevel.Fast, false)]
    [InlineData(ArchiveWriteFormat.TarBz2, ArchiveCompressionLevel.Normal, false)]
    [InlineData(ArchiveWriteFormat.TarBz2, ArchiveCompressionLevel.Maximum, false)]
    [InlineData(ArchiveWriteFormat.Zip, ArchiveCompressionLevel.Fast, true)]
    [InlineData(ArchiveWriteFormat.Zip, ArchiveCompressionLevel.Normal, true)]
    [InlineData(ArchiveWriteFormat.Zip, ArchiveCompressionLevel.Maximum, true)]
    public async Task PresetQuality_Roundtrip_MatchesExactPayload(
        ArchiveWriteFormat format, ArchiveCompressionLevel level, bool isAesZip)
    {
        var caseId = Guid.NewGuid();
        var tempDir = Path.Combine(Path.GetTempPath(), "uzt-preset-" + caseId.ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            var sourceFile = Path.Combine(tempDir, UnicodeBasename);
            var payload = CreateHybridPayload();
            await File.WriteAllBytesAsync(sourceFile, payload);
            File.SetLastWriteTimeUtc(sourceFile, FixedUtcTime);

            var expectedPayloadSha = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
            var archiveExt = ArchiveWriteFormats.Extension(format);
            var archiveFile = Path.Combine(tempDir, "archive" + archiveExt);
            var password = isAesZip ? Guid.NewGuid().ToString("N") : null;

            var creator = new ArchiveCreateService();
            var reader = new ArchiveService();

            var createOptions = new ArchiveCreateOptions(
                [sourceFile],
                archiveFile,
                Format: format,
                Level: level,
                Password: password);

            var createResult = await creator.CreateAsync(createOptions);
            Assert.True(File.Exists(archiveFile), "归档文件未生成");
            Assert.Equal(1, createResult.EntryCount);

            var extractDir = Path.Combine(tempDir, "extracted");
            await reader.ExtractToDirectoryAsync(archiveFile, extractDir, password: password);

            var extractedFiles = Directory.GetFiles(extractDir, "*", SearchOption.AllDirectories);
            Assert.Single(extractedFiles);

            var extractedFile = extractedFiles[0];
            Assert.Equal(UnicodeBasename, Path.GetFileName(extractedFile));

            var extractedBytes = await File.ReadAllBytesAsync(extractedFile);
            var extractedSha = Convert.ToHexString(SHA256.HashData(extractedBytes)).ToLowerInvariant();
            Assert.Equal(expectedPayloadSha, extractedSha);

            var archiveBytes = new FileInfo(archiveFile).Length;
            var archiveSha = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(archiveFile))).ToLowerInvariant();
            var (coreSha, coreVer) = GetCoreAssemblyMetadata();
            Assert.Matches("^[a-f0-9]{64}$", coreSha);

            SavePresetResult(new PresetExecutionRecord(
                CaseId: caseId.ToString(),
                Format: isAesZip ? "AesZip" : format.ToString(),
                Level: level.ToString(),
                Encrypted: isAesZip,
                ArchiveBytes: archiveBytes,
                SourceBytes: payload.Length,
                PayloadSha256: expectedPayloadSha,
                ArchiveSha256: archiveSha,
                CoreDllSha256: coreSha,
                CoreDllVersion: coreVer));
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, recursive: true);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private static byte[] CreateHybridPayload()
    {
        const int randomPartLength = 256 * 1024;
        const int textPartLength = 1024 * 1024;
        var buffer = new byte[randomPartLength + textPartLength];

        var rng = new Random(20261011);
        rng.NextBytes(buffer.AsSpan(0, randomPartLength));

        var textPattern = "UnZipToolPresetHybridPayloadQualityBlock\n"u8;
        for (var offset = randomPartLength; offset < buffer.Length;)
        {
            var chunk = Math.Min(textPattern.Length, buffer.Length - offset);
            textPattern[..chunk].CopyTo(buffer.AsSpan(offset, chunk));
            offset += chunk;
        }

        return buffer;
    }

    private static (string Sha256, string Version) GetCoreAssemblyMetadata()
    {
        var assembly = typeof(ArchiveCreateService).Assembly;
        var loc = assembly.Location;
        var ver = !string.IsNullOrEmpty(loc) && File.Exists(loc)
            ? FileVersionInfo.GetVersionInfo(loc).FileVersion ?? assembly.GetName().Version?.ToString() ?? "unknown"
            : assembly.GetName().Version?.ToString() ?? "unknown";
        var sha = !string.IsNullOrEmpty(loc) && File.Exists(loc)
            ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(loc))).ToLowerInvariant()
            : "unknown";
        return (sha, ver);
    }

    private static void SavePresetResult(PresetExecutionRecord record)
    {
        var targetDir = Path.Combine(AppContext.BaseDirectory, "TestResults", "quality-presets", record.CaseId);
        Directory.CreateDirectory(targetDir);
        var targetFile = Path.Combine(targetDir, "result.json");

        var json = JsonSerializer.Serialize(record, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(targetFile, json);
    }

    private sealed record PresetExecutionRecord(
        string CaseId,
        string Format,
        string Level,
        bool Encrypted,
        long ArchiveBytes,
        long SourceBytes,
        string PayloadSha256,
        string ArchiveSha256,
        string CoreDllSha256,
        string CoreDllVersion);
}

using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using UnZipTool.Core.Automation;
using UnZipTool.Core.Exceptions;

using UnZipTool.Core.Models;
using UnZipTool.Core.Scheduling;
using UnZipTool.Core.Services;

namespace UnZipTool.Tests;

public sealed class WorkflowRealArchiveTests
{
    private sealed class EncryptedMockArchiveService : IArchiveService
    {
        public bool IsSupportedFile(string filePath) => true;
        public IReadOnlyList<ArchiveEntryInfo> OpenArchive(string path, string? password = null)
        {
            return
            [
                new ArchiveEntryInfo("secret.txt", 1024, 200, DateTimeOffset.Now, true)
            ];
        }
        public Task ExtractToDirectoryAsync(string archivePath, string destDir, IProgress<double>? progress = null, CancellationToken cancellationToken = default, string? password = null)
        {
            throw new ArchiveEncryptedException(archivePath);
        }
        public Task ExtractEntryAsync(string archivePath, string entryKey, string destFilePath, CancellationToken cancellationToken = default, string? password = null) => Task.CompletedTask;
        public Task ExtractEntriesAsync(string archivePath, string destDir, IReadOnlyCollection<string> entryKeys, IProgress<double>? progress = null, CancellationToken cancellationToken = default, string? password = null) => Task.CompletedTask;
    }

    private static string ComputeSha256(byte[] data)
    {
        return Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
    }

    [Fact]
    public async Task RealZip_ExtractsAndVerifiesSha256Integrity()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "UnZipTool_RealZip_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var zipPath = Path.Combine(tempDir, "sample_real.zip");
            var outDir = Path.Combine(tempDir, "output_base");
            Directory.CreateDirectory(outDir);

            var originalText = "Hello UnZipTool Automation Workflow 2026! 真实哈希校验测试。";
            var originalBytes = Encoding.UTF8.GetBytes(originalText);
            var expectedHash = ComputeSha256(originalBytes);

            // 制作真实的 Zip 压缩包
            using (var zipStream = new FileStream(zipPath, FileMode.Create))
            using (var zipArchive = new ZipArchive(zipStream, ZipArchiveMode.Create))
            {
                var entry = zipArchive.CreateEntry("documents/hello.txt");
                using var entryStream = entry.Open();
                entryStream.Write(originalBytes);
            }

            var archiveService = new ArchiveService();
            var engine = new WorkflowEngine(archiveService);

            var options = new WorkflowOptions
            {
                SourceDirectory = Path.Combine(tempDir, "source"),
                OutputDirectory = outDir,
                EnableExtract = true,
                EnableConvertImages = false,
                EnableConvertDocsToPdf = false,
                EnableSmartOrganize = false
            };

            var record = WorkflowEngine.CreateRunRecord(zipPath, options);
            var pauseController = new TaskPauseController();

            await engine.ExecuteRunAsync(record, options, pauseController, CancellationToken.None);

            Assert.Equal(ScheduledTaskState.Succeeded, record.OverallState);
            Assert.Equal(1.0, record.OverallProgress);

            // 校验解压得到的文件
            var extractedFile = Path.Combine(record.TaskSubdirectory, "documents", "hello.txt");
            Assert.True(File.Exists(extractedFile), $"解压文件应存在于: {extractedFile}");

            var extractedBytes = File.ReadAllBytes(extractedFile);
            var actualHash = ComputeSha256(extractedBytes);

            Assert.Equal(expectedHash, actualHash);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task ZipBomb_PreflightBlocksMassiveExpansion()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "UnZipTool_BombTest_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var zipPath = Path.Combine(tempDir, "bomb.zip");
            var payload = new byte[1024]; // 1 KB
            Array.Fill(payload, (byte)'A');

            using (var zipStream = new FileStream(zipPath, FileMode.Create))
            using (var zipArchive = new ZipArchive(zipStream, ZipArchiveMode.Create))
            {
                var entry = zipArchive.CreateEntry("bigfile.bin");
                using var entryStream = entry.Open();
                entryStream.Write(payload);
            }

            var archiveService = new ArchiveService();
            var engine = new WorkflowEngine(archiveService);

            // 安全上限设为 500 字节，小于解压后的 1024 字节
            var options = new WorkflowOptions
            {
                SourceDirectory = Path.Combine(tempDir, "source"),
                OutputDirectory = Path.Combine(tempDir, "out"),
                EnableExtract = true,
                MaxExpandedBytes = 500
            };

            var record = WorkflowEngine.CreateRunRecord(zipPath, options);
            var pauseController = new TaskPauseController();

            await engine.ExecuteRunAsync(record, options, pauseController, CancellationToken.None);

            Assert.Equal(ScheduledTaskState.Failed, record.OverallState);
            Assert.Equal(WorkflowStepState.Failed, record.Steps[0].State);
            Assert.Contains("超过了工作流安全上限", record.Steps[0].ErrorMessage);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task UnattendedEncryptedArchive_FailsWithoutPopup()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "UnZipTool_PassTest_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var fakeEncryptedPath = Path.Combine(tempDir, "protected.zip");
            File.WriteAllText(fakeEncryptedPath, "encrypted-zip-content");

            var archiveService = new EncryptedMockArchiveService();
            var engine = new WorkflowEngine(archiveService);

            var options = new WorkflowOptions
            {
                SourceDirectory = Path.Combine(tempDir, "source"),
                OutputDirectory = Path.Combine(tempDir, "out"),
                EnableExtract = true
            };

            var record = WorkflowEngine.CreateRunRecord(fakeEncryptedPath, options);
            var pauseController = new TaskPauseController();

            // 执行无人值守工作流
            await engine.ExecuteRunAsync(record, options, pauseController, CancellationToken.None);

            // 应明确报错且不挂起
            Assert.Equal(ScheduledTaskState.Failed, record.OverallState);
            Assert.Equal(WorkflowStepState.Failed, record.Steps[0].State);
            Assert.Contains("无人值守解压失败", record.Steps[0].ErrorMessage);
            Assert.Contains("不弹出交互提示", record.Steps[0].ErrorMessage);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void WorkflowStore_NeverPersistsPassword()
    {
        var options = new WorkflowOptions
        {
            SourceDirectory = "C:\\Watch",
            OutputDirectory = "C:\\Target",
            EnableExtract = true,
            EnableConvertImages = true
        };

        var json = System.Text.Json.JsonSerializer.Serialize(options);

        // 严格断言：序列化后的 JSON 绝对不包含 password 关键字
        Assert.DoesNotContain("password", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("passwd", json, StringComparison.OrdinalIgnoreCase);
    }
}

using UnZipTool.Core.Automation;
using UnZipTool.Core.Services;

namespace UnZipTool.Tests;

public sealed class WorkflowMonitorTests
{
    private sealed class MonitorMockArchiveService : IArchiveService
    {
        public bool IsSupportedFile(string filePath) => filePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
        public IReadOnlyList<UnZipTool.Core.Models.ArchiveEntryInfo> OpenArchive(string path, string? password = null) => [];
        public Task ExtractToDirectoryAsync(string archivePath, string destDir, IProgress<double>? progress = null, CancellationToken cancellationToken = default, string? password = null) => Task.CompletedTask;
        public Task ExtractEntryAsync(string archivePath, string entryKey, string destFilePath, CancellationToken cancellationToken = default, string? password = null) => Task.CompletedTask;
        public Task ExtractEntriesAsync(string archivePath, string destDir, IReadOnlyCollection<string> entryKeys, IProgress<double>? progress = null, CancellationToken cancellationToken = default, string? password = null) => Task.CompletedTask;
    }

    [Fact]
    public void Validate_RejectsSelfAndNestedMonitoringLoops()
    {
        var temp = Path.GetTempPath();
        var baseDir = Path.Combine(temp, "UnZipTool_WatchLoopTest");
        var subDir = Path.Combine(baseDir, "nested_output");

        // 相同目录：拒绝
        var sameDirOpts = new WorkflowOptions
        {
            SourceDirectory = baseDir,
            OutputDirectory = baseDir
        };
        var (sameValid, sameErr) = sameDirOpts.Validate();
        Assert.False(sameValid);
        Assert.Contains("以防循环触发", sameErr);

        // 输出目录位于监控目录子路径：拒绝
        var nestedOutOpts = new WorkflowOptions
        {
            SourceDirectory = baseDir,
            OutputDirectory = subDir
        };
        var (nestedOutValid, _) = nestedOutOpts.Validate();
        Assert.False(nestedOutValid);

        // 监控目录位于输出目录子路径：拒绝
        var nestedInOpts = new WorkflowOptions
        {
            SourceDirectory = subDir,
            OutputDirectory = baseDir
        };
        var (nestedInValid, _) = nestedInOpts.Validate();
        Assert.False(nestedInValid);

        // 彼此独立目录：通过
        var distinctOpts = new WorkflowOptions
        {
            SourceDirectory = Path.Combine(temp, "watch_source"),
            OutputDirectory = Path.Combine(temp, "watch_target")
        };
        var (distinctValid, _) = distinctOpts.Validate();
        Assert.True(distinctValid);
    }

    [Fact]
    public void SettleTime_BlocksUnsettledFilesUntilMatured()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "UnZipTool_SettleTest_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var archiveService = new MonitorMockArchiveService();
            using var monitor = new WorkflowFolderMonitor(archiveService, Path.Combine(tempDir, "processed.json"));

            var options = new WorkflowOptions
            {
                SourceDirectory = tempDir,
                OutputDirectory = Path.Combine(Path.GetTempPath(), "target_" + Guid.NewGuid().ToString("N")),
                SettleSeconds = 10
            };
            monitor.UpdateOptions(options);

            var filePath = Path.Combine(tempDir, "incoming.zip");
            File.WriteAllText(filePath, "zip content");
            var writeTime = DateTime.UtcNow;
            File.SetLastWriteTimeUtc(filePath, writeTime);

            // 当时间紧贴写入时间时（不足10秒）：不就绪
            var pendingImmediate = monitor.ScanPendingNow(writeTime.AddSeconds(2));
            Assert.DoesNotContain(filePath, pendingImmediate);

            // 当时间推移超过10秒时：就绪
            var pendingMatured = monitor.ScanPendingNow(writeTime.AddSeconds(12));
            Assert.Contains(filePath, pendingMatured);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void DeduplicationLedger_PreventsDuplicateProcessingOfSameArchive()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "UnZipTool_DedupTest_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var archiveService = new MonitorMockArchiveService();
            using var monitor = new WorkflowFolderMonitor(archiveService, Path.Combine(tempDir, "processed.json"));

            var options = new WorkflowOptions
            {
                SourceDirectory = tempDir,
                OutputDirectory = Path.Combine(Path.GetTempPath(), "target_" + Guid.NewGuid().ToString("N")),
                SettleSeconds = 1
            };
            monitor.UpdateOptions(options);

            var filePath = Path.Combine(tempDir, "archive.zip");
            File.WriteAllText(filePath, "test payload");

            Assert.False(monitor.IsAlreadyProcessed(filePath));

            // 初次扫描发现文件
            Assert.Empty(monitor.ScanPendingNow(DateTime.UtcNow));
            var firstScan = monitor.ScanPendingNow(DateTime.UtcNow.AddMinutes(1));
            Assert.Contains(filePath, firstScan);

            // 标记为已处理
            monitor.MarkProcessed(filePath);
            Assert.True(monitor.IsAlreadyProcessed(filePath));

            // 二次扫描：去重台账拦截，不再重复触发！
            var secondScan = monitor.ScanPendingNow(DateTime.UtcNow.AddMinutes(2));
            Assert.DoesNotContain(filePath, secondScan);

            // 如果文件内容或时间被修改，去重台账识别为新文件
            File.WriteAllText(filePath, "new updated payload content");
            File.SetLastWriteTimeUtc(filePath, DateTime.UtcNow.AddMinutes(5));

            Assert.False(monitor.IsAlreadyProcessed(filePath));
            Assert.Empty(monitor.ScanPendingNow(DateTime.UtcNow.AddMinutes(5)));
            var thirdScan = monitor.ScanPendingNow(DateTime.UtcNow.AddMinutes(6));
            Assert.Contains(filePath, thirdScan);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }
}

using UnZipTool.Core.Automation;

using UnZipTool.Core.Models;
using UnZipTool.Core.Scheduling;
using UnZipTool.Core.Services;

namespace UnZipTool.Tests;

public sealed class WorkflowPipelineTests
{
    private sealed class PipelineMockArchiveService : IArchiveService
    {
        public int ExtractCallCount { get; private set; }
        public bool ShouldFail { get; set; }

        public bool IsSupportedFile(string filePath) => true;
        public IReadOnlyList<ArchiveEntryInfo> OpenArchive(string path, string? password = null)
        {
            return
            [
                new ArchiveEntryInfo("test.txt", 100, 50, DateTimeOffset.Now)
            ];
        }

        public Task ExtractToDirectoryAsync(string archivePath, string destDir, IProgress<double>? progress = null, CancellationToken cancellationToken = default, string? password = null)
        {
            ExtractCallCount++;
            if (ShouldFail)
            {
                throw new InvalidOperationException("模拟解压失败");
            }

            Directory.CreateDirectory(destDir);
            File.WriteAllText(Path.Combine(destDir, "test.txt"), "extracted content");
            progress?.Report(1.0);
            return Task.CompletedTask;
        }

        public Task ExtractEntryAsync(string archivePath, string entryKey, string destFilePath, CancellationToken cancellationToken = default, string? password = null) => Task.CompletedTask;
        public Task ExtractEntriesAsync(string archivePath, string destDir, IReadOnlyCollection<string> entryKeys, IProgress<double>? progress = null, CancellationToken cancellationToken = default, string? password = null) => Task.CompletedTask;
    }

    [Fact]
    public async Task Pipeline_StepFailure_BlocksDownstreamSteps()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "UnZipTool_PipeBlock_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {

            var archiveService = new PipelineMockArchiveService { ShouldFail = true };
            var engine = new WorkflowEngine(archiveService);

            var archivePath = Path.Combine(tempDir, "sample.zip");
            File.WriteAllText(archivePath, "dummy-zip");

            var options = new WorkflowOptions
            {
                SourceDirectory = Path.Combine(tempDir, "source"),
                OutputDirectory = Path.Combine(tempDir, "out"),
                EnableExtract = true,
                EnableConvertImages = true,
                EnableConvertDocsToPdf = true,
                EnableSmartOrganize = true
            };

            var record = WorkflowEngine.CreateRunRecord(archivePath, options);
            Assert.Equal(4, record.Steps.Count);

            var pauseController = new TaskPauseController();
            await engine.ExecuteRunAsync(record, options, pauseController, CancellationToken.None);

            // 第一步失败
            Assert.Equal(WorkflowStepState.Failed, record.Steps[0].State);
            Assert.Contains("模拟解压失败", record.Steps[0].ErrorMessage);

            // 后续所有步骤均被阻断跳过
            Assert.Equal(WorkflowStepState.Skipped, record.Steps[1].State);
            Assert.Equal(WorkflowStepState.Skipped, record.Steps[2].State);
            Assert.Equal(WorkflowStepState.Skipped, record.Steps[3].State);

            Assert.Equal(ScheduledTaskState.Failed, record.OverallState);
            Assert.Contains("步骤失败", record.OverallStateText);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task Pipeline_Retry_SkipsAlreadySucceededSteps()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "UnZipTool_PipeRetry_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {

            var archiveService = new PipelineMockArchiveService { ShouldFail = false };
            var engine = new WorkflowEngine(archiveService);

            var archivePath = Path.Combine(tempDir, "sample.zip");
            File.WriteAllText(archivePath, "dummy-zip");

            var options = new WorkflowOptions
            {
                SourceDirectory = Path.Combine(tempDir, "source"),
                OutputDirectory = Path.Combine(tempDir, "out"),
                EnableExtract = true,
                EnableSmartOrganize = true
            };

            var record = WorkflowEngine.CreateRunRecord(archivePath, options);
            Assert.Equal(2, record.Steps.Count);

            // 模拟第一步（解压）已经成功，第二步待执行
            Directory.CreateDirectory(record.TaskSubdirectory);
            record.Steps[0].State = WorkflowStepState.Succeeded;
            record.Steps[0].Progress = 1.0;
            record.Steps[0].StateText = "已完成 (前序已成功)";

            var pauseController = new TaskPauseController();
            await engine.ExecuteRunAsync(record, options, pauseController, CancellationToken.None);

            // 核心保障：第一步绝对不重复执行（ExtractCallCount 保持为 0）
            Assert.Equal(0, archiveService.ExtractCallCount);

            // 第二步成功执行
            Assert.Equal(WorkflowStepState.Succeeded, record.Steps[1].State);
            Assert.Equal(ScheduledTaskState.Succeeded, record.OverallState);
            Assert.Equal(1.0, record.OverallProgress);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task Pipeline_CancellationBetweenSteps_HaltsStartingNewSteps()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "UnZipTool_PipeCancel_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {

            var archiveService = new PipelineMockArchiveService { ShouldFail = false };
            var engine = new WorkflowEngine(archiveService);

            var archivePath = Path.Combine(tempDir, "sample.zip");
            File.WriteAllText(archivePath, "dummy-zip");

            var options = new WorkflowOptions
            {
                SourceDirectory = Path.Combine(tempDir, "source"),
                OutputDirectory = Path.Combine(tempDir, "out"),
                EnableExtract = true,
                EnableSmartOrganize = true
            };

            var record = WorkflowEngine.CreateRunRecord(archivePath, options);

            record.Steps[0].State = WorkflowStepState.Succeeded;
            using var canceled = new CancellationTokenSource();
            canceled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                engine.ExecuteRunAsync(record, options, new TaskPauseController(), canceled.Token));
            Assert.Equal(WorkflowStepState.Succeeded, record.Steps[0].State);
            Assert.Null(record.Steps[1].StartedAt);
            Assert.Equal(ScheduledTaskState.Canceled, record.OverallState);
            Assert.NotNull(record.FinishedAt);
            Assert.False(Directory.Exists(record.TaskSubdirectory));
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }
}

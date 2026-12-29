
using UnZipTool.Core.Scheduling;
using UnZipTool.Core.Services;

namespace UnZipTool.Tests;

public sealed class TaskLifecycleTests
{
    private sealed class MockArchiveService(Action? onExtract = null) : IArchiveService
    {
        public bool IsSupportedFile(string filePath) => true;
        public IReadOnlyList<UnZipTool.Core.Models.ArchiveEntryInfo> OpenArchive(string path, string? password = null) => [];
        public Task ExtractToDirectoryAsync(string archivePath, string destDir, IProgress<double>? progress = null, CancellationToken cancellationToken = default, string? password = null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            onExtract?.Invoke();
            Directory.CreateDirectory(destDir);
            progress?.Report(1.0);
            return Task.CompletedTask;
        }
        public Task ExtractEntryAsync(string archivePath, string entryKey, string destFilePath, CancellationToken cancellationToken = default, string? password = null) => Task.CompletedTask;
        public Task ExtractEntriesAsync(string archivePath, string destDir, IReadOnlyCollection<string> entryKeys, IProgress<double>? progress = null, CancellationToken cancellationToken = default, string? password = null) => Task.CompletedTask;
    }

    [Fact]
    public void MonotonicProgress_NeverRegresses()
    {
        var snapshot = new TaskInputSnapshot(ScheduledTaskKind.Extract, ["test.zip"], "C:\\out");
        var task = new ScheduledTaskItem("id1", "测试任务", snapshot);

        Assert.Equal(0.0, task.Progress);

        task.ReportProgress(0.25);
        Assert.Equal(0.25, task.Progress);

        // 回退值被忽略
        task.ReportProgress(0.10);
        Assert.Equal(0.25, task.Progress);

        task.ReportProgress(0.75);
        Assert.Equal(0.75, task.Progress);

        // 超界值截断为 1.0
        task.ReportProgress(1.50);
        Assert.Equal(1.0, task.Progress);

        task.ReportProgress(0.90);
        Assert.Equal(1.0, task.Progress);
    }

    [Fact]
    public async Task PauseController_BlocksAtBoundaryUntilResumed()
    {
        var controller = new TaskPauseController();
        var pausedCalled = false;

        controller.RequestPause();
        Assert.True(controller.IsPauseRequested);

        var checkTask = Task.Run(async () =>
        {
            await controller.CheckBoundaryAsync(() => { pausedCalled = true; });
        });

        // 给一小段等待，确认 pausedCalled 被触发，且 checkTask 仍在挂起等待
        await Task.Delay(100);
        Assert.True(pausedCalled);
        Assert.False(checkTask.IsCompleted);

        // 恢复执行
        controller.Resume();
        await checkTask.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.True(checkTask.IsCompletedSuccessfully);
        Assert.False(controller.IsPauseRequested);
    }

    [Fact]
    public async Task TaskCancellation_CancelsPromptly()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "UnZipTool_CancelTest_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {

            var slowArchive = new MockArchiveService(onExtract: () => Thread.Sleep(2000));
            using var scheduler = new CrossModeTaskScheduler(slowArchive);

            var snapshot = new TaskInputSnapshot(ScheduledTaskKind.Extract, ["source.zip"], Path.Combine(tempDir, "out"));
            var task = new ScheduledTaskItem("cancel-task", "可取消任务", snapshot);

            scheduler.Enqueue(task);

            // 等待开始后发起取消
            var start = DateTime.UtcNow;
            while (task.State == ScheduledTaskState.Queued && DateTime.UtcNow - start < TimeSpan.FromSeconds(2))
            {
                await Task.Delay(20);
            }

            task.Cancel();

            var cancelWait = DateTime.UtcNow;
            while (task.State != ScheduledTaskState.Canceled && DateTime.UtcNow - cancelWait < TimeSpan.FromSeconds(3))
            {
                await Task.Delay(50);
            }

            Assert.Equal(ScheduledTaskState.Canceled, task.State);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task TaskFailure_NeverDeletesPreExistingUserFiles()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "UnZipTool_SafeFail_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            // 用户源文件和目标已有文件
            var sourceFile = Path.Combine(tempDir, "user_precious_data.zip");
            File.WriteAllText(sourceFile, "precious original archive data");

            var destDir = Path.Combine(tempDir, "dest");
            Directory.CreateDirectory(destDir);
            var preExistingFile = Path.Combine(destDir, "important_document.txt");
            File.WriteAllText(preExistingFile, "important existing doc");

            var failingArchive = new MockArchiveService(onExtract: () => throw new InvalidOperationException("模拟解压引擎内部异常"));

            using var scheduler = new CrossModeTaskScheduler(failingArchive);

            var snapshot = new TaskInputSnapshot(ScheduledTaskKind.Extract, [sourceFile], destDir);
            var task = new ScheduledTaskItem("fail-task", "失败测试任务", snapshot);

            scheduler.Enqueue(task);

            var start = DateTime.UtcNow;
            while (task.State is ScheduledTaskState.Queued or ScheduledTaskState.Running && DateTime.UtcNow - start < TimeSpan.FromSeconds(3))
            {
                await Task.Delay(50);
            }

            Assert.Equal(ScheduledTaskState.Failed, task.State);
            Assert.Contains("输出已存在", task.ErrorMessage); // Refuse before the engine can touch user files.

            // 核心保障验证：用户的源文件和目标目录中原有的重要文件绝对不能被删除或篡改！
            Assert.True(File.Exists(sourceFile), "用户源文件被错误删除了！");
            Assert.Equal("precious original archive data", File.ReadAllText(sourceFile));

            Assert.True(File.Exists(preExistingFile), "目标目录已有的用户预存文件被错误删除了！");
            Assert.Equal("important existing doc", File.ReadAllText(preExistingFile));
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }
}


using UnZipTool.Core.Scheduling;
using UnZipTool.Core.Services;

namespace UnZipTool.Tests;

public class SchedulerConcurrencyTests
{
    private sealed class DelayedArchiveService(TimeSpan delay, Action onRunning, Action onFinished) : IArchiveService
    {
        public bool IsSupportedFile(string filePath) => true;
        public IReadOnlyList<UnZipTool.Core.Models.ArchiveEntryInfo> OpenArchive(string path, string? password = null) => [];
        public async Task ExtractToDirectoryAsync(string archivePath, string destDir, IProgress<double>? progress = null, CancellationToken cancellationToken = default, string? password = null)
        {
            onRunning();
            try
            {
                await Task.Delay(delay, cancellationToken);
            }
            finally
            {
                onFinished();
            }
        }
        public Task ExtractEntryAsync(string archivePath, string entryKey, string destFilePath, CancellationToken cancellationToken = default, string? password = null) => Task.CompletedTask;
        public Task ExtractEntriesAsync(string archivePath, string destDir, IReadOnlyCollection<string> entryKeys, IProgress<double>? progress = null, CancellationToken cancellationToken = default, string? password = null) => Task.CompletedTask;
    }

    [Theory]
    [InlineData(1, 1, 1)]   // 1 核: max(1, 0) = 1 => 默认 1, 上限 1
    [InlineData(2, 1, 1)]   // 2 核: max(1, 1) = 1 => 默认 1, 上限 1
    [InlineData(3, 2, 2)]   // 3 核: max(1, 2) = 2 => 默认 2, 上限 2
    [InlineData(4, 2, 3)]   // 4 核: max(1, 3) = 3 => 默认 2, 上限 3
    [InlineData(8, 2, 4)]   // 8 核: max(1, 7) = 7 => 默认 2, 上限 4
    [InlineData(16, 2, 4)]  // 16 核: max(1, 15) = 15 => 默认 2, 上限 4
    public void ConcurrencyFormula_MatchesSpecifications(int cpu, int expectedDefault, int expectedMax)
    {
        var def = TaskConcurrencyPolicy.ComputeDefaultConcurrency(cpu);
        var max = TaskConcurrencyPolicy.ComputeMaxConcurrency(cpu);
        var min = TaskConcurrencyPolicy.ComputeMinConcurrency();

        Assert.Equal(expectedDefault, def);
        Assert.Equal(expectedMax, max);
        Assert.Equal(1, min);

        // Clamp 校验
        Assert.Equal(1, TaskConcurrencyPolicy.Clamp(0, cpu));
        Assert.Equal(expectedMax, TaskConcurrencyPolicy.Clamp(99, cpu));
    }

    [Fact]
    public async Task RuntimeConcurrency_NeverExceedsLimit()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "UnZipTool_ConcTest_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {

            var active = 0;
            var peak = 0;
            var lockObj = new object();

            var archiveService = new DelayedArchiveService(
                TimeSpan.FromMilliseconds(150),
                onRunning: () =>
                {
                    lock (lockObj)
                    {
                        active++;
                        if (active > peak) peak = active;
                    }
                },
                onFinished: () =>
                {
                    lock (lockObj)
                    {
                        active--;
                    }
                });

            // 并发限制设置为 2
            using var scheduler = new CrossModeTaskScheduler(archiveService, concurrencyLimit: 2);

            var tasks = new List<ScheduledTaskItem>();
            for (var i = 0; i < 5; i++)
            {
                var snapshot = new TaskInputSnapshot(
                    ScheduledTaskKind.Extract,
                    [$"source_{i}.zip"],
                    Path.Combine(tempDir, $"dest_{i}")); // 互不冲突的目标路径
                var item = new ScheduledTaskItem($"t{i}", $"任务{i}", snapshot);
                tasks.Add(item);
                scheduler.Enqueue(item);
            }

            var start = DateTime.UtcNow;
            while (tasks.Any(t => t.State is ScheduledTaskState.Queued or ScheduledTaskState.Running)
                   && DateTime.UtcNow - start < TimeSpan.FromSeconds(5))
            {
                await Task.Delay(50);
            }

            Assert.All(tasks, t => Assert.Equal(ScheduledTaskState.Succeeded, t.State));
            Assert.True(peak <= 2, $"峰值并发数 {peak} 不应超过限制 2");
            Assert.True(peak >= 1, "峰值并发数应至少为 1");
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }
}

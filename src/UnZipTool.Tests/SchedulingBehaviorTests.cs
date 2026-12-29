using UnZipTool.Core.Models;
using UnZipTool.Core.Services;
using UnZipTool.Core.Scheduling;
namespace UnZipTool.Tests;

public sealed class SchedulingBehaviorTests
{
    [Fact]
    public async Task RetryCannotOverlapAnEngineStillFinishingCancellation()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        try
        {

            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var scheduler = new CrossModeTaskScheduler(new ControlledArchive((_, _, _) => release.Task), concurrencyLimit: 1);
            var item = Item(root, "finishing"); scheduler.Enqueue(item);
            await Until(() => item.State == ScheduledTaskState.Running);
            item.Cancel();
            try { await Assert.ThrowsAsync<InvalidOperationException>(() => scheduler.RetryAsync(item.Id)); }
            finally { release.TrySetResult(); }
            await Until(() => item.State == ScheduledTaskState.Canceled && scheduler.RunningTaskCount == 0);
        }
        finally { Directory.Delete(root, true); }
    }
    private sealed class ControlledArchive(Func<string, IProgress<double>?, CancellationToken, Task> execute) : IArchiveService
    {
        public bool IsSupportedFile(string path) => true;
        public IReadOnlyList<ArchiveEntryInfo> OpenArchive(string path, string? password = null) => [];
        public Task ExtractToDirectoryAsync(string path, string dest, IProgress<double>? progress = null, CancellationToken cancellationToken = default, string? password = null) => execute(path, progress, cancellationToken);
        public Task ExtractEntryAsync(string a, string b, string c, CancellationToken cancellationToken = default, string? password = null) => Task.CompletedTask;
        public Task ExtractEntriesAsync(string a, string b, IReadOnlyCollection<string> c, IProgress<double>? progress = null, CancellationToken cancellationToken = default, string? password = null) => Task.CompletedTask;
    }
    private static async Task Until(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!condition()) await Task.Delay(10, timeout.Token);
    }
    private static ScheduledTaskItem Item(string root, string id) => new(id, id,
        new TaskInputSnapshot(ScheduledTaskKind.Extract, [id], Path.Combine(root, id)));

    [Fact]
    public async Task PausedQueueDoesNotBlockOtherTasksAndCanceledItemCanRetry()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {

            var count = 0;
            using var scheduler = new CrossModeTaskScheduler(new ControlledArchive((_, _, _) => { Interlocked.Increment(ref count); return Task.CompletedTask; }), concurrencyLimit: 1);
            var paused = Item(root, "paused"); paused.RequestPause(); scheduler.Enqueue(paused);
            var other = Item(root, "other"); scheduler.Enqueue(other);
            await Until(() => other.State == ScheduledTaskState.Succeeded);
            Assert.Equal(ScheduledTaskState.Paused, paused.State);
            scheduler.Cancel(paused.Id);
            Assert.Equal(ScheduledTaskState.Canceled, paused.State);
            await scheduler.RetryAsync(paused.Id);
            await Until(() => paused.State == ScheduledTaskState.Succeeded);
            Assert.Equal(2, count);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task LoweringConcurrencyPreventsAnotherStartUntilActiveCountDrops()
    {
        if (TaskConcurrencyPolicy.MaxConcurrency < 2) return;
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        try
        {

            var gates = new Dictionary<string, TaskCompletionSource> {
                ["first"] = new(TaskCreationOptions.RunContinuationsAsynchronously),
                ["second"] = new(TaskCreationOptions.RunContinuationsAsynchronously),
                ["third"] = new(TaskCreationOptions.RunContinuationsAsynchronously) };
            using var scheduler = new CrossModeTaskScheduler(new ControlledArchive((id, _, ct) => gates[id].Task.WaitAsync(ct)), concurrencyLimit: 2);
            var first = Item(root, "first"); var second = Item(root, "second"); var third = Item(root, "third");
            scheduler.Enqueue(first); scheduler.Enqueue(second);
            await Until(() => first.State == ScheduledTaskState.Running && second.State == ScheduledTaskState.Running);
            scheduler.ConcurrencyLimit = 1; scheduler.Enqueue(third);
            gates["first"].SetResult(); await Until(() => first.State == ScheduledTaskState.Succeeded);
            await Task.Delay(120); Assert.Equal(ScheduledTaskState.Queued, third.State);
            gates["second"].SetResult(); await Until(() => third.State == ScheduledTaskState.Running);
            gates["third"].SetResult(); await Until(() => third.State == ScheduledTaskState.Succeeded);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task EnginePercentageIsNormalizedAndExistingDestinationIsPreserved()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        try
        {

            var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var proceed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var scheduler = new CrossModeTaskScheduler(new ControlledArchive(async (_, progress, ct) => { progress!.Report(25); reached.SetResult(); await proceed.Task.WaitAsync(ct); }), concurrencyLimit: 1);
            var item = Item(root, "progress"); scheduler.Enqueue(item); await reached.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal(.25, item.Progress); proceed.SetResult(); await Until(() => item.State == ScheduledTaskState.Succeeded);
            var existing = Item(root, "existing"); Directory.CreateDirectory(existing.Input.DestinationPath);
            var retained = Path.Combine(existing.Input.DestinationPath, "keep.txt"); File.WriteAllText(retained, "keep");
            scheduler.Enqueue(existing); await Until(() => existing.State == ScheduledTaskState.Failed);
            Assert.Equal("keep", File.ReadAllText(retained));
        }
        finally { Directory.Delete(root, true); }
    }
}

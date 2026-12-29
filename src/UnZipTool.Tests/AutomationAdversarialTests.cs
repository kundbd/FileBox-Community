using UnZipTool.Core.Scheduling;

namespace UnZipTool.Tests;

public sealed class AutomationAdversarialTests
{
    [Fact]
    public void VolumeRootConflictsWithEveryChild()
    {
        var root = Path.GetPathRoot(Path.GetFullPath(Path.GetTempPath()))!;
        Assert.True(OutputLockRegistry.PathsConflict(root, Path.Combine(root, "filebox-output")));
        Assert.True(OutputLockRegistry.PathsConflict(Path.Combine(root, "filebox-output"), root));
        Assert.False(OutputLockRegistry.PathsConflict(Path.Combine(root, "foo"), Path.Combine(root, "foobar")));
    }

    [Fact]
    public void TaskSnapshotDoesNotObserveCallerMutations()
    {
        var sources = new List<string> { "original.zip" };
        var parameters = new Dictionary<string, string> { ["format"] = "zip" };
        var task = new ScheduledTaskItem("immutable-test", "test",
            new TaskInputSnapshot(ScheduledTaskKind.Extract, sources, Path.GetTempPath(), parameters));
        sources[0] = "different.zip";
        parameters["format"] = "rar";
        Assert.Equal("original.zip", task.Input.SourcePaths[0]);
        Assert.Equal("zip", task.Input.Parameters!["format"]);
    }

    [Fact]
    public async Task ReleasingParentWakesAllNonConflictingChildren()
    {
        var registry = new OutputLockRegistry();
        var parent = Path.Combine(Path.GetTempPath(), "filebox-lock-" + Guid.NewGuid().ToString("N"));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var held = await registry.AcquireLockAsync(parent, "parent", cancellation.Token);
        var first = registry.AcquireLockAsync(Path.Combine(parent, "a"), "a", cancellation.Token);
        var second = registry.AcquireLockAsync(Path.Combine(parent, "b"), "b", cancellation.Token);
        held.Dispose();
        IDisposable? firstLock = null;
        IDisposable? secondLock = null;
        try
        {
            firstLock = await first.WaitAsync(TimeSpan.FromSeconds(2));
            secondLock = await second.WaitAsync(TimeSpan.FromSeconds(2));
        }
        finally
        {
            firstLock?.Dispose();
            secondLock?.Dispose();
            cancellation.Cancel();
        }
    }
}

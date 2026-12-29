using UnZipTool.Core.Scheduling;

namespace UnZipTool.Tests;

public sealed class OutputLockTests
{
    [Fact]
    public void SamePath_ConflictsAndRejectsSecondAcquisition()
    {
        var registry = new OutputLockRegistry();
        var path = Path.Combine(Path.GetTempPath(), "UnZipTool_Lock_" + Guid.NewGuid().ToString("N"));

        var ok1 = registry.TryAcquireLock(path, "task-1", out var releaser1, out var conflictId1, out var conflictPath1);
        Assert.True(ok1);
        Assert.NotNull(releaser1);
        Assert.Null(conflictId1);
        Assert.Null(conflictPath1);

        var ok2 = registry.TryAcquireLock(path, "task-2", out var releaser2, out var conflictId2, out var conflictPath2);
        Assert.False(ok2);
        Assert.Null(releaser2);
        Assert.Equal("task-1", conflictId2);
        Assert.Equal(OutputLockRegistry.NormalizePath(path), conflictPath2);

        releaser1!.Dispose();

        var ok3 = registry.TryAcquireLock(path, "task-2", out var releaser3, out _, out _);
        Assert.True(ok3);
        Assert.NotNull(releaser3);
        releaser3!.Dispose();
    }

    [Fact]
    public async Task NestedPaths_ConflictInBothDirections()
    {
        var registry = new OutputLockRegistry();
        var parent = Path.Combine(Path.GetTempPath(), "UnZipTool_Parent_" + Guid.NewGuid().ToString("N"));
        var child = Path.Combine(parent, "subfolder", "nested");

        // 父目录先锁，子目录被阻断
        using (var parentLock = await registry.AcquireLockAsync(parent, "task-parent"))
        {
            Assert.True(registry.HasConflict(child, out var cId, out var cPath));
            Assert.Equal("task-parent", cId);
            Assert.Equal(OutputLockRegistry.NormalizePath(parent), cPath);

            var okChild = registry.TryAcquireLock(child, "task-child", out var childLock, out _, out _);
            Assert.False(okChild);
            Assert.Null(childLock);
        }

        // 子目录先锁，父目录被阻断
        using (var childLock = await registry.AcquireLockAsync(child, "task-child"))
        {
            Assert.True(registry.HasConflict(parent, out var pId, out var pPath));
            Assert.Equal("task-child", pId);
            Assert.Equal(OutputLockRegistry.NormalizePath(child), pPath);

            var okParent = registry.TryAcquireLock(parent, "task-parent", out var parentLock, out _, out _);
            Assert.False(okParent);
            Assert.Null(parentLock);
        }
    }

    [Fact]
    public async Task SiblingAndPrefixOverlaps_DoNotConflict()
    {
        var registry = new OutputLockRegistry();
        var baseDir = Path.Combine(Path.GetTempPath(), "UnZipTool_Sibling_" + Guid.NewGuid().ToString("N"));
        var pathA = Path.Combine(baseDir, "report");
        var pathB = Path.Combine(baseDir, "report_archive"); // 前缀相同但不是父子目录
        var pathC = Path.Combine(baseDir, "data");

        using var lockA = await registry.AcquireLockAsync(pathA, "task-A");
        using var lockB = await registry.AcquireLockAsync(pathB, "task-B");
        using var lockC = await registry.AcquireLockAsync(pathC, "task-C");

        Assert.NotNull(lockA);
        Assert.NotNull(lockB);
        Assert.NotNull(lockC);
    }

    [Fact]
    public void Normalization_HandlesSlashesAndCase()
    {
        var temp = Path.GetTempPath();
        var p1 = Path.Combine(temp, "AbCdE") + "/";
        var p2 = Path.Combine(temp, "ABCDE") + "\\";

        Assert.True(OutputLockRegistry.PathsConflict(p1, p2));
        Assert.Equal(OutputLockRegistry.NormalizePath(p1), OutputLockRegistry.NormalizePath(p2), ignoreCase: true);
    }

    [Fact]
    public async Task Waiter_ReceivesLockOnReleaseOrCancelsCleanly()
    {
        var registry = new OutputLockRegistry();
        var path = Path.Combine(Path.GetTempPath(), "UnZipTool_Wait_" + Guid.NewGuid().ToString("N"));

        var lock1 = await registry.AcquireLockAsync(path, "task-1");

        // 任务2异步等待
        var waitTask2 = registry.AcquireLockAsync(path, "task-2");
        Assert.False(waitTask2.IsCompleted);

        // 任务3等待但被取消
        using var cts = new CancellationTokenSource();
        var waitTask3 = registry.AcquireLockAsync(path, "task-3", cts.Token);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waitTask3);

        // 释放任务1后，任务2成功获取锁
        lock1.Dispose();
        var lock2 = await waitTask2.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.NotNull(lock2);

        // 重复释放不抛异常
        lock1.Dispose();
        lock2.Dispose();
    }
}

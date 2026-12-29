using System.IO;

namespace UnZipTool.Core.Scheduling;

/// <summary>
/// 输出目录锁管理器：防止相同目标路径或相互嵌套的目标路径发生并发写冲突。
/// </summary>
public sealed class OutputLockRegistry
{
    private readonly object _sync = new();
    private readonly Dictionary<string, ActiveLockEntry> _activeLocks = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<LockWaiter> _waiters = [];

    private sealed record ActiveLockEntry(string NormalizedPath, string TaskId, int LockCount);

    private sealed class LockWaiter(string normalizedPath, string taskId, TaskCompletionSource<IDisposable> tcs, CancellationToken ct)
    {
        public string NormalizedPath { get; } = normalizedPath;
        public string TaskId { get; } = taskId;
        public TaskCompletionSource<IDisposable> Tcs { get; } = tcs;
        public CancellationToken CancellationToken { get; } = ct;
    }

    private sealed class LockReleaser(OutputLockRegistry registry, string normalizedPath, string taskId) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                registry.Release(normalizedPath, taskId);
            }
        }
    }

    /// <summary>
    /// 标准化路径（去除末尾分隔符，转为完整规范路径）。
    /// </summary>
    public static string NormalizePath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }

    /// <summary>
    /// 判断两个路径是否冲突（相同或互为父子嵌套目录）。
    /// </summary>
    public static bool PathsConflict(string pathA, string pathB)
    {
        var normA = NormalizePath(pathA);
        var normB = NormalizePath(pathB);

        if (string.IsNullOrEmpty(normA) || string.IsNullOrEmpty(normB)) return false;

        if (string.Equals(normA, normB, StringComparison.OrdinalIgnoreCase)) return true;

        var prefixA = Path.EndsInDirectorySeparator(normA) ? normA : normA + Path.DirectorySeparatorChar;
        var prefixB = Path.EndsInDirectorySeparator(normB) ? normB : normB + Path.DirectorySeparatorChar;

        if (normA.StartsWith(prefixB, StringComparison.OrdinalIgnoreCase)) return true;
        if (normB.StartsWith(prefixA, StringComparison.OrdinalIgnoreCase)) return true;

        return false;
    }

    /// <summary>
    /// 检查指定路径是否正处于锁定冲突中。
    /// </summary>
    public bool HasConflict(string path, out string? conflictingTaskId, out string? conflictingPath)
    {
        var normalized = NormalizePath(path);
        lock (_sync)
        {
            foreach (var entry in _activeLocks.Values)
            {
                if (PathsConflict(normalized, entry.NormalizedPath))
                {
                    conflictingTaskId = entry.TaskId;
                    conflictingPath = entry.NormalizedPath;
                    return true;
                }
            }
        }

        conflictingTaskId = null;
        conflictingPath = null;
        return false;
    }

    /// <summary>
    /// 尝试立即获取输出锁。
    /// </summary>
    public bool TryAcquireLock(
        string path,
        string taskId,
        out IDisposable? releaser,
        out string? conflictingTaskId,
        out string? conflictingPath)
    {
        var normalized = NormalizePath(path);
        if (string.IsNullOrEmpty(normalized))
        {
            releaser = null;
            conflictingTaskId = null;
            conflictingPath = null;
            return false;
        }

        lock (_sync)
        {
            foreach (var entry in _activeLocks.Values)
            {
                if (PathsConflict(normalized, entry.NormalizedPath))
                {
                    releaser = null;
                    conflictingTaskId = entry.TaskId;
                    conflictingPath = entry.NormalizedPath;
                    return false;
                }
            }

            _activeLocks[normalized] = new ActiveLockEntry(normalized, taskId, 1);
            releaser = new LockReleaser(this, normalized, taskId);
            conflictingTaskId = null;
            conflictingPath = null;
            return true;
        }
    }

    /// <summary>
    /// 异步获取输出锁；如果发生冲突则等待，直到锁释放或被取消。
    /// </summary>
    public Task<IDisposable> AcquireLockAsync(string path, string taskId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var normalized = NormalizePath(path);

        lock (_sync)
        {
            if (TryAcquireLock(normalized, taskId, out var releaser, out _, out _))
            {
                return Task.FromResult(releaser!);
            }

            var tcs = new TaskCompletionSource<IDisposable>(TaskCreationOptions.RunContinuationsAsynchronously);
            var waiter = new LockWaiter(normalized, taskId, tcs, cancellationToken);
            _waiters.Add(waiter);

            if (cancellationToken.CanBeCanceled)
            {
                cancellationToken.Register(() =>
                {
                    lock (_sync)
                    {
                        if (_waiters.Remove(waiter))
                        {
                            tcs.TrySetCanceled(cancellationToken);
                        }
                    }
                });
            }

            return tcs.Task;
        }
    }

    private void Release(string normalizedPath, string taskId)
    {
        lock (_sync)
        {
            if (_activeLocks.TryGetValue(normalizedPath, out var current) && current.TaskId == taskId)
            {
                _activeLocks.Remove(normalizedPath);
            }

            // 检查是否有等待中的锁可以获取
            for (var i = 0; i < _waiters.Count; i++)
            {
                var waiter = _waiters[i];
                if (waiter.CancellationToken.IsCancellationRequested)
                {
                    _waiters.RemoveAt(i);
                    i--;
                    waiter.Tcs.TrySetCanceled(waiter.CancellationToken);
                    continue;
                }

                if (TryAcquireLock(waiter.NormalizedPath, waiter.TaskId, out var releaser, out _, out _))
                {
                    _waiters.RemoveAt(i);
                    waiter.Tcs.TrySetResult(releaser!);
                    i--;
                }
            }
        }
    }
}

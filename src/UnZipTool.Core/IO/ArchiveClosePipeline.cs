using System.IO;

namespace UnZipTool.Core.IO;

/// <summary>Opt-in experiment. Only owns verified output streams, never decoders or publication threads.</summary>
internal sealed class ArchiveClosePipeline : IDisposable
{
    private static readonly AsyncLocal<ArchiveClosePipeline?> Ambient = new();
    private static long _operations;
    private static long _transfers;
    private static int _maximumPending;
    private readonly ArchiveClosePipeline? _previous;
    private readonly CancellationToken _token;
    private readonly Action? _beforeClose;
    private readonly Queue<Pending> _pending = new(2);
    private bool _completed;
    private bool _disposed;
    internal static ArchiveClosePipeline? Current => Ambient.Value;
    public Action? BeforePublishForTests { get; set; }

    private ArchiveClosePipeline(CancellationToken token, Action? beforeClose)
    {
        _previous = Ambient.Value;
        _token = token;
        _beforeClose = beforeClose;
        Ambient.Value = this;
        Interlocked.Increment(ref _operations);
    }
    public static object Snapshot() => new { operations = Interlocked.Read(ref _operations),
        transfers = Interlocked.Read(ref _transfers), maximum_pending = Volatile.Read(ref _maximumPending) };
    public static ArchiveClosePipeline BeginForTests(CancellationToken token, Action? beforeClose = null)
        => new(token, beforeClose);

    internal static ArchiveClosePipeline? TryBegin(string directory, CancellationToken token)
    {
        if (Current is not null || !OperatingSystem.IsWindows() || Environment.ProcessorCount < 4 ||
            Environment.GetEnvironmentVariable("FILEBOX_EXPERIMENTAL_CLOSE_PIPELINE") != "1") return null;
        try
        {
            // Fail closed for UNC, mount aliases and unknown volumes. No positive path-safety cache.
            string full = Path.GetFullPath(directory);
            string? root = Path.GetPathRoot(full);
            if (root is null || root.StartsWith(@"\\", StringComparison.Ordinal) || root.Length != 3) return null;
            ArchivePathGuard.ValidateRoot(full);
            if (!string.Equals(new DriveInfo(root).DriveFormat, "exFAT", StringComparison.OrdinalIgnoreCase)) return null;
            return new(token, null);
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    internal void BeforeWrite()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_completed) throw new InvalidOperationException("Close pipeline already completed");
        _token.ThrowIfCancellationRequested();
        if (_pending.Count == 2) FinishOldest();
    }

    internal void Transfer(FileStream output, string temporary, ArchiveOutputTarget target, CancellationToken entryToken)
    {
        if (_pending.Count >= 2) throw new InvalidOperationException("Close pipeline capacity exceeded");
        if (_pending.Any(p => string.Equals(p.Target.Path, target.Path, StringComparison.OrdinalIgnoreCase)))
            throw new IOException("等待写入的文件路径冲突，已取消发布。");
        var pending = new Pending(output, temporary, target, entryToken, ArchiveWriteDiagnostics.Current);
        _pending.Enqueue(pending);
        Interlocked.Increment(ref _transfers);
        int observed = Volatile.Read(ref _maximumPending);
        while (observed < _pending.Count)
        {
            int actual = Interlocked.CompareExchange(ref _maximumPending, _pending.Count, observed);
            if (actual == observed) break;
            observed = actual;
        }
        // Never cancel a queued close task: even a canceled operation must release its owned handle.
        pending.CloseTask = Task.Run(() =>
        {
            using var timing = pending.Diagnostics?.Measure(ArchiveWriteDiagnostics.Stage.OutputClose);
            try { _beforeClose?.Invoke(); }
            finally { pending.Identity = FileIdentity.CloseAndCapture(output); }
        });
    }

    private void FinishOldest()
    {
        var pending = _pending.Peek();
        pending.CloseTask?.GetAwaiter().GetResult();
        _token.ThrowIfCancellationRequested();
        pending.EntryToken.ThrowIfCancellationRequested();
        BeforePublishForTests?.Invoke();
        using (pending.Diagnostics?.Measure(ArchiveWriteDiagnostics.Stage.Publish))
            pending.Target.Publish(pending.Temporary, pending.Identity ?? throw new IOException("未能确认临时文件的身份。"));
        _pending.Dequeue();
    }

    public void Complete()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _token.ThrowIfCancellationRequested();
        while (_pending.Count > 0) FinishOldest();
        _completed = true;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Ambient.Value = _previous;
        Exception? cleanupError = null;
        while (_pending.TryDequeue(out var pending))
        {
            // Complete/BeforeWrite reports task faults. Here we only join and clean uncommitted output.
            try { pending.CloseTask?.GetAwaiter().GetResult(); } catch { }
            try
            {
                pending.Output.Dispose();
                if (pending.Identity is { } identity && File.Exists(pending.Temporary))
                    StagedFiles.RemoveUnchangedFile(pending.Temporary, identity);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { cleanupError ??= error; }
        }
        if (cleanupError is not null) throw new IOException("无法安全清理未发布的解压临时文件。", cleanupError);
    }

    private sealed record Pending(FileStream Output, string Temporary, ArchiveOutputTarget Target,
        CancellationToken EntryToken, ArchiveWriteDiagnostics.Capture? Diagnostics)
    {
        public Task? CloseTask { get; set; }
        public string? Identity { get; set; }
    }
}

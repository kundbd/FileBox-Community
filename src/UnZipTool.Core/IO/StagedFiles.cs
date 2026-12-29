using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace UnZipTool.Core.IO;

/// <summary>
/// 新建网页资源、自解压条目或归档分卷。回滚只处理发布前已登记的对象，绝不把用户可见的
/// 目录搬回会被递归清理的暂存区，也不根据发布后的目录内容认领文件。
/// </summary>
internal sealed class StagedFiles
{
    private sealed record Entry(string Destination, string? Identity, List<Entry>? Children);
    private readonly Stack<(Entry Root, string? Parent)> _journal = new();
    private readonly CancellationToken _token;
    private string? _retainedDirectory;

    public StagedFiles() { }
    public StagedFiles(CancellationToken token) => _token = token;

    // 外部转换器使用路径写入期间，不允许重命名整个暂存区后放入同名目录。
    internal static IDisposable? PinDirectory(string path) => Open(path, Access.Parent);

    internal static bool CanTrackDirectory(string path)
    {
        using var directory = Open(path, Access.Parent);
        return Stamp(directory) is not null;
    }

    // 尚未提交的 HTML 资源也只按转换结束时的清单清理，不递归删除临时目录。
    internal void RememberTemporary(string path)
    {
        ArchivePathGuard.ValidateFile(path);
        using var parent = Open(Path.GetDirectoryName(path)!, Access.Parent);
        using var handle = Open(path, Access.Metadata);
        _journal.Push((CaptureTree(path, path, handle, Access.Metadata), Stamp(parent)));
    }

    public void Move(string source, string destination) => MoveCore(source, destination, null);

    internal string MoveFile(string source, string destination, string expected)
        => MoveCore(source, destination, expected) ?? FileIdentity.Read(destination);

    private string? MoveCore(string source, string destination, string? expected)
    {
        _token.ThrowIfCancellationRequested();
        source = Path.GetFullPath(source);
        destination = Path.GetFullPath(destination);
        ArchivePathGuard.ValidateFile(destination);
        ArchivePathGuard.ValidateFile(source);
        using var parent = Open(Path.GetDirectoryName(destination)!, Access.Parent);
        using var handle = Open(source, Access.Move);
        if (expected is not null && ((File.GetAttributes(source) & FileAttributes.Directory) != 0 ||
            (Stamp(handle) ?? FileIdentity.Read(source, _token)) != expected))
            throw new IOException($"暂存文件已被修改，已保留：{source}");
        var root = CaptureTree(source, destination, handle, Access.Inspect);

        _token.ThrowIfCancellationRequested();
        ArchivePathGuard.ValidateFile(source);
        ArchivePathGuard.ValidateFile(destination);
        if (root.Children is not null) Directory.Move(source, destination);
        else File.Move(source, destination, overwrite: false);

        // 只有顶层对象因改名变更了时间戳。从原句柄读取，不能重新按路径
        // 抓取快照，否则刚好换到这个名字的外部文件也会被登记。
        root = root with { Identity = Stamp(handle) };
        _journal.Push((root, Stamp(parent)));
        if (root.Identity is not null)
        {
            using var placed = Open(destination, Access.Move);
            if (Stamp(placed) != root.Identity)
                throw new IOException($"发布期间文件已改变，请检查输出目录：{destination}");
        }
        return root.Identity;
    }

    // A name alone does not prove ownership, even for a randomly named .part or .bak.
    internal static void RemoveUnchangedFile(string path, string identity)
    {
        ArchivePathGuard.ValidateFile(path);
        using var parent = Open(Path.GetDirectoryName(path)!, Access.Parent);
        if (!identity.Contains(':'))
        {
            // Filesystems without a stable ID use FileIdentity's content hash.
            if (FileIdentity.Read(path) != identity) throw new IOException($"文件已变化，已保留：{path}");
            File.Delete(path);
            return;
        }
        var failures = new List<Exception>();
        new StagedFiles().Undo(new Entry(path, identity, null), failures);
        if (failures.Count != 0) throw new IOException(failures[0].Message, failures[0]);
    }

    private Entry CaptureTree(string source, string destination, SafeFileHandle? handle, Access access)
    {
        var root = Capture(source, destination, handle);
        var pending = new Stack<(string Source, Entry Entry)>();
        if (root.Children is not null) pending.Push((source, root));
        while (pending.TryPop(out var next))
        {
            ArchivePathGuard.ValidateRoot(next.Source);
            foreach (var path in Directory.EnumerateFileSystemEntries(next.Source))
            {
                _token.ThrowIfCancellationRequested();
                ArchivePathGuard.ValidateFile(path);
                using var child = Open(path, access);
                var item = Capture(path, Path.Combine(next.Entry.Destination, Path.GetFileName(path)), child);
                next.Entry.Children!.Add(item);
                if (item.Children is not null) pending.Push((path, item));
            }
        }

        return root;
    }

    // 报告最初的失败原因与保留的路径，不能用清理异常覆盖原始错误。
    public void RollBackAfter(Exception cause)
    {
        try { RollBack(); }
        catch (IOException error)
        {
            throw new IOException($"{cause.Message} {error.Message}", new AggregateException(cause, error));
        }
        if (_retainedDirectory is not null)
            throw new IOException($"{cause.Message} 已保留外部更改的目录：{_retainedDirectory}", cause);
    }

    public void RollBack()
    {
        _retainedDirectory = null;
        List<Exception> failures = [];
        while (_journal.TryPop(out var item))
        {
            try
            {
                var parentPath = Path.GetDirectoryName(item.Root.Destination)!;
                using var parent = Open(parentPath, Access.Parent);
                if (!SameObject(item.Parent, Stamp(parent)))
                    throw new IOException($"输出目录已变化或无法确认身份，保留现有文件：{parentPath}");
                Undo(item.Root, failures);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                failures.Add(error);
            }
        }
        if (failures.Count > 0)
            throw new IOException($"部分文件已变化、正在使用或无法安全撤销，已保留。{failures[0].Message}",
                new AggregateException(failures));
    }

    private void Undo(Entry entry, List<Exception> failures)
    {
        try
        {
            if (!RuntimeHelpers.TryEnsureSufficientExecutionStack())
                throw new IOException("目录层级过深，已停止撤销。");

            // 固定父目录，禁止它在撤销子项时被换成另一目录或链接。
            // 文件核验和删除必须使用同一句柄，期间不共享写入、改名或删除权限。
            using var handle = Open(entry.Destination, Access.Undo);
            var current = Stamp(handle);
            if (!SameObject(entry.Identity, current) || entry.Children is null && entry.Identity != current)
                throw new IOException($"文件或目录已变化，已保留：{entry.Destination}");

            if (entry.Children is { } children)
            {
                foreach (var child in children) Undo(child, failures);
                if (entry.Identity != current)
                {
                    _retainedDirectory ??= entry.Destination; // 已改过的目录即使现在为空也不删除。
                    return;
                }
            }

            // FileDispositionInfo 只会删除这个文件或空目录。即使刚好有新内容写入，
            // 文件系统也会拒绝删除非空目录，不进行递归重试。
            const int fileDispositionInfo = 4, directoryNotEmpty = 145;
            int delete = 1;
            if (!SetFileInformationByHandle(handle!, fileDispositionInfo, ref delete, sizeof(int)))
            {
                var code = Marshal.GetLastWin32Error();
                if (entry.Children is not null && code == directoryNotEmpty)
                {
                    _retainedDirectory ??= entry.Destination;
                    return;
                }
                throw new IOException($"无法撤销：{entry.Destination}", new Win32Exception(code));
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            failures.Add(error);
        }
    }

    private static Entry Capture(string source, string destination, SafeFileHandle? handle)
    {
        var attributes = File.GetAttributes(source);
        if ((attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException($"输出内容包含链接：{source}");
        return new Entry(destination, Stamp(handle), (attributes & FileAttributes.Directory) != 0 ? [] : null);
    }

    private static string? Stamp(SafeFileHandle? handle) =>
        handle is null ? null : FileIdentity.FromHandle(handle);

    // FileIdentity 的最后一段是变更时间。目录增删子项会改变它，但不改变目录的身份。
    internal static bool SameObject(string? before, string? after)
    {
        if (before is null || after is null) return false;
        var split = before.LastIndexOf(':');
        return split > 0 && split == after.LastIndexOf(':')
            && before.AsSpan(0, split).SequenceEqual(after.AsSpan(0, split));
    }

    private enum Access { Parent, Move, Inspect, Undo, Metadata }

    private static SafeFileHandle? Open(string path, Access access)
    {
        ArchivePathGuard.ValidateRoot(path);
        // 没有可验证的文件 ID 和按句柄删除能力时，允许新建，失败时保留输出并明确报告。
        if (!OperatingSystem.IsWindows()) return null;
        const uint read = 0x80000000, attributes = 0x80, delete = 0x10000;
        const uint backupSemantics = 0x02000000, openReparsePoint = 0x00200000;
        var share = access switch
        {
            Access.Parent => FileShare.ReadWrite,
            Access.Move => FileShare.Read | FileShare.Delete,
            Access.Metadata => FileShare.ReadWrite | FileShare.Delete,
            _ => FileShare.Read,
        };
        var native = path;
        if (!path.StartsWith(@"\\?\", StringComparison.Ordinal))
            native = path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path[2..] : @"\\?\" + path;
        var rights = access switch { Access.Metadata => attributes, Access.Undo => read | delete, _ => read };
        var handle = CreateFileW(native, rights,
            share, IntPtr.Zero, FileMode.Open, backupSemantics | openReparsePoint, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            var error = new Win32Exception(Marshal.GetLastWin32Error());
            handle.Dispose();
            throw new IOException($"无法安全访问：{path}。{error.Message}", error);
        }
        return handle;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, FileShare share,
        IntPtr security, FileMode creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int type, ref int data, uint size);
}

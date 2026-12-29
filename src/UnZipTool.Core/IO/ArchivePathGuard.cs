using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace UnZipTool.Core.IO;

/// <summary>
/// 压缩包条目的独立路径校验。即使第三方库更改自己的防护逻辑，也不允许
/// 绝对路径、父目录跳转或已有目录链接把文件写出目标目录。
/// </summary>
internal static partial class ArchivePathGuard
{
    [GeneratedRegex(@"^(?:CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³]) *(?:\..*)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ReservedDeviceName();

    internal static bool IsReservedDeviceName(string part) => ReservedDeviceName().IsMatch(part);

    /// <summary>Validate the destination name as well as every existing parent.</summary>
    public static void ValidateFile(string fullPath)
    {
        var parent = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrEmpty(parent)) throw new IOException("请选择有效的文件路径。");
        Validate(parent, Path.GetFileName(fullPath), null);
    }

    internal static void DeleteTemporaryFile(string path)
    {
        if (!File.Exists(path)) return;
        ValidateFile(path);
        File.Delete(path);
    }

    public static void ValidateRoot(string root)
    {
        using var measurement = ArchiveWriteDiagnostics.Current?.Measure(ArchiveWriteDiagnostics.Stage.PathValidation);
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        CheckExistingAncestors(Path.GetFullPath(root));
    }

    public static void Validate(string root, string? entryKey, string? linkTarget)
        => ValidateTarget(root, entryKey, linkTarget, null, true);

    internal static bool ValidateTarget(string root, string? entryKey, string? linkTarget,
        bool? directory, bool overwriteExisting)
    {
        using var measurement = ArchiveWriteDiagnostics.Current?.Measure(ArchiveWriteDiagnostics.Stage.PathValidation);
        return CheckExistingAncestors(Prepare(root, entryKey, linkTarget), directory, overwriteExisting);
    }

    // Only paths returned by Prepare are admitted here. No physical attributes are cached.
    internal static bool ValidatePrepared(string target, long preparationTicks, ArchiveWriteDiagnostics.Capture? capture,
        bool? directory, bool overwriteExisting)
    {
        var started = capture is null ? 0 : System.Diagnostics.Stopwatch.GetTimestamp();
        try { return CheckExistingAncestors(target, directory, overwriteExisting); }
        finally
        {
            capture?.Record(ArchiveWriteDiagnostics.Stage.PathValidation,
                preparationTicks + System.Diagnostics.Stopwatch.GetTimestamp() - started, false, null, null);
        }
    }

    internal static string Prepare(string root, string? entryKey, string? linkTarget)
    {
        if (string.IsNullOrWhiteSpace(entryKey))
            throw new IOException("压缩包包含空文件名，已停止解压。");
        if (linkTarget is not null)
            throw new IOException($"压缩包包含链接条目，已停止解压：{entryKey}");
        if (Path.IsPathRooted(entryKey) || entryKey.Contains(':'))
            throw new IOException($"压缩包包含绝对路径或设备路径，已停止解压：{entryKey}");

        var parts = entryKey.Replace('\\', '/').Split('/');
        foreach (var part in parts)
        {
            if (part == "..")
                throw new IOException($"压缩包包含上级目录路径，已停止解压：{entryKey}");
            if (part.Length == 0 || part == ".")
                continue; // 合法的 ./ 前缀或目录条目的末尾斜线。
            if (part.EndsWith('.') || part.EndsWith(' ') || ReservedDeviceName().IsMatch(part) ||
                part.Any(static c => c < 32 || "\"<>|*?".Contains(c)))
                throw new IOException($"压缩包包含无效的 Windows 文件名，已停止解压：{entryKey}");
        }

        var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var target = Path.GetFullPath(Path.Combine(fullRoot, entryKey.Replace('/', Path.DirectorySeparatorChar)));
        var prefix = Path.EndsInDirectorySeparator(fullRoot)
            ? fullRoot : fullRoot + Path.DirectorySeparatorChar;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!target.StartsWith(prefix, comparison))
            throw new IOException($"压缩包路径超出目标目录，已停止解压：{entryKey}");

        // Physical ancestors are checked separately, and checked again at every existing write boundary.
        return target;
    }

    // Return true only for a physical file that was present and eligible for
    // replacement at the time of preflight. A folder may never replace a file.
    private static bool CheckExistingAncestors(string path, bool? directory = null, bool overwriteExisting = true)
    {
        var diagnostics = ArchiveWriteDiagnostics.Current;
        bool existingFile = false;
        path = Path.TrimEndingDirectorySeparator(path);
        using var walk = diagnostics?.Measure(ArchiveWriteDiagnostics.Stage.AncestorWalk);
        for (var current = path; current is not null; current = Path.GetDirectoryName(current))
        {
            try
            {
                var attributes = ReadAttributes(current, diagnostics);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException($"解压路径包含目录链接，已停止解压：{current}");
                if (directory.HasValue && attributes != 0)
                {
                    var isDirectory = (attributes & FileAttributes.Directory) != 0;
                    if (isDirectory != (current != path || directory.Value) || !isDirectory && !overwriteExisting)
                        throw new Exceptions.ArchiveDestinationConflictException(current);
                    if (!isDirectory) existingFile = true;
                }
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
            if (Path.GetDirectoryName(current) == current)
                break;
        }
        return existingFile;
    }

    private static FileAttributes ReadAttributes(string path, ArchiveWriteDiagnostics.Capture? diagnostics)
    {
        if (!OperatingSystem.IsWindows())
            return File.GetAttributes(path);

        // A fresh physical query for every ancestor. Never cache a positive result:
        // another process can replace a previously ordinary directory with a junction.
        var nativePath = path;
        if (path.Length >= 260 && !path.StartsWith(@"\\?\", StringComparison.Ordinal))
            nativePath = path.StartsWith(@"\\", StringComparison.Ordinal)
                ? @"\\?\UNC\" + path[2..] : @"\\?\" + path;
        uint attributes;
        int error;
        using (diagnostics?.Measure(ArchiveWriteDiagnostics.Stage.AttributeQuery))
        {
            attributes = GetFileAttributesW(nativePath);
            // Save native error before CPU accounting calls another SetLastError P/Invoke.
            error = attributes == uint.MaxValue ? Marshal.GetLastWin32Error() : 0;
        }
        if (attributes != uint.MaxValue)
            return (FileAttributes)attributes;

        if (error is 2 or 3) // FILE_NOT_FOUND / PATH_NOT_FOUND only.
            return 0;

        // Preserve .NET's access-denied / device / invalid-path exception semantics.
        // Unexpected native failures must never turn into an assumed safe directory.
        using (diagnostics?.Measure(ArchiveWriteDiagnostics.Stage.AttributeFallback))
            return File.GetAttributes(path);
    }

    [DllImport("kernel32.dll", EntryPoint = "GetFileAttributesW", CharSet = CharSet.Unicode,
        ExactSpelling = true, SetLastError = true)]
    private static extern uint GetFileAttributesW(string fileName);
}

/// <summary>Remember the file the user agreed to replace while a new archive is built.</summary>
internal readonly record struct ArchiveOutputTarget(string Path, long? Length, DateTime? ModifiedUtc, bool OverwriteExisting = true, string? Identity = null)
{
    public static ArchiveOutputTarget Capture(string path, bool overwriteExisting = true, CancellationToken token = default)
    {
        ArchivePathGuard.ValidateFile(path);
        var file = new FileInfo(path);
        if (!file.Exists) return new(path, null, null, overwriteExisting);
        if (!overwriteExisting) throw new Exceptions.ArchiveDestinationConflictException(path);
        return new(path, file.Length, file.LastWriteTimeUtc, Identity: FileIdentity.Read(path, token));
    }

    public void Publish(string pending, string? expectedIdentity = null)
    {
        ArchivePathGuard.ValidateFile(pending);
        if (Capture(Path, OverwriteExisting) != this)
            throw new IOException("目标文件在操作期间发生变化，未覆盖。请检查后重试。");
        if (expectedIdentity is not null && FileIdentity.Read(pending) != expectedIdentity)
            throw new IOException($"临时文件已发生变化，未写入目标：{pending}");
        // File.Move without replacement remains the final arbiter if another
        // writer gets there between the check above and this filesystem call.
        try { File.Move(pending, Path, overwrite: OverwriteExisting && Length.HasValue); }
        catch (IOException) when (!OverwriteExisting && (File.Exists(Path) || Directory.Exists(Path)))
        {
            throw new Exceptions.ArchiveDestinationConflictException(Path);
        }
    }
}

/// <summary>Prevent aliases and file/directory conflicts when writing an archive.</summary>
internal sealed class ArchiveNameIndex(bool reading = false)
{
    private readonly HashSet<string> _files = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _directories = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _explicitDirectories = new(StringComparer.OrdinalIgnoreCase);

    public void Reserve(string name, bool directory = false)
    {
        var key = name.Replace('\\', '/').TrimEnd('/');
        if (key.Length == 0 || key.Split('/').Any(part => part is "" or "." or ".."))
            throw new IOException("无效的包内路径：" + name);
        if (_files.Contains(key) || (directory ? !_explicitDirectories.Add(key) : _directories.Contains(key)))
            throw Conflict(name);
        for (int slash = key.LastIndexOf('/'); slash > 0; slash = key.LastIndexOf('/', slash - 1))
        {
            var parent = key[..slash];
            if (_files.Contains(parent)) throw Conflict(name);
            if (!_directories.Add(parent)) break;
        }
        if (directory) _directories.Add(key);
        else _files.Add(key);
    }

    private Exception Conflict(string name) => reading
        ? new Exceptions.ArchiveEntryConflictException(name)
        : new IOException("包内名称冲突，请先改名：" + name);
}

using System.IO;
using System.Security.Cryptography;

namespace UnZipTool.Core.Organizing;

public sealed record OrganizeMoveReceipt(string EntryName, string OriginalPath, string OrganizedPath, string ContentSha256);

/// <summary>In-memory receipts for one execution. Never overwrites or removes directories.</summary>
public sealed class SmartOrganizeUndoJournal(string rootDirectory, IEnumerable<OrganizeMoveReceipt> receipts)
{
    private readonly List<OrganizeMoveReceipt> _remaining = receipts.ToList();
    public int RemainingCount => _remaining.Count;

    internal static string Fingerprint(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    public OrganizeExecutionResult Undo()
    {
        var blockers = new List<OrganizeBlocker>();
        string root;
        try
        {
            root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootDirectory));
            if (!Directory.Exists(root) || UnsafeChain(root) || string.Equals(root, Path.TrimEndingDirectorySeparator(Path.GetPathRoot(root)!), StringComparison.OrdinalIgnoreCase))
                return new(false, [new(OrganizeBlockerKind.RootUnusable, "无法确认原整理目录。")], [], []);
        }
        catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return new(false, [new(OrganizeBlockerKind.RootUnusable, "无法读取原整理目录。")], [], []);
        }
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var receipt in _remaining)
        {
            try
            {
                var name = receipt.EntryName;
                var original = Path.GetFullPath(receipt.OriginalPath);
                var organized = Path.GetFullPath(receipt.OrganizedPath);
                var relative = Path.GetRelativePath(root, organized).Replace('\\', '/');
                var parts = relative.Split('/');
                var safe = !string.IsNullOrWhiteSpace(name) && name is not "." and not ".."
                    && !name.Contains(':') && !name.Contains('/') && !name.Contains('\\') && !Path.IsPathRooted(name)
                    && names.Add(name)
                    && string.Equals(original, Path.Combine(root, name), StringComparison.OrdinalIgnoreCase)
                    && organized.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                    && parts.Length == 2 && parts[0] is not "." and not ".."
                    && string.Equals(parts[1], name, StringComparison.OrdinalIgnoreCase);
                if (!safe || !File.Exists(organized) || UnsafeChain(organized))
                {
                    blockers.Add(new(OrganizeBlockerKind.TargetUnsafe, name));
                    continue;
                }
                if (File.Exists(original) || Directory.Exists(original))
                {
                    blockers.Add(new(OrganizeBlockerKind.TargetExists, name));
                    continue;
                }
                if (!string.Equals(Fingerprint(organized), receipt.ContentSha256, StringComparison.Ordinal))
                    blockers.Add(new(OrganizeBlockerKind.SourceNotFromArchive, name));
            }
            catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
            {
                blockers.Add(new(OrganizeBlockerKind.TargetUnsafe, receipt.EntryName));
            }
        }
        if (blockers.Count > 0) return new(false, blockers, [], []);
        var restored = new List<string>();
        var failures = new List<OrganizeMoveFailure>();
        foreach (var receipt in _remaining.ToArray())
        {
            try
            {
                // Repeat checks just before writing; never overwrite an intervening file.
                if (UnsafeChain(root) || UnsafeChain(receipt.OrganizedPath) || Fingerprint(receipt.OrganizedPath) != receipt.ContentSha256)
                    throw new IOException("文件或目录在检查后发生变化。");
                File.Move(receipt.OrganizedPath, receipt.OriginalPath, overwrite: false);
                restored.Add(receipt.EntryName);
                _remaining.Remove(receipt);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                failures.Add(new(receipt.EntryName, error.Message));
            }
        }
        return new(true, [], restored, failures);
    }

    internal static bool UnsafeChain(string path)
    {
        try
        {
            for (string? current = path; current is not null; current = Path.GetDirectoryName(current))
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) return true;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return true;
        }
        return false;
    }
}

using System.IO;

namespace UnZipTool.Core.IO;

/// <summary>A one-file temporary workspace. A live lease prevents stale-file cleanup.</summary>
internal sealed class TemporaryPayload : IDisposable
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "FileBox.Community", "payloads");
    private readonly FileStream _lease;
    private readonly string _directory;
    public string FileName => Path.Combine(_directory, "payload.zip");

    public TemporaryPayload()
    {
        ArchivePathGuard.ValidateRoot(Root);
        Directory.CreateDirectory(Root);
        CleanAbandoned();
        _directory = Path.Combine(Root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
        ArchivePathGuard.ValidateRoot(_directory);
        _lease = new FileStream(Path.Combine(_directory, "in-use"), FileMode.CreateNew, FileAccess.Write, FileShare.None);
    }

    public void Dispose()
    {
        try { ArchivePathGuard.DeleteTemporaryFile(FileName); }
        finally { _lease.Dispose(); }
        ArchivePathGuard.DeleteTemporaryFile(Path.Combine(_directory, "in-use"));
        Directory.Delete(_directory, recursive: false);
    }

    private static void CleanAbandoned()
    {
        foreach (string directory in Directory.EnumerateDirectories(Root))
        {
            if (!Guid.TryParseExact(Path.GetFileName(directory), "N", out _)) continue;
            try
            {
                string marker = Path.Combine(directory, "in-use");
                ArchivePathGuard.ValidateFile(marker);
                if (!File.Exists(marker) || File.GetLastWriteTimeUtc(marker) > DateTime.UtcNow.AddDays(-1)) continue;
                using (var lease = new FileStream(marker, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    if (lease.Length != 0) continue;
                    ArchivePathGuard.DeleteTemporaryFile(Path.Combine(directory, "payload.zip"));
                }
                ArchivePathGuard.DeleteTemporaryFile(marker);
                Directory.Delete(directory, recursive: false);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // May belong to another running FileBox process.
            }
        }
    }
}

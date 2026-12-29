using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;
using UnZipTool.Core.Exceptions;

namespace UnZipTool.Core.IO;

/// <summary>
/// Capture the existing output files before displaying a replacement prompt.
/// Pass this immutable set only if the user agrees. A directory is never blanket
/// permission to replace files that appear while waiting for a password.
/// </summary>
public sealed class OutputApproval
{
    private readonly Dictionary<string, ArchiveOutputTarget> _files = new(
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    private OutputApproval() { }

    public static OutputApproval Capture(IEnumerable<string> paths, CancellationToken token = default)
    {
        var approval = new OutputApproval();
        foreach (var path in paths)
        {
            token.ThrowIfCancellationRequested();
            var target = ArchiveOutputTarget.Capture(Path.GetFullPath(path), token: token);
            if (target.Length.HasValue) approval._files[target.Path] = target;
        }
        return approval;
    }

    public static OutputApproval ForExtraction(string directory, IEnumerable<string> names, CancellationToken token = default)
    {
        ArchivePathGuard.ValidateRoot(directory);
        return Capture(names.Select(name => ArchivePathGuard.Prepare(directory, name, null)), token);
    }

    public bool Contains(string path) => Find(path).HasValue;

    public bool IsCurrent(string path) => Find(path) is { } expected
        && expected == ArchiveOutputTarget.Capture(Path.GetFullPath(path));

    internal ArchiveOutputTarget? Find(string path)
        => _files.TryGetValue(Path.GetFullPath(path), out var file) ? file : null;

    internal void Verify(ArchiveOutputTarget current)
    {
        var expected = Find(current.Path);
        if (expected.HasValue ? expected.Value != current : current.Length.HasValue)
            throw new ArchiveDestinationConflictException(current.Path);
    }

    internal void VerifyVolumes(IReadOnlyCollection<ArchiveOutputTarget> volumes)
    {
        if (volumes.Count != _files.Count)
            throw new IOException("分卷列表在确认期间发生变化，未替换已有文件。请重新检查。");
        foreach (var volume in volumes) Verify(volume);
    }
}

/// <summary>
/// Length and last-write time alone do not detect a replacement with copied dates.
/// On Windows use the volume, file ID and change time from one open handle. File
/// systems without stable identifiers fall back to a content comparison.
/// </summary>
internal static class FileIdentity
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Identifier
    {
        public ulong Volume, Low, High;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicInfo
    {
        public long Created, Accessed, Modified, Changed;
        public uint Attributes;
    }

    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadId(SafeFileHandle handle, int infoClass, out Identifier id, uint length);

    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadTimes(SafeFileHandle handle, int infoClass, out BasicInfo info, uint length);

    internal static string Read(string path, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (FromHandle(stream.SafeFileHandle) is { } identity) return identity;
        return ContentHash(stream, token);
    }

    // Capture the original file ID while the writer is still exclusive. The last
    // close can change timestamps, so compare the object first, then save its stamp.
    // Without an ID, hash the contents before releasing the exclusive handle.
    internal static string CloseAndCapture(FileStream stream)
    {
        string? openIdentity;
        using (stream)
        {
            stream.Flush();
            openIdentity = FromHandle(stream.SafeFileHandle);
            if (openIdentity is null)
            {
                stream.Position = 0;
                return ContentHash(stream, CancellationToken.None);
            }
        }
        ArchivePathGuard.ValidateFile(stream.Name);
        var identity = Read(stream.Name);
        if (!StagedFiles.SameObject(openIdentity, identity))
            throw new IOException($"临时文件已被替换，已保留：{stream.Name}");
        return identity;
    }

    private static string ContentHash(FileStream stream, CancellationToken token)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(128 * 1024);
        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                var read = stream.Read(buffer, 0, buffer.Length);
                if (read == 0) return Convert.ToHexString(hash.GetHashAndReset());
                hash.AppendData(buffer, 0, read);
            }
        }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
    }

    internal static string? FromHandle(SafeFileHandle handle)
    {
        const int fileIdInfo = 18, fileBasicInfo = 0;
        if (OperatingSystem.IsWindows()
            && ReadId(handle, fileIdInfo, out var id, (uint)Marshal.SizeOf<Identifier>())
            && (id.Low != 0 || id.High != 0)
            && ReadTimes(handle, fileBasicInfo, out var times, (uint)Marshal.SizeOf<BasicInfo>())
            && times.Changed != 0)
            return $"{id.Volume:x16}:{id.High:x16}{id.Low:x16}:{times.Changed:x16}";

        return null;
    }
}

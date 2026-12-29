using System.IO;
using System.Buffers.Binary;
using System.Text;
using ICSharpCode.SharpZipLib.Zip;
using UnZipTool.Core.Exceptions;
using UnZipTool.Core.IO;
using UnZipTool.Core.Models;

namespace UnZipTool.Core.Services;

/// <summary>Interoperable two-layer AES ZIP. Only the constant inner name is public.</summary>
public static class PrivateZip
{
    public const string Marker = "FileBox private ZIP v1";
    public const string PayloadName = "contents.zip";
    public static bool IsPrivate(string path)
    {
        if (!path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) return false;
        // Our marker is the fixed EOCD comment. Do not enumerate the whole archive just to detect it.
        using var stream = File.OpenRead(path); var marker = Encoding.ASCII.GetBytes(Marker);
        var length = 22 + marker.Length; if (stream.Length < length) return false;
        stream.Seek(-length, SeekOrigin.End); var tail = new byte[length]; stream.ReadExactly(tail);
        return tail.AsSpan(0,4).SequenceEqual(new byte[]{80,75,5,6}) &&
            BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(20,2)) == marker.Length && tail.AsSpan(22).SequenceEqual(marker);
    }

    public static async Task<ArchiveCreateResult> CreateAsync(ArchiveCreateOptions options,
        IProgress<double>? progress = null, CancellationToken token = default)
    {
        if (options.Format != ArchiveWriteFormat.Zip || options.IsSplit || string.IsNullOrEmpty(options.Password))
            throw new ArgumentException("文件名保护需要 ZIP、密码且不能分卷。");
        var dest = Path.GetFullPath(options.DestinationPath);
        if (!dest.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("文件名保护包请保存为 .zip 文件。");
        // First validate original source/output relationship using the normal creator before making an outer archive.
        foreach (var source in options.SourcePaths)
        {
            var full = Path.GetFullPath(source);
            if (full.Equals(dest, StringComparison.OrdinalIgnoreCase) || Directory.Exists(full) &&
                dest.StartsWith(Path.TrimEndingDirectorySeparator(full) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new IOException("输出文件不能在来源目录内，也不能覆盖来源。");
        }
        var target = ArchiveOutputTarget.Capture(dest);
        options.ApprovedOutputs?.Verify(target);
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        using var workspace = new TemporaryPayload();
        var inner = workspace.FileName;
        var outer = Path.Combine(Path.GetDirectoryName(dest)!, $".filebox-private-{Guid.NewGuid():N}.tmp");
        try
        {
            var result = await new ArchiveCreateService().CreateAsync(options with { DestinationPath = inner, Password = null, ApprovedOutputs = null },
                progress is null ? null : new InnerProgress(progress), token).ConfigureAwait(false);
            await Task.Run(() =>
            {
                using var input = File.OpenRead(inner);
                using var output = new ZipOutputStream(new FileStream(outer, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { Password = options.Password };
                output.SetLevel(0); output.SetComment(Marker);
                output.PutNextEntry(new ZipEntry(PayloadName) { Size = input.Length, AESKeySize = 256, IsUnicodeText = true });
                var buffer = new byte[65536]; int n;
                while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
                { token.ThrowIfCancellationRequested(); output.Write(buffer, 0, n); }
                output.CloseEntry(); output.Finish();
            }, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            target.Publish(outer);
            progress?.Report(100);
            return result with { DestinationPath = dest, ArchiveBytes = new FileInfo(dest).Length };
        }
        finally
        {
            ArchivePathGuard.DeleteTemporaryFile(outer);
        }
    }

    private sealed class InnerProgress(IProgress<double> progress) : IProgress<double>
    {
        public void Report(double value) => progress.Report(value * .8);
    }

    /// <summary>Short-lived random temporary file; no real filenames in its filesystem name.</summary>
    public sealed class Payload : IDisposable
    {
        public string Path { get; }
        private readonly FileStream _lease;
        private readonly TemporaryPayload _workspace;
        internal Payload(TemporaryPayload workspace, FileStream lease)
        {
            _workspace = workspace;
            Path = workspace.FileName;
            _lease = lease;
        }
        public void Dispose() { _lease.Dispose(); _workspace.Dispose(); }
    }

    public static Payload Open(string path, string? password, CancellationToken token = default)
    {
        if (string.IsNullOrEmpty(password)) throw new ArchiveEncryptedException(path);
        using var zip = new ZipFile(path) { Password = password };
        if (zip.ZipFileComment != Marker || zip.Count != 1 || zip[0].Name != PayloadName || zip[0].AESKeySize != 256)
            throw new InvalidDataException("文件名保护包结构无效。");
        var budget = ArchiveExpansionBudget.ForLength(new FileInfo(path).Length);
        budget.CheckDeclared(zip[0].Size);
        var workspace = new TemporaryPayload();
        var temp = workspace.FileName;
        FileStream? lease = null;
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                using var input = zip.GetInputStream(0); var buffer = new byte[65536]; int n; long read = 0;
                while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    token.ThrowIfCancellationRequested();
                    budget.Consume(n);
                    read = checked(read + n);
                    if (read > zip[0].Size) throw new InvalidDataException("文件名保护包数据超出声明大小。");
                    output.Write(buffer, 0, n);
                }
                if (read != zip[0].Size) throw new InvalidDataException("文件名保护包数据不完整。");
            }
            lease = new FileStream(temp, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.SequentialScan);
            if (IsPrivate(temp)) throw new InvalidDataException("不支持嵌套文件名保护包。");
            return new Payload(workspace, lease);
        }
        catch (ZipException e) { lease?.Dispose(); workspace.Dispose(); throw new ArchiveEncryptedException(path, e); }
        catch { lease?.Dispose(); workspace.Dispose(); throw; }
    }
}

using System.IO;
using System.Buffers;
using System.Security.Cryptography;
using UnZipTool.Core.IO;

namespace UnZipTool.Core.Automation;

// Use the engine's fresh ancestor checks for every additional automation I/O boundary.
internal static class AutomationFileSafety
{
    internal static UnZipTool.Core.Models.ImageTargetFormat ImageFormat(string format) => format.ToLowerInvariant() switch
    {
        "jpg" or "jpeg" => UnZipTool.Core.Models.ImageTargetFormat.Jpeg,
        "png" => UnZipTool.Core.Models.ImageTargetFormat.Png,
        "bmp" => UnZipTool.Core.Models.ImageTargetFormat.Bmp,
        "tiff" => UnZipTool.Core.Models.ImageTargetFormat.Tiff,
        _ => throw new ArgumentException("图片目标格式不受支持。")
    };
    internal static void ValidatePath(string path) => ArchivePathGuard.ValidateRoot(path);

    internal static void ValidateDirectory(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            throw new ArgumentException("监控目录和输出目录需要完整路径。");
        var full = Path.GetFullPath(path);
        if (OperatingSystem.IsWindows() && full.StartsWith(@"\\", StringComparison.Ordinal))
            throw new ArgumentException("请选择本地目录。");
        var root = Path.GetPathRoot(full)!;
        if (full.Length > root.Length)
            ArchivePathGuard.ValidateTarget(root, full[root.Length..], null, directory: true, overwriteExisting: false);
        else ValidatePath(full);
    }

    internal static string FileDigest(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        ValidatePath(path);
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = ArrayPool<byte>.Shared.Rent(65536);
        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                var count = stream.Read(buffer);
                if (count == 0) break;
                hash.AppendData(buffer, 0, count);
            }
            return Convert.ToHexString(hash.GetHashAndReset());
        }
        finally { ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
    }

    internal static void VerifyResult(string path, string digest, CancellationToken token)
    {
        ValidatePath(path);
        if (!File.Exists(path) || FileDigest(path, token) != digest)
            throw new IOException("已完成的结果丢失或内容已改变，请检查后重新运行：" + path);
    }

    internal static IEnumerable<string> EnumerateFiles(string root, CancellationToken token)
    {
        ValidatePath(root);
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.TryPop(out var directory))
        {
            token.ThrowIfCancellationRequested();
            ValidatePath(directory);
            foreach (var file in Directory.EnumerateFiles(directory))
            {
                token.ThrowIfCancellationRequested();
                ValidatePath(file);
                yield return file;
            }
            foreach (var child in Directory.EnumerateDirectories(directory))
            {
                ValidatePath(child);
                pending.Push(child);
            }
        }
    }

    internal static void RequireNewOutput(string path)
    {
        ValidatePath(path);
        if (File.Exists(path) || Directory.Exists(path))
            throw new IOException("输出已存在，任务不会覆盖已有结果：" + path);
    }

    internal static async Task<string> ConvertFileAsync(string source, string destination,
        Func<string, Task> convert, CancellationToken token, bool requireNewDirectory = false)
    {
        token.ThrowIfCancellationRequested();
        ValidatePath(source);
        RequireNewOutput(destination);
        var parent = Path.GetDirectoryName(Path.GetFullPath(destination))!;
        var publishDirectory = requireNewDirectory || !Directory.Exists(parent);
        // Publish the first converted file together with its directory. A failed
        // converter never gets to remove an empty directory created by someone else.
        var working = publishDirectory
            ? Path.Combine(Path.GetDirectoryName(parent)!, ".filebox-convert-" + Guid.NewGuid().ToString("N"))
            : parent;
        var temporary = Path.Combine(working, publishDirectory ? Path.GetFileName(destination)
            : Guid.NewGuid().ToString("N") + ".partial" + Path.GetExtension(destination));
        if (publishDirectory)
        {
            RequireNewOutput(parent);
            RequireNewOutput(working);
            Directory.CreateDirectory(working);
        }
        var started = false;
        var committed = false;
        try
        {
            RequireNewOutput(temporary);
            started = true;
            await convert(temporary).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            var digest = FileDigest(temporary, token);
            RequireNewOutput(destination);
            ValidatePath(temporary);
            if (publishDirectory)
            {
                RequireNewOutput(parent);
                token.ThrowIfCancellationRequested();
                Directory.Move(working, parent);
            }
            else
            {
                token.ThrowIfCancellationRequested();
                File.Move(temporary, destination, overwrite: false);
            }
            committed = true;
            return digest;
        }
        finally
        {
            if (started && !committed) ArchivePathGuard.DeleteTemporaryFile(temporary);
            if (publishDirectory && !committed && Directory.Exists(working))
            {
                ValidatePath(working);
                Directory.Delete(working, recursive: false);
            }
        }
    }
}

using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using UnZipTool.Core.Models;
using UnZipTool.Core.IO;

namespace UnZipTool.Core.Services;

public static class SelfExtractingArchive
{
    private static readonly byte[] Magic = Encoding.ASCII.GetBytes("FBXSFX01");
    private const int FooterSize = 64;

    public static async Task<ArchiveCreateResult> CreateAsync(ArchiveCreateOptions options, Stream template,
        IProgress<double>? progress = null, CancellationToken token = default)
    {
        if (options.Format != ArchiveWriteFormat.Zip || options.IsSplit)
            throw new ArgumentException("自解压文件只支持 ZIP，且不能分卷。");
        var output = Path.GetFullPath(options.DestinationPath);
        if (options.SourcePaths.Any(p => string.Equals(Path.GetFullPath(p), output, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("输出文件不能覆盖要压缩的源文件，请换一个保存位置。");
        if (!output.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("自解压文件请保存为 .exe。");
        var destination = ArchiveOutputTarget.Capture(output);
        options.ApprovedOutputs?.Verify(destination);
        var parent = Path.GetDirectoryName(output)!;
        Directory.CreateDirectory(parent);
        var prefix = Path.Combine(parent, ".filebox-sfx-" + Guid.NewGuid().ToString("N"));
        var zip = prefix + ".zip";
        var temporary = prefix + ".tmp";
        try
        {
            var result = await new ArchiveCreateService().CreateAsync(options with { DestinationPath = zip, ApprovedOutputs = null },
                new ForwardProgress(p => progress?.Report(p * .75)), token);
            await using (var target = new FileStream(temporary, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                await template.CopyToAsync(target, token);
                if (target.Length < 2) throw new InvalidDataException("自解压模板不完整。");
                target.Position = 0;
                if (target.ReadByte() != 'M' || target.ReadByte() != 'Z') throw new InvalidDataException("自解压模板无效。");
                target.Position = target.Length;
                var offset = target.Position;
                await using var payload = File.OpenRead(zip);
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[65536];
                int count;
                while ((count = await payload.ReadAsync(buffer, token)) > 0)
                {
                    hash.AppendData(buffer, 0, count);
                    await target.WriteAsync(buffer.AsMemory(0, count), token);
                    progress?.Report(75 + 24 * payload.Position / Math.Max(1.0, payload.Length));
                }
                var footer = new byte[FooterSize];
                Magic.CopyTo(footer, 0);
                BinaryPrimitives.WriteInt32LittleEndian(footer.AsSpan(8), 1);
                BinaryPrimitives.WriteInt64LittleEndian(footer.AsSpan(16), offset);
                BinaryPrimitives.WriteInt64LittleEndian(footer.AsSpan(24), payload.Length);
                hash.GetHashAndReset().CopyTo(footer, 32);
                await target.WriteAsync(footer, token);
                await target.FlushAsync(token);
            }
            token.ThrowIfCancellationRequested();
            destination.Publish(temporary);
            progress?.Report(100);
            return result with { DestinationPath = output, ArchiveBytes = new FileInfo(output).Length };
        }
        finally { TryDelete(zip); TryDelete(temporary); }
    }

    public static async Task ExtractAsync(string executable, string destination, string? password = null,
        IProgress<double>? progress = null, CancellationToken token = default)
    {
        var target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        ArchivePathGuard.ValidateRoot(target);
        var existingDirectory = Directory.Exists(target);
        if (File.Exists(target) || existingDirectory && Directory.EnumerateFileSystemEntries(target).Any())
            throw new IOException("目标目录已有内容，请选择空目录，避免覆盖原文件。");
        var parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(target));
        if (string.IsNullOrEmpty(parent)) throw new IOException("请选择一个文件夹，而不是磁盘根目录。");
        Directory.CreateDirectory(parent);
        var stage = Path.Combine(parent, ".filebox-extract-" + Guid.NewGuid().ToString("N"));
        var temporary = Path.Combine(Path.GetTempPath(), "filebox-payload-" + Guid.NewGuid().ToString("N") + ".zip");
        try
        {
            await using (var source = File.OpenRead(executable))
            {
                if (source.Length < FooterSize + 2) throw new InvalidDataException("这不是完整的文件盒子自解压文件。");
                source.Position = source.Length - FooterSize;
                var footer = new byte[FooterSize];
                await source.ReadExactlyAsync(footer, token);
                var offset = BinaryPrimitives.ReadInt64LittleEndian(footer.AsSpan(16));
                var length = BinaryPrimitives.ReadInt64LittleEndian(footer.AsSpan(24));
                if (!footer.AsSpan(0, 8).SequenceEqual(Magic) || BinaryPrimitives.ReadInt32LittleEndian(footer.AsSpan(8)) != 1
                    || offset < 2 || length <= 0 || offset > source.Length - FooterSize
                    || length != source.Length - FooterSize - offset)
                    throw new InvalidDataException("自解压数据索引损坏，请重新获取文件。");
                source.Position = offset;
                await using var payload = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[65536];
                long remaining = length;
                while (remaining > 0)
                {
                    var count = await source.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, remaining)), token);
                    if (count == 0) throw new InvalidDataException("自解压文件被截断。");
                    hash.AppendData(buffer, 0, count);
                    await payload.WriteAsync(buffer.AsMemory(0, count), token);
                    remaining -= count;
                    progress?.Report(20 * (length - remaining) / (double)length);
                }
                if (!CryptographicOperations.FixedTimeEquals(hash.GetHashAndReset(), footer.AsSpan(32, 32)))
                    throw new InvalidDataException("自解压数据校验失败，请重新获取文件。");
            }
            token.ThrowIfCancellationRequested();
            await new ArchiveService().ExtractToDirectoryAsync(temporary, stage,
                new ForwardProgress(p => progress?.Report(20 + p * .79)), token, password);
            token.ThrowIfCancellationRequested();
            ArchivePathGuard.ValidateRoot(target);
            ArchivePathGuard.ValidateRoot(stage);
            if (!existingDirectory)
            {
                Directory.Move(stage, target);
            }
            else
            {
                // Keep the caller's original empty folder, including its permissions.
                if (Directory.EnumerateFileSystemEntries(target).Any())
                    throw new IOException("输出目录已变化，请选择其他空目录。");
                var batch = new StagedFiles(token);
                try
                {
                    foreach (var child in Directory.GetFileSystemEntries(stage))
                    {
                        token.ThrowIfCancellationRequested();
                        batch.Move(child, Path.Combine(target, Path.GetFileName(child)));
                    }
                }
                catch (Exception error)
                {
                    batch.RollBackAfter(error);
                    throw;
                }
            }
            progress?.Report(100);
        }
        finally
        {
            TryDelete(temporary);
            // stage is a locally generated sibling directory, never the user destination.
            if (Directory.Exists(stage)) { try { ArchivePathGuard.ValidateRoot(stage); Directory.Delete(stage, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        }
    }

    private static void TryDelete(string file) { try { ArchivePathGuard.DeleteTemporaryFile(file); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    private sealed class ForwardProgress(Action<double> report) : IProgress<double> { public void Report(double value) => report(value); }
}

using System.IO;
using ICSharpCode.SharpZipLib.Checksum;
using ICSharpCode.SharpZipLib.Zip;
using UnZipTool.Core.IO;
using UnZipTool.Core.Exceptions;
using UnZipTool.Core.Formats;

namespace UnZipTool.Core.Services;

public sealed record ArchivePreview(byte[] Data, bool IsImage);
public static class SafeArchivePreview
{
    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".txt", ".md", ".json", ".csv", ".log", ".xml", ".yaml", ".yml", ".ini", ".cs", ".py", ".js", ".css", ".html", ".sql", ".toml" };
    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".png", ".jpg", ".jpeg", ".bmp" };
    public static bool CanPreview(string name) => TextExtensions.Contains(Path.GetExtension(name)) || ImageExtensions.Contains(Path.GetExtension(name));
    public static Task<ArchivePreview> ReadAsync(string path, string entryName, string? password = null,
        CancellationToken token = default) => Task.Run(() => ReadEntry(path, entryName, password, token), token);

    private static ArchivePreview ReadEntry(string path, string entryName, string? password, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!CanPreview(entryName)) throw new InvalidOperationException("此类型暂不支持软件内预览，请解压后使用对应软件打开。");
        var image = ImageExtensions.Contains(Path.GetExtension(entryName)); var limit = image ? 20 * 1024 * 1024 : 2 * 1024 * 1024;
        if (PrivateZip.IsPrivate(path))
        {
            using var payload = PrivateZip.Open(path, password, token);
            return ReadEntry(payload.Path, entryName, null, token);
        }
        using var source = ArchiveInput.OpenRead(path);
        var budget = ArchiveExpansionBudget.ForLength(ArchiveInput.CompressedLength(path, source));
        byte[] Read(Stream input, long size, long? expectedCrc = null)
        {
            budget.CheckDeclared(size);
            if (size > limit) throw new IOException("文件超过预览上限（文本 2 MB、图片 20 MB），请先解压。");
            using var output = new MemoryStream(); var buffer = new byte[65536]; var crc = new Crc32(); int n;
            while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                token.ThrowIfCancellationRequested(); if (output.Length + n > limit) throw new IOException("文件超过预览上限。");
                budget.Consume(n);
                output.Write(buffer, 0, n); crc.Update(new ArraySegment<byte>(buffer, 0, n));
            }
            if (size >= 0 && size != output.Length || expectedCrc is not null && crc.Value != expectedCrc)
                throw new InvalidDataException("预览数据校验失败。");
            return output.ToArray();
        }
        if (ArchiveFormatDetector.Detect(path) == ArchiveFormat.Zip)
        {
            using var zip = new ZipFile(source, true, ArchiveTextEncoding.CreateZipCodec()) { Password = password };
            var plan = new ArchiveExtractionPlan([entryName]);
            foreach (ZipEntry item in zip)
            {
                token.ThrowIfCancellationRequested();
                plan.Observe(item.Name, item.IsDirectory);
            }
            var index = zip.FindEntry(entryName, false);
            if (index < 0) throw new IOException("包内文件已变化，请重新打开。");
            var entry = zip[index]; if (entry.IsCrypted && string.IsNullOrEmpty(password)) throw new ArchiveEncryptedException(path);
            using var input = zip.GetInputStream(index);
            return new ArchivePreview(Read(input, entry.Size, entry.AESKeySize != 0 && entry.Crc == 0 ? null : entry.Crc), image);
        }
        if (StandaloneCompressedFile.TryGetInfo(path, measureLength: false, out var single))
        {
            if (single.FileName != entryName) throw new IOException("包内文件已变化，请重新打开。");
            using var decoder = StandaloneCompressedFile.OpenDecoder(path);
            return new ArchivePreview(Read(decoder, -1), image);
        }
        if (ArchiveService.UseTarReader(path))
        {
            using var logical = ArchiveService.OpenLogicalReader(path, password, token);
            var skip = new byte[65536];
            var plan = new ArchiveExtractionPlan([entryName]);
            ArchivePreview? selected = null;
            while (logical.MoveToNextEntry())
            {
                token.ThrowIfCancellationRequested();
                var entry = logical.Entry;
                plan.Observe(entry.Key, entry.IsDirectory);
                if (entry.IsDirectory) continue;
                budget.CheckDeclared(entry.Size);
                using var input = logical.OpenEntryStream();
                if (entry.Key == entryName)
                {
                    selected = new ArchivePreview(Read(input, entry.Size), image);
                    continue; // A later header may reveal an ambiguous name.
                }

                // Skipped members of a compressed TAR still cost real decoding work.
                int count;
                while ((count = input.Read(skip)) > 0)
                {
                    token.ThrowIfCancellationRequested();
                    budget.Consume(count);
                }
            }
            logical.Complete(token);
            return selected ?? throw new IOException("包内文件已变化，请重新打开。");
        }
        using var archive = ArchiveInput.OpenArchive(path, source, ArchiveTextEncoding.CreateReaderOptions(password));
        var found = ArchiveService.FindUniqueEntry(archive, entryName, token) ?? throw new IOException("包内文件不存在。");
        if (ArchiveService.HasEncryptedPayload(found) && string.IsNullOrEmpty(password)) throw new ArchiveEncryptedException(path);
        using var stream = found.OpenEntryStream(); return new ArchivePreview(Read(stream, found.Size), image);
    }
}

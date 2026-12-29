using System.IO;
using ICSharpCode.SharpZipLib.Checksum;
using ICSharpCode.SharpZipLib.Zip;
using SharpCompress.Common;
using UnZipTool.Core.Exceptions;
using UnZipTool.Core.Formats;
using UnZipTool.Core.IO;

namespace UnZipTool.Core.Services;

public sealed record ArchiveCheckResult(int Files, long Bytes, bool ChecksumsVerified)
{
    public string Describe() => ChecksumsVerified
        ? $"校验通过：{Files} 个文件，已核对 CRC 或加密认证。"
        : "已完成数据流读取。本格式未进行独立校验值核对，不能据此保证没有损坏。";
}

public sealed class ArchiveCheckService
{
    public Task<ArchiveCheckResult> CheckAsync(string path, string? password = null,
        IProgress<double>? progress = null, CancellationToken token = default) => Task.Run(() => Check(path, password, progress, token), token);

    private static ArchiveCheckResult Check(string path, string? password, IProgress<double>? progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (PrivateZip.IsPrivate(path))
        {
            using var payload = PrivateZip.Open(path, password, token);
            return Check(payload.Path, null, progress, token);
        }
        using var input = ArchiveInput.OpenRead(path);
        var budget = ArchiveExpansionBudget.ForLength(ArchiveInput.CompressedLength(path, input));
        var buffer = new byte[65536];
        var files = 0; long bytes = 0;
        if (ArchiveFormatDetector.Detect(path) == ArchiveFormat.Zip)
        {
            using var archive = new ZipFile(input, true, ArchiveTextEncoding.CreateZipCodec()) { Password = password };
            var total = archive.Cast<ZipEntry>().Where(e => e.IsFile).Sum(e => (double)Math.Max(0, e.Size));
            foreach (ZipEntry entry in archive)
            {
                token.ThrowIfCancellationRequested();
                if (!entry.IsFile) continue;
                if (entry.IsCrypted && string.IsNullOrEmpty(password)) throw new ArchiveEncryptedException(path);
                budget.CheckDeclared(entry.Size);
                using var stream = archive.GetInputStream(entry);
                var crc = new Crc32(); long read = 0; int count;
                while ((count = stream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    token.ThrowIfCancellationRequested();
                    budget.Consume(count);
                    crc.Update(new ArraySegment<byte>(buffer, 0, count)); read = checked(read + count);
                    progress?.Report(Math.Min(99, 99 * (bytes + (double)read) / Math.Max(1, total)));
                }
                if (read != entry.Size || (entry.AESKeySize == 0 || entry.Crc != 0) && crc.Value != entry.Crc)
                    throw new InvalidDataException($"数据校验失败：{entry.Name}");
                files++; bytes = checked(bytes + read);
                if (total == 0) progress?.Report(99.0 * files / Math.Max(1.0, archive.Count));
            }
            token.ThrowIfCancellationRequested(); progress?.Report(100);
            return new ArchiveCheckResult(files, bytes, true);
        }
        var expectedFiles = 0;
        void ReadEntry(Stream stream, string? key, long expectedSize)
        {
            budget.CheckDeclared(expectedSize);
            long read = 0; int count;
            while ((count = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                token.ThrowIfCancellationRequested();
                budget.Consume(count);
                read = checked(read + count);
            }
            if (expectedSize > 0 && read != expectedSize) throw new InvalidDataException($"数据不完整：{key}");
            files++; bytes = checked(bytes + read);
            if (expectedFiles > 0) progress?.Report(Math.Min(99, 99.0 * files / expectedFiles));
        }
        if (StandaloneCompressedFile.TryGetInfo(path, measureLength: false, out var single))
        {
            using var stream = StandaloneCompressedFile.OpenDecoder(path);
            ReadEntry(stream, single.FileName, -1);
            expectedFiles = 1;
        }
        else if (ArchiveService.UseTarReader(path))
        {
            using var logical = ArchiveService.OpenLogicalReader(path, password, token);
            while (logical.MoveToNextEntry())
            {
                token.ThrowIfCancellationRequested();
                var entry = logical.Entry;
                if (entry.IsDirectory) continue;
                if (entry.IsEncrypted && string.IsNullOrEmpty(password)) throw new ArchiveEncryptedException(path);
                using var stream = logical.OpenEntryStream();
                ReadEntry(stream, entry.Key, entry.Size);
                progress?.Report(logical.SourceProgress);
            }
            logical.Complete(token);
            token.ThrowIfCancellationRequested();
            progress?.Report(100);
            return new ArchiveCheckResult(files, bytes, false);
        }
        else
        {
            using var archive = ArchiveInput.OpenArchive(path, input, ArchiveTextEncoding.CreateReaderOptions(password));
            // Read the directory before opening any individual streams. Some formats
            // share a source cursor between lazy header loading and decompression.
            var entries = archive.Entries.Where(e => !e.IsDirectory).ToArray();
            // A protected 7z block may reject the password while advancing the
            // reader, before OpenEntryStream returns a stream to inspect.
            if (string.IsNullOrEmpty(password) && entries.Any(ArchiveService.HasEncryptedPayload))
                throw new ArchiveEncryptedException(path);
            expectedFiles = entries.Length;
            if (archive.Type == ArchiveType.SevenZip || archive.IsSolid)
            {
                using var reader = archive.ExtractAllEntries();
                while (reader.MoveToNextEntry())
                {
                    token.ThrowIfCancellationRequested(); if (reader.Entry.IsDirectory) continue;
                    using var stream = reader.OpenEntryStream();
                    ReadEntry(stream, reader.Entry.Key, reader.Entry.Size);
                }
            }
            else
            {
                foreach (var entry in entries)
                {
                    token.ThrowIfCancellationRequested();
                    using var stream = entry.OpenEntryStream();
                    ReadEntry(stream, entry.Key, entry.Size);
                }
            }
        }
        if (files != expectedFiles) throw new InvalidDataException("归档数据提前结束，文件数量不匹配。");
        token.ThrowIfCancellationRequested(); progress?.Report(100);
        return new ArchiveCheckResult(files, bytes, false);
    }
}

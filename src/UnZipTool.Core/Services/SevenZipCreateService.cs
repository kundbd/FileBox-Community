using System.IO;
using UnZipTool.Core.IO;
using UnZipTool.Core.Models;

namespace UnZipTool.Core.Services;

public sealed class SevenZipCreateService
{
    public async Task<ArchiveCreateResult> CreateAsync(ArchiveCreateOptions options,
        IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Level != ArchiveCompressionLevel.Normal || options.VolumeSizeBytes != 0 || !string.IsNullOrEmpty(options.Password))
            throw new ArgumentException("7z 仅支持标准档，暂不支持密码或分卷。");
        ArgumentException.ThrowIfNullOrWhiteSpace(options.DestinationPath);
        if (options.SourcePaths is null || options.SourcePaths.Count == 0) throw new ArgumentException("至少选择一个来源。");
        var destination = Path.GetFullPath(options.DestinationPath);
        if (!destination.EndsWith(".7z", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("7z 输出文件必须使用 .7z 扩展名。");
        var plan = await Task.Run(() => Enumerate(options, destination, cancellationToken), cancellationToken).ConfigureAwait(false);
        await new SevenZipPrototypeWriter().CreateAsync(plan.Entries, destination, progress, cancellationToken).ConfigureAwait(false);
        return new(destination, plan.Files, plan.Bytes, new FileInfo(destination).Length);
    }

    private sealed record Plan(List<SevenZipPrototypeEntry> Entries, int Files, long Bytes);
    private static Plan Enumerate(ArchiveCreateOptions options, string destination, CancellationToken token)
    {
        var entries = new List<SevenZipPrototypeEntry>();
        var files = 0; long bytes = 0;
        void Add(string path, string name, bool directory)
        {
            token.ThrowIfCancellationRequested();
            if (entries.Count >= SevenZipPrototypeWriter.MaxEntries) throw new IOException($"7z 写入器的元数据安全上限为 {SevenZipPrototypeWriter.MaxEntries} 个文件和目录。大量文件请使用 ZIP。");
            ArchivePathGuard.ValidateRoot(path);
            entries.Add(new(path, name, directory));
            if (!directory) { files++; bytes = checked(bytes + new FileInfo(path).Length); }
        }
        void Walk(string path, string prefix)
        {
            token.ThrowIfCancellationRequested();
            ArchivePathGuard.ValidateRoot(path);
            foreach (var child in Directory.EnumerateFileSystemEntries(path).Order(StringComparer.Ordinal))
            {
                token.ThrowIfCancellationRequested();
                ArchivePathGuard.ValidateRoot(child);
                var name = prefix + Path.GetFileName(child);
                if (Directory.Exists(child)) { Add(child, name, true); Walk(child, name + "/"); }
                else Add(child, name, false);
            }
        }
        foreach (var source in options.SourcePaths)
        {
            token.ThrowIfCancellationRequested();
            ArgumentException.ThrowIfNullOrWhiteSpace(source);
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
            ArchivePathGuard.ValidateRoot(full);
            var name = Path.GetFileName(full);
            if (Directory.Exists(full))
            {
                if (string.IsNullOrEmpty(name)) throw new ArgumentException("请选具体文件夹，不要选磁盘根目录。");
                if (destination.StartsWith(Path.EndsInDirectorySeparator(full) ? full : full + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException("输出 7z 不能放在来源文件夹内。");
                if (options.IncludeRootFolder)
                {
                    if (string.IsNullOrEmpty(name)) throw new ArgumentException("请选具体文件夹，不要选磁盘根目录。");
                    Add(full, name, true);
                }
                Walk(full, options.IncludeRootFolder ? name + "/" : "");
            }
            else if (File.Exists(full)) Add(full, name, false);
            else throw new FileNotFoundException("来源不存在。", full);
        }
        if (entries.Count == 0) throw new Exceptions.ArchiveServiceException(ArchiveCreateService.NoEntriesMessage);
        return new(entries, files, bytes);
    }
}

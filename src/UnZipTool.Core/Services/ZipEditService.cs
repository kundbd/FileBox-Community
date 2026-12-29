using System.IO;
using ICSharpCode.SharpZipLib.Zip;
using UnZipTool.Core.IO;
using UnZipTool.Core.Exceptions;

namespace UnZipTool.Core.Services;

public sealed record ZipEditRequest(IReadOnlyCollection<string>? Delete = null,
    IReadOnlyDictionary<string, string>? Rename = null, IReadOnlyList<string>? AddFiles = null)
{
    public OutputApproval? SourceVersion { get; init; }
}

/// <summary>Transactional ZIP rewrite. The original is never edited in place.</summary>
public sealed class ZipEditService
{
    public Task EditAsync(string path, ZipEditRequest request, string? password = null,
        IProgress<double>? progress = null, CancellationToken token = default) => Task.Run(async () =>
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || ArchiveInput.IsVolumePart(path))
            throw new InvalidOperationException("只能编辑未分卷的 ZIP 压缩包。");
        if (PrivateZip.IsPrivate(path)) throw new InvalidOperationException("文件名保护包请先解压，再重新制作。");
        var full = Path.GetFullPath(path);
        var original = ArchiveOutputTarget.Capture(full);
        if (request.SourceVersion is { } opened && opened.Find(full) != original)
            throw new InvalidOperationException("压缩包自打开后发生变化，请重新打开再编辑。");
        var budget = ArchiveExpansionBudget.ForLength(original.Length ?? throw new FileNotFoundException("压缩包已移动。", full));
        var temp = Path.Combine(Path.GetDirectoryName(full)!, $".filebox-edit-{Guid.NewGuid():N}.zip");
        var guardRoot = Path.Combine(Path.GetTempPath(), "filebox-name-validation-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (var zip = new ZipFile(full, ArchiveTextEncoding.CreateZipCodec()) { Password = password })
            {
                var names = new ArchiveNameIndex();
                var written = 0;
                var deletions = new HashSet<string>(request.Delete ?? [], StringComparer.Ordinal);
                var renames = request.Rename ?? new Dictionary<string, string>();
                // Never let one deletion or rename stand for several different payloads.
                // Reserve the original names before applying *any* edit, including deletions.
                var originalNames = new ArchiveExtractionPlan();
                var oldNames = new HashSet<string>(StringComparer.Ordinal);
                foreach (ZipEntry entry in zip)
                {
                    token.ThrowIfCancellationRequested();
                    originalNames.Observe(entry.Name, entry.IsDirectory);
                    oldNames.Add(entry.Name);
                }
                if (deletions.Any(n => !oldNames.Contains(n)) || renames.Keys.Any(n => !oldNames.Contains(n)))
                    throw new InvalidOperationException("压缩包已改变，请重新打开后操作。");
                await new ArchiveCheckService().CheckAsync(full, password, null, token).ConfigureAwait(false);
                using var output = new ZipOutputStream(new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None),
                    ArchiveTextEncoding.CreateZipCodec())
                    { Password = password };
                output.SetLevel(6);
                if (!string.IsNullOrEmpty(zip.ZipFileComment)) output.SetComment(zip.ZipFileComment);
                var encryptAdded = zip.Cast<ZipEntry>().Any(e => e.IsCrypted);
                var addedKeySize = zip.Cast<ZipEntry>().Where(e => e.IsCrypted).Select(e => e.AESKeySize).DefaultIfEmpty(0).Max();
                var buffer = new byte[65536];
                void Copy(Stream input, bool fromArchive)
                {
                    int n;
                    while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        token.ThrowIfCancellationRequested();
                        if (fromArchive) budget.Consume(n);
                        output.Write(buffer, 0, n);
                    }
                }
                void Reserve(string name, bool directory = false)
                {
                    if (!directory && (name.EndsWith('/') || name.EndsWith('\\')))
                        throw new IOException("不能将文件改名为目录。");
                    var normalized = ArchivePathGuard.Prepare(guardRoot, name, null);
                    names.Reserve(Path.GetRelativePath(guardRoot, normalized), directory);
                }
                foreach (ZipEntry entry in zip)
                {
                    token.ThrowIfCancellationRequested();
                    if (deletions.Contains(entry.Name)) continue;
                    if (((entry.ExternalFileAttributes >> 16) & 0xF000) == 0xA000)
                        throw new IOException("不编辑含链接条目的 ZIP。");
                    var name = renames.TryGetValue(entry.Name, out var renamed) ? renamed.Replace('\\', '/') : entry.Name;
                    if (entry.IsDirectory && !name.EndsWith('/')) name += "/";
                    Reserve(name, entry.IsDirectory);
                    var replacement = new ZipEntry(name) { DateTime = entry.DateTime, Size = entry.Size,
                        IsUnicodeText = true, AESKeySize = entry.AESKeySize, Comment = entry.Comment,
                        HostSystem = entry.HostSystem, ExternalFileAttributes = entry.ExternalFileAttributes };
                    if (entry.IsCrypted && string.IsNullOrEmpty(password)) throw new ArchiveEncryptedException(path);
                    // ZipOutputStream.Password applies to unencrypted entries too; explicitly clear it per entry.
                    output.Password = entry.IsCrypted ? password : null;
                    output.PutNextEntry(replacement);
                    if (entry.IsFile)
                    {
                        budget.CheckDeclared(entry.Size);
                        using var input = zip.GetInputStream(entry);
                        Copy(input, fromArchive: true);
                    }
                    output.CloseEntry();
                    written++;
                    progress?.Report(Math.Min(90, 90.0 * written / Math.Max(1, zip.Count)));
                }
                foreach (var source in request.AddFiles ?? [])
                {
                    token.ThrowIfCancellationRequested();
                    if (!File.Exists(source)) throw new FileNotFoundException("待添加文件不存在。", source);
                    ArchivePathGuard.ValidateRoot(source);
                    if (Path.GetFullPath(source).Equals(full, StringComparison.OrdinalIgnoreCase)) throw new IOException("不能把压缩包自身添加进去。");
                    var name = Path.GetFileName(source); Reserve(name);
                    output.Password = encryptAdded ? password : null;
                    output.PutNextEntry(new ZipEntry(name) { Size = new FileInfo(source).Length,
                        IsUnicodeText = true, DateTime = File.GetLastWriteTime(source), AESKeySize = addedKeySize });
                    using var input = File.OpenRead(source); Copy(input, fromArchive: false); output.CloseEntry();
                }
                output.Finish();
            }
            await new ArchiveCheckService().CheckAsync(temp, password, null, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            original.Publish(temp);
            progress?.Report(100);
        }
        finally { ArchivePathGuard.DeleteTemporaryFile(temp); }
    }, token);
}

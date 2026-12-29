using System.IO;
using UnZipTool.Core.Exceptions;
using UnZipTool.Core.IO;

namespace UnZipTool.Core.Services;

/// <summary>
/// 在目标盘的独立目录完成转换，再发布已经关闭的文件。
/// 外部程序即使返回成功，也必须交出本次生成的有效文件。
/// </summary>
internal sealed class ConversionOutput : IDisposable
{
    private readonly string _destination;
    private readonly ArchiveOutputTarget _original;
    private readonly IDisposable? _lease;
    private StagedFiles? _temporary;
    private bool _published, _disposed;
    public string DirectoryPath { get; }
    public string FilePath { get; }

    public ConversionOutput(string destinationPath, string? producedFileName = null)
        : this(destinationPath, producedFileName, null) { }

    public ConversionOutput(string destinationPath, string? producedFileName, OutputApproval? approvedOutputs)
        : this(destinationPath, producedFileName, approvedOutputs, default) { }

    public ConversionOutput(string destinationPath, string? producedFileName, OutputApproval? approvedOutputs,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        _destination = Path.GetFullPath(destinationPath);
        var parent = Path.GetDirectoryName(_destination)
            ?? throw new ArchiveServiceException("请选择有效的输出目录。");
        var name = producedFileName ?? Path.GetFileName(_destination);
        if (string.IsNullOrWhiteSpace(name) || name != Path.GetFileName(name) || name is "." or "..")
            throw new ArchiveServiceException("输出文件名无效。");

        _original = ArchiveOutputTarget.Capture(_destination, token: token);
        approvedOutputs?.Verify(_original);
        DirectoryPath = Path.Combine(parent, ".filebox-" + Guid.NewGuid().ToString("N"));
        FilePath = Path.Combine(DirectoryPath, name);
        Directory.CreateDirectory(DirectoryPath);
        _lease = StagedFiles.PinDirectory(DirectoryPath);
    }

    public long Publish(CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_published) throw new InvalidOperationException("转换结果已经发布。");
        token.ThrowIfCancellationRequested();
        ArchivePathGuard.ValidateRoot(FilePath);
        if (!File.Exists(FilePath))
            throw new ArchiveServiceException("没有生成转换结果。请检查文件是否损坏或当前引擎是否支持此格式。");

        long length;
        using (var stream = File.Open(FilePath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            length = stream.Length;
            if (length == 0)
                throw new ArchiveServiceException("转换生成了空文件，原文件已保留。");

            if (Path.GetExtension(_destination).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
            {
                Span<byte> header = stackalloc byte[5];
                if (stream.Read(header) != header.Length || !header.SequenceEqual("%PDF-"u8))
                    throw new ArchiveServiceException("转换结果不是有效的 PDF，原文件已保留。");
            }
        }

        _temporary = new StagedFiles(token);
        _temporary.RememberTemporary(FilePath);
        if (ArchiveOutputTarget.Capture(_destination, token: token) != _original)
            throw new ArchiveServiceException("转换期间目标文件已改变，请检查后重试。");

        token.ThrowIfCancellationRequested();
        var batch = new StagedFiles(token);
        try
        {
            if (Path.GetExtension(_destination).Equals(".html", StringComparison.OrdinalIgnoreCase))
                PublishWebResources(batch, token);
            token.ThrowIfCancellationRequested();
            _original.Publish(FilePath);
            _published = true;
            return length;
        }
        catch (Exception error)
        {
            batch.RollBackAfter(error);
            throw;
        }
    }

    // 同一路径也可能以短文件名、硬链接或大小写不同的形式出现。
    internal bool ReplacesSource(string path, CancellationToken token) =>
        _destination.Equals(Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase)
        || _original.Identity is { } id && FileIdentity.Read(path, token) == id;

    // Word 与 LibreOffice 导出网页时可能附带图片或资源目录。
    // 用户的覆盖确认只针对主文件，不能替换另一个网页的资源。
    private void PublishWebResources(StagedFiles batch, CancellationToken token)
    {
        var companions = new List<(string Source, string Destination)>();
        foreach (var item in Directory.EnumerateFileSystemEntries(DirectoryPath))
        {
            token.ThrowIfCancellationRequested();
            if (item.Equals(FilePath, StringComparison.OrdinalIgnoreCase)) continue;
            _temporary!.RememberTemporary(item);
            companions.Add((item, Path.Combine(Path.GetDirectoryName(_destination)!, Path.GetFileName(item))));
        }
        foreach (var (item, target) in companions)
        {
            token.ThrowIfCancellationRequested();
            ArchivePathGuard.ValidateRoot(item);
            ArchivePathGuard.ValidateRoot(target);
            if (File.Exists(target) || Directory.Exists(target) || target.Equals(_destination, StringComparison.OrdinalIgnoreCase))
                throw new ArchiveServiceException($"网页资源「{Path.GetFileName(item)}」已存在，请另选输出目录。");
        }

        foreach (var (source, target) in companions)
            batch.Move(source, target);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            // 已发布过的名字不再属于本次任务。即便目录里又出现同名文件也不能清理。
            if (!_published)
            {
                if (_temporary is null) ArchivePathGuard.DeleteTemporaryFile(FilePath);
                else _temporary.RollBack();
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // 未释放或不再安全的路径留给用户处理。
        }
        finally { _lease?.Dispose(); }

        // 不能因为存在未知内容而递归删除整个输出暂存区。
        RemoveTemporaryDirectory(DirectoryPath, recursive: false);
    }

    internal static void RemoveTemporaryDirectory(string path, bool recursive = true)
    {
        try
        {
            ArchivePathGuard.ValidateRoot(path);
            Directory.Delete(path, recursive);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 外部程序尚在释放文件时，保留临时目录，避免覆盖原始异常或误删用户资料。
        }
    }
}

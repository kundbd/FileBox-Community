using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using UnZipTool.Core.Services;
using Xunit;

namespace UnZipTool.Tests;

public sealed class EngineClosePipelineTests : IDisposable
{
    private static readonly Assembly CoreAssembly = typeof(ArchiveService).Assembly;
    private static readonly Type PipelineType = CoreAssembly.GetType("UnZipTool.Core.IO.ArchiveClosePipeline")
        ?? throw new InvalidOperationException("未找到 ArchiveClosePipeline 内部类型。");
    private static readonly Type WriterType = CoreAssembly.GetType("UnZipTool.Core.IO.ArchiveEntryWriter")
        ?? throw new InvalidOperationException("未找到 ArchiveEntryWriter 内部类型。");

    private readonly string _root = Path.Combine(Path.GetTempPath(), "filebox-closepipe-" + Guid.NewGuid().ToString("N"));
    public EngineClosePipelineTests() => Directory.CreateDirectory(_root);

    [Fact]
    public void 两文件Complete成功SHA_UTC_无pending可独占重开()
    {
        var f1 = Path.Combine(_root, "a.bin"); var f2 = Path.Combine(_root, "b.bin");
        var p1 = new byte[] { 1, 2, 3, 4 }; var p2 = new byte[] { 5, 6, 7, 8, 9 };
        var t1 = new DateTime(2025, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        var t2 = new DateTime(2025, 2, 2, 12, 0, 0, DateTimeKind.Utc);
        using (var s = BeginScope())
        {
            WriteStream(() => new MemoryStream(p1), f1, modifiedTime: t1, expectedSize: p1.Length);
            WriteStream(() => new MemoryStream(p2), f2, modifiedTime: t2, expectedSize: p2.Length);
            CompleteScope(s);
        }
        Assert.Equal(SHA256.HashData(p1), SHA256.HashData(File.ReadAllBytes(f1)));
        Assert.Equal(SHA256.HashData(p2), SHA256.HashData(File.ReadAllBytes(f2)));
        Assert.Equal(t1, File.GetLastWriteTimeUtc(f1));
        Assert.Equal(t2, File.GetLastWriteTimeUtc(f2));
        Assert.Empty(Directory.EnumerateFiles(_root, "*pending*"));
        using var fs = new FileStream(f1, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.True(fs.CanRead);
    }

    [Fact]
    public void scopeDispose无Complete不发布原目标保持()
    {
        var f = Path.Combine(_root, "orig.bin");
        File.WriteAllText(f, "original");
        using (var s = BeginScope()) { WriteStream(() => new MemoryStream([1, 2, 3]), f); }
        Assert.Equal("original", File.ReadAllText(f));
        Assert.Empty(Directory.EnumerateFiles(_root, "*pending*"));
    }

    [Fact]
    public void 预取消原目标保持()
    {
        var f = Path.Combine(_root, "cancel_pre.bin");
        File.WriteAllText(f, "initial");
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        using var s = BeginScope(cts.Token);
        Assert.ThrowsAny<OperationCanceledException>(() => WriteStream(() => new MemoryStream([1, 2]), f, token: cts.Token));
        Assert.Equal("initial", File.ReadAllText(f));
        Assert.Empty(Directory.EnumerateFiles(_root, "*pending*"));
    }

    [Fact]
    public void callback关闭错误原目标保护()
    {
        var f = Path.Combine(_root, "err.bin");
        File.WriteAllText(f, "guard");
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        Assert.Throws<IOException>(() =>
        {
            using var s = BeginScope(cts.Token, () => throw new IOException("disk full"));
            WriteStream(() => new MemoryStream([1, 2]), f, token: cts.Token);
            CompleteScope(s);
        });
        Assert.Equal("guard", File.ReadAllText(f));
        Assert.Empty(Directory.EnumerateFiles(_root, "*pending*"));
    }

    [Fact]
    public void decoderDispose认证失败原目标保护()
    {
        var f = Path.Combine(_root, "auth.bin");
        File.WriteAllText(f, "guard-auth");
        using var s = BeginScope();
        Assert.Throws<IOException>(() => WriteStream(() => new FaultyDisposeStream([1, 2, 3]), f));
        Assert.Equal("guard-auth", File.ReadAllText(f));
        Assert.Empty(Directory.EnumerateFiles(_root, "*pending*"));
    }

    [Fact]
    public void 第二entry长度失败并清理()
    {
        var f1 = Path.Combine(_root, "entry1.bin"); var f2 = Path.Combine(_root, "entry2.bin");
        File.WriteAllText(f2, "orig2");
        using var s = BeginScope();
        WriteStream(() => new MemoryStream([1]), f1, expectedSize: 1);
        Assert.Throws<IOException>(() => WriteStream(() => new MemoryStream([2]), f2, expectedSize: 99));
        Assert.Equal("orig2", File.ReadAllText(f2));
        Assert.Empty(Directory.EnumerateFiles(_root, "*pending*"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void 同名待发布内容冲突时不发布任一版本(bool existed)
    {
        var f = Path.Combine(_root, "same.bin");
        if (existed) File.WriteAllBytes(f, [0x42]);
        using (var s = BeginScope())
        {
            WriteStream(() => new MemoryStream([1, 1]), f);
            var error = Assert.Throws<IOException>(() => WriteStream(() => new MemoryStream([2, 2, 2]), f));
            Assert.Contains("冲突", error.Message);
        }
        if (existed) Assert.Equal(new byte[] { 0x42 }, File.ReadAllBytes(f));
        else Assert.False(File.Exists(f));
        Assert.Empty(Directory.EnumerateFiles(_root, "*pending*"));
    }

    [Fact]
    public void 嵌套scope恢复()
    {
        var fOuter = Path.Combine(_root, "out.bin"); var fInner = Path.Combine(_root, "in.bin");
        using (var outer = BeginScope())
        {
            using (var inner = BeginScope()) { WriteStream(() => new MemoryStream([8]), fInner); }
            WriteStream(() => new MemoryStream([9]), fOuter);
            CompleteScope(outer);
        }
        Assert.False(File.Exists(fInner));
        Assert.Equal(new byte[] { 9 }, File.ReadAllBytes(fOuter));
        Assert.Empty(Directory.EnumerateFiles(_root, "*pending*"));
    }

    [Fact]
    public void 取消afterWrite_beforeComplete无pending()
    {
        var f = Path.Combine(_root, "cancel_after.bin");
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var s = BeginScope(cts.Token);
        try
        {
            WriteStream(() => new MemoryStream([1, 2, 3]), f, token: cts.Token);
            cts.Cancel();
            Assert.ThrowsAny<OperationCanceledException>(() => CompleteScope(s));
        }
        finally { s.Dispose(); }
        Assert.False(File.Exists(f));
        Assert.Empty(Directory.EnumerateFiles(_root, "*pending*"));
    }

    private static IDisposable BeginScope(CancellationToken token = default, Action? beforeClose = null)
    {
        var m = PipelineType.GetMethod("BeginForTests", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("未找到 ArchiveClosePipeline.BeginForTests。");
        try { return (IDisposable)m.Invoke(null, [token, beforeClose])!; }
        catch (TargetInvocationException tie) when (tie.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(tie.InnerException).Throw(); throw;
        }
    }

    private static void CompleteScope(IDisposable scope)
    {
        var m = scope.GetType().GetMethod("Complete", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("未找到 Complete 方法。");
        try { m.Invoke(scope, null); }
        catch (TargetInvocationException tie) when (tie.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(tie.InnerException).Throw();
        }
    }

    private static void WriteStream(Func<Stream> openInput, string destination, CancellationToken token = default,
        long expectedSize = -1, DateTime? modifiedTime = null, uint? expectedCrc = null, Action<long>? bytesCopied = null)
    {
        var m = WriterType.GetMethod("WriteStream", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic,
            null, [typeof(Func<Stream>), typeof(string), typeof(CancellationToken), typeof(long), typeof(DateTime?), typeof(uint?), typeof(Action<long>)], null)
            ?? throw new InvalidOperationException("未找到 ArchiveEntryWriter.WriteStream。");
        try { m.Invoke(null, [openInput, destination, token, expectedSize, modifiedTime, expectedCrc, bytesCopied]); }
        catch (TargetInvocationException tie) when (tie.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(tie.InnerException).Throw();
        }
    }

    public void Dispose()
    {
        var full = Path.GetFullPath(_root);
        var tempPrefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(tempPrefix, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("非法路径。");
        if (Directory.Exists(full)) Directory.Delete(full, recursive: true);
    }

    private sealed class FaultyDisposeStream(byte[] data) : MemoryStream(data)
    {
        protected override void Dispose(bool disposing) { base.Dispose(disposing); throw new IOException("认证失败"); }
    }
}

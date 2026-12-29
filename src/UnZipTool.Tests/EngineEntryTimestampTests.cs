using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using UnZipTool.Core.Services;
using Xunit;

namespace UnZipTool.Tests;

public sealed class EngineEntryTimestampTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "filebox-entry-time-" + Guid.NewGuid().ToString("N"));
    public EngineEntryTimestampTests() => Directory.CreateDirectory(_root);

    [Theory]
    [InlineData(0, DateTimeKind.Utc)]
    [InlineData(1, DateTimeKind.Utc)]
    [InlineData(4096, DateTimeKind.Local)]
    [InlineData(65537, DateTimeKind.Unspecified)]
    public void SuccessfulWrite_PreservesContentAndTimestampAfterClosing(int size, DateTimeKind kind)
    {
        var bytes = new byte[size];
        new Random(11).NextBytes(bytes);
        var modified = new DateTime(2024, 3, 15, 12, 13, 14, kind);
        var target = Path.Combine(_root, "written.bin");
        Write(() => new MemoryStream(bytes), target, size, modified);
        Assert.Equal(SHA256.HashData(bytes), SHA256.HashData(File.ReadAllBytes(target)));
        Assert.InRange(Math.Abs((File.GetLastWriteTimeUtc(target) - modified.ToUniversalTime()).TotalSeconds), 0, 2);
        // FileShare.None must no longer be held when the public write returns.
        using var reopened = new FileStream(target, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Empty(Directory.GetFiles(_root, ".filebox-pending-*"));
    }

    [Fact]
    public void DecoderDisposalAuthenticationFailure_PreservesOldContentAndTimeAndRemovesPending()
    {
        var target = Path.Combine(_root, "existing.bin");
        File.WriteAllBytes(target, [1, 2, 3]);
        var oldTime = new DateTime(2020, 1, 2, 3, 4, 6, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(target, oldTime);
        var error = Assert.Throws<IOException>(() => Write(() => new AuthenticationFailureStream([4, 5, 6]),
            target, 3, new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc)));
        Assert.Contains("authentication", error.Message);
        Assert.Equal(new byte[] {1, 2, 3}, File.ReadAllBytes(target));
        Assert.InRange(Math.Abs((File.GetLastWriteTimeUtc(target) - oldTime).TotalSeconds), 0, 2);
        Assert.Empty(Directory.GetFiles(_root, ".filebox-pending-*"));
    }

    private static void Write(Func<Stream> input, string target, long size, DateTime modified)
    {
        var method = typeof(ArchiveService).Assembly.GetType("UnZipTool.Core.IO.ArchiveEntryWriter", true)!
            .GetMethod("WriteStream", BindingFlags.Static | BindingFlags.Public)!;
        try { method.Invoke(null, [input, target, CancellationToken.None, size, modified, null, null]); }
        catch (TargetInvocationException error) when (error.InnerException is not null)
        { ExceptionDispatchInfo.Capture(error.InnerException).Throw(); }
    }

    private sealed class AuthenticationFailureStream(byte[] bytes) : MemoryStream(bytes)
    {
        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing) throw new IOException("decoder authentication failed on disposal");
        }
    }

    public void Dispose()
    {
        var fullRoot = Path.GetFullPath(_root);
        var tempPrefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())) + Path.DirectorySeparatorChar;
        if (!fullRoot.StartsWith(tempPrefix, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException();
        Directory.Delete(fullRoot, recursive: true);
    }
}

using System.Diagnostics;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using UnZipTool.Core.Services;
using Xunit;

namespace UnZipTool.Tests;

public sealed class EnginePendingCleanupTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "filebox-cleanup-" + Guid.NewGuid().ToString("N"));
    private readonly List<string> _links = new();
    private static Type Writer => typeof(ArchiveService).Assembly.GetType("UnZipTool.Core.IO.ArchiveEntryWriter", true)!;
    public EnginePendingCleanupTests() => Directory.CreateDirectory(_root);

    private static void Cleanup(string pending)
    {
        var method = Writer.GetMethod("CleanupPending", BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new InvalidOperationException("CleanupPending safety boundary is absent.");
        var identity = typeof(ArchiveService).Assembly.GetType("UnZipTool.Core.IO.FileIdentity", true)!
            .GetMethod("Read", BindingFlags.NonPublic | BindingFlags.Static)!;
        var stamp = File.Exists(pending) ? identity.Invoke(null, [pending, CancellationToken.None]) : null;
        Invoke(method, [pending, stamp]);
    }
    private static void Invoke(MethodInfo method, object?[] args)
    {
        try { method.Invoke(null, args); }
        catch (TargetInvocationException error) when (error.InnerException is not null)
        { ExceptionDispatchInfo.Capture(error.InnerException).Throw(); }
    }
    private void Junction(string link, string target)
    {
        Assert.True(OperatingSystem.IsWindows(), "Real junction coverage requires Windows; no silent skip.");
        foreach (var item in new[] { link, target })
            Assert.StartsWith(Path.GetFullPath(_root) + Path.DirectorySeparatorChar, Path.GetFullPath(item));
        var info = new ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true };
        info.Arguments = $"/c mklink /J \"{link}\" \"{target}\""; // Only generated fixture paths.
        using var process = Process.Start(info)!;
        var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(10000)) { process.Kill(); throw new TimeoutException("Fixture junction creation timeout."); }
        Assert.True(process.ExitCode == 0, stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult());
        _links.Add(link);
        Assert.True((File.GetAttributes(link) & FileAttributes.ReparsePoint) != 0);
    }
    [Fact]
    public void LegacyPrimitive_ActuallyFollowsJunction_OnlyInIsolatedFixture()
    {
        var outside = Path.Combine(_root, "outside"); Directory.CreateDirectory(outside);
        var sentinel = Path.Combine(outside, ".filebox-pending-sentinel"); File.WriteAllText(sentinel, "fixture");
        var alias = Path.Combine(_root, "alias"); Junction(alias, outside);
        var pending = Path.Combine(alias, Path.GetFileName(sentinel));
        // Reproduce the old finally's exact primitive; this is evidence of risk, NOT a safety pass.
        if (File.Exists(pending)) File.Delete(pending);
        Assert.False(File.Exists(sentinel));
    }
    [Fact]
    public void OrdinaryPendingIsRemoved_AndSiblingIsPreserved()
    {
        var pending = Path.Combine(_root, ".filebox-pending-local"); var sibling = Path.Combine(_root, "sibling");
        File.WriteAllText(pending, "incomplete"); File.WriteAllText(sibling, "keep");
        Cleanup(pending); Cleanup(pending);
        Assert.False(File.Exists(pending)); Assert.Equal("keep", File.ReadAllText(sibling));
    }
    [Fact]
    public void RealJunctionAncestorIsRejected_ExternalSentinelHashUnchanged()
    {
        var outside = Path.Combine(_root, "outside"); Directory.CreateDirectory(outside);
        var sentinel = Path.Combine(outside, ".filebox-pending-sentinel"); File.WriteAllText(sentinel, "do not delete");
        var hash = SHA256.HashData(File.ReadAllBytes(sentinel));
        var alias = Path.Combine(_root, "alias"); Junction(alias, outside);
        var error = Assert.Throws<IOException>(() => Cleanup(Path.Combine(alias, Path.GetFileName(sentinel))));
        Assert.Contains("目录链接", error.Message);
        Assert.Equal(hash, SHA256.HashData(File.ReadAllBytes(sentinel)));
    }
    [Fact]
    public void PreviouslyOrdinaryAncestorReplacementIsRejected_NoSafetyCache()
    {
        var original = Path.Combine(_root, "original"); Directory.CreateDirectory(original);
        var pending = Path.Combine(original, ".filebox-pending-owned"); File.WriteAllText(pending, "owned incomplete");
        var guard = typeof(ArchiveService).Assembly.GetType("UnZipTool.Core.IO.ArchivePathGuard", true)!;
        Invoke(guard.GetMethod("ValidateRoot")!, [original]);
        var moved = Path.Combine(_root, "moved"); Directory.Move(original, moved);
        var outside = Path.Combine(_root, "outside"); Directory.CreateDirectory(outside);
        var sentinel = Path.Combine(outside, Path.GetFileName(pending)); File.WriteAllText(sentinel, "external same basename");
        Junction(original, outside);
        Assert.Throws<IOException>(() => Cleanup(pending));
        Assert.Equal("external same basename", File.ReadAllText(sentinel));
        Assert.Equal("owned incomplete", File.ReadAllText(Path.Combine(moved, Path.GetFileName(pending))));
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WriterFailureOrCancellationPreservesOriginalAndCleansOwnedPending(bool cancel)
    {
        var target = Path.Combine(_root, "target.bin"); File.WriteAllText(target, "original");
        using var cancellation = new CancellationTokenSource();
        var method = Writer.GetMethod("WriteStream")!;
        Action<long> callback = _ => { if (cancel) cancellation.Cancel(); else throw new IOException("copy failure"); };
        var error = Record.Exception(() => Invoke(method, [new Func<Stream>(() => new MemoryStream([1,2,3])),
            target, cancellation.Token, 3L, null, null, callback]));
        if (cancel) Assert.IsAssignableFrom<OperationCanceledException>(error); else Assert.IsType<IOException>(error);
        Assert.Equal("original", File.ReadAllText(target));
        Assert.Empty(Directory.GetFiles(_root, ".filebox-pending-*"));
        using var exclusive = new FileStream(target, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReadOnlyPendingCleanupFailureDoesNotMaskAuthenticationOrCancellation(bool cancel)
    {
        var target = Path.Combine(_root, "target.bin"); File.WriteAllText(target, "original");
        using var cancellation = new CancellationTokenSource();
        string? pending = null;
        var decoder = new CallbackDisposeStream(() => {
            pending = Directory.GetFiles(_root, ".filebox-pending-*").Single();
            File.SetAttributes(pending, FileAttributes.ReadOnly);
            if (cancel) cancellation.Cancel(); else throw new IOException("decoder authentication failed");
        });
        try
        {
            var error = Record.Exception(() => Invoke(Writer.GetMethod("WriteStream")!,
                [new Func<Stream>(() => decoder), target, cancellation.Token, 3L, null, null, null]));
            if (cancel) Assert.IsAssignableFrom<OperationCanceledException>(error);
            else { Assert.IsType<IOException>(error); Assert.Equal("decoder authentication failed", error!.Message); }
            Assert.NotNull(error); Assert.Equal(true, error.Data["FileboxPendingCleanupBlocked"]);
            Assert.IsType<string>(error.Data["FileboxPendingCleanupError"]);
            Assert.Equal("original", File.ReadAllText(target)); Assert.NotNull(pending); Assert.True(File.Exists(pending));
            using var exclusive = new FileStream(pending, FileMode.Open, FileAccess.Read, FileShare.None);
        }
        finally { if (pending is not null && File.Exists(pending)) File.SetAttributes(pending, FileAttributes.Normal); }
    }
    private sealed class CallbackDisposeStream(Action callback) : MemoryStream(new byte[] { 1, 2, 3 })
    {
        private bool _called;
        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing && !_called) { _called = true; callback(); }
        }
    }
    public void Dispose()
    {
        var prefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())) + Path.DirectorySeparatorChar;
        if (!Path.GetFullPath(_root).StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException();
        foreach (var link in _links)
        {
            if (!Path.GetFullPath(link).StartsWith(Path.GetFullPath(_root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException();
            if ((File.GetAttributes(link) & FileAttributes.ReparsePoint) == 0) throw new InvalidOperationException("Fixture link replaced; refusing recursive cleanup.");
            Directory.Delete(link, false); // Delete the link itself before recursively removing our verified fixture.
        }
        Directory.Delete(_root, true);
    }
}

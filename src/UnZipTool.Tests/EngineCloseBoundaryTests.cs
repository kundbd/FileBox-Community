using System.Reflection;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using UnZipTool.Core.Services;

namespace UnZipTool.Tests;

public sealed class EngineCloseBoundaryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "filebox-close-boundary-" + Guid.NewGuid().ToString("N"));
    public EngineCloseBoundaryTests() => Directory.CreateDirectory(_root);
    [Fact]
    public void OutstandingCloseMustFinishBeforePublish()
    {
        using var gate = new ManualResetEventSlim();
        using var started = new ManualResetEventSlim();
        using var scope = Begin(() => { started.Set(); if (!gate.Wait(5000)) throw new IOException("Timed close gate"); });
        string path = Path.Combine(_root, "target"); File.WriteAllBytes(path, [1]);
        try
        {
            Write(() => new MemoryStream([2]), path, 1);
            Assert.True(started.Wait(5000));
            Assert.Equal(new byte[] { 1 }, File.ReadAllBytes(path));
            Assert.Single(Directory.GetFiles(_root, ".filebox-pending-*"));
            gate.Set(); Complete(scope);
            Assert.Equal(new byte[] { 2 }, File.ReadAllBytes(path));
            Assert.Empty(Directory.GetFiles(_root, ".filebox-pending-*"));
        }
        finally { gate.Set(); }
    }
    [Fact]
    public void UncompletedScopeDoesNotPublishAndDrainsClose()
    {
        string path = Path.Combine(_root, "target"); File.WriteAllBytes(path, [1]);
        using (var scope = Begin()) Write(() => new MemoryStream([2]), path, 1);
        Assert.Equal(new byte[] { 1 }, File.ReadAllBytes(path));
        Assert.Empty(Directory.GetFiles(_root, ".filebox-pending-*"));
    }
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void OutputChangedBeforePublishIsPreserved(bool pipeline, bool existed)
    {
        var target = Path.Combine(_root, "changed.txt");
        if (existed) File.WriteAllText(target, "old");
        using (var scope = pipeline ? Begin() : null)
        {
            void Publish()
            {
                Write(() =>
                {
                    File.WriteAllText(target, "new data from another writer");
                    return new MemoryStream([42]);
                }, target, 1);
                if (scope is not null) Complete(scope);
            }

            Assert.Throws<IOException>(Publish);
        }
        Assert.Equal("new data from another writer", File.ReadAllText(target));
        Assert.Empty(Directory.GetFiles(_root, ".filebox-pending-*"));
    }

    [Fact]
    public void FailedDecoderIsNotTransferredOrPublished()
    {
        string path = Path.Combine(_root, "target"); File.WriteAllBytes(path, [1]);
        using (var scope = Begin()) Assert.Throws<IOException>(() => Write(() => new FaultDecoder(), path, 1));
        Assert.Equal(new byte[] { 1 }, File.ReadAllBytes(path));
        Assert.Empty(Directory.GetFiles(_root, ".filebox-pending-*"));
    }
    [Fact]
    public void CloseWorkerErrorPreservesTargetAndIsObserved()
    {
        string path = Path.Combine(_root, "target"); File.WriteAllBytes(path, [1]);
        using (var scope = Begin(() => throw new IOException("injected close boundary")))
        {
            Write(() => new MemoryStream([2]), path, 1);
            var error = Assert.Throws<IOException>(() => Complete(scope));
            Assert.Contains("injected", error.Message);
        }
        Assert.Equal(new byte[] { 1 }, File.ReadAllBytes(path));
        using var input = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Empty(Directory.GetFiles(_root, ".filebox-pending-*"));
    }
    [Fact]
    public void ThirdPreparationPublishesOldestFirstAndMaintainsCapacity()
    {
        using var scope = Begin();
        string first = Path.Combine(_root, "first");
        Write(() => new MemoryStream([1]), first, 1);
        Write(() => new MemoryStream([2]), Path.Combine(_root, "second"), 1);
        Assert.Equal(2, Directory.GetFiles(_root, ".filebox-pending-*").Length);
        Write(() => { Assert.True(File.Exists(first)); return new MemoryStream([3]); }, Path.Combine(_root, "third"), 1);
        Assert.Equal(2, Directory.GetFiles(_root, ".filebox-pending-*").Length);
        Complete(scope);
        Assert.Empty(Directory.GetFiles(_root, ".filebox-pending-*"));
    }
    [Fact]
    public void CrcFailureAbortsEarlierUnpublishedEntry()
    {
        using var scope = Begin();
        string first = Path.Combine(_root, "first");
        Write(() => new MemoryStream([1]), first, 1);
        var writer = typeof(ArchiveService).Assembly.GetType("UnZipTool.Core.IO.ArchiveEntryWriter", true)!.GetMethod("WriteStream")!;
        Assert.Throws<IOException>(() => Invoke(writer, null, [new Func<Stream>(() => new MemoryStream([2])), Path.Combine(_root, "second"), CancellationToken.None, 1L, null, (uint)0, null]));
        Assert.False(File.Exists(first));
        Assert.Empty(Directory.GetFiles(_root, ".filebox-pending-*"));
    }
    [Fact]
    public void PublicationRevalidatesNewJunctionAfterOutputClose()
    {
        string mutable = Path.Combine(_root, "mutable"), moved = Path.Combine(_root, "moved"), outside = Path.Combine(_root, "outside");
        Directory.CreateDirectory(mutable); Directory.CreateDirectory(outside);
        string sentinel = Path.Combine(outside, "target"); File.WriteAllBytes(sentinel, [9]);
        using var scope = Begin();
        Write(() => new MemoryStream([2]), Path.Combine(mutable, "target"), 1);
        scope.GetType().GetProperty("BeforePublishForTests")!.SetValue(scope, new Action(() =>
        {
            Directory.Move(mutable, moved);
            var info = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true };
            info.ArgumentList.Add("-NoProfile"); info.ArgumentList.Add("-Command");
            info.ArgumentList.Add("$ErrorActionPreference='Stop'; New-Item -ItemType Junction -Path '" + mutable.Replace("'", "''") + "' -Target '" + outside.Replace("'", "''") + "' | Out-Null");
            using var helper = Process.Start(info)!;
            if (!helper.WaitForExit(5000)) { helper.Kill(); Assert.Fail("Junction helper timed out"); }
            Assert.Equal(0, helper.ExitCode);
        }));
        try
        {
            Assert.Throws<IOException>(() => Complete(scope));
            Assert.Equal(new byte[] { 9 }, File.ReadAllBytes(sentinel));
            Assert.Single(Directory.GetFiles(outside));
        }
        finally
        {
            // Delete only the junction itself, never recurse through it; restore our owned directory for cleanup.
            if (Directory.Exists(moved))
            {
                if ((File.GetAttributes(mutable) & FileAttributes.ReparsePoint) != 0) Directory.Delete(mutable, false);
                Directory.Move(moved, mutable);
            }
        }
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReplacedPendingIsNeitherPublishedNorRemoved(bool changeTarget)
    {
        string target = Path.Combine(_root, "target");
        File.WriteAllBytes(target, [1]);
        var scope = Begin();
        string? pending = null;
        scope.GetType().GetProperty("BeforePublishForTests")!.SetValue(scope, new Action(() =>
        {
            pending = Assert.Single(Directory.GetFiles(_root, ".filebox-pending-*"));
            var replacement = Path.Combine(_root, "new");
            File.WriteAllBytes(replacement, [3]);
            File.SetLastWriteTimeUtc(replacement, File.GetLastWriteTimeUtc(pending));
            File.Move(replacement, pending, overwrite: true);
            if (changeTarget) File.WriteAllBytes(target, [4]);
        }));
        try
        {
            Write(() => new MemoryStream([2]), target, 1);
            Assert.ThrowsAny<IOException>(() => Complete(scope));
        }
        finally
        {
            var cleanupError = Record.Exception(scope.Dispose);
            if (cleanupError is not null) Assert.IsType<IOException>(cleanupError);
        }
        Assert.NotNull(pending);
        Assert.Equal(new byte[] { 3 }, File.ReadAllBytes(pending));
        Assert.Equal(new byte[] { changeTarget ? (byte)4 : (byte)1 }, File.ReadAllBytes(target));
    }

    private static IDisposable Begin(Action? hook = null) => (IDisposable)Invoke(
        typeof(ArchiveService).Assembly.GetType("UnZipTool.Core.IO.ArchiveClosePipeline", true)!
            .GetMethod("BeginForTests", BindingFlags.Public | BindingFlags.Static)!, null, [CancellationToken.None, hook])!;
    private static void Complete(IDisposable scope) => Invoke(scope.GetType().GetMethod("Complete")!, scope, []);
    private static void Write(Func<Stream> input, string path, long size) => Invoke(
        typeof(ArchiveService).Assembly.GetType("UnZipTool.Core.IO.ArchiveEntryWriter", true)!.GetMethod("WriteStream")!,
        null, [input, path, CancellationToken.None, size, null, null, null]);
    private static object? Invoke(MethodInfo method, object? target, object?[] args)
    {
        try { return method.Invoke(target, args); }
        catch (TargetInvocationException e) when (e.InnerException is not null) { ExceptionDispatchInfo.Capture(e.InnerException).Throw(); throw; }
    }
    private sealed class FaultDecoder() : MemoryStream(new byte[] { 2 })
    {
        protected override void Dispose(bool disposing) { base.Dispose(disposing); if (disposing) throw new IOException("decoder authentication failed"); }
    }
    public void Dispose()
    {
        string path = Path.GetFullPath(_root);
        string prefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())) + Path.DirectorySeparatorChar;
        if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException();
        Directory.Delete(path, true);
    }
}

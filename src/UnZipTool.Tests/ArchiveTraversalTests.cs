using System.Formats.Tar;
using System.IO.Compression;
using UnZipTool.Core.Services;
using UnZipTool.Core.Exceptions;

namespace UnZipTool.Tests;

public sealed class ArchiveTraversalTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "uzt-slip-" + Guid.NewGuid().ToString("N"));
    private readonly ArchiveService _service = new();

    public ArchiveTraversalTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Theory]
    [InlineData("../outside.txt")]
    [InlineData("..\\outside.txt")]
    [InlineData("../../outside.txt")]
    [InlineData("C:/outside.txt")]
    [InlineData("folder/CON.txt")]
    [InlineData("folder/file.txt:stream")]
    [InlineData("folder/trailing. ")]
    public async Task MaliciousZipFileNamesCannotEscapeOrCreateFiles(string key)
    {
        var archive = Path.Combine(_root, "malicious.zip");
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
        using (var output = new StreamWriter(zip.CreateEntry(key).Open()))
            output.Write("attack");

        var destination = Path.Combine(_root, "output");
        await Assert.ThrowsAsync<CorruptedArchiveException>(() => _service.ExtractToDirectoryAsync(archive, destination));
        Assert.False(File.Exists(Path.Combine(_root, "outside.txt")));
        Assert.Empty(Directory.GetFiles(destination, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task MaliciousZipDirectoryEntryIsRejected()
    {
        var archive = Path.Combine(_root, "directory.zip");
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
        {
            zip.CreateEntry("../escaped/");
            using var output = new StreamWriter(zip.CreateEntry("safe.txt").Open());
            output.Write("safe");
        }
        await Assert.ThrowsAsync<CorruptedArchiveException>(() =>
            _service.ExtractToDirectoryAsync(archive, Path.Combine(_root, "output")));
        Assert.False(Directory.Exists(Path.Combine(_root, "escaped")));
    }

    [Fact]
    public async Task MaliciousTarFileNameIsRejected()
    {
        var archive = Path.Combine(_root, "malicious.tar");
        using (var output = File.Create(archive))
        using (var writer = new TarWriter(output))
        using (var data = new MemoryStream("attack"u8.ToArray()))
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "../outside.txt") { DataStream = data });

        await Assert.ThrowsAsync<CorruptedArchiveException>(() =>
            _service.ExtractToDirectoryAsync(archive, Path.Combine(_root, "output")));
        Assert.False(File.Exists(Path.Combine(_root, "outside.txt")));
    }

    [Fact]
    public async Task ExistingDirectoryLinkCannotRedirectExtraction()
    {
        var outside = Path.Combine(_root, "outside");
        var destination = Path.Combine(_root, "output");
        Directory.CreateDirectory(outside);
        Directory.CreateDirectory(destination);
        using var link = new ArchiveTestLink(Path.Combine(destination, "link"), outside);

        var archive = Path.Combine(_root, "link.zip");
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
        using (var output = new StreamWriter(zip.CreateEntry("link/inside.txt").Open()))
            output.Write("attack");

        await Assert.ThrowsAsync<CorruptedArchiveException>(() => _service.ExtractToDirectoryAsync(archive, destination));
        Assert.False(File.Exists(Path.Combine(outside, "inside.txt")));
    }

    [Fact]
    public async Task NormalUnicodeFileNameStillExtracts()
    {
        var archive = Path.Combine(_root, "normal.zip");
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
        using (var output = new StreamWriter(zip.CreateEntry("资料/中文 文件.txt").Open()))
            output.Write("safe");

        var destination = Path.Combine(_root, "output");
        await _service.ExtractToDirectoryAsync(archive, destination);
        Assert.Equal("safe", File.ReadAllText(Path.Combine(destination, "资料", "中文 文件.txt")));
    }
}

internal sealed class ArchiveTestLink : IDisposable
{
    private readonly string _link;

    public ArchiveTestLink(string link, string target)
    {
        var temp = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())) + Path.DirectorySeparatorChar;
        _link = Path.GetFullPath(link);
        Assert.StartsWith(temp, _link, StringComparison.OrdinalIgnoreCase);
        try { Directory.CreateSymbolicLink(link, target); }
        catch (Exception ex) when (OperatingSystem.IsWindows() && ex is IOException or UnauthorizedAccessException)
        {
            // Windows may require developer mode for symbolic links. An NTFS
            // junction exercises the same reparse-point guard without elevation.
            var start = new System.Diagnostics.ProcessStartInfo(
                Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))
            {
                UseShellExecute = false, CreateNoWindow = true
            };
            start.Environment["FILEBOX_TEST_LINK"] = link;
            start.Environment["FILEBOX_TEST_TARGET"] = target;
            start.ArgumentList.Add("-NoProfile");
            start.ArgumentList.Add("-NonInteractive");
            start.ArgumentList.Add("-Command");
            start.ArgumentList.Add("$ErrorActionPreference='Stop'; New-Item -ItemType Junction -Path $env:FILEBOX_TEST_LINK -Target $env:FILEBOX_TEST_TARGET | Out-Null");
            using var helper = System.Diagnostics.Process.Start(start)!;
            if (!helper.WaitForExit(30000))
            {
                helper.Kill();
                throw new TimeoutException("Unable to create an NTFS junction in the test directory.");
            }
            Assert.Equal(0, helper.ExitCode);
        }
        Assert.True((File.GetAttributes(_link) & FileAttributes.ReparsePoint) != 0);
    }

    public void Dispose()
    {
        // Remove only the link before the fixture can enumerate or delete its tree.
        Assert.True((File.GetAttributes(_link) & FileAttributes.ReparsePoint) != 0);
        Directory.Delete(_link, recursive: false);
    }
}

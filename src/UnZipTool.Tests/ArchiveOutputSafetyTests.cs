using UnZipTool.Core.Exceptions;
using UnZipTool.Core.IO;
using UnZipTool.Core.Models;
using UnZipTool.Core.Services;

namespace UnZipTool.Tests;

public sealed class ArchiveOutputSafetyTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("filebox-output-").FullName;
    private readonly ArchiveCreateService _creator = new();
    private const int VolumeSize = 16 * 1024;
    private string At(string file) => Path.Combine(_root, file);

    private string Source(string name, string content = "source")
    {
        var file = At(name);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, content);
        return file;
    }

    private void AssertNoStagingFiles() =>
        Assert.Empty(Directory.EnumerateFiles(_root, ".filebox-*", SearchOption.AllDirectories));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OutputAndVolumesMustNotReplaceAnInput(bool split)
    {
        var input = Source(split ? "data.zip.002" : "data.zip");
        var target = At("data.zip");
        await Assert.ThrowsAnyAsync<ArgumentException>(() =>
            _creator.CreateAsync(new([input], target, VolumeSizeBytes: split ? VolumeSize : 0)));
        Assert.Equal("source", File.ReadAllText(input));
        Assert.Single(Directory.EnumerateFiles(_root));
    }

    [Fact]
    public async Task MissingSourceInBatchDoesNotPublishAPartialArchive()
    {
        var existing = Source("out.zip", "original");
        var first = Source("a.txt");
        await Assert.ThrowsAnyAsync<ArgumentException>(() =>
            _creator.CreateAsync(new([first, At("missing.txt")], existing)));
        Assert.Equal("original", File.ReadAllText(existing));
        AssertNoStagingFiles();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SameNameFromDifferentFoldersDoesNotSilentlyDropEitherFile(bool encrypted)
    {
        var first = Source("one/hello.txt", "first");
        var second = Source("two/HELLO.txt", "second");
        var existing = Source("out.zip", "original");
        await Assert.ThrowsAnyAsync<IOException>(() => _creator.CreateAsync(
            new([first, second], existing, Password: encrypted ? Guid.NewGuid().ToString("N") : null)));
        Assert.Equal("original", File.ReadAllText(existing));
        AssertNoStagingFiles();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NeighboringPartFilesAreNeverUsedOrDeleted(bool split)
    {
        var input = Source("note.txt");
        var neighbors = new[] { "data.zip.part", "data.zip.001.part", "data.zip.002.part" };
        foreach (var path in neighbors) Source(path, path);
        await _creator.CreateAsync(new([input], At("data.zip"), VolumeSizeBytes: split ? VolumeSize : 0));
        foreach (var path in neighbors) Assert.Equal(path, File.ReadAllText(At(path)));
        AssertNoStagingFiles();
    }

    [Fact]
    public async Task LockedInputDoesNotReplaceTargetOrLeaveTemporaryData()
    {
        var input = Source("occupied.txt");
        var existing = Source("out.zip", "original");
        using var locked = new FileStream(input, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var error = await Assert.ThrowsAsync<ArchiveServiceException>(() =>
            _creator.CreateAsync(new([input], existing)));
        Assert.IsAssignableFrom<IOException>(error.InnerException);
        Assert.Equal("original", File.ReadAllText(existing));
        AssertNoStagingFiles();
    }

    [Fact]
    public async Task OutputCreatedDuringCompressionIsNotReplaced()
    {
        var file = Source("source.txt", new string('A', 64 * 1024));
        string destination = At("result.zip");
        var progress = new InlineProgress(value =>
        {
            if (value > 0 && !File.Exists(destination)) File.WriteAllText(destination, "created elsewhere");
        });
        await Assert.ThrowsAnyAsync<IOException>(() => _creator.CreateAsync(new([file], destination), progress));
        Assert.Equal("created elsewhere", File.ReadAllText(destination));
        AssertNoStagingFiles();
    }

    [Fact]
    public async Task ExistingTargetModifiedByAnotherWriterIsPreserved()
    {
        var file = Source("source.txt", new string('A', 64 * 1024));
        string destination = Source("result.zip", "old");
        var progress = new InlineProgress(value =>
        {
            if (value > 0 && File.ReadAllText(destination) == "old")
                File.WriteAllText(destination, "new content from another program");
        });
        await Assert.ThrowsAnyAsync<IOException>(() => _creator.CreateAsync(new([file], destination), progress));
        Assert.Equal("new content from another program", File.ReadAllText(destination));
        AssertNoStagingFiles();
    }

    [Fact]
    public async Task LongUnicodePathAndPunctuationRoundTrip()
    {
        var nested = string.Join(Path.DirectorySeparatorChar, Enumerable.Repeat("归档 🍃 [测试] 0123456789", 14));
        var source = Source(Path.Combine(nested, "α & β # %.txt"), "繁體 中文 / 日本語 / 🚀");
        var target = Path.Combine(_root, nested, "输出.zip");
        Assert.True(target.Length > 260);
        await _creator.CreateAsync(new([source], target));
        var outDir = At("verified");
        await new ArchiveService().ExtractToDirectoryAsync(target, outDir);
        Assert.Equal(File.ReadAllBytes(source), File.ReadAllBytes(Path.Combine(outDir, Path.GetFileName(source))));
        AssertNoStagingFiles();
    }

    [Fact]
    public async Task RecursivePackingRejectsDirectoryLinksWithoutReadingOutsideContent()
    {
        var source = Directory.CreateDirectory(At("input")).FullName;
        Source("input/safe.txt");
        var external = Source("unrelated/control.txt", "unchanged");
        using (new ArchiveTestLink(At("input/link"), At("unrelated")))
        {
            await Assert.ThrowsAnyAsync<IOException>(() => _creator.CreateAsync(new([source], At("out.zip"))));
            Assert.False(File.Exists(At("out.zip")));
        }
        Assert.False(Directory.Exists(At("input/link")));
        Assert.Equal("unchanged", File.ReadAllText(external));
        AssertNoStagingFiles();
    }

    [Fact]
    public void LockedSecondVolumeRollsBackTheFirstAndKeepsOldData()
    {
        var target = At("data.zip");
        var previous = new byte[3 * VolumeSize];
        new Random(41).NextBytes(previous);
        using (var stream = new SplittingStream(target, VolumeSize))
        {
            stream.Write(previous);
            stream.Commit();
        }
        using (var replacement = new SplittingStream(target, VolumeSize))
        using (var locked = File.OpenRead(target + ".002"))
        {
            replacement.Write(new byte[1024]);
            Assert.ThrowsAny<IOException>(() => replacement.Commit());
        }
        using var reopened = MultiVolumeStream.Open(target + ".001");
        var actual = new byte[previous.Length];
        reopened.ReadExactly(actual);
        Assert.Equal(previous, actual);
        AssertNoStagingFiles();
    }

    [Fact]
    public void CompetingWriterCannotReplaceAnAlreadyCommittedSet()
    {
        var target = At("data.zip");
        using (var first = new SplittingStream(target, VolumeSize))
        using (var second = new SplittingStream(target, VolumeSize))
        {
            first.Write("first"u8);
            second.Write("second"u8);
            first.Commit();
            first.Discard();
            Assert.ThrowsAny<IOException>(() => second.Commit());
        }
        Assert.Equal("first", File.ReadAllText(target + ".001"));
        AssertNoStagingFiles();
    }

    [Fact]
    public void InterruptedVolumeOpenReleasesPreviouslyOpenedHandles()
    {
        var first = Source("data.zip.001");
        var second = Source("data.zip.002");
        using var locked = new FileStream(second, FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.ThrowsAny<IOException>(() => MultiVolumeStream.Open(first));
        using var reopened = new FileStream(first, FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.True(reopened.Length > 0);
    }

    [Fact]
    public void IncompleteExistingSetIsNotOverwritten()
    {
        var tail = Source("data.zip.003");
        Assert.ThrowsAny<IOException>(() => new SplittingStream(At("data.zip"), VolumeSize));
        Assert.Equal("source", File.ReadAllText(tail));
        AssertNoStagingFiles();
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task SingleEntryRespectsApprovalForTheActualDestination(bool tar, bool initiallyPresent)
    {
        var source = Source("piece.txt", "in archive");
        var archive = At(tar ? "data.tar" : "data.zip");
        await _creator.CreateAsync(new([source], archive, tar ? ArchiveWriteFormat.Tar : ArchiveWriteFormat.Zip));
        var target = At("renamed.txt");
        if (initiallyPresent) File.WriteAllText(target, "previous");
        var approved = OutputApproval.Capture([target]);
        var service = new ArchiveService(overwriteExisting: true, approved: approved);
        // Advance past one Windows NTFS ChangeTime clock tick (~15.6 ms) for same-length in-place overwrite.
        await Task.Delay(40);
        File.WriteAllText(target, "external");

        var conflict = await Assert.ThrowsAsync<ArchiveDestinationConflictException>(
            () => service.ExtractEntryAsync(archive, "piece.txt", target));
        Assert.Equal(target, conflict.DestinationPath);
        Assert.Equal("external", File.ReadAllText(target));

        var retry = new ArchiveService(overwriteExisting: true, approved: OutputApproval.Capture([target]));
        await retry.ExtractEntryAsync(archive, "piece.txt", target);
        Assert.Equal("in archive", File.ReadAllText(target));
        AssertNoStagingFiles();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ChangedPendingVolumeMustSurviveCommitAndDiscard(bool attemptCommit)
    {
        var target = At("data.zip");
        var original = Source("data.zip.001", "original archive");
        string pending;
        using (var stream = new SplittingStream(target, VolumeSize))
        {
            stream.Write(new byte[VolumeSize]);
            pending = Assert.Single(stream.VolumePaths);
            File.Move(Source("other.txt", "other application"), pending, overwrite: true);
            if (attemptCommit) Assert.ThrowsAny<IOException>(() => stream.Commit());
            else stream.Discard();
        }

        Assert.Equal("other application", File.ReadAllText(pending));
        Assert.Equal("original archive", File.ReadAllText(original));
        Assert.Empty(Directory.GetFiles(_root, "*.bak"));
    }

    private sealed class InlineProgress(Action<double> action) : IProgress<double>
    {
        public void Report(double value) => action(value);
    }

    public void Dispose() => Directory.Delete(_root, true);
}

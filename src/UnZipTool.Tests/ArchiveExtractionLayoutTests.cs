using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using UnZipTool.Core.Exceptions;
using UnZipTool.Core.IO;
using UnZipTool.Core.Models;
using UnZipTool.Core.Services;

namespace UnZipTool.Tests;

public sealed class ArchiveExtractionLayoutTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("filebox-layout-").FullName;
    private readonly ArchiveService _engine = new();
    private string At(string name) => Path.GetFullPath(Path.Combine(_root, name));

    // Independent emitters let the tests create duplicate names, implicit
    // directories, and directory-only archives even if the app rejects them.
    private string Pack(string format, params string[] names)
    {
        var path = At("fixture." + format);
        if (format == "zip")
        {
            using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
            foreach (var name in names)
            {
                var entry = zip.CreateEntry(name);
                if (name.EndsWith('/')) continue;
                using var data = entry.Open();
                data.Write(Encoding.UTF8.GetBytes(name));
            }
        }
        else
        {
            using var file = File.Create(path);
            using var gzip = format == "tar.gz" ? new GZipStream(file, CompressionMode.Compress, true) : null;
            using var tar = new TarWriter((Stream?)gzip ?? file);
            foreach (var name in names)
            {
                if (name.EndsWith('/')) tar.WriteEntry(new PaxTarEntry(TarEntryType.Directory, name));
                else
                {
                    using var data = new MemoryStream(Encoding.UTF8.GetBytes(name));
                    tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, name) { DataStream = data });
                }
            }
        }
        return path;
    }

    private async Task AssertConflict(Func<Task> action)
    {
        var error = await Assert.ThrowsAsync<ArchiveEntryConflictException>(action);
        Assert.Contains("冲突", error.Message);
        Assert.Empty(Directory.GetFiles(_root, ".filebox-*", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData("zip", "a.txt", "a.txt")]
    [InlineData("zip", "目录/前缀.txt", "目录/前缀.TXT")]
    [InlineData("zip", "folder/File.txt", "folder\\file.TXT")]
    [InlineData("zip", "./folder/ITEM.txt", "folder//item.txt")]
    [InlineData("zip", "file", "FILE/")]
    [InlineData("zip", "file/", "file")]
    [InlineData("zip", "file", "file/nested.txt")]
    [InlineData("zip", "file/nested.txt", "FILE")]
    [InlineData("tar", "dir/data", "DIR/DATA")]
    [InlineData("tar.gz", "file/nested.txt", "file")]
    [InlineData("tar.gz", "data", "./data")]
    public async Task FullExtractionRejectsConflictBeforeWriting(string format, string a, string b)
    {
        var archive = Pack(format, "sentinel", "would-create/", "first.txt", a, b);
        var dest = Directory.CreateDirectory(At("out")).FullName;
        var sentinel = At("out/sentinel");
        File.WriteAllText(sentinel, "original");

        await AssertConflict(() => _engine.ExtractToDirectoryAsync(archive, dest));
        Assert.Equal("original", File.ReadAllText(sentinel));
        Assert.Equal(sentinel, Assert.Single(Directory.GetFileSystemEntries(dest)));
    }

    [Theory]
    [InlineData("zip", "a.txt")]
    [InlineData("zip", "./a.txt")]
    [InlineData("zip", "A.txt")]
    [InlineData("tar", "a.txt")]
    [InlineData("tar.gz", "A.TXT")]
    public async Task AmbiguousSelectionsNeverPublishAnEntry(string format, string alias)
    {
        var archive = Pack(format, "first.txt", "a.txt", alias);
        var dest = Directory.CreateDirectory(At("out")).FullName;
        var sentinel = At("out/a.txt");
        File.WriteAllText(sentinel, "original");

        await AssertConflict(() => _engine.ExtractEntriesAsync(archive, dest, ["first.txt", "a.txt"]));
        await AssertConflict(() => _engine.ExtractEntryAsync(archive, "a.txt", sentinel));
        await AssertConflict(() => SafeArchivePreview.ReadAsync(archive, "a.txt"));
        Assert.Equal("original", File.ReadAllText(sentinel));
        Assert.Equal(sentinel, Assert.Single(Directory.GetFiles(dest)));

        // A unique selection remains recoverable even from a different part of a conflicted archive.
        await _engine.ExtractEntriesAsync(archive, dest, ["first.txt"]);
        Assert.Equal("first.txt", File.ReadAllText(At("out/first.txt")));
    }

    [Theory]
    [InlineData("zip", false)]
    [InlineData("zip", true)]
    [InlineData("tar", false)]
    [InlineData("tar", true)]
    [InlineData("tar.gz", false)]
    [InlineData("tar.gz", true)]
    public async Task FullExtractionKeepsExplicitEmptyDirectories(string format, bool mixed)
    {
        var names = new List<string> { "root/空目录/", "elsewhere/", "root/" };
        if (mixed) names.Add("root/note.txt");
        var archive = Pack(format, names.ToArray());
        var dest = At("all");
        await _engine.ExtractToDirectoryAsync(archive, dest);
        Assert.True(Directory.Exists(At("all/root/空目录")));
        Assert.True(Directory.Exists(At("all/elsewhere")));
        Assert.Empty(Directory.GetFileSystemEntries(At("all/root/空目录")));
        Assert.Equal(mixed ? 1 : 0, Directory.GetFiles(dest, "*", SearchOption.AllDirectories).Length);
        if (mixed) Assert.Equal("root/note.txt", File.ReadAllText(At("all/root/note.txt")));
    }

    [Theory]
    [InlineData(ArchiveWriteFormat.Zip, false)]
    [InlineData(ArchiveWriteFormat.Zip, true)]
    [InlineData(ArchiveWriteFormat.Tar, false)]
    [InlineData(ArchiveWriteFormat.TarGz, false)]
    [InlineData(ArchiveWriteFormat.TarBz2, false)]
    [InlineData(ArchiveWriteFormat.SevenZip, false)]
    public async Task PackingAndExtractingPreservesEmptyDescendants(ArchiveWriteFormat format, bool encrypted)
    {
        var password = encrypted ? Guid.NewGuid().ToString("N") : null;
        Directory.CreateDirectory(At("folder/empty/深层"));
        File.WriteAllText(At("folder/main.txt"), "payload");
        var archive = At("mixed" + ArchiveWriteFormats.Extension(format));
        await new ArchiveCreateService().CreateAsync(new([At("folder")], archive, format, Password: password));
        await _engine.ExtractToDirectoryAsync(archive, At("all"), password: password);
        Assert.True(Directory.Exists(At("all/folder/empty/深层")));
        Assert.Equal("payload", File.ReadAllText(At("all/folder/main.txt")));
        var selected = Assert.Single(_engine.OpenArchive(archive, password));
        await _engine.ExtractEntriesAsync(archive, At("subset"), [selected.FileName], password: password);
        Assert.False(Directory.Exists(At("subset/folder/empty")));
        Assert.Equal("payload", File.ReadAllText(At("subset/folder/main.txt")));
    }

    [Theory]
    [InlineData("a.txt", true)]
    [InlineData("a.txt", false)]
    [InlineData("A.txt", true)]
    [InlineData("./a.txt", true)]
    [InlineData("a.txt/more", true)]
    public async Task AmbiguousOriginalZipCannotBeEdited(string alias, bool delete)
    {
        var archive = Pack("zip", "first.txt", "a.txt", alias);
        var before = File.ReadAllBytes(archive);
        var request = delete ? new ZipEditRequest(Delete: ["a.txt"])
            : new ZipEditRequest(Rename: new Dictionary<string, string> { ["a.txt"] = "new.txt" });
        await AssertConflict(() => new ZipEditService().EditAsync(archive, request));
        Assert.Equal(before, File.ReadAllBytes(archive));
        Assert.Single(Directory.GetFiles(_root));
    }

    [Theory]
    [InlineData("zip")]
    [InlineData("tar")]
    [InlineData("tar.gz")]
    public async Task StrictSelectionsRejectMissingNamesBeforeWriting(string format)
    {
        var archive = Pack(format, "present.txt", "empty/");
        var engine = new ArchiveService(overwriteExisting: true, requireAllSelected: true);
        var error = await Assert.ThrowsAsync<ArchiveEntryNotFoundException>(() =>
            engine.ExtractEntriesAsync(archive, At("out"), ["present.txt", "missing.txt"]));
        Assert.Contains("missing.txt", error.Message);
        Assert.Empty(Directory.GetFileSystemEntries(At("out")));
        await engine.ExtractEntriesAsync(archive, At("out"), ["present.txt"]);
        Assert.Equal("present.txt", File.ReadAllText(At("out/present.txt")));
        Assert.False(Directory.Exists(At("out/empty")));
    }

    [Theory]
    [InlineData("zip")]
    [InlineData("tar")]
    [InlineData("tar.gz")]
    public async Task ExistingFileNeedsApprovalBeforeAnyPublication(string format)
    {
        var archive = Pack(format, "first.txt", "empty/", "existing.txt");
        var dest = Directory.CreateDirectory(At("out")).FullName;
        var sentinel = At("out/existing.txt");
        File.WriteAllText(sentinel, "keep this data");
        var engine = new ArchiveService(overwriteExisting: false, requireAllSelected: true);
        await Assert.ThrowsAsync<ArchiveDestinationConflictException>(() => engine.ExtractToDirectoryAsync(archive, dest));
        await Assert.ThrowsAsync<ArchiveDestinationConflictException>(() =>
            engine.ExtractEntriesAsync(archive, dest, ["first.txt", "existing.txt"]));
        await Assert.ThrowsAsync<ArchiveDestinationConflictException>(() =>
            engine.ExtractEntryAsync(archive, "first.txt", sentinel));
        Assert.Equal("keep this data", File.ReadAllText(sentinel));
        Assert.Equal(sentinel, Assert.Single(Directory.GetFileSystemEntries(dest)));

        await engine.ExtractEntriesAsync(archive, dest, ["first.txt"]);
        Assert.Equal("first.txt", File.ReadAllText(At("out/first.txt")));
        await new ArchiveService(overwriteExisting: true, requireAllSelected: true)
            .ExtractEntriesAsync(archive, dest, ["existing.txt"]);
        Assert.Equal("existing.txt", File.ReadAllText(sentinel));
    }

    [Theory]
    [InlineData("zip", "blocked/child.txt", false)]
    [InlineData("zip", "blocked/", false)]
    [InlineData("zip", "blocked", true)]
    [InlineData("tar.gz", "blocked/child.txt", false)]
    public async Task DirectoryFileMismatchCannotReplaceAnEarlierFile(string format, string name, bool folder)
    {
        var archive = Pack(format, "first.txt", name);
        var dest = Directory.CreateDirectory(At("out")).FullName;
        if (folder) Directory.CreateDirectory(At("out/blocked"));
        else File.WriteAllText(At("out/blocked"), "blocked");
        File.WriteAllText(At("out/first.txt"), "original");
        await Assert.ThrowsAsync<ArchiveDestinationConflictException>(() =>
            new ArchiveService(overwriteExisting: true).ExtractToDirectoryAsync(archive, dest));
        Assert.Equal("original", File.ReadAllText(At("out/first.txt")));
        if (folder) Assert.True(Directory.Exists(At("out/blocked")));
        else Assert.Equal("blocked", File.ReadAllText(At("out/blocked")));
    }

    [Theory]
    [InlineData("zip", false)]
    [InlineData("zip", true)]
    [InlineData("tar.gz", false)]
    [InlineData("tar.gz", true)]
    public async Task LateArrivalIsNeverReplacedWithoutApproval(string format, bool selected)
    {
        var archive = Pack(format, "first.txt", "late.txt");
        var dest = At("out");
        var target = At("out/late.txt");
        var engine = new ArchiveService(overwriteExisting: false, requireAllSelected: true);
        var progress = new InlineProgress(value =>
        {
            if (value > 0 && value < 100 && !File.Exists(target)) File.WriteAllText(target, "other program");
        });
        await Assert.ThrowsAsync<ArchiveDestinationConflictException>(() => selected
            ? engine.ExtractEntriesAsync(archive, dest, ["first.txt", "late.txt"], progress)
            : engine.ExtractToDirectoryAsync(archive, dest, progress));
        Assert.Equal("other program", File.ReadAllText(target));
        Assert.Empty(Directory.EnumerateFiles(dest, ".filebox-*"));
    }

    [Theory]
    [InlineData("zip")]
    [InlineData("tar")]
    [InlineData("tar.gz")]
    public async Task CallerLimitChecksWholePayloadAndRestoresOuterScope(string format)
    {
        var archive = Pack(format, "first", "second");
        using (ArchiveReadLimits.Begin(11))
        {
            Assert.Equal(2, _engine.OpenArchive(archive).Count);
            using (ArchiveReadLimits.Begin(10))
            using (ArchiveReadLimits.Begin(1000))
            {
                var policy = Assert.Throws<ArchiveExpansionLimitException>(() => _engine.OpenArchive(archive));
                Assert.Equal(10, policy.MaximumBytes);
                await Assert.ThrowsAsync<ArchiveExpansionLimitException>(() =>
                    _engine.ExtractToDirectoryAsync(archive, At("blocked")));
                Assert.Empty(Directory.GetFiles(At("blocked")));
            }
            await _engine.ExtractToDirectoryAsync(archive, At("permitted"));
            Assert.Equal("first", File.ReadAllText(At("permitted/first")));
            Assert.Equal("second", File.ReadAllText(At("permitted/second")));
        }
        Assert.Equal(2, _engine.OpenArchive(archive).Count);
    }

    [Fact]
    public async Task PreflightCanBeCancelledThroughAnOuterScopeWithoutAffectingOtherOperations()
    {
        var archive = Pack("zip", "first", "second");
        using var outer = new CancellationTokenSource();
        using var inner = new CancellationTokenSource();
        using (ArchiveReadLimits.Begin(long.MaxValue, outer.Token))
        using (ArchiveReadLimits.Begin(100, inner.Token))
        {
            outer.Cancel();
            Assert.Throws<OperationCanceledException>(() => _engine.OpenArchive(archive));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                _engine.ExtractToDirectoryAsync(archive, At("blocked")));
            Assert.False(Directory.Exists(At("blocked")));
        }

        async Task ReadInScope(long threshold)
        {
            using var policy = ArchiveReadLimits.Begin(threshold);
            await Task.Yield();
            if (threshold < 11) Assert.Throws<ArchiveExpansionLimitException>(() => _engine.OpenArchive(archive));
            else Assert.Equal(2, _engine.OpenArchive(archive).Count);
        }
        await Task.WhenAll(ReadInScope(7), ReadInScope(11));
        Assert.Equal(2, _engine.OpenArchive(archive).Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EvenApprovedReplacementMustMatchThePreflightSnapshot(bool existing)
    {
        var archive = Pack("zip", "first.txt", "late.txt");
        var target = At("out/late.txt");
        Directory.CreateDirectory(At("out"));
        if (existing) File.WriteAllText(target, "old");
        var progress = new InlineProgress(value =>
        {
            if (value > 0 && value < 100 && (!File.Exists(target) || File.ReadAllText(target) == "old"))
                File.WriteAllText(target, "changed by another program");
        });
        await Assert.ThrowsAsync<ArchiveDestinationConflictException>(() =>
            new ArchiveService(overwriteExisting: true).ExtractToDirectoryAsync(archive, At("out"), progress));
        Assert.Equal("changed by another program", File.ReadAllText(target));
        Assert.Empty(Directory.GetFiles(At("out"), ".filebox-*"));
    }

    [Theory]
    [InlineData(ArchiveWriteFormat.Zip)]
    [InlineData(ArchiveWriteFormat.SevenZip)]
    [InlineData(ArchiveWriteFormat.Tar)]
    [InlineData(ArchiveWriteFormat.TarGz)]
    [InlineData(ArchiveWriteFormat.TarBz2)]
    public async Task DirectoryOnlyArchivesRoundTripEvenWithNoRegularFile(ArchiveWriteFormat format)
    {
        var root = Directory.CreateDirectory(At("空目录")).FullName;
        var creator = new ArchiveCreateService();
        var suffix = ArchiveWriteFormats.Extension(format);

        async Task RoundTrip(string job, string[] sources, bool includeRoot, params string[] expected)
        {
            var archive = At(job + suffix);
            var output = At(job);
            var result = await creator.CreateAsync(new(sources, archive, format, IncludeRootFolder: includeRoot));
            Assert.Equal(0, result.EntryCount);
            Assert.Equal(0, result.SourceBytes);
            Assert.True(result.ArchiveBytes > 0);
            Assert.Contains("仅含目录", result.Describe());
            Assert.Equal(new FileInfo(archive).Length, result.ArchiveBytes);
            Assert.Empty(_engine.OpenArchive(archive)); // The list API returns only files.
            var check = await new ArchiveCheckService().CheckAsync(archive);
            Assert.Equal(0, check.Files);
            Assert.Equal(0, check.Bytes);
            await _engine.ExtractToDirectoryAsync(archive, output);
            Assert.Empty(Directory.GetFiles(output, "*", SearchOption.AllDirectories));
            var actual = Directory.GetDirectories(output, "*", SearchOption.AllDirectories)
                .Select(path => Path.GetRelativePath(output, path).Replace('\\', '/')).Order(StringComparer.Ordinal);
            Assert.Equal(expected.Order(StringComparer.Ordinal), actual);
        }

        await RoundTrip("single", [root], true, "空目录");
        var other = Directory.CreateDirectory(At("另一个")).FullName;
        Directory.CreateDirectory(At("空目录/分支/中文 🚀"));
        Directory.CreateDirectory(At("空目录/并列"));
        await RoundTrip("whole", [root, other], true, "空目录", "另一个",
            "空目录/分支", "空目录/分支/中文 🚀", "空目录/并列");
        await RoundTrip("children", [root], false, "分支", "分支/中文 🚀", "并列");

        var invalid = At("invalid" + suffix);
        var error = await Assert.ThrowsAsync<ArchiveServiceException>(() =>
            creator.CreateAsync(new([other], invalid, format, IncludeRootFolder: false)));
        Assert.Contains("没有可压缩的文件", error.Message);
        Assert.False(File.Exists(invalid));
        Assert.Empty(Directory.EnumerateFiles(_root, ".filebox-*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task DirectoryOnlyZipCanBeSplitAndRestoredFromTheLastVolume()
    {
        var input = Directory.CreateDirectory(At("目录树")).FullName;
        for (int i = 0; i < 160; i++) Directory.CreateDirectory(At($"目录树/目录_{i:D3}_0123456789"));
        var result = await new ArchiveCreateService().CreateAsync(new([input], At("tree.zip"),
            VolumeSizeBytes: 16 * 1024));
        Assert.Equal(0, result.EntryCount);
        Assert.True(result.VolumeCount > 1);
        Assert.Contains($"切成 {result.VolumeCount} 卷", result.Describe());
        await _engine.ExtractToDirectoryAsync(result.VolumePaths![^1], At("restored"));
        var names = Directory.GetDirectories(At("restored/目录树")).Select(Path.GetFileName).Order(StringComparer.Ordinal);
        Assert.Equal(Enumerable.Range(0, 160).Select(i => $"目录_{i:D3}_0123456789"), names);
        Assert.Empty(Directory.GetFiles(At("restored"), "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task EmptyDirectoryCannotSilentlyProduceAnUnprotectedPasswordZip()
    {
        var input = Directory.CreateDirectory(At("names-only")).FullName;
        var archive = Pack("zip", "original");
        var original = File.ReadAllBytes(archive);
        var error = await Assert.ThrowsAsync<ArchiveServiceException>(() =>
            new ArchiveCreateService().CreateAsync(new([input], archive, Password: Guid.NewGuid().ToString("N"))));
        Assert.Contains("文件名保护", error.Message);
        Assert.Equal(original, File.ReadAllBytes(archive));
    }

    [Fact]
    public async Task PrivateDirectoryOnlyZipProtectsNamesAndRestoresItsTree()
    {
        var input = Directory.CreateDirectory(At("private-empty")).FullName;
        var archive = At("private.zip");
        var password = Guid.NewGuid().ToString("N");
        var result = await PrivateZip.CreateAsync(new([input], archive, Password: password));
        Assert.Equal(0, result.EntryCount);
        Assert.DoesNotContain("private-empty", Encoding.UTF8.GetString(File.ReadAllBytes(archive)));
        Assert.Throws<ArchiveEncryptedException>(() => _engine.OpenArchive(archive));
        await _engine.ExtractToDirectoryAsync(archive, At("out"), password: password);
        Assert.True(Directory.Exists(At("out/private-empty")));
        Assert.Empty(Directory.EnumerateFileSystemEntries(At("out/private-empty")));
    }

    [Fact]
    public async Task DuplicateDirectoryOnlySourcesCannotReplaceAValidZip()
    {
        var a = Directory.CreateDirectory(At("one/empty")).FullName;
        var b = Directory.CreateDirectory(At("two/EMPTY")).FullName;
        var archive = Pack("zip", "original");
        var before = File.ReadAllBytes(archive);
        var error = await Assert.ThrowsAsync<IOException>(() =>
            new ArchiveCreateService().CreateAsync(new([a, b], archive)));
        Assert.Contains("冲突", error.Message);
        Assert.Equal(before, File.ReadAllBytes(archive));
        Assert.Empty(Directory.EnumerateFiles(_root, ".filebox-*", SearchOption.AllDirectories));
    }

    private sealed class InlineProgress(Action<double> observe) : IProgress<double>
    {
        public void Report(double value) => observe(value);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}

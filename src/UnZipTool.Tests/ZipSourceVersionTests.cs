using System.IO;
using System.IO.Compression;
using UnZipTool.App.ViewModels;
using UnZipTool.Core.IO;
using UnZipTool.Core.Services;

namespace UnZipTool.Tests;

[Collection("WPF window")]
public sealed class ZipSourceVersionTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("FileBox-Edit-");
    private string At(string name) => Path.Combine(_root.FullName, name);

    private static void Pack(string path, string content)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        zip.Comment = "海边旅行 · Day 1";
        foreach (var name in new[] { "keep.txt", "part.txt" })
        {
            var entry = zip.CreateEntry(name, CompressionLevel.NoCompression);
            entry.Comment = "备注 ✓";
            using var writer = new StreamWriter(entry.Open());
            writer.Write(content);
        }
    }

    [Fact]
    public async Task SameLengthAndTimestampDoNotIdentifyTheSameFile()
    {
        var path = At("data.txt");
        var other = At("other.txt");
        File.WriteAllText(path, "original");
        var stamp = File.GetLastWriteTimeUtc(path);
        var version = OutputApproval.Capture([path]);
        Assert.True(version.IsCurrent(path));
        File.WriteAllText(other, "external");
        File.SetLastWriteTimeUtc(other, stamp);
        File.Move(other, path, true);
        Assert.False(version.IsCurrent(path));
        Assert.Equal("external", await File.ReadAllTextAsync(path));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnEditAppliesOnlyToTheFileThatWasOpened(bool replace)
    {
        var archive = At("sample.zip");
        Pack(archive, "old-content");
        Task? task = null;
        WpfTestApplication.Invoke(() => task = ExerciseAsync());
        await task!;

        async Task ExerciseAsync()
        {
            var model = new MainViewModel();
            await model.LoadFileAsync(archive);
            Assert.True(model.CanEditZip);
            Assert.Equal(2, model.Entries.Count);
            if (replace)
            {
                var other = At("other.zip");
                Pack(other, "new-content");
                File.SetLastWriteTimeUtc(other, File.GetLastWriteTimeUtc(archive));
                File.Move(other, archive, true);
            }

            byte[] before = await File.ReadAllBytesAsync(archive);
            await model.EditZipAsync(new(Delete: ["part.txt"]));
            if (replace) Assert.Equal(before, await File.ReadAllBytesAsync(archive));
            using var result = ZipFile.OpenRead(archive);
            Assert.Equal(replace ? 2 : 1, result.Entries.Count);
            Assert.Equal("海边旅行 · Day 1", result.Comment);
            Assert.Equal("备注 ✓", result.GetEntry("keep.txt")!.Comment);
            Assert.False(model.IsBusy);
        }
    }

    [Fact]
    public async Task RenamePreservesArchiveAndEntryComments()
    {
        string path = At("edit.zip");
        Pack(path, "data");
        await new ZipEditService().EditAsync(path,
            new(Rename: new Dictionary<string, string> { ["part.txt"] = "已改名.txt" }));
        using var result = ZipFile.OpenRead(path);
        Assert.Equal("海边旅行 · Day 1", result.Comment);
        Assert.Equal("备注 ✓", result.GetEntry("已改名.txt")!.Comment);
        Assert.Equal("备注 ✓", result.GetEntry("keep.txt")!.Comment);
    }

    public void Dispose() => _root.Delete(true);
}

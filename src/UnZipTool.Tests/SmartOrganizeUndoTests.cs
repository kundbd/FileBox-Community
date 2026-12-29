using System.IO;
using UnZipTool.Core.Models;
using UnZipTool.Core.Organizing;

namespace UnZipTool.Tests;

public sealed class SmartOrganizeUndoTests : IDisposable
{
    [Fact]
    public async Task RefreshKeepsUndoAndPreventsAnotherOrganizeUntilRestored()
    {
        File.WriteAllText(Path.Combine(_root, "a.jpg"), "original");
        var entries = new[] { new ArchiveEntryInfo("a.jpg", 8, 8, null) };
        var viewModel = new UnZipTool.App.ViewModels.SmartOrganizeViewModel(entries, rootDirectory: _root);
        await viewModel.RefreshAsync();
        Assert.Equal(1, await viewModel.ApplyAsync());
        Assert.True(viewModel.HasUndo);
        await viewModel.RefreshAsync();
        Assert.True(viewModel.CanUndo);
        Assert.False(viewModel.CanApply);
        Assert.Equal(0, await viewModel.ApplyAsync());
        Assert.Equal(1, await viewModel.UndoAsync());
        Assert.False(viewModel.HasUndo);
        Assert.True(viewModel.CanApply);
        Assert.Equal("original", File.ReadAllText(Path.Combine(_root, "a.jpg")));
    }
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "filebox-undo-" + Guid.NewGuid().ToString("N"));
    public SmartOrganizeUndoTests() => Directory.CreateDirectory(_root);
    public void Dispose() => Directory.Delete(_root, recursive: true);

    private SmartOrganizeUndoJournal Move(params string[] names)
    {
        foreach (var name in names) File.WriteAllText(Path.Combine(_root, name), "original");
        var entries = names.Select(name => new ArchiveEntryInfo(name, 8, 8, null, false)).ToArray();
        var plan = new SmartOrganizePlanner().Plan(entries, rootIsFresh: true);
        var result = new SmartOrganizeExecutor().Execute(plan, _root, names);
        Assert.Equal(names.Length, result.MovedFiles.Count);
        return result.UndoJournal!;
    }

    [Fact]
    public void UndoRestoresOnlyMovedFilesAndCannotRestoreTwice()
    {
        var journal = Move("a.jpg", "b.txt");
        File.WriteAllText(Path.Combine(_root, "other.txt"), "untouched");
        Assert.Equal(2, journal.Undo().MovedFiles.Count);
        Assert.Equal("original", File.ReadAllText(Path.Combine(_root, "a.jpg")));
        Assert.Equal("untouched", File.ReadAllText(Path.Combine(_root, "other.txt")));
        Assert.Empty(journal.Undo().MovedFiles);
        Assert.Equal(0, journal.RemainingCount);
    }

    [Fact]
    public void SameLengthContentChangeBlocksEntireUndo()
    {
        var journal = Move("a.jpg", "b.jpg");
        var changed = Directory.GetFiles(_root, "a.jpg", SearchOption.AllDirectories).Single();
        File.WriteAllText(changed, "modified");
        var result = journal.Undo();
        Assert.False(result.Executed);
        Assert.Equal(2, journal.RemainingCount);
        Assert.False(File.Exists(Path.Combine(_root, "b.jpg")));
        Assert.Equal("modified", File.ReadAllText(changed));
    }

    [Fact]
    public void OriginalNameConflictBlocksEverythingAndCanBeRetried()
    {
        var journal = Move("a.jpg", "b.jpg");
        var original = Path.Combine(_root, "a.jpg");
        File.WriteAllText(original, "do not overwrite");
        Assert.False(journal.Undo().Executed);
        Assert.False(File.Exists(Path.Combine(_root, "b.jpg")));
        Assert.Equal("do not overwrite", File.ReadAllText(original));
        File.Delete(original);
        Assert.Equal(2, journal.Undo().MovedFiles.Count);
    }

    [Fact]
    public void OutsideReceiptIsRejectedBeforeAnyMove()
    {
        var outside = Path.Combine(Path.GetTempPath(), "outside-" + Guid.NewGuid().ToString("N") + ".txt");
        try
        {
            File.WriteAllText(outside, "untouched");
            var journal = new SmartOrganizeUndoJournal(_root, [new("outside.txt", Path.Combine(_root, "outside.txt"), outside, "invalid")]);
            Assert.False(journal.Undo().Executed);
            Assert.Equal("untouched", File.ReadAllText(outside));
        }
        finally { File.Delete(outside); }
    }

    [Fact]
    public void LinkedCategoryIsRejected()
    {
        var category = Path.Combine(_root, "link");
        var target = Path.Combine(_root, "real");
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, "a.jpg"), "original");
        CreateDirectoryLink(category, target);
        try
        {
            var expected = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData("original"u8));
            var journal = new SmartOrganizeUndoJournal(_root, [new("a.jpg", Path.Combine(_root, "a.jpg"), Path.Combine(category, "a.jpg"), expected)]);
            Assert.False(journal.Undo().Executed);
            Assert.False(File.Exists(Path.Combine(_root, "a.jpg")));
        }
        finally { Directory.Delete(category); }
    }

    internal static void CreateDirectoryLink(string category, string target)
    {
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(category, target);
            return;
        }

        var start = new System.Diagnostics.ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        start.ArgumentList.Add("-NoProfile");
        start.ArgumentList.Add("-NonInteractive");
        start.ArgumentList.Add("-Command");
        start.ArgumentList.Add("$ErrorActionPreference='Stop'; New-Item -ItemType Junction -Path '"
            + category.Replace("'", "''") + "' -Target '" + target.Replace("'", "''") + "' | Out-Null");
        using var process = System.Diagnostics.Process.Start(start)!;
        if (!process.WaitForExit(10000)) { process.Kill(); throw new TimeoutException("Junction fixture timed out."); }
        Assert.Equal(0, process.ExitCode);
        Assert.NotNull(new DirectoryInfo(category).LinkTarget);
    }
}

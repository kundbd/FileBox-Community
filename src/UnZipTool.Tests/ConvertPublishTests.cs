using System.Diagnostics;
using System.IO;
using System.Reflection;
using UnZipTool.Core.Exceptions;
using UnZipTool.Core.IO;
using UnZipTool.Core.Services;

namespace UnZipTool.Tests;

/// <summary>网页资源和自解压输出共用同一批次撤销逻辑。</summary>
public sealed class ConvertPublishTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("filebox-publish-").FullName;
    private static readonly Type Output = typeof(OutputApproval).Assembly.GetType("UnZipTool.Core.Services.ConversionOutput", true)!;
    private static readonly Type Batch = typeof(OutputApproval).Assembly.GetType("UnZipTool.Core.IO.StagedFiles", true)!;
    private readonly object _batch = Activator.CreateInstance(Batch)!;

    private string At(string name) => Path.Combine(_root, name);
    private void Move(string source, string destination) => Batch.GetMethod("Move")!.Invoke(_batch, [source, destination]);
    private void Undo() => Batch.GetMethod("RollBack")!.Invoke(_batch, null);
    private static T Property<T>(object instance, string name) => (T)Output.GetProperty(name)!.GetValue(instance)!;

    [Fact]
    public void 撤销后保留外部追加的文件和目录且不将它们带回暂存区()
    {
        var published = At("网页_files");
        var note = Path.Combine(published, "图片", "新笔记.txt");
        var folder = Path.Combine(published, "外部新目录");
        using (var output = (IDisposable)Activator.CreateInstance(Output, At("网页.html"), null)!)
        {
            var stage = Property<string>(output, "DirectoryPath");
            var resources = Path.Combine(stage, "网页_files");
            var child = Directory.CreateDirectory(Path.Combine(resources, "图片")).FullName;
            File.WriteAllText(Path.Combine(child, "旧图片"), "generated");
            Move(resources, published);
            Directory.CreateDirectory(folder);
            File.WriteAllText(note, "written later");
            Undo();
            Assert.False(Directory.Exists(resources));
            Assert.False(File.Exists(Path.Combine(published, "图片", "旧图片")));
        }

        Assert.Equal("written later", File.ReadAllText(note));
        Assert.True(Directory.Exists(folder));
    }

    [Fact]
    public void 批次回滚清除原封未动的文件和空目录但保留调用方的目录()
    {
        var stage = At("stage");
        var target = Directory.CreateDirectory(At("target")).FullName;
        Directory.CreateDirectory(Path.Combine(stage, "empty", "subdir"));
        File.WriteAllText(Path.Combine(stage, "leaf"), "generated");
        File.WriteAllText(At("part"), "part");
        Move(stage, Path.Combine(target, "files"));
        Move(At("part"), Path.Combine(target, "part"));
        Undo();
        Assert.Empty(Directory.EnumerateFileSystemEntries(target));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void 不撤销相同长度和日期的替换文件或外部编辑(bool replace)
    {
        var stage = Directory.CreateDirectory(At("stage")).FullName;
        File.WriteAllText(Path.Combine(stage, "entry"), "old");
        File.WriteAllText(Path.Combine(stage, "untouched"), "remove this");
        var target = At("out");
        Move(stage, target);
        var entry = Path.Combine(target, "entry");
        var time = File.GetLastWriteTimeUtc(entry);
        // Advance past one Windows NTFS ChangeTime clock tick (~15.6 ms) before mutating the same file in place.
        Thread.Sleep(40);
        if (replace) File.Move(entry, At("saved"));
        File.WriteAllText(entry, "new");
        File.SetLastWriteTimeUtc(entry, time);
        var error = Assert.Throws<TargetInvocationException>(Undo);
        Assert.IsType<IOException>(error.InnerException);
        Assert.Equal("new", File.ReadAllText(entry));
        if (replace) Assert.Equal("old", File.ReadAllText(At("saved")));
        Assert.False(File.Exists(Path.Combine(target, "untouched")));
    }

    [Fact]
    public void 目录被替换后不跟随原路径操作()
    {
        Directory.CreateDirectory(At("stage"));
        File.WriteAllText(At("stage/item"), "part");
        Move(At("stage"), At("out"));
        Directory.Move(At("out"), At("saved"));
        Directory.CreateDirectory(At("out"));
        File.WriteAllText(At("out/item"), "replaced");
        Assert.Throws<TargetInvocationException>(Undo);
        Assert.Equal("part", File.ReadAllText(At("saved/item")));
        Assert.Equal("replaced", File.ReadAllText(At("out/item")));
    }

    [Fact]
    public void 单文件占用时不撤销也不移回暂存区()
    {
        File.WriteAllText(At("part"), "generated");
        Move(At("part"), At("out"));
        using (File.Open(At("out"), FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
            Assert.Throws<TargetInvocationException>(Undo);
        Assert.False(File.Exists(At("part")));
        Assert.Equal("generated", File.ReadAllText(At("out")));
    }

    [Fact]
    public void 输出文件在转换期间同长同日期被替换时拒绝发布()
    {
        var target = At("out.html");
        File.WriteAllText(target, "old");
        var stamp = File.GetLastWriteTimeUtc(target);
        using var output = (IDisposable)Activator.CreateInstance(Output, target, null)!;
        File.WriteAllText(Property<string>(output, "FilePath"), "generated");
        File.Move(target, At("saved"));
        File.WriteAllText(target, "new");
        File.SetLastWriteTimeUtc(target, stamp);
        var error = Assert.Throws<TargetInvocationException>(() =>
            Output.GetMethod("Publish")!.Invoke(output, [CancellationToken.None]));
        Assert.IsType<ArchiveServiceException>(error.InnerException);
        Assert.Equal("new", File.ReadAllText(target));
    }

    [Fact]
    public void 用户确认前记录的空目标不可覆盖新出现的文件()
    {
        var target = At("out.html");
        var approval = OutputApproval.Capture([target]);
        File.WriteAllText(target, "appeared after prompt");
        var error = Assert.Throws<TargetInvocationException>(() =>
            Activator.CreateInstance(Output, target, null, approval));
        Assert.IsType<ArchiveDestinationConflictException>(error.InnerException);
        Assert.Equal("appeared after prompt", File.ReadAllText(target));
        Assert.Empty(Directory.GetDirectories(_root, ".filebox-*"));
    }

    [Fact]
    public void 原路径被改名再放回也不做删除()
    {
        File.WriteAllText(At("part"), "generated");
        Move(At("part"), At("out"));
        // Advance past one Windows NTFS ChangeTime clock tick (~15.6 ms) so rename-out/rename-back stamps a newer ChangeTime.
        Thread.Sleep(40);
        File.Move(At("out"), At("saved"));
        File.Move(At("saved"), At("out"));
        Assert.Throws<TargetInvocationException>(Undo);
        Assert.Equal("generated", File.ReadAllText(At("out")));
    }

    [Fact]
    public void 保留新增目录并让用户看到原始错误及具体路径()
    {
        Directory.CreateDirectory(At("resources"));
        Move(At("resources"), At("out"));
        Directory.CreateDirectory(At("out/added"));
        var cause = new IOException("主文件被占用");
        var error = Assert.Throws<TargetInvocationException>(() =>
            Batch.GetMethod("RollBackAfter")!.Invoke(_batch, [cause]));
        var result = Assert.IsType<IOException>(error.InnerException);
        Assert.Same(cause, result.InnerException);
        Assert.Contains(cause.Message, result.Message);
        Assert.Contains(At("out"), result.Message);
        Assert.True(Directory.Exists(At("out/added")));
    }

    [Fact]
    public void 取消拒绝继续发布但不阻止撤销前一项()
    {
        using var cts = new CancellationTokenSource();
        var batch = Activator.CreateInstance(Batch, cts.Token)!;
        File.WriteAllText(At("part1"), "one");
        File.WriteAllText(At("part2"), "two");
        Batch.GetMethod("Move")!.Invoke(batch, [At("part1"), At("first")]);
        cts.Cancel();
        var error = Assert.Throws<TargetInvocationException>(() =>
            Batch.GetMethod("Move")!.Invoke(batch, [At("part2"), At("second")]));
        Assert.IsType<OperationCanceledException>(error.InnerException);
        Batch.GetMethod("RollBack")!.Invoke(batch, null);
        Assert.False(File.Exists(At("first")));
        Assert.False(File.Exists(At("second")));
        Assert.Equal("two", File.ReadAllText(At("part2")));
    }

    [Fact]
    public void 正常网页连同附属图片和目录一起交付()
    {
        using (var output = (IDisposable)Activator.CreateInstance(Output, At("page.html"), null)!)
        {
            var stage = Property<string>(output, "DirectoryPath");
            var images = Directory.CreateDirectory(Path.Combine(stage, "page_files", "images")).FullName;
            File.WriteAllText(Path.Combine(images, "picture"), "image");
            File.WriteAllText(Path.Combine(stage, "page.css"), "style");
            File.WriteAllText(Property<string>(output, "FilePath"), "page");
            Output.GetMethod("Publish")!.Invoke(output, [CancellationToken.None]);
        }
        Assert.Equal("page", File.ReadAllText(At("page.html")));
        Assert.Equal("style", File.ReadAllText(At("page.css")));
        Assert.Equal("image", File.ReadAllText(At("page_files/images/picture")));
        Assert.Empty(Directory.GetDirectories(_root, ".filebox-*"));
    }

    [Fact]
    public void 成功后暂存区内新出现的同名文件也不清理()
    {
        string stage;
        using (var output = (IDisposable)Activator.CreateInstance(Output, At("page.html"), null)!)
        {
            stage = Property<string>(output, "DirectoryPath");
            var main = Property<string>(output, "FilePath");
            var sidecar = Path.Combine(stage, "style.css");
            File.WriteAllText(main, "page");
            File.WriteAllText(sidecar, "style");
            Output.GetMethod("Publish")!.Invoke(output, [CancellationToken.None]);
            File.WriteAllText(main, "new page");
            File.WriteAllText(sidecar, "new style");
        }
        Assert.Equal("new page", File.ReadAllText(Path.Combine(stage, "page.html")));
        Assert.Equal("new style", File.ReadAllText(Path.Combine(stage, "style.css")));
        Assert.Equal("style", File.ReadAllText(At("style.css")));
    }

    [Fact]
    public void 转换期间暂存区不能被改名替换()
    {
        using (var output = (IDisposable)Activator.CreateInstance(Output, At("page.html"), null)!)
        {
            var stage = Property<string>(output, "DirectoryPath");
            Assert.Throws<IOException>(() => Directory.Move(stage, At("replacement")));
            File.WriteAllText(Property<string>(output, "FilePath"), "unfinished");
        }
        Assert.Empty(Directory.EnumerateFileSystemEntries(_root));
    }

    [Fact]
    public void 网页发生冲突后暂存区内外部追加或修改的文件也保留()
    {
        var destination = At("page.html");
        Directory.CreateDirectory(At("page_files"));
        string resources;
        using (var output = (IDisposable)Activator.CreateInstance(Output, destination, null)!)
        {
            var stage = Property<string>(output, "DirectoryPath");
            resources = Directory.CreateDirectory(Path.Combine(stage, "page_files")).FullName;
            File.WriteAllText(Property<string>(output, "FilePath"), "result");
            File.WriteAllText(Path.Combine(resources, "pending"), "pending");
            File.WriteAllText(Path.Combine(resources, "modified"), "before");
            var failure = Assert.Throws<TargetInvocationException>(() =>
                Output.GetMethod("Publish")!.Invoke(output, [CancellationToken.None]));
            Assert.IsType<ArchiveServiceException>(failure.InnerException);
            File.WriteAllText(Path.Combine(resources, "added"), "outside");
            File.WriteAllText(Path.Combine(resources, "modified"), "after");
        }
        Assert.False(File.Exists(destination));
        Assert.False(File.Exists(Path.Combine(resources, "pending")));
        Assert.Equal("outside", File.ReadAllText(Path.Combine(resources, "added")));
        Assert.Equal("after", File.ReadAllText(Path.Combine(resources, "modified")));
        Assert.Empty(Directory.EnumerateFileSystemEntries(At("page_files")));
    }

    [Fact]
    public void 第二项资源被锁定时回滚前一项且不动主文件()
    {
        File.WriteAllText(At("page.html"), "original");
        using (var output = (IDisposable)Activator.CreateInstance(Output, At("page.html"), null)!)
        {
            var stage = Property<string>(output, "DirectoryPath");
            var main = Property<string>(output, "FilePath");
            File.WriteAllText(main, "generated");
            File.WriteAllText(Path.Combine(stage, "a.css"), "style");
            File.WriteAllText(Path.Combine(stage, "b.css"), "style");
            var order = Directory.GetFiles(stage).Where(path => path != main).ToArray();
            using var locked = File.Open(order[1], FileMode.Open, FileAccess.Write, FileShare.None);
            var error = Assert.Throws<TargetInvocationException>(() =>
                Output.GetMethod("Publish")!.Invoke(output, [CancellationToken.None]));
            Assert.IsType<IOException>(error.InnerException);
            Assert.False(File.Exists(order[0]));
            Assert.Empty(Directory.EnumerateFiles(_root, "*.css"));
        }
        Assert.Equal("original", File.ReadAllText(At("page.html")));
        Assert.Empty(Directory.GetDirectories(_root, ".filebox-*"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void 拒绝发布及撤销途中遇到的嵌套目录链接(bool beforeMove)
    {
        Directory.CreateDirectory(At("stage/images"));
        File.WriteAllText(At("stage/images/image"), "picture");
        Directory.CreateDirectory(At("outside"));
        File.WriteAllText(At("outside/image"), "external");
        if (!beforeMove) Move(At("stage"), At("out"));
        var link = At(beforeMove ? "stage/images" : "out/images");
        Directory.Move(link, At("saved"));
        var start = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true };
        start.ArgumentList.Add("-NonInteractive");
        start.ArgumentList.Add("-NoProfile");
        start.ArgumentList.Add("-Command");
        start.ArgumentList.Add("$ErrorActionPreference='Stop'; New-Item -ItemType Junction -Path $env:FILEBOX_TEST_LINK -Target $env:FILEBOX_TEST_TARGET | Out-Null");
        start.Environment["FILEBOX_TEST_LINK"] = link;
        start.Environment["FILEBOX_TEST_TARGET"] = At("outside");
        using var process = Process.Start(start)!;
        Assert.True(process.WaitForExit(30000));
        Assert.Equal(0, process.ExitCode);
        Assert.True(File.GetAttributes(link).HasFlag(FileAttributes.ReparsePoint));
        try
        {
            var error = Assert.Throws<TargetInvocationException>(() =>
            {
                if (beforeMove) Move(At("stage"), At("out"));
                else Undo();
            });
            Assert.IsType<IOException>(error.InnerException);
            Assert.Equal("external", File.ReadAllText(At("outside/image")));
            Assert.Equal("picture", File.ReadAllText(At("saved/image")));
            Assert.True(File.GetAttributes(link).HasFlag(FileAttributes.ReparsePoint));
        }
        finally
        {
            if (Directory.Exists(link) && File.GetAttributes(link).HasFlag(FileAttributes.ReparsePoint))
                Directory.Delete(link, recursive: false);
        }
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}

using UnZipTool.Core.Models;
using UnZipTool.Core.Organizing;

namespace UnZipTool.Tests;

/// <summary>
/// 安全移动执行器：**真的在临时目录里移动文件**，逐条验证五道闸门
/// （只动本次解压的文件 / 不越界 / 不覆盖 / 不碰链接 / 全量校验后才动手）。
/// </summary>
public sealed class SmartOrganizeExecutorTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "uzt-organize-" + Guid.NewGuid().ToString("N"));
    private readonly SmartOrganizeExecutor _executor = new();

    public SmartOrganizeExecutorTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    // ───────────────────────── 正常路径 ─────────────────────────

    [Fact]
    public void FlatKnownFilesAreMovedIntoCategoryFolders()
    {
        var entries = new[] { Entry("a.jpg", "12345"), Entry("b.pdf", "123") };
        var plan = Plan(entries);
        Assert.True(plan.IsMovable);

        // 模拟"解压到 _root"的结果：文件就在解压根目录下，大小与条目一致
        WriteFile("a.jpg", "12345");
        WriteFile("b.pdf", "123");

        var result = _executor.Execute(plan, _root, entries.Select(static e => e.FileName).ToArray());

        Assert.True(result.Executed);
        Assert.Empty(result.Blockers);
        Assert.Empty(result.Failures);
        Assert.Equal(new[] { "a.jpg", "b.pdf" }, result.MovedFiles.Order().ToArray());

        Assert.Equal("12345", File.ReadAllText(Path.Combine(_root, "图片", "a.jpg")));
        Assert.Equal("123", File.ReadAllText(Path.Combine(_root, "文档", "b.pdf")));
        Assert.False(File.Exists(Path.Combine(_root, "a.jpg")));
        Assert.False(File.Exists(Path.Combine(_root, "b.pdf")));
    }

    [Fact]
    public void FilesThatWereNotExtractedAreNeverTouched()
    {
        var entries = new[] { Entry("a.jpg", "12345") };
        var plan = Plan(entries);

        WriteFile("a.jpg", "12345");
        WriteFile("unrelated.txt", "keep me");          // 不在压缩包里
        Directory.CreateDirectory(Path.Combine(_root, "other"));
        WriteFile(Path.Combine("other", "note.md"), "keep me too");

        var result = _executor.Execute(plan, _root, ["a.jpg"]);

        Assert.True(result.Executed);
        Assert.Equal("keep me", File.ReadAllText(Path.Combine(_root, "unrelated.txt")));
        Assert.Equal("keep me too", File.ReadAllText(Path.Combine(_root, "other", "note.md")));
    }

    // ───────────────────────── 闸门 1：计划本身 ─────────────────────────

    [Fact]
    public void PreviewOnlyPlanIsRefusedWithoutTouchingAnything()
    {
        var entries = new[] { Entry("a.jpg", "12345"), Entry("照片/b.jpg", "1") };
        var plan = Plan(entries);
        Assert.False(plan.IsMovable);

        WriteFile("a.jpg", "12345");
        Directory.CreateDirectory(Path.Combine(_root, "照片"));
        WriteFile(Path.Combine("照片", "b.jpg"), "1");

        var result = _executor.Execute(plan, _root, entries.Select(static e => e.FileName).ToArray());

        Assert.False(result.Executed);
        Assert.Contains(result.Blockers, static b => b.Kind == OrganizeBlockerKind.PlanNotMovable);
        Assert.True(File.Exists(Path.Combine(_root, "a.jpg")));
        Assert.True(File.Exists(Path.Combine(_root, "照片", "b.jpg")));
    }

    [Fact]
    public void PlanPreviewedAgainstAnotherRootIsRefused()
    {
        var entries = new[] { Entry("a.jpg", "12345") };
        var plan = Plan(entries);
        WriteFile("a.jpg", "12345");

        // 计划是在别的目录上生成的（用户预览后又改了「解压到」）→ 拒绝
        var result = _executor.Execute(
            plan with { RootDirectory = Path.Combine(_root, "somewhere-else") },
            _root,
            ["a.jpg"]);

        Assert.False(result.Executed);
        Assert.Contains(result.Blockers, static b => b.Kind == OrganizeBlockerKind.PlanNotMovable);
        Assert.True(File.Exists(Path.Combine(_root, "a.jpg")));
    }

    // ───────────────────────── 闸门 2：源必须是本次解压产生的 ─────────────────────────

    [Fact]
    public void EntryThatIsNotInTheArchiveIsRefused()
    {
        var entries = new[] { Entry("a.jpg", "12345") };
        var plan = Plan(entries);
        WriteFile("a.jpg", "12345");

        // 压缩包当前的条目表里没有 a.jpg → 不能确认它是本次解出来的
        var result = _executor.Execute(plan, _root, ["something-else.jpg"]);

        Assert.False(result.Executed);
        Assert.Contains(result.Blockers, static b => b.Kind == OrganizeBlockerKind.SourceNotFromArchive);
        Assert.True(File.Exists(Path.Combine(_root, "a.jpg")));
    }

    [Fact]
    public void SizeMismatchIsRefused()
    {
        var entries = new[] { Entry("a.jpg", "12345") };
        var plan = Plan(entries);

        // 磁盘上的文件比压缩包里记录的短 → 不是这次解出来的那份
        WriteFile("a.jpg", "12");

        var result = _executor.Execute(plan, _root, ["a.jpg"]);

        Assert.False(result.Executed);
        Assert.Contains(result.Blockers, static b => b.Kind == OrganizeBlockerKind.SourceNotFromArchive);
        Assert.True(File.Exists(Path.Combine(_root, "a.jpg")));
    }

    [Fact]
    public void MissingSourceFileIsRefused()
    {
        var entries = new[] { Entry("a.jpg", "12345") };
        var plan = Plan(entries);

        var result = _executor.Execute(plan, _root, ["a.jpg"]);

        Assert.False(result.Executed);
        Assert.Contains(result.Blockers, static b => b.Kind == OrganizeBlockerKind.SourceNotFromArchive);
    }

    [Fact]
    public void NestedEntryNameIsRefused()
    {
        // 手工构造的计划：条目名带目录（正常流程不会产出这种计划）
        var plan = HandMadePlan(
            new SmartOrganizeSuggestion(
                "sub/a.jpg", 5, OrganizeCategory.Images,
                OrganizeBasis.Extension, ".jpg", "sub/图片/a.jpg"));

        var result = _executor.Execute(plan, _root, ["sub/a.jpg"]);

        Assert.False(result.Executed);
        Assert.Contains(result.Blockers, static b => b.Kind == OrganizeBlockerKind.SourceNotFromArchive);
    }

    // ───────────────────────── 闸门 3：目标 ─────────────────────────

    [Fact]
    public void ExistingTargetIsNeverOverwritten()
    {
        var entries = new[] { Entry("a.jpg", "12345"), Entry("b.pdf", "123") };
        var plan = Plan(entries);

        WriteFile("a.jpg", "12345");
        WriteFile("b.pdf", "123");
        Directory.CreateDirectory(Path.Combine(_root, "图片"));
        WriteFile(Path.Combine("图片", "a.jpg"), "ORIGINAL");

        var result = _executor.Execute(plan, _root, ["a.jpg", "b.pdf"]);

        Assert.False(result.Executed);
        Assert.Contains(result.Blockers, static b => b.Kind == OrganizeBlockerKind.TargetExists);

        // 原有的文件一个字都没变；另一条也不能被"顺手"移走
        Assert.Equal("ORIGINAL", File.ReadAllText(Path.Combine(_root, "图片", "a.jpg")));
        Assert.True(File.Exists(Path.Combine(_root, "b.pdf")));
        Assert.False(File.Exists(Path.Combine(_root, "文档", "b.pdf")));
    }

    [Fact]
    public void TamperedTargetOutsideRootIsRefused()
    {
        var plan = HandMadePlan(
            new SmartOrganizeSuggestion(
                "a.jpg", 5, OrganizeCategory.Images,
                OrganizeBasis.Extension, ".jpg", "../evil/a.jpg"));

        WriteFile("a.jpg", "12345");

        var result = _executor.Execute(plan, _root, ["a.jpg"]);

        Assert.False(result.Executed);
        Assert.Contains(result.Blockers, static b => b.Kind == OrganizeBlockerKind.TargetUnsafe);
        Assert.True(File.Exists(Path.Combine(_root, "a.jpg")));
    }

    [Fact]
    public void TargetFolderThatDoesNotMatchTheCategoryIsRefused()
    {
        // 目标写成了另一个分类目录名 → 计划与实际规则不一致，拒绝
        var plan = HandMadePlan(
            new SmartOrganizeSuggestion(
                "a.jpg", 5, OrganizeCategory.Images,
                OrganizeBasis.Extension, ".jpg", "文档/a.jpg"));

        WriteFile("a.jpg", "12345");

        var result = _executor.Execute(plan, _root, ["a.jpg"]);

        Assert.False(result.Executed);
        Assert.Contains(result.Blockers, static b => b.Kind == OrganizeBlockerKind.TargetUnsafe);
    }

    // ───────────────────────── 闸门 4：根目录 ─────────────────────────

    [Fact]
    public void MissingRootIsRefused()
    {
        var entries = new[] { Entry("a.jpg", "12345") };
        var plan = Plan(entries);

        var result = _executor.Execute(plan, Path.Combine(_root, "nope"), ["a.jpg"]);

        Assert.False(result.Executed);
        Assert.Contains(result.Blockers, static b => b.Kind == OrganizeBlockerKind.RootUnusable);
    }

    [Fact]
    public void DriveRootIsRefused()
    {
        var entries = new[] { Entry("a.jpg", "12345") };
        var plan = Plan(entries);

        var result = _executor.Execute(plan, Path.GetPathRoot(_root)!, ["a.jpg"]);

        Assert.False(result.Executed);
        Assert.Contains(result.Blockers, static b => b.Kind == OrganizeBlockerKind.RootUnusable);
    }

    [Fact]
    public void LinkedCategoryFolderIsRefused()
    {
        var outside = Path.Combine(Path.GetTempPath(), "uzt-organize-outside-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outside);

        try
        {
            var entries = new[] { Entry("a.jpg", "12345") };
            var plan = Plan(entries);
            WriteFile("a.jpg", "12345");

            SmartOrganizeUndoTests.CreateDirectoryLink(Path.Combine(_root, "图片"), outside);

            var result = _executor.Execute(plan, _root, ["a.jpg"]);

            Assert.False(result.Executed);
            Assert.Contains(result.Blockers, static b => b.Kind == OrganizeBlockerKind.TargetUnsafe);
            Assert.Empty(Directory.GetFiles(outside));
        }
        finally
        {
            try { Directory.Delete(outside, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public void ManyBlockersAreAllReportedBeforeAnyMove()
    {
        var entries = new[] { Entry("a.jpg", "12345"), Entry("b.pdf", "123"), Entry("c.mp3", "1") };
        var plan = Plan(entries);

        WriteFile("a.jpg", "12345");        // 正常
        WriteFile("b.pdf", "9999");         // 磁盘上比压缩包里记录的长 → 不是本次解出的
        WriteFile("c.mp3", "1");            // 源正常，但目标位置已被占
        Directory.CreateDirectory(Path.Combine(_root, "音频"));
        WriteFile(Path.Combine("音频", "c.mp3"), "x");

        var result = _executor.Execute(plan, _root, ["a.jpg", "b.pdf", "c.mp3"]);

        Assert.False(result.Executed);
        Assert.Equal(2, result.Blockers.Count);
        Assert.Contains(result.Blockers, static b => b.Kind == OrganizeBlockerKind.SourceNotFromArchive);
        Assert.Contains(result.Blockers, static b => b.Kind == OrganizeBlockerKind.TargetExists);

        // 全量校验失败 → 连合法的 a.jpg 也不能被移动
        Assert.True(File.Exists(Path.Combine(_root, "a.jpg")));
        Assert.False(File.Exists(Path.Combine(_root, "图片", "a.jpg")));
    }

    [Fact]
    public void ExistingFileInPlaceOfCategoryBlocksEveryMove()
    {
        WriteFile("a.jpg", "a");
        WriteFile("b.pdf", "b");
        WriteFile("文档", "already here");
        var plan = Plan([Entry("a.jpg", "a"), Entry("b.pdf", "b")]);
        var result = _executor.Execute(plan, _root, ["a.jpg", "b.pdf"]);

        Assert.False(result.Executed);
        Assert.Equal("a", File.ReadAllText(Path.Combine(_root, "a.jpg")));
        Assert.Equal("b", File.ReadAllText(Path.Combine(_root, "b.pdf")));
        Assert.Equal("already here", File.ReadAllText(Path.Combine(_root, "文档")));
    }

    [Fact]
    public void LinkedAncestorBlocksEveryMove()
    {
        var actual = Path.Combine(_root, "real");
        var link = Path.Combine(_root, "link");
        WriteFile(Path.Combine("real", "extract", "a.jpg"), "a");
        SmartOrganizeUndoTests.CreateDirectoryLink(link, actual);
        try
        {
            var plan = new SmartOrganizePlanner().Plan([Entry("a.jpg", "a")]);
            var result = _executor.Execute(plan, Path.Combine(link, "extract"), ["a.jpg"]);
            Assert.False(result.Executed);
            Assert.Contains(result.Blockers, b => b.Kind == OrganizeBlockerKind.RootUnusable);
            Assert.Equal("a", File.ReadAllText(Path.Combine(actual, "extract", "a.jpg")));
        }
        finally { Directory.Delete(link); }
    }

    [Fact]
    public void FolderProviderCannotMoveAcrossMultiplePathSegments()
    {
        WriteFile("a.jpg", "a");
        static string Folder(OrganizeCategory _) => "images/extra";
        var plan = new SmartOrganizePlanner(Folder).Plan([Entry("a.jpg", "a")]);
        var result = new SmartOrganizeExecutor(Folder).Execute(plan, _root, ["a.jpg"]);
        Assert.False(result.Executed);
        Assert.Contains(result.Blockers, b => b.Kind == OrganizeBlockerKind.TargetUnsafe);
        Assert.Equal("a", File.ReadAllText(Path.Combine(_root, "a.jpg")));
    }

    // ───────────────────────── 测试辅助 ─────────────────────────

    private static ArchiveEntryInfo Entry(string name, string content)
        => new(name, content.Length, content.Length, null);

    private static SmartOrganizePlan HandMadePlan(params SmartOrganizeSuggestion[] suggestions)
        => new(null, suggestions, true, OrganizeSafetyReason.None, []);

    /// <summary>生成"针对本次解压目录"的计划（与实际解压结果一一对应）。</summary>
    private SmartOrganizePlan Plan(IReadOnlyList<ArchiveEntryInfo> entries)
        => new SmartOrganizePlanner().Plan(entries) with { RootDirectory = _root };

    private void WriteFile(string relativePath, string content)
    {
        var path = Path.Combine(_root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }
}

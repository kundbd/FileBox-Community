using UnZipTool.Core.Models;
using UnZipTool.Core.Organizing;

namespace UnZipTool.Tests;

/// <summary>
/// 智能整理的规则分类与安全判定。
///
/// 这一组测试盯的是两件最容易被"顺手放松"的事：
/// · 分类依据必须**确定性**（扩展名 / 文件名 / 原路径三条规则，谁优先是定死的）；
/// · 只要有一点不确定（子目录 / 项目结构 / 判断不出类型 / 撞名），就绝不能允许移动。
/// </summary>
public sealed class SmartOrganizeRuleTests
{
    private readonly SmartOrganizePlanner _planner = new();

    private static ArchiveEntryInfo Entry(string name, long size = 100)
        => new(name, size, size / 2, null);

    // ───────────────────────── 规则分类 ─────────────────────────

    [Theory]
    [InlineData("a.jpg", OrganizeCategory.Images, ".jpg")]
    [InlineData("A.JPG", OrganizeCategory.Images, ".jpg")]
    [InlineData("b.pdf", OrganizeCategory.Documents, ".pdf")]
    [InlineData("c.mp3", OrganizeCategory.Audio, ".mp3")]
    [InlineData("d.mp4", OrganizeCategory.Video, ".mp4")]
    [InlineData("e.zip", OrganizeCategory.Archives, ".zip")]
    [InlineData("f.exe", OrganizeCategory.Programs, ".exe")]
    [InlineData("g.cs", OrganizeCategory.Code, ".cs")]
    [InlineData("h.ttf", OrganizeCategory.Fonts, ".ttf")]
    [InlineData("data.tar.gz", OrganizeCategory.Archives, ".gz")]
    public void ExtensionDecidesCategory(string name, OrganizeCategory expected, string detail)
    {
        var guess = EntryCategoryRules.Guess(name);

        Assert.Equal(expected, guess.Category);
        Assert.Equal(OrganizeBasis.Extension, guess.Basis);
        Assert.Equal(detail, guess.Detail);
    }

    [Fact]
    public void FileNameKeywordBeatsExtension()
    {
        // 名字里有「发票」，扩展名只能说明"是个文档"——关键词更具体
        var guess = EntryCategoryRules.Guess("发票-2024-01.xlsx");

        Assert.Equal(OrganizeCategory.Documents, guess.Category);
        Assert.Equal(OrganizeBasis.FileName, guess.Basis);
        Assert.Equal("发票", guess.Detail);
    }

    [Fact]
    public void FileNameKeywordWorksWithoutExtension()
    {
        var guess = EntryCategoryRules.Guess("Screenshot_2024");

        Assert.Equal(OrganizeCategory.Images, guess.Category);
        Assert.Equal(OrganizeBasis.FileName, guess.Basis);
    }

    [Fact]
    public void OriginalPathBeatsFileNameAndExtension()
    {
        // 原路径说「图片」，文件名关键词说「readme」，扩展名说 docx：
        // 原路径最接近用户自己的意图，必须优先
        var guess = EntryCategoryRules.Guess("图片/readme.docx");

        Assert.Equal(OrganizeCategory.Images, guess.Category);
        Assert.Equal(OrganizeBasis.OriginalPath, guess.Basis);
        Assert.Equal("图片", guess.Detail);
    }

    [Fact]
    public void OriginalPathWorksAcrossLevels()
    {
        var guess = EntryCategoryRules.Guess("资料/源码/2019/main.c");

        Assert.Equal(OrganizeCategory.Code, guess.Category);
        Assert.Equal(OrganizeBasis.OriginalPath, guess.Basis);
        Assert.Equal("源码", guess.Detail);
    }

    [Theory]
    [InlineData("weird.qqq")]
    [InlineData("noextension")]
    [InlineData("trailing.")]
    [InlineData("")]
    [InlineData("   ")]
    public void UnknownEntriesAreExplicitlyUncertain(string name)
    {
        var guess = EntryCategoryRules.Guess(name);

        Assert.Equal(OrganizeCategory.Other, guess.Category);
        Assert.Equal(OrganizeBasis.Unknown, guess.Basis);
        Assert.True(guess.IsUncertain);
    }

    [Fact]
    public void ExtensionGuessingDoesNotTreatVersionNumbersAsExtensions()
    {
        // 「3.5.1」的"扩展名"是 1，不该被当成类型；这里既没有关键词也认不出扩展名
        var guess = EntryCategoryRules.Guess("release 3.5.1");

        Assert.Equal(OrganizeCategory.Other, guess.Category);
        Assert.Equal(OrganizeBasis.Unknown, guess.Basis);
    }

    // ───────────────────────── 安全判定 ─────────────────────────

    [Fact]
    public void FlatKnownListIsMovable()
    {
        var plan = _planner.Plan([Entry("a.jpg"), Entry("b.pdf"), Entry("c.mp3")]);

        Assert.True(plan.IsMovable);
        Assert.Equal(OrganizeSafetyReason.None, plan.Reason);
        Assert.Equal(
            new[] { "图片/a.jpg", "文档/b.pdf", "音频/c.mp3" },
            plan.Suggestions.Select(static s => s.TargetRelativePath).ToArray());
    }

    [Fact]
    public void SubdirectoriesForcePreviewOnly()
    {
        var plan = _planner.Plan([Entry("a.jpg"), Entry("照片/2024/b.jpg")]);

        Assert.False(plan.IsMovable);
        Assert.Equal(OrganizeSafetyReason.HasSubdirectories, plan.Reason);
        Assert.Contains("照片/2024/b.jpg", plan.Details);
    }

    [Fact]
    public void BackslashSeparatorCountsAsSubdirectory()
    {
        var plan = _planner.Plan([Entry("a.jpg"), Entry(@"照片\b.jpg")]);

        Assert.False(plan.IsMovable);
        Assert.Equal(OrganizeSafetyReason.HasSubdirectories, plan.Reason);
    }

    [Theory]
    [InlineData("app.sln")]
    [InlineData("Tools.csproj")]
    [InlineData("package.json")]
    [InlineData("go.mod")]
    [InlineData("requirements.txt")]
    [InlineData("Dockerfile")]
    public void ProjectMarkersForcePreviewOnly(string marker)
    {
        var plan = _planner.Plan([Entry("Program.cs"), Entry(marker)]);

        Assert.False(plan.IsMovable);
        Assert.Equal(OrganizeSafetyReason.LooksLikeProject, plan.Reason);
        Assert.Contains(marker, plan.Details, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void SubdirectoriesWinOverProjectMarkersWhenReportingReason()
    {
        // 两个原因同时成立时，报告"目录结构"——它是最外层、最直观的那条
        var plan = _planner.Plan([Entry("app.sln"), Entry("src/main.cs")]);

        Assert.False(plan.IsMovable);
        Assert.Equal(OrganizeSafetyReason.HasSubdirectories, plan.Reason);
    }

    [Fact]
    public void UncertainEntryForcesPreviewOnlyAndHasNoTarget()
    {
        var plan = _planner.Plan([Entry("a.jpg"), Entry("weird.qqq")]);

        Assert.False(plan.IsMovable);
        Assert.Equal(OrganizeSafetyReason.UncertainEntries, plan.Reason);
        Assert.Contains("weird.qqq", plan.Details);

        // 不确定的条目不能显示"建议位置"，否则等于在暗示它会被移动
        var uncertain = plan.Suggestions.Single(static s => s.EntryName == "weird.qqq");
        Assert.Equal(string.Empty, uncertain.TargetRelativePath);
        Assert.Equal(OrganizeCategory.Other, uncertain.Category);
    }

    [Fact]
    public void CaseInsensitiveNameCollisionForcesPreviewOnly()
    {
        var plan = _planner.Plan([Entry("a.jpg"), Entry("A.JPG")]);

        Assert.False(plan.IsMovable);
        Assert.Equal(OrganizeSafetyReason.NameCollision, plan.Reason);
        Assert.Single(plan.Details);
        Assert.Equal("图片/a.jpg", plan.Details[0], ignoreCase: true);
    }

    [Fact]
    public void EmptyArchiveHasNothingToOrganize()
    {
        var plan = _planner.Plan([]);

        Assert.False(plan.IsMovable);
        Assert.Equal(OrganizeSafetyReason.NothingToOrganize, plan.Reason);
        Assert.Empty(plan.Suggestions);
    }

    [Fact]
    public void RuleOnlyPlanHasDeterministicEvidenceForEveryEntry()
    {
        var plan = _planner.Plan([Entry("a.jpg"), Entry("b.pdf")]);

        var repeated = _planner.Plan([Entry("a.jpg"), Entry("b.pdf")]);
        Assert.Equal(2, plan.Suggestions.Count);
        Assert.All(plan.Suggestions, static s =>
        {
            Assert.Equal(OrganizeBasis.Extension, s.Basis);
            Assert.NotEmpty(s.BasisDetail);
        });
        Assert.Equal(plan.Suggestions.ToArray(), repeated.Suggestions.ToArray());
    }

    [Fact]
    public void TargetFolderNamesFollowTheProvidedProvider()
    {
        var planner = new SmartOrganizePlanner(
            category => category == OrganizeCategory.Images ? "Images" : "Other");

        var plan = planner.Plan([Entry("a.jpg")]);

        Assert.Equal("Images/a.jpg", plan.Suggestions[0].TargetRelativePath);
    }

    [Fact]
    public void CategoryCountsAreGroupedInFixedOrder()
    {
        var plan = _planner.Plan([Entry("a.jpg"), Entry("b.jpg"), Entry("c.pdf")]);

        Assert.Equal(
            new[] { (OrganizeCategory.Documents, 1), (OrganizeCategory.Images, 2) },
            plan.CategoryCounts.ToArray());
    }
}

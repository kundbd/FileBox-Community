using UnZipTool.Core.Models;
using UnZipTool.Core.Organizing;

namespace UnZipTool.Tests;

/// <summary>
/// 文件助手的建议规则。
///
/// 这一组测试盯的是两件最容易被"顺手放松"的事：
/// · 只推本程序**真有的能力** —— 认不出的图片格式、不需要转换的 PDF 都不该出现建议；
/// · 事实拿不到就不下结论 —— 没有磁盘可用空间时，既不说"够"也不说"不够"。
/// </summary>
public sealed class FileAssistantRecommendationTests
{
    private static ArchiveEntryInfo Entry(string name, long size = 100)
        => new(name, size, size / 2, null);

    private static FileAssistantTipKind[] Kinds(IReadOnlyList<FileAssistantTip> tips)
        => tips.Select(static t => t.Kind).ToArray();

    // ───────────────────────── 先解压再整理 ─────────────────────────

    [Fact]
    public void WithoutAFreshDestinationItSaysExtractFirst()
    {
        var tips = FileAssistantRecommendations.Build(
            [Entry("a.zip", 10)],
            new FileAssistantContext(DestinationReady: false));

        var tip = Assert.Single(tips);
        Assert.Equal(FileAssistantTipKind.ExtractFirst, tip.Kind);
        Assert.Equal(FileAssistantTipLevel.Caution, tip.Level);
        Assert.Equal(10, tip.Bytes);
    }

    [Fact]
    public void AReadyDestinationDoesNotSayExtractFirst()
    {
        var tips = FileAssistantRecommendations.Build([Entry("a.jpg")]);

        Assert.DoesNotContain(FileAssistantTipKind.ExtractFirst, Kinds(tips));
    }

    // ───────────────────────── 保留目录结构 ─────────────────────────

    [Fact]
    public void SubdirectoriesProduceAPreserveStructureTip()
    {
        var tips = FileAssistantRecommendations.Build(
            [Entry("a.jpg"), Entry("照片/2024/b.jpg")]);

        var tip = Assert.Single(tips, static t => t.Kind == FileAssistantTipKind.PreserveStructure);
        Assert.Equal(FileAssistantTipLevel.Caution, tip.Level);
        Assert.Contains("照片/2024/b.jpg", tip.Examples);
    }

    [Fact]
    public void FlatProjectMarkersAlsoProduceAPreserveStructureTip()
    {
        var tips = FileAssistantRecommendations.Build([Entry("Program.cs"), Entry("app.sln")]);

        var tip = Assert.Single(tips, static t => t.Kind == FileAssistantTipKind.PreserveStructure);
        Assert.Contains("app.sln", tip.Examples, StringComparer.OrdinalIgnoreCase);
    }

    // ───────────────────────── 转换建议只推真实能力 ─────────────────────────

    [Fact]
    public void ReadableImagesProduceAnImageConversionTip()
    {
        var tips = FileAssistantRecommendations.Build(
            [Entry("a.png"), Entry("b.jpg"), Entry("c.pdf"), Entry("notes.txt")]);

        var tip = Assert.Single(tips, static t => t.Kind == FileAssistantTipKind.ConvertImages);
        Assert.Equal(2, tip.Count);
        Assert.Equal(FileAssistantTipLevel.Info, tip.Level);
        Assert.Equal(new[] { "a.png", "b.jpg" }, tip.Examples);
    }

    [Theory]
    [InlineData("photo.heic")]
    [InlineData("vector.svg")]
    [InlineData("poster.psd")]
    [InlineData("shot.raw")]
    public void ImageFormatsThisAppCannotReadAreNotPromised(string name)
    {
        var tips = FileAssistantRecommendations.Build([Entry(name)]);

        Assert.DoesNotContain(FileAssistantTipKind.ConvertImages, Kinds(tips));
    }

    [Fact]
    public void SupportedDocumentsProduceAPdfConversionTip()
    {
        var tips = FileAssistantRecommendations.Build(
            [Entry("report.docx"), Entry("sheet.xlsx"), Entry("slides.odp")]);

        var tip = Assert.Single(tips, static t => t.Kind == FileAssistantTipKind.ConvertDocumentsToPdf);
        Assert.Equal(3, tip.Count);
    }

    [Fact]
    public void PdfFilesAreNotSuggestedForConversion()
    {
        var tips = FileAssistantRecommendations.Build([Entry("already.pdf"), Entry("image.png")]);

        Assert.DoesNotContain(FileAssistantTipKind.ConvertDocumentsToPdf, Kinds(tips));
        // 图片自己那条建议仍然在（PNG 可互转 / 合成 PDF）
        Assert.Contains(FileAssistantTipKind.ConvertImages, Kinds(tips));
    }

    // ───────────────────────── 磁盘空间：不知道就不说 ─────────────────────────

    [Fact]
    public void UnknownFreeSpaceProducesNoDiskConclusion()
    {
        var tips = FileAssistantRecommendations.Build(
            [Entry("big.bin", 4L * 1024 * 1024 * 1024)],
            new FileAssistantContext(AvailableFreeBytes: null));

        Assert.DoesNotContain(FileAssistantTipKind.DiskSpaceShort, Kinds(tips));
        Assert.DoesNotContain(FileAssistantTipKind.DiskSpaceEnough, Kinds(tips));
    }

    [Fact]
    public void NotEnoughFreeSpaceIsReportedAsCaution()
    {
        var total = 3L * 1024 * 1024 * 1024;
        var tips = FileAssistantRecommendations.Build(
            [Entry("big.bin", total)],
            new FileAssistantContext(AvailableFreeBytes: 1024L * 1024 * 1024));

        var tip = Assert.Single(tips, static t => t.Kind == FileAssistantTipKind.DiskSpaceShort);
        Assert.Equal(FileAssistantTipLevel.Caution, tip.Level);
        Assert.Equal(total, tip.Bytes);
        Assert.Equal(1024L * 1024 * 1024, tip.AvailableBytes);
    }

    [Fact]
    public void PlentyOfFreeSpaceIsOnlyMentionedForNonTrivialExtractions()
    {
        var small = FileAssistantRecommendations.Build(
            [Entry("small.bin", 1024)],
            new FileAssistantContext(AvailableFreeBytes: 100L * 1024 * 1024 * 1024));

        Assert.DoesNotContain(FileAssistantTipKind.DiskSpaceEnough, Kinds(small));

        var large = FileAssistantRecommendations.Build(
            [Entry("large.bin", FileAssistantRecommendations.DiskSpaceHintThreshold)],
            new FileAssistantContext(AvailableFreeBytes: 100L * 1024 * 1024 * 1024));

        Assert.Contains(FileAssistantTipKind.DiskSpaceEnough, Kinds(large));
    }

    // ───────────────────────── 压缩包体积 ─────────────────────────

    [Fact]
    public void LargeCompressedSizeIsMentioned()
    {
        var tips = FileAssistantRecommendations.Build(
            [Entry("a.jpg")],
            new FileAssistantContext(CompressedBytes: FileAssistantRecommendations.LargeArchiveThreshold));

        var tip = Assert.Single(tips, static t => t.Kind == FileAssistantTipKind.LargeArchive);
        Assert.Equal(FileAssistantRecommendations.LargeArchiveThreshold, tip.Bytes);
    }

    [Fact]
    public void SmallCompressedSizeIsNotMentioned()
    {
        var tips = FileAssistantRecommendations.Build(
            [Entry("a.jpg")],
            new FileAssistantContext(CompressedBytes: 1024));

        Assert.DoesNotContain(FileAssistantTipKind.LargeArchive, Kinds(tips));
    }

    // ───────────────────────── 边界与确定性 ─────────────────────────

    [Fact]
    public void ExtractedFilesDoNotRequireTheirSpaceASecondTime()
    {
        var tips = FileAssistantRecommendations.Build(
            [Entry("big.bin", long.MaxValue)],
            new FileAssistantContext(AvailableFreeBytes: 1024, AlreadyExtracted: true));
        Assert.DoesNotContain(FileAssistantTipKind.DiskSpaceShort, Kinds(tips));
        Assert.DoesNotContain(FileAssistantTipKind.DiskSpaceEnough, Kinds(tips));
    }

    [Fact]
    public void ExtremeArchiveSizesDoNotOverflow()
    {
        var tips = FileAssistantRecommendations.Build(
            [Entry("a.bin", long.MaxValue), Entry("b.bin", 10)],
            new FileAssistantContext(AvailableFreeBytes: 1024));
        var tip = Assert.Single(tips, static t => t.Kind == FileAssistantTipKind.DiskSpaceShort);
        Assert.Equal(long.MaxValue, tip.Bytes);
    }

    [Fact]
    public void EmptyArchiveWithReadyDestinationProducesNothing()
    {
        Assert.Empty(FileAssistantRecommendations.Build([]));
    }

    [Fact]
    public void SameInputAlwaysProducesTheSameTips()
    {
        ArchiveEntryInfo[] entries = [Entry("a.jpg"), Entry("b.docx"), Entry("照片/c.png")];
        var context = new FileAssistantContext(CompressedBytes: 1024, AvailableFreeBytes: 2048);

        var first = FileAssistantRecommendations.Build(entries, context);
        var second = FileAssistantRecommendations.Build(entries, context);

        Assert.Equal(Kinds(first), Kinds(second));
        Assert.Equal(
            first.Select(static t => t.Count).ToArray(),
            second.Select(static t => t.Count).ToArray());
    }
}

using UnZipTool.App.Help;

namespace UnZipTool.Tests;

/// <summary>
/// 帮助中心的离线内容与搜索（纯逻辑，不需要窗口与网络）。
///
/// 除了搜索行为，这里还**把内容约束写成断言**：
/// 撤销必须写明"只对本次窗口有效"、整理必须写明"不能覆盖"。
/// 这些是用户最容易被误导、也最容易在改文案时被顺手删掉的几句。
/// </summary>
public sealed class HelpCatalogTests
{
    [Fact]
    public void 每个分类都至少有一篇内容()
    {
        foreach (var category in HelpCatalog.Categories)
        {
            var articles = HelpCatalog.Search(null, category.Id);

            Assert.True(
                articles.Count > 0,
                $"分类「{category.Title}」没有任何内容");
        }
    }

    [Fact]
    public void 条目_id_唯一且都归类到已存在的分类()
    {
        var ids = HelpCatalog.Articles.Select(article => article.Id).ToList();

        Assert.Equal(ids.Count, ids.Distinct(StringComparer.Ordinal).Count());

        var categoryIds = HelpCatalog.Categories.Select(category => category.Id).ToHashSet(StringComparer.Ordinal);

        foreach (var article in HelpCatalog.Articles)
        {
            Assert.True(
                categoryIds.Contains(article.CategoryId),
                $"条目「{article.Title}」的分类 {article.CategoryId} 不存在");
        }
    }

    [Fact]
    public void 每篇都有步骤和局限_且都不为空()
    {
        foreach (var article in HelpCatalog.Articles)
        {
            Assert.True(article.Steps.Count > 0, $"条目「{article.Title}」没有操作步骤");
            Assert.True(article.Limitations.Count > 0, $"条目「{article.Title}」没有写明局限");

            foreach (var text in article.Steps.Concat(article.Limitations))
            {
                Assert.False(string.IsNullOrWhiteSpace(text), $"条目「{article.Title}」有空白文案");
            }
        }
    }

    // ───────────────────────── 搜索 ─────────────────────────

    [Fact]
    public void 空搜索返回所选分类的全部内容()
    {
        var all = HelpCatalog.Search(null, HelpCatalog.AllCategoryId);

        Assert.Equal(HelpCatalog.Articles.Count, all.Count);
        Assert.Equal(HelpCatalog.Articles.Count, HelpCatalog.Search("   ", null).Count);
    }

    [Fact]
    public void 分类过滤只返回该分类的条目()
    {
        var extract = HelpCatalog.Search(null, "extract");

        Assert.NotEmpty(extract);
        Assert.All(extract, article => Assert.Equal("extract", article.CategoryId));
    }

    [Fact]
    public void 搜索会命中标题()
    {
        var results = HelpCatalog.Search("分卷", HelpCatalog.AllCategoryId);

        Assert.NotEmpty(results);
        Assert.Contains(results, article => article.Title.Contains("分卷", StringComparison.Ordinal));
    }

    [Fact]
    public void 搜索也会命中步骤正文与局限()
    {
        // "覆盖" 只出现在文件助手的局限里，不在任何标题上。
        var results = HelpCatalog.Search("覆盖", HelpCatalog.AllCategoryId);

        Assert.NotEmpty(results);
        Assert.Contains(results, article => article.Id == "assistant-organize");
    }

    [Fact]
    public void 标题命中的结果排在前面()
    {
        var results = HelpCatalog.Search("解压", HelpCatalog.AllCategoryId);

        Assert.True(results.Count > 1, "「解压」应该命中不止一篇");
        Assert.Contains("解压", results[0].Title, StringComparison.Ordinal);
    }

    [Fact]
    public void 搜索无结果时返回空列表()
    {
        Assert.Empty(HelpCatalog.Search("这个词一定不存在zzz", HelpCatalog.AllCategoryId));
    }

    [Fact]
    public void 分类标题可查询_全部是伪分类()
    {
        Assert.Equal("全部", HelpCatalog.CategoryTitle(HelpCatalog.AllCategoryId));
        Assert.Equal("解压", HelpCatalog.CategoryTitle("extract"));
        Assert.Equal("常见问题", HelpCatalog.CategoryTitle("faq"));

        // 未知 id 原样返回：界面上会露出这个 id，而不是变成空白。
        Assert.Equal("nope", HelpCatalog.CategoryTitle("nope"));
    }

    // ───────────────────────── 内容约束 ─────────────────────────

    [Fact]
    public void 监控说明包含范围与文档依赖()
    {
        var text = string.Join(" ", Single("workflow-watch").Limitations);
        Assert.Contains("可信目录", text);
        Assert.Contains("LibreOffice", text);
    }

    [Fact]
    public void 任务调度包含冲突提示()
        => Assert.Contains("并发写入", string.Join(" ", Single("workflow-queue").Limitations));
    [Fact]
    public void 文件助手条目写明不能覆盖且撤销只限本次窗口()
    {
        var article = Single("assistant-organize");

        var text = string.Join(" ", article.Limitations);

        Assert.Contains("绝不能覆盖", text, StringComparison.Ordinal);
        Assert.Contains("本次窗口", text, StringComparison.Ordinal);
    }

    [Fact]
    public void 后台说明给出退出方法()
        => Assert.Contains("退出", string.Join(" ", Single("faq-background").Steps));

    [Fact]
    public void 覆盖了任务要求的全部帮助分类()
    {
        var titles = HelpCatalog.Categories.Select(category => category.Title).ToList();

        Assert.Contains("解压", titles);
        Assert.Contains("压缩", titles);
        Assert.Contains("文档与图片转换", titles);
        Assert.Contains("文件助手", titles);
        Assert.Contains("自动化", titles);
        Assert.Contains("常见问题", titles);
    }

    // ───────────────────────── 视图包装 ─────────────────────────

    [Fact]
    public void 视图包装给步骤编号并保留局限()
    {
        var article = Single("assistant-organize");
        var view = new HelpArticleView(article);

        Assert.Equal(article.Title, view.Title);
        Assert.Equal(article.Steps.Count, view.StepLines.Count);
        Assert.Equal(article.Limitations.Count, view.LimitationLines.Count);
        Assert.True(view.HasLimitations);

        for (var i = 0; i < view.StepLines.Count; i++)
        {
            Assert.StartsWith($"{i + 1}. ", view.StepLines[i], StringComparison.Ordinal);
        }
    }

    private static HelpArticle Single(string id)
    {
        var article = HelpCatalog.Articles.SingleOrDefault(item => string.Equals(item.Id, id, StringComparison.Ordinal));

        Assert.NotNull(article);
        return article!;
    }
}

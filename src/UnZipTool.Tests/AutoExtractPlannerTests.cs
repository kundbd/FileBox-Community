using UnZipTool.Core.Automation;

namespace UnZipTool.Tests;

/// <summary>
/// 自动解压的判定逻辑测试。
///
/// 这段逻辑决定"哪些包该解、哪些该跳过"，而且运行在**无人值守**的场景下 ——
/// 判错了用户不会当场看到，可能几周后才发现某个包一直没被处理，
/// 或者磁盘被反复解压的文件塞满。所以边界必须测到。
/// </summary>
public class AutoExtractPlannerTests
{
    private static readonly DateTime Now = new(2026, 9, 23, 12, 0, 0, DateTimeKind.Utc);

    private static AutoExtractOptions Options(
        int settleSeconds = 120, long maxExpandedBytes = 2L * 1024 * 1024 * 1024)
        => new(@"C:\收件箱", @"C:\输出", maxExpandedBytes, settleSeconds);

    private static CandidateArchive File(string name, long size = 1000)
        => new($@"C:\收件箱\{name}", size, Now.AddHours(-1));

    // ═════════════ 基本筛选 ═════════════

    [Fact]
    public void 未处理过的文件全部入选()
    {
        var pending = AutoExtractPlanner.SelectPending(
            [File("a.zip"), File("b.rar")], [], Now, Options());

        Assert.Equal(2, pending.Count);
    }

    [Fact]
    public void 已成功处理过的文件被跳过()
    {
        var file = File("a.zip");

        var pending = AutoExtractPlanner.SelectPending(
            [file],
            [new ProcessedArchive(file.Path, file.SizeBytes, file.ModifiedUtc, Now)],
            Now,
            Options());

        Assert.Empty(pending);
    }

    [Fact]
    public void 内容变了就重新处理()
    {
        // 用户删掉旧的、放进同名的新包 —— 只看路径会误判成"已处理"
        var old = new CandidateArchive(@"C:\收件箱\a.zip", 1000, Now.AddHours(-2));
        var updated = new CandidateArchive(@"C:\收件箱\a.zip", 2000, Now.AddHours(-1));

        var pending = AutoExtractPlanner.SelectPending(
            [updated],
            [new ProcessedArchive(old.Path, old.SizeBytes, old.ModifiedUtc, Now)],
            Now,
            Options());

        Assert.Single(pending);
    }

    [Fact]
    public void 只有修改时间变了也要重新处理()
    {
        var old = new CandidateArchive(@"C:\收件箱\a.zip", 1000, Now.AddHours(-2));
        var updated = new CandidateArchive(@"C:\收件箱\a.zip", 1000, Now.AddHours(-1));

        var pending = AutoExtractPlanner.SelectPending(
            [updated],
            [new ProcessedArchive(old.Path, old.SizeBytes, old.ModifiedUtc, Now)],
            Now,
            Options());

        Assert.Single(pending);
    }

    [Fact]
    public void 路径大小写不同视为同一个文件()
    {
        // Windows 路径不区分大小写
        var file = new CandidateArchive(@"C:\收件箱\A.ZIP", 1000, Now.AddHours(-1));
        var record = new ProcessedArchive(@"C:\收件箱\a.zip", 1000, Now.AddHours(-1), Now);

        var pending = AutoExtractPlanner.SelectPending([file], [record], Now, Options());

        Assert.Empty(pending);
    }

    // ═════════════ 稳定性等待（防半成品） ═════════════

    [Fact]
    public void 刚写入的文件本轮不动()
    {
        // 正在下载的压缩包体积还在涨，这时解压要么失败要么解出损坏内容
        var fresh = new CandidateArchive(@"C:\收件箱\下载中.zip", 1000, Now.AddSeconds(-10));

        var pending = AutoExtractPlanner.SelectPending([fresh], [], Now, Options());

        Assert.Empty(pending);
    }

    [Fact]
    public void 超过等待时间的文件可以处理()
    {
        var settled = new CandidateArchive(@"C:\收件箱\下完了.zip", 1000, Now.AddSeconds(-121));

        var pending = AutoExtractPlanner.SelectPending([settled], [], Now, Options());

        Assert.Single(pending);
    }

    [Fact]
    public void 恰好等于等待时间时可以处理()
    {
        var exactly = new CandidateArchive(@"C:\收件箱\x.zip", 1000, Now.AddSeconds(-120));

        var pending = AutoExtractPlanner.SelectPending([exactly], [], Now, Options());

        Assert.Single(pending);
    }

    [Fact]
    public void 等待时间可配置为零()
    {
        var fresh = new CandidateArchive(@"C:\收件箱\x.zip", 1000, Now.AddSeconds(-1));

        var pending = AutoExtractPlanner.SelectPending([fresh], [], Now, Options(settleSeconds: 0));

        Assert.Single(pending);
    }

    [Fact]
    public void 未来时间戳的文件不会被误判为已稳定()
    {
        // 时间戳比现在还晚（系统时钟回拨、或文件来自其它时区）
        // now - modified 是负数，小于等待时间 → 应当跳过，而不是当成"很久以前"
        var future = new CandidateArchive(@"C:\收件箱\x.zip", 1000, Now.AddMinutes(5));

        var pending = AutoExtractPlanner.SelectPending([future], [], Now, Options());

        Assert.Empty(pending);
    }

    // ═════════════ 排序 ═════════════

    [Fact]
    public void 按修改时间从旧到新处理()
    {
        // 先来的先处理：用户能按时间顺序看到结果，磁盘写入也更连续
        var newer = new CandidateArchive(@"C:\收件箱\新.zip", 1, Now.AddMinutes(-10));
        var older = new CandidateArchive(@"C:\收件箱\旧.zip", 1, Now.AddMinutes(-50));
        var middle = new CandidateArchive(@"C:\收件箱\中.zip", 1, Now.AddMinutes(-30));

        var pending = AutoExtractPlanner.SelectPending([newer, older, middle], [], Now, Options());

        Assert.Equal(["旧.zip", "中.zip", "新.zip"], pending.Select(p => Path.GetFileName(p.Path)));
    }

    // ═════════════ 体积上限（防压缩炸弹） ═════════════

    [Fact]
    public void 展开体积超限被拦()
    {
        Assert.True(AutoExtractPlanner.ExceedsSizeLimit(3L * 1024 * 1024 * 1024, 2L * 1024 * 1024 * 1024));
    }

    [Fact]
    public void 展开体积恰好等于上限时放行()
    {
        Assert.False(AutoExtractPlanner.ExceedsSizeLimit(2L * 1024 * 1024 * 1024, 2L * 1024 * 1024 * 1024));
    }

    [Fact]
    public void 上限为零表示不限制()
    {
        Assert.False(AutoExtractPlanner.ExceedsSizeLimit(long.MaxValue, 0));
    }

    [Fact]
    public void 上限为负数也表示不限制()
    {
        Assert.False(AutoExtractPlanner.ExceedsSizeLimit(long.MaxValue, -1));
    }

    // ═════════════ 配置完整性 ═════════════

    [Fact]
    public void 未配置目录时判定为不可用()
    {
        Assert.False(AutoExtractOptions.Empty.IsUsable);
        Assert.False(new AutoExtractOptions(@"C:\只填了源", "").IsUsable);
        Assert.False(new AutoExtractOptions("", @"C:\只填了输出").IsUsable);
        Assert.False(new AutoExtractOptions("   ", @"C:\输出").IsUsable);
    }

    [Fact]
    public void 两个目录都填了才可用()
    {
        Assert.True(new AutoExtractOptions(@"C:\源", @"C:\输出").IsUsable);
    }

    // ═════════════ 边界输入 ═════════════

    [Fact]
    public void 空列表返回空()
    {
        Assert.Empty(AutoExtractPlanner.SelectPending([], [], Now, Options()));
    }

    [Fact]
    public void 路径为空白的候选被忽略()
    {
        var pending = AutoExtractPlanner.SelectPending(
            [new CandidateArchive("   ", 1, Now.AddHours(-1)), File("ok.zip")],
            [],
            Now,
            Options());

        Assert.Single(pending);
    }

    [Fact]
    public void 混合场景_只挑出真正需要处理的()
    {
        var done = File("已处理.zip");
        var fresh = new CandidateArchive(@"C:\收件箱\下载中.zip", 500, Now.AddSeconds(-5));
        var pendingFile = File("待处理.zip");
        var changed = new CandidateArchive(@"C:\收件箱\改过了.zip", 9999, Now.AddMinutes(-20));

        var processed = new[]
        {
            new ProcessedArchive(done.Path, done.SizeBytes, done.ModifiedUtc, Now),
            new ProcessedArchive(changed.Path, 1111, Now.AddMinutes(-40), Now),   // 大小对不上
        };

        var result = AutoExtractPlanner.SelectPending(
            [done, fresh, pendingFile, changed], processed, Now, Options());

        Assert.Equal(
            ["待处理.zip", "改过了.zip"],
            result.Select(p => Path.GetFileName(p.Path)));
    }
}

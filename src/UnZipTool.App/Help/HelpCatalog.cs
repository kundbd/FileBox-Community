namespace UnZipTool.App.Help;

/// <summary>帮助中心的一个分类。</summary>
internal sealed record HelpCategory(string Id, string Title);

/// <summary>
/// 一篇帮助条目：<paramref name="Steps"/> 是简洁操作步骤，
/// <paramref name="Limitations"/> 是必须如实说清的局限。
/// </summary>
internal sealed record HelpArticle(
    string Id,
    string CategoryId,
    string Title,
    string Summary,
    IReadOnlyList<string> Steps,
    IReadOnlyList<string> Limitations);

/// <summary>
/// 本地帮助内容与搜索。
/// </summary>
internal static class HelpCatalog
{
    /// <summary>「全部」伪分类的 id（不是真实分类）。</summary>
    public const string AllCategoryId = "all";

    /// <summary>分类顺序即界面显示顺序。</summary>
    public static IReadOnlyList<HelpCategory> Categories { get; } =
    [
        new HelpCategory("extract", "解压"),
        new HelpCategory("create", "压缩"),
        new HelpCategory("convert", "文档与图片转换"),
        new HelpCategory("assistant", "文件助手"),
        new HelpCategory("workflow", "自动化"),
        new HelpCategory("faq", "常见问题"),
    ];

    /// <summary>全部条目（顺序即界面显示顺序）。</summary>
    public static IReadOnlyList<HelpArticle> Articles { get; } =
    [
        new HelpArticle("workspace-colors", "faq", "更换界面配色与明暗模式", "主题与配色会保存在这台电脑上。",
            ["点击左侧导航切换解压、压缩、文档转换或图片转换。", "点击“主题”，预览外观并选择强调配色。", "点击“设置”，选择浅色、深色或跟随系统。", "可在解压页的输出路径框中更改保存位置。"],
            ["解压目录留空时，默认在压缩包旁创建带“_解压后”后缀的文件夹。"]),
        new HelpArticle("sevenzip-create", "create", "创建 7z", "文件盒子使用托管 LZMA 编码写入 7z。",
            ["进入“压缩”，在格式下拉框选“7z（.7z）”。", "加入文件或文件夹，选一个尚不存在的 .7z 输出路径，点“开始压缩”。", "完成后可以直接用文件盒子打开和解压，命令行可用 --format 7z。"],
            ["首版固定标准档，最多 10000 个文件及目录；暂不支持密码、文件名保护、固实压缩、分卷或 7z 自解压。", "输出已存在时拒绝覆盖；加密需求请使用 ZIP。"]),
        new HelpArticle("archive-browser", "extract", "目录浏览与安全预览", "包内按目录查找文件。",
            ["打开压缩包，使用“全部文件”下拉框选择目录；“上一级”返回父目录。", "搜索框搜索当前目录及子目录；点击文件名、大小、修改时间表头排序。", "双击文本或 PNG/JPG/BMP 图片，在软件内预览。"],
            ["文本预览最多 2 MB，图片文件最多 20 MB、4000 万像素；程序、脚本及其他类型不会自动运行。"]),
        new HelpArticle("zip-edit", "extract", "编辑 ZIP 内的文件", "添加、删除、重命名。",
            ["打开普通 ZIP，点“编辑 ZIP”。", "可添加文件；先选中列表项目再删除，重命名时只选一个文件。", "编辑会重新制作压缩包，完成后刷新列表；可使用取消按钮中止。"],
            ["取消或失败会保留原包。分卷、文件名保护包和非 ZIP 不支持编辑。加密条目保持加密，不将密码写入磁盘。"]),
        new HelpArticle("queue-control", "extract", "暂停和调整批量队列", "暂停在两个包之间生效。",
            ["多次拖入压缩包可追加队列，每行可填写自己的输出目录。", "开始前用“上移/下移”调序；运行时点“暂停”，当前包会先完成。", "暂停生效后可调整等待项顺序，再点“继续”；也可以直接取消。"],
            ["正在处理及本批已完成项目不能调序；暂停不会中断当前包。"]),
        new HelpArticle("private-zip", "create", "保护真实文件名", "外层用 AES-256 加密，内层是普通 ZIP。",
            ["在压缩页面加入来源，点“设置密码”。", "勾选“保护文件名（需密码）”，保存为 ZIP 后开始压缩。", "用文件盒子打开时输入密码，直接看到内层文件；其他支持 AES ZIP 的工具先解开外层 contents.zip 再解开内层。"],
            ["不能与分卷或自解压混用。外层名称和总体积仍可见。临时文件中可能含明文数据，密码只在内存中暂存。"]),
        new HelpArticle("zip-recovery", "extract", "尝试恢复损坏 ZIP", "将可校验文件另存到新目录。",
            ["即使打开 ZIP 报错，仍可点“尝试恢复 ZIP”。", "选择保存结果的父目录；软件自动创建新的恢复目录。", "查看 recovery-report.json，了解保存、跳过和停止原因。"],
            ["只保留通过 CRC 或加密认证的数据，不修改原包。无法重建缺失内容；中央目录损坏的 AES 包、分卷和非 ZIP 暂不支持恢复。"]),
        new HelpArticle("archive-cli", "faq", "脚本和命令行自动化", "无窗口检查、压缩、解压、恢复。",
            ["命令：FileBox.exe --archive help。", "使用 check/create/extract/recover；--json 输出结构化结果。", "密码通过 --password-env 环境变量名传入，避免出现在命令行；自动化创建和解压不覆盖已有目标。"],
            ["请等待进程完成并检查退出码，详细示例见项目文档。"]),
        // ───────────────────────── 解压 ─────────────────────────
        new HelpArticle(
            "extract-basic",
            "extract",
            "解压一个压缩包",
            "支持 zip / rar / 7z / tar 系列（含 tar.gz、tar.bz2、tar.xz）。",
            [
                "在「解压」页点「浏览」选择压缩包，或直接把文件拖进窗口。",
                "确认「解压到」目录，默认在压缩包旁边。",
                "点「解压」开始；完成后可以点提示里的「打开文件夹」。",
            ],
            [
                "请确认目标磁盘有足够的空间，切勿运行来源不明的文件。",
                "输出目录里已有同名文件时会先询问，默认不覆盖。",
            ]),

        new HelpArticle(
            "extract-encrypted",
            "extract",
            "加密压缩包与密码",
            "含 GBK 中文密码的老包也能解开。",
            [
                "打开加密包时会弹出密码输入框，输入后回车。",
                "当前压缩包的密码只缓存在内存中。移出列表、清空选择或彻底退出可清除缓存。",
                "批量解压时，每个包会各自询问一次。",
            ],
            [
                "隐藏到托盘会保持会话。文件名保护包处理期间可能生成未加密的临时 ZIP，正常完成后会清理。",
                "文件盒子无法找回遗忘的压缩包密码。",
            ]),

        new HelpArticle(
            "extract-multi",
            "extract",
            "分卷包、固实 7z 与批量解压",
            "分卷要放在同一目录；固实 7z 只能顺序读取。",
            [
                "分卷包请确保所有分卷都在同一个文件夹里，选第一个分卷即可。",
                "批量解压时，在「浏览」窗口按住 Ctrl 或 Shift 多选压缩包，文件会进入队列逐个处理。",
                "包内搜索后可以只解压选中的条目。",
            ],
            [
                "拖入多个同组字节分卷会合并为一个任务；中间缺卷会提示缺失卷名。编号连续仍不代表数据完整。",
                "固实 7z 选中部分文件时仍可能需要读取前面的数据。",
            ]),

        new HelpArticle("archive-check", "extract", "检查压缩包是否完整", "读取全部数据，不会解压到磁盘或修改压缩包。",
            ["打开压缩包后点「检查压缩包」。", "加密 ZIP 会要求输入密码；检查期间可以取消。", "结果会说明已进行的校验与未验证的部分。"],
            ["ZIP 核对 CRC 或加密认证；其他格式只报告数据流读取结果，不保证没有损坏。", "检查不是修复，也不能找回缺失分卷。"]),

        new HelpArticle("create-sfx", "create", "制作自解压文件", "收件人需要 .NET 10 桌面运行时（x64），无需安装文件盒子。",
            ["在「压缩」页添加文件，勾选「自解压文件（EXE）」。", "需要加密时点「设置密码」，选择 EXE 保存位置，再点「开始压缩」。", "接收者双击 EXE，选择空目录，必要时输入密码，再开始解压。"],
            ["压缩结果是一个 Windows 可执行文件。", "仅支持 Windows 64 位、ZIP 数据，不支持分卷；不会自动运行包内程序。", "系统或传输工具可能提示 EXE 未签名。请确认来源，只运行自己信任的程序。", "数据校验用于检查意外损坏，不能证明文件来源可信。"]),

        // ───────────────────────── 压缩 ─────────────────────────
        new HelpArticle(
            "create-basic",
            "create",
            "压缩文件或文件夹",
            "可创建 ZIP、TAR、tar.gz、tar.bz2、gz 等，压缩选项随格式而变化。",
            [
                "切到「压缩」页，点「添加文件」或「添加文件夹」。",
                "选择输出格式、压缩级别与输出位置。",
                "点「开始」；同名目标文件会先询问。",
            ],
            [
                "目标文件已存在时默认不覆盖。",
                "密码、压缩级别与分卷选项取决于所选格式。",
            ]),

        new HelpArticle("create-encrypted", "create", "创建加密 ZIP", "使用 AES-256 设置 ZIP 密码，无需安装 7-Zip。",
            ["添加文件并选择 ZIP，点击「设置密码」。", "输入并确认密码，再开始压缩；结束后密码会清空。"],
            ["密码不保存，忘记后无法恢复。ZIP 内文件名仍可见。", "需要支持 AES 的解压工具；其他格式不支持密码。", "加密分卷会先生成临时加密包再切分，需要额外的磁盘空间。"]),
        new HelpArticle(
            "create-split",
            "create",
            "分卷压缩",
            "把一个大包切成多个固定大小的卷。",
            [
                "在压缩页设置「分卷大小」。",
                "压好后所有卷要一起保留，解压时选第一卷。",
            ],
            [
                "分卷是纯字节切分，缺少任意一卷都无法还原。",
                "分卷包不能只解压其中一个卷。",
            ]),

        // ───────────────────── 文档与图片转换 ─────────────────────
        new HelpArticle(
            "convert-document",
            "convert",
            "把 Word / Excel / PPT 转成 PDF",
            "需要本机已安装 Microsoft Office 或 LibreOffice。",
            [
                "先确认本机装了 Microsoft Office 或 LibreOffice（界面会提示）。",
                "切到「文档转换」页，添加待转换文件。",
                "选择目标格式与输出目录，点「开始转换」。",
            ],
            [
                "文档转换需要本机安装 Microsoft Office 或 LibreOffice。",
                "不同格式的排版和字体可能有差异，请检查结果。",
                "输出文件已存在时默认跳过，不覆盖。",
            ]),

        new HelpArticle(
            "convert-image",
            "convert",
            "图片格式互转与合成 PDF",
            "PNG / JPG / BMP / GIF / TIFF 等互转，多页 PDF 合成。",
            [
                "切到「图片转换」页，添加图片。",
                "选择目标格式（或选 PDF 合成），指定输出目录。",
                "点「开始转换」。动图和多页图片只导出首帧，请另存并保留原件。",
            ],
            [
                "输出文件已存在时默认跳过，不覆盖。",
                "合成 PDF 时按列表顺序排列页面，可以用上移 / 下移调整。",
            ]),

        // ───────────────────────── 文件助手 ─────────────────────────
        new HelpArticle(
            "assistant-organize",
            "assistant",
            "用文件助手整理解压结果",
            "助手完全离线，用内置规则给出分类与建议，不连接模型服务。",
            [
                "打开压缩包后，点「查看分类建议」。",
                "当文件列表没有子目录、分类明确、没有同名冲突，且目录是本次解压新建的，才可确认整理。",
                "确认后执行；执行结果会如实报告，不覆盖任何已有文件。",
            ],
            [
                "默认只预览，不会自动改动文件。",
                "绝不能覆盖输出目录里已有的文件；有同名冲突时整批停手。",
                "撤销只对本次窗口内的整理有效：关掉窗口后无法再回退。",
                "助手不联网、不上传文件名，也不需要显卡。",
            ]),

        new HelpArticle("workflow-watch", "workflow", "监控文件夹",
            "使用自动化工作流处理新到的压缩包。",
            ["选择输入与输出目录，保留解压步骤。", "检查转换和分类规则，然后启动目录监控。"],
            ["只监控可信目录。关闭应用会停止本次监控。", "文档转换需要本机安装 Office 或 LibreOffice。"]),
        new HelpArticle("workflow-queue", "workflow", "暂停与重试",
            "在任务调度中管理多个本地任务。",
            ["选择任务后暂停、继续或取消。", "检查输出目录和可用空间后再重试失败的项目。"],
            ["处理同一输出目录的任务会排队等待，避免并发写入。"]),
        new HelpArticle(
            "faq-background",
            "faq",
            "关了窗口，程序怎么还在运行？",
            "这是「保留在后台」，不是没关掉。",
            [
                "关闭主窗口时选「保留在后台」，程序会隐藏主窗口，只留托盘图标。",
                "想彻底退出：右键托盘图标选「退出」，或双击托盘图标恢复窗口后选「退出程序」。",
                "不想每次询问：在设置里把关闭行为改成「直接退出程序」。",
            ],
            [
                "托盘图标创建失败时窗口保持打开，可到设置里选择「直接退出程序」。",
            ]),

        new HelpArticle(
            "faq-garbled",
            "faq",
            "解压后中文文件名乱码",
            "编码会自动识别，但极老的包仍可能识别不出。",
            [
                "本软件会自动在 GBK 与 UTF-8 之间判断，大多数包不会乱码。",
                "仍乱码时，请保留原包，向打包者确认文件名编码。",
            ],
            [
                "压缩包本身没有记录编码时，任何工具都只能猜。",
                "本软件不会为了“猜对”去改写包内文件。",
            ]),

        new HelpArticle(
            "faq-smartscreen",
            "faq",
            "提示「Windows 已保护你的电脑」",
            "当前预览版未做代码签名。",
            [
                "先核实文件来源。遇到可疑文件或安全软件报警，请取消并核对发布信息。",
                "对照发布页的 SHA256SUMS.txt 核验下载文件的 SHA-256。",
                "可在 PowerShell 中运行 Get-FileHash，后面加上下载文件的路径。",
            ],
            [
                "这类提示与签名和信誉检查有关；文件哈希一致也不能单独证明文件安全。",
                "请从文件盒子社区版的 GitHub 发布页下载。",
            ]),
    ];

    /// <summary>分类显示名。</summary>
    public static string CategoryTitle(string categoryId)
    {
        if (string.Equals(categoryId, AllCategoryId, StringComparison.Ordinal))
        {
            return "全部";
        }

        foreach (var category in Categories)
        {
            if (string.Equals(category.Id, categoryId, StringComparison.Ordinal))
            {
                return category.Title;
            }
        }

        return categoryId;
    }

    /// <summary>
    /// 搜索 + 分类过滤（纯函数，可单测）。
    ///
    /// <paramref name="categoryId"/> 为空或 <see cref="AllCategoryId"/> 时不过滤分类；
    /// <paramref name="query"/> 为空时返回该分类全部条目（保持内容顺序）。
    /// 标题命中的排在前面，其余按内容顺序（LINQ 的排序是稳定的）。
    /// </summary>
    public static IReadOnlyList<HelpArticle> Search(string? query, string? categoryId)
    {
        var text = (query ?? string.Empty).Trim();
        var scoped = string.IsNullOrEmpty(categoryId)
                      || string.Equals(categoryId, AllCategoryId, StringComparison.Ordinal)
            ? Articles
            : Articles.Where(article => string.Equals(article.CategoryId, categoryId, StringComparison.Ordinal)).ToList();

        if (text.Length == 0)
        {
            return scoped;
        }

        return scoped
            .Where(article => Matches(article, text))
            .OrderByDescending(article => Contains(article.Title, text))
            .ToList();
    }

    private static bool Matches(HelpArticle article, string query)
    {
        if (Contains(article.Title, query) || Contains(article.Summary, query))
        {
            return true;
        }

        foreach (var step in article.Steps)
        {
            if (Contains(step, query))
            {
                return true;
            }
        }

        foreach (var limitation in article.Limitations)
        {
            if (Contains(limitation, query))
            {
                return true;
            }
        }

        return false;
    }

    private static bool Contains(string? value, string query)
        => value is not null && (value.Contains(query, StringComparison.OrdinalIgnoreCase)
            || Localization.Get(value).Contains(query, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// 帮助条目的界面视图：把步骤编号、局限前缀与本地化一次性算好，
/// 让 XAML 只负责排版（DataTemplate 里不做逻辑）。
/// </summary>
internal sealed class HelpArticleView
{
    /// <summary>包装一篇条目。</summary>
    public HelpArticleView(HelpArticle article)
    {
        ArgumentNullException.ThrowIfNull(article);

        Title = Localization.Get(article.Title);
        CategoryTitle = Localization.Get(HelpCatalog.CategoryTitle(article.CategoryId));
        Summary = Localization.Get(article.Summary);

        var steps = new List<string>(article.Steps.Count);

        for (var i = 0; i < article.Steps.Count; i++)
        {
            steps.Add($"{i + 1}. {Localization.Get(article.Steps[i])}");
        }

        StepLines = steps;

        var limits = new List<string>(article.Limitations.Count);

        foreach (var limitation in article.Limitations)
        {
            limits.Add(Localization.Get(limitation));
        }

        LimitationLines = limits;
    }

    /// <summary>条目标题。</summary>
    public string Title { get; }

    /// <summary>所属分类显示名。</summary>
    public string CategoryTitle { get; }

    /// <summary>一句话说明。</summary>
    public string Summary { get; }

    /// <summary>带编号的操作步骤。</summary>
    public IReadOnlyList<string> StepLines { get; }

    /// <summary>局限 / 注意。</summary>
    public IReadOnlyList<string> LimitationLines { get; }

    /// <summary>是否有需要提醒的局限。</summary>
    public bool HasLimitations => LimitationLines.Count > 0;
}

using System.IO;

namespace UnZipTool.Core.Organizing;

/// <summary>一条分类判断的结果。</summary>
/// <param name="Category">判断出的分类。</param>
/// <param name="Basis">依据的是哪一类信息。</param>
/// <param name="Detail">
/// 依据的具体内容（如扩展名 <c>.jpg</c>、命中的关键词、用到的路径片段）。
/// 只放**名词性片段**，不放整句 —— 界面文案由 App 层用字典拼，Core 不产出句子。
/// </param>
public sealed record CategoryGuess(OrganizeCategory Category, OrganizeBasis Basis, string Detail)
{
    /// <summary>是否为"无法判断"。</summary>
    public bool IsUncertain => Category == OrganizeCategory.Other || Basis == OrganizeBasis.Unknown;
}

/// <summary>
/// 内置分类规则：**先用原路径，再用文件名关键词，最后用扩展名**。
///
/// ## 为什么是这个优先级
///
/// 1. **原路径**最能说明用户自己的意图 —— 包里的 <c>发票/2024-01.pdf</c> 已经
///    被原作者分好类了，跟着它走比按扩展名重新猜更符合预期；
/// 2. **文件名关键词**次之：<c>简历-张三.docx</c> 的关键信息在名字里，
///    扩展名只说得出"这是一份文档"；
/// 3. **扩展名**是兜底：它一定能给出一个答案（或明确给出"不知道"）。
///
/// ## 为什么规则必须完全确定
///
/// 这套规则是"规则来源"这个标签的事实依据：同样的输入必须得到同样的输出，
/// 才能让用户在预览里核对。任何随机、时间相关或依赖外部服务的判断
/// 都不参与分类。
/// </summary>
public static class EntryCategoryRules
{
    /// <summary>文件名关键词 → 分类。命中即返回，按数组顺序优先。</summary>
    private static readonly (string Keyword, OrganizeCategory Category)[] FileNameKeywords =
    [
        // 票据 / 合同 / 证件类：中文文件名里最常见的"需要分开放"的东西
        ("发票", OrganizeCategory.Documents),
        ("invoice", OrganizeCategory.Documents),
        ("receipt", OrganizeCategory.Documents),
        ("合同", OrganizeCategory.Documents),
        ("contract", OrganizeCategory.Documents),
        ("简历", OrganizeCategory.Documents),
        ("resume", OrganizeCategory.Documents),
        ("cv", OrganizeCategory.Documents),
        ("报告", OrganizeCategory.Documents),
        ("report", OrganizeCategory.Documents),
        ("说明书", OrganizeCategory.Documents),
        ("使用说明", OrganizeCategory.Documents),
        ("readme", OrganizeCategory.Documents),
        ("license", OrganizeCategory.Documents),
        ("教程", OrganizeCategory.Documents),
        ("笔记", OrganizeCategory.Documents),
        ("note", OrganizeCategory.Documents),

        // 图片：截图/壁纸这类名字里带不出扩展名的常见情况
        ("截图", OrganizeCategory.Images),
        ("screenshot", OrganizeCategory.Images),
        ("壁纸", OrganizeCategory.Images),
        ("wallpaper", OrganizeCategory.Images),
        ("照片", OrganizeCategory.Images),
        ("photo", OrganizeCategory.Images),
        ("头像", OrganizeCategory.Images),
        ("avatar", OrganizeCategory.Images),

        // 安装包 / 便携程序
        ("setup", OrganizeCategory.Programs),
        ("installer", OrganizeCategory.Programs),
        ("安装", OrganizeCategory.Programs),
        ("便携", OrganizeCategory.Programs),
        ("portable", OrganizeCategory.Programs),
        ("绿色版", OrganizeCategory.Programs),
        ("patch", OrganizeCategory.Programs),
        ("crack", OrganizeCategory.Programs),

        // 备份包
        ("备份", OrganizeCategory.Archives),
        ("backup", OrganizeCategory.Archives),
    ];

    /// <summary>原路径片段 → 分类。只用于路径里的目录名，不用于文件名。</summary>
    private static readonly (string Segment, OrganizeCategory Category)[] PathKeywords =
    [
        ("文档", OrganizeCategory.Documents),
        ("documents", OrganizeCategory.Documents),
        ("docs", OrganizeCategory.Documents),
        ("报告", OrganizeCategory.Documents),
        ("图片", OrganizeCategory.Images),
        ("照片", OrganizeCategory.Images),
        ("images", OrganizeCategory.Images),
        ("photos", OrganizeCategory.Images),
        ("pictures", OrganizeCategory.Images),
        ("音频", OrganizeCategory.Audio),
        ("音乐", OrganizeCategory.Audio),
        ("audio", OrganizeCategory.Audio),
        ("music", OrganizeCategory.Audio),
        ("视频", OrganizeCategory.Video),
        ("video", OrganizeCategory.Video),
        ("movies", OrganizeCategory.Video),
        ("代码", OrganizeCategory.Code),
        ("源码", OrganizeCategory.Code),
        ("src", OrganizeCategory.Code),
        ("source", OrganizeCategory.Code),
        ("字体", OrganizeCategory.Fonts),
        ("fonts", OrganizeCategory.Fonts),
        ("安装包", OrganizeCategory.Programs),
        ("installer", OrganizeCategory.Programs),
    ];

    /// <summary>扩展名（小写，不含点）→ 分类。</summary>
    private static readonly Dictionary<string, OrganizeCategory> ExtensionCategories = BuildExtensionMap();

    /// <summary>
    /// 判断一个压缩包条目属于哪个分类。
    /// </summary>
    /// <param name="entryName">条目在压缩包内的相对路径（可含 <c>/</c> 或 <c>\</c>）。</param>
    public static CategoryGuess Guess(string entryName)
    {
        if (string.IsNullOrWhiteSpace(entryName))
        {
            return new CategoryGuess(OrganizeCategory.Other, OrganizeBasis.Unknown, string.Empty);
        }

        var normalized = entryName.Replace('\\', '/');
        var fileName = Path.GetFileName(normalized);

        // ① 原路径：取路径里的目录段（不含文件名本身）
        var lastSlash = normalized.LastIndexOf('/');
        if (lastSlash > 0)
        {
            var directory = normalized[..lastSlash];

            foreach (var segment in directory.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                var trimmed = segment.Trim();

                foreach (var (keyword, category) in PathKeywords)
                {
                    if (trimmed.Contains(keyword, StringComparison.OrdinalIgnoreCase))
                    {
                        return new CategoryGuess(category, OrganizeBasis.OriginalPath, trimmed);
                    }
                }
            }
        }

        // ② 文件名关键词
        foreach (var (keyword, category) in FileNameKeywords)
        {
            if (fileName.Contains(keyword, StringComparison.OrdinalIgnoreCase))
            {
                return new CategoryGuess(category, OrganizeBasis.FileName, keyword);
            }
        }

        // ③ 扩展名
        var extension = GetExtension(fileName);
        if (extension.Length > 0 && ExtensionCategories.TryGetValue(extension, out var byExtension))
        {
            return new CategoryGuess(byExtension, OrganizeBasis.Extension, "." + extension);
        }

        // ④ 不知道就是不知道：不猜、不塞进"其他"以外的任何分类
        return new CategoryGuess(
            OrganizeCategory.Other,
            OrganizeBasis.Unknown,
            extension.Length > 0 ? "." + extension : fileName);
    }

    /// <summary>
    /// 取小写扩展名（不含点）；没有扩展名时返回空串。
    ///
    /// 只取**最后一个点之后**的部分，且要求长度 1–10：
    /// <c>.tar.gz</c> 算 <c>gz</c>（压缩包），<c>3.5.1</c> 这种"点很多的版本号"
    /// 不会被误当成扩展名。
    /// </summary>
    private static string GetExtension(string fileName)
    {
        var dot = fileName.LastIndexOf('.');
        if (dot < 0 || dot == fileName.Length - 1)
        {
            return string.Empty;
        }

        var extension = fileName[(dot + 1)..].Trim().ToLowerInvariant();
        return extension.Length is > 0 and <= 10 ? extension : string.Empty;
    }

    private static Dictionary<string, OrganizeCategory> BuildExtensionMap()
    {
        var map = new Dictionary<string, OrganizeCategory>(StringComparer.OrdinalIgnoreCase);

        void Add(OrganizeCategory category, params string[] extensions)
        {
            foreach (var extension in extensions)
            {
                map[extension] = category;
            }
        }

        Add(OrganizeCategory.Documents,
            "pdf", "doc", "docx", "xls", "xlsx", "xlsm", "ppt", "pptx", "pps", "ppsx",
            "odt", "ods", "odp", "rtf", "txt", "md", "csv", "tsv", "epub", "mobi", "azw3",
            "wps", "et", "dps", "pages", "numbers", "key", "one", "log", "srt", "vtt");

        Add(OrganizeCategory.Images,
            "jpg", "jpeg", "png", "gif", "bmp", "webp", "tif", "tiff", "svg", "ico",
            "heic", "heif", "avif", "raw", "cr2", "nef", "arw", "dng", "psd", "ai", "eps", "jfif");

        Add(OrganizeCategory.Audio,
            "mp3", "wav", "flac", "aac", "m4a", "ogg", "oga", "wma", "ape", "opus", "mid", "midi", "aiff");

        Add(OrganizeCategory.Video,
            "mp4", "mkv", "avi", "mov", "wmv", "flv", "webm", "m4v", "mpg", "mpeg", "ts",
            "rmvb", "rm", "3gp", "vob");

        Add(OrganizeCategory.Archives,
            "zip", "rar", "7z", "tar", "gz", "tgz", "bz2", "tbz", "tbz2", "xz", "txz",
            "zst", "lz", "lzma", "cab", "iso", "img", "apk", "jar", "war", "whl", "nupkg", "crx");

        Add(OrganizeCategory.Programs,
            "exe", "msi", "msix", "appx", "appxbundle", "msixbundle", "dmg", "pkg", "deb", "rpm",
            "appimage", "bat", "cmd", "com", "dll", "sys", "ocx", "scr", "lnk",
            "so", "dylib", "bin", "dat", "reg", "cer", "pfx");

        Add(OrganizeCategory.Code,
            "cs", "js", "mjs", "cjs", "ts", "tsx", "jsx", "py", "java", "c", "cc", "cpp", "cxx",
            "h", "hpp", "go", "rs", "rb", "php", "swift", "kt", "kts", "scala", "lua", "pl", "r",
            "html", "htm", "css", "scss", "less", "vue", "svelte",
            "json", "xml", "yml", "yaml", "toml", "ini", "cfg", "conf", "properties",
            "sql", "sh", "bash", "zsh", "ps1", "psm1", "patch", "diff", "sln", "csproj",
            "vcxproj", "gradle");

        Add(OrganizeCategory.Fonts,
            "ttf", "otf", "ttc", "woff", "woff2", "eot", "fon", "fnt");

        return map;
    }
}

using System.IO;
using UnZipTool.Core.Models;

namespace UnZipTool.Core.Organizing;

/// <summary>
/// 把"压缩包条目列表"变成"一份可核对的整理计划"。
///
/// ## 三条硬规矩
///
/// 1. **默认只预览**：<see cref="SmartOrganizePlan.IsMovable"/> 只有在
///    "扁平列表 + 每条都能确定分类 + 没有同名冲突"时才为 true；
/// 2. **不猜**：判断不出来就落到 <see cref="OrganizeCategory.Other"/>，
///    而只要出现 Other，整份计划就退化为只预览 —— 宁可不动，不要动错；
/// 3. 每条建议提供分类依据，便于预览时核对。
///
/// ## 为什么"有子目录"就一律不移动
///
/// 包内目录结构是**原作者给出的信息**：<c>项目/src/…</c>、<c>照片/2024/…</c>
/// 这类结构被压平重排，几乎一定是破坏而不是整理。更关键的是：
/// 一旦允许带目录移动，就必须处理"目标分类目录与包内目录同名"
/// （<c>图片/图片/a.jpg</c>）、部分目录被移走导致的空目录等一连串情况，
/// 风险与收益完全不成比例。所以这一类只预览。
/// </summary>
public sealed class SmartOrganizePlanner
{
    /// <summary>最多展示几条"原因举例"，避免弹窗里堆一大段。</summary>
    private const int MaxDetails = 8;

    /// <summary>项目标志文件（按文件名精确匹配，忽略大小写）。</summary>
    private static readonly HashSet<string> ProjectMarkerFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "package.json", "package-lock.json", "pnpm-lock.yaml", "yarn.lock", "tsconfig.json",
        ".gitignore", ".gitattributes", ".gitmodules", ".editorconfig", ".npmrc", ".env",
        "dockerfile", "docker-compose.yml", "docker-compose.yaml", "makefile", "cmakelists.txt",
        "go.mod", "go.sum", "cargo.toml", "cargo.lock", "pyproject.toml", "requirements.txt",
        "setup.py", "setup.cfg", "pipfile", "poetry.lock", "gemfile", "gemfile.lock",
        "composer.json", "pom.xml", "build.gradle", "build.gradle.kts", "settings.gradle",
        "settings.gradle.kts", "gradlew", "build.xml", "meson.build", "configure.ac",
        "platformio.ini", "west.yml", "directory.build.props", "directory.build.targets",
    };

    /// <summary>项目标志文件的扩展名（小写，不含点）。</summary>
    private static readonly HashSet<string> ProjectMarkerExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "sln", "csproj", "vbproj", "fsproj", "vcxproj", "vcproj", "xcodeproj", "pbxproj",
        "pro", "dsp", "iml", "ipr", "podspec", "nuspec", "cabal", "rockspec",
    };

    private readonly Func<OrganizeCategory, string> _folderName;

    /// <summary>构造函数。</summary>
    /// <param name="folderName">
    /// 分类 → 目标文件夹名。默认用 Core 内置的中文名（同时是界面字典键），
    /// App 层传入 <c>Localization.Get</c> 包装以跟随界面语言。
    /// </param>
    public SmartOrganizePlanner(Func<OrganizeCategory, string>? folderName = null)
        => _folderName = folderName ?? OrganizeCategories.DefaultFolderName;

    /// <summary>只用内置规则生成计划（不联网、不调用任何模型）。</summary>
    /// <param name="entries">压缩包条目。</param>
    /// <param name="rootIsFresh">
    /// 解压目录是否为**本次刚新建**的。<see langword="false"/> 时计划一律不可移动：
    /// 复用一个旧目录意味着里面可能还有上次的文件，无法保证"只动本次解出来的东西"。
    /// </param>
    /// <param name="rootDirectory">用于绑定预览与执行的解压目录。</param>
    public SmartOrganizePlan Plan(
        IReadOnlyList<ArchiveEntryInfo> entries, bool rootIsFresh = true, string? rootDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(entries);

        var suggestions = new List<SmartOrganizeSuggestion>(entries.Count);

        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            var guess = EntryCategoryRules.Guess(entry.FileName);
            var fileName = Path.GetFileName(entry.FileName.Replace('\\', '/'));

            // 不确定的条目不给"建议位置"：给了就等于在暗示它会被移动
            var target = guess.Category == OrganizeCategory.Other
                ? string.Empty
                : _folderName(guess.Category) + "/" + fileName;

            suggestions.Add(new SmartOrganizeSuggestion(
                entry.FileName,
                entry.Size,
                guess.Category,
                guess.Basis,
                guess.Detail,
                target));
        }

        var (movable, reason, details) = EvaluateSafety(entries, suggestions);

        // 解压目录不是本次新建的 → 无论分类多确定都不移动（见 OrganizeSafetyReason.RootNotReady）
        if (movable && !rootIsFresh)
        {
            movable = false;
            reason = OrganizeSafetyReason.RootNotReady;
            details = [];
        }

        return new SmartOrganizePlan(rootDirectory, suggestions, movable, reason, details);
    }

    /// <summary>
    /// 安全判定。**顺序即优先级**：目录结构 &gt; 项目 &gt; 不确定 &gt; 同名冲突。
    /// </summary>
    internal static (bool IsMovable, OrganizeSafetyReason Reason, IReadOnlyList<string> Details) EvaluateSafety(
        IReadOnlyList<ArchiveEntryInfo> entries,
        IReadOnlyList<SmartOrganizeSuggestion> suggestions)
    {
        if (entries.Count == 0)
        {
            return (false, OrganizeSafetyReason.NothingToOrganize, []);
        }

        // ① 含子目录 → 只预览
        var nested = entries
            .Select(static e => e.FileName.Replace('\\', '/'))
            .Where(static name => name.Contains('/'))
            .Take(MaxDetails)
            .ToArray();

        if (nested.Length > 0)
        {
            return (false, OrganizeSafetyReason.HasSubdirectories, nested);
        }

        // ② 项目结构 → 只预览
        var markers = entries
            .Select(static e => Path.GetFileName(e.FileName.Replace('\\', '/')))
            .Where(IsProjectMarker)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(MaxDetails)
            .ToArray();

        if (markers.Length > 0)
        {
            return (false, OrganizeSafetyReason.LooksLikeProject, markers);
        }

        // ③ 有判断不出来的条目 → 只预览
        var uncertain = suggestions
            .Where(static s => s.Category == OrganizeCategory.Other)
            .Select(static s => s.EntryName)
            .Take(MaxDetails)
            .ToArray();

        if (uncertain.Length > 0)
        {
            return (false, OrganizeSafetyReason.UncertainEntries, uncertain);
        }

        // ④ 整理后会撞名 → 只预览（绝不靠覆盖来"解决"）
        var collisions = suggestions
            .Where(static s => s.TargetRelativePath.Length > 0)
            .GroupBy(static s => s.TargetRelativePath, StringComparer.OrdinalIgnoreCase)
            .Where(static g => g.Count() > 1)
            .Select(static g => g.Key)
            .Take(MaxDetails)
            .ToArray();

        if (collisions.Length > 0)
        {
            return (false, OrganizeSafetyReason.NameCollision, collisions);
        }

        return (true, OrganizeSafetyReason.None, []);
    }

    /// <summary>是否为项目标志文件。</summary>
    internal static bool IsProjectMarker(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return false;
        }

        if (ProjectMarkerFiles.Contains(fileName))
        {
            return true;
        }

        var dot = fileName.LastIndexOf('.');
        return dot >= 0
               && dot < fileName.Length - 1
               && ProjectMarkerExtensions.Contains(fileName[(dot + 1)..]);
    }
}

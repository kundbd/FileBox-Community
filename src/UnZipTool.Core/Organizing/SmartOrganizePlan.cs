using UnZipTool.Core.Models;

namespace UnZipTool.Core.Organizing;

/// <summary>计划为什么不能移动文件；<see cref="None"/> 表示可以移动。</summary>
public enum OrganizeSafetyReason
{
    /// <summary>扁平列表、分类确定、无冲突 —— 用户确认后可以整理。</summary>
    None,

    /// <summary>包里还有别的目录：原目录结构本身可能就是用户要的，只预览。</summary>
    HasSubdirectories,

    /// <summary>看起来是一个项目（含 sln / package.json / go.mod 等标志文件），只预览。</summary>
    LooksLikeProject,

    /// <summary>存在无法判断类型的条目，只预览。</summary>
    UncertainEntries,

    /// <summary>整理后会出现同名文件，只预览（绝不用覆盖来"解决"冲突）。</summary>
    NameCollision,

    /// <summary>
    /// 还没有"本次解压新建出来的目录"可用（尚未解压，或目标目录本来就有东西），只预览。
    ///
    /// 这条与本程序的安全模型配套：只有解压目录**是本次刚建出来的**，
    /// 才能确定里面的文件都是这次解出来的。用户复用一个旧目录时，
    /// 里面可能还躺着上次的文件 —— 那就不该由我们替他重排。
    /// </summary>
    RootNotReady,

    /// <summary>没有任何条目，没什么可整理的。</summary>
    NothingToOrganize,
}

/// <summary>一条整理建议（一个压缩包条目）。</summary>
/// <param name="EntryName">条目在压缩包内的相对路径（与 <see cref="ArchiveEntryInfo.FileName"/> 一致）。</param>
/// <param name="Size">解压后大小（字节）。</param>
/// <param name="Category">分类。</param>
/// <param name="Basis">判断依据。</param>
/// <param name="BasisDetail">依据的具体片段（扩展名 / 关键词 / 路径段）。</param>
/// <param name="TargetRelativePath">
/// 相对于解压目录的建议位置（如 <c>图片/a.jpg</c>）。
/// 只预览时它仍然会被算出来并显示 —— 用户需要看到"如果整理会变成什么样"，
/// 但**不会**被用于任何文件操作。
/// </param>
public sealed record SmartOrganizeSuggestion(
    string EntryName,
    long Size,
    OrganizeCategory Category,
    OrganizeBasis Basis,
    string BasisDetail,
    string TargetRelativePath);

/// <summary>
/// 一次智能整理的完整计划（纯数据，可单元测试）。
/// </summary>
/// <param name="RootDirectory">被整理的解压目录；未指定时为 <see langword="null"/>。</param>
/// <param name="Suggestions">逐条建议。</param>
/// <param name="IsMovable">
/// 是否允许执行移动。**只有扁平列表且全部条目分类确定、无同名冲突时才为 true。**
/// </param>
/// <param name="Reason">不能移动的原因。</param>
/// <param name="Details">原因的具体例子（条目名 / 标志文件 / 冲突名），最多 8 条。</param>
public sealed record SmartOrganizePlan(
    string? RootDirectory,
    IReadOnlyList<SmartOrganizeSuggestion> Suggestions,
    bool IsMovable,
    OrganizeSafetyReason Reason,
    IReadOnlyList<string> Details)
{
    /// <summary>无法判断类型的条数。</summary>
    public int UncertainCount => Suggestions.Count(static s => s.Category == OrganizeCategory.Other);

    /// <summary>按分类统计条数（只含出现过的分类，顺序固定）。</summary>
    public IReadOnlyList<(OrganizeCategory Category, int Count)> CategoryCounts =>
        OrganizeCategories.All
            .Select(category => (Category: category, Count: Suggestions.Count(s => s.Category == category)))
            .Where(static pair => pair.Count > 0)
            .ToArray();
}

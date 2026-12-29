namespace UnZipTool.Core.Organizing;

/// <summary>
/// 智能整理的分类。
///
/// 分类集合**刻意保持很小**：整理的目标是"把下载目录里的东西分开放"，
/// 分得太细反而要用户去猜某个文件为什么进了 12 个文件夹中的一个。
/// </summary>
public enum OrganizeCategory
{
    /// <summary>文档（pdf / Office / 文本 / 电子书）。</summary>
    Documents,

    /// <summary>图片。</summary>
    Images,

    /// <summary>音频。</summary>
    Audio,

    /// <summary>视频。</summary>
    Video,

    /// <summary>压缩包（含镜像）。</summary>
    Archives,

    /// <summary>程序与安装包。</summary>
    Programs,

    /// <summary>代码与脚本。</summary>
    Code,

    /// <summary>字体。</summary>
    Fonts,

    /// <summary>
    /// 无法判断类型。
    ///
    /// 这个分类**永远不会真的用于移动文件**：只要计划里出现 Other，
    /// 整个计划就退化为"只预览"（见 <see cref="SmartOrganizePlanner"/>）。
    /// 把它做成一个正式枚举值而不是 <c>null</c>，是为了让"不确定"这件事
    /// 在预览表里看得见，而不是悄悄消失。
    /// </summary>
    Other,
}

/// <summary>
/// 按固定顺序显示分类，提供默认文件夹名称。
///
/// ## 为什么文件夹名放在 Core
///
/// 文件夹名同时也是界面文案的**字典键**（本项目的键就是中文原文）。
/// App 层用 <c>Localization.Get(默认文件夹名)</c> 就能拿到当前语言的文件夹名，
/// Core 不需要依赖任何界面资源；单元测试也能直接断言默认名字。
/// </summary>
public static class OrganizeCategories
{
    /// <summary>全部分类（固定顺序，界面上按这个顺序分组展示）。</summary>
    public static IReadOnlyList<OrganizeCategory> All { get; } =
    [
        OrganizeCategory.Documents,
        OrganizeCategory.Images,
        OrganizeCategory.Audio,
        OrganizeCategory.Video,
        OrganizeCategory.Archives,
        OrganizeCategory.Programs,
        OrganizeCategory.Code,
        OrganizeCategory.Fonts,
        OrganizeCategory.Other,
    ];

    /// <summary>默认文件夹名（简体中文，同时是界面文案的字典键）。</summary>
    public static string DefaultFolderName(OrganizeCategory category) => category switch
    {
        OrganizeCategory.Documents => "文档",
        OrganizeCategory.Images => "图片",
        OrganizeCategory.Audio => "音频",
        OrganizeCategory.Video => "视频",
        OrganizeCategory.Archives => "压缩包",
        OrganizeCategory.Programs => "程序",
        OrganizeCategory.Code => "代码",
        OrganizeCategory.Fonts => "字体",
        _ => "其他",
    };
}

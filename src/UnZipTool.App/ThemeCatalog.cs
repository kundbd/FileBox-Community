namespace UnZipTool.App;

internal sealed record ThemeEntry(
    AppVisualTheme Theme, string Name, string Traditional, string English,
    ThemeLayoutKind LayoutKind = ThemeLayoutKind.Classic,
    ThemeMaterialKind MaterialKind = ThemeMaterialKind.Classic)
{
    public string DisplayName => Localization.Current.Name switch
    {
        "en-US" => English,
        "zh-TW" => Traditional,
        _ => Name
    };
    internal bool PreviewIsDark => Theme is AppVisualTheme.Purple or AppVisualTheme.Star or AppVisualTheme.Galaxy;
    internal AppAccent DefaultAccent => Theme switch
    {
        AppVisualTheme.Screen or AppVisualTheme.Planet or AppVisualTheme.Desk => AppAccent.Mint,
        AppVisualTheme.Purple or AppVisualTheme.Galaxy => AppAccent.Purple,
        AppVisualTheme.Space or AppVisualTheme.Satellite => AppAccent.Blue,
        AppVisualTheme.Star => AppAccent.Yellow,
        AppVisualTheme.Paper => AppAccent.Brick,
        _ => AppAccent.Coral
    };
}

internal enum ThemeLayoutKind
{
    /// <summary>旧主题：沿用 3.6 的既有布局（不重挂画布）。</summary>
    Classic,

    /// <summary>左上圆形投放环、右上两张横卡、下方宽表和底部导航。</summary>
    OrbitDock,

    /// <summary>左上倾斜投放 + 中下表 + 右侧两卡与输出 + 底部液态玻璃导航。</summary>
    BottomGlassDock,

    /// <summary>顶部横导航 + 上部横投放 + 左下两卡 + 下中表 + 右输出。</summary>
    TopBarForge,

    /// <summary>浮动底部导航：左上倾斜投放 + 右上两卡 + 居中宽表 + 右下输出 + 底部浮动导航。</summary>
    FloatingDockNebula,

    /// <summary>清简：紧凑左竖导航、短投放条、主文件列表和底部输出栏。</summary>
    CompactSidebar,

    /// <summary>纸张工作室：顶部横导航 + 左侧窄栏红色导入 + 中央大标题与大文件列表 + 右侧输出解压（杂志排版）。</summary>
    PaperStudio,

    /// <summary>桌面文件场景：顶部窄木托盘导入 + 左侧彩色文件夹标签导航 + 奶油纸张文件夹面板内的大文件列表 + 右侧便签输出。</summary>
    DeskScene,

    /// <summary>邮局柜台：顶部信格导航、盖章标题、三张操作卡和下方文件清单。</summary>
    PostOfficeCounter,
}

/// <summary>材质族：决定玻璃 / 金属 / 描边 / 圆角的处理强度。</summary>
internal enum ThemeMaterialKind
{
    /// <summary>旧主题材质（沿用 <see cref="AppVisualThemePalette"/> 与既有装饰）。</summary>
    Classic,

    /// <summary>冷银蓝磨砂金属：细描边 + 冷光晕 + 小圆角。</summary>
    BrushedSilver,

    /// <summary>蓝海玻璃：高透面板 + 柔和内高光 + 大圆角。</summary>
    OceanGlass,

    /// <summary>黑金工坊：暖黑底 + 香槟铜双描边 + 最小圆角。</summary>
    BrassForge,

    /// <summary>深紫玻璃：靛紫半透 + 星光点缀 + 最大圆角。</summary>
    NebulaGlass,

    /// <summary>清简平面：纯色白 / 灰 / 蓝，无玻璃、无渐变、无阴影，小圆角 + 1px 中性描边。</summary>
    FlatPaper,

    /// <summary>纸张工作室：米白纸纹 + 墨黑细线 + 朱砂红，矩形按钮与极小圆角，无玻璃、无霓虹。</summary>
    PaperInk,

    /// <summary>桌面文件场景：浅灰绿桌面 + 奶油纸张 + 木托盘 + 彩色文件夹标签，极浅自然阴影与轻纸纤维。</summary>
    DeskCraft,

    /// <summary>邮局柜台：奶白柜台纸 + 胡桃木信格木框 + 墨绿铭牌 + 朱砂邮戳，全直角纸标签与极小圆角。</summary>
    PostOfficeCraft,
}

internal static class ThemeCatalog
{
    internal static IReadOnlyList<ThemeEntry> All { get; } =
    [
        new(AppVisualTheme.Minimal, "清简", "清簡", "Minimal", ThemeLayoutKind.CompactSidebar, ThemeMaterialKind.FlatPaper),
        new(AppVisualTheme.Screen, "银幕视窗", "銀幕視窗", "Screen"),
        new(AppVisualTheme.Editorial, "构成", "構成", "Composition"),
        new(AppVisualTheme.Purple, "紫电信号", "紫電訊號", "Purple Signal"),
        new(AppVisualTheme.Space, "空间工作台", "空間工作臺", "Spatial Workspace"),
        new(AppVisualTheme.Satellite, "星轨对接", "星軌對接", "Orbit Dock", ThemeLayoutKind.OrbitDock, ThemeMaterialKind.BrushedSilver),
        new(AppVisualTheme.Planet, "窗边潮汐", "窗邊潮汐", "Window Tide", ThemeLayoutKind.BottomGlassDock, ThemeMaterialKind.OceanGlass),
        new(AppVisualTheme.Star, "日冕工坊", "日冕工坊", "Solar Workshop", ThemeLayoutKind.TopBarForge, ThemeMaterialKind.BrassForge),
        new(AppVisualTheme.Galaxy, "星河秘境", "星河秘境", "Galaxy", ThemeLayoutKind.FloatingDockNebula, ThemeMaterialKind.NebulaGlass),
        new(AppVisualTheme.Paper, "纸张工作室", "紙張工作室", "Paper Studio", ThemeLayoutKind.PaperStudio, ThemeMaterialKind.PaperInk),
        new(AppVisualTheme.Desk, "桌面文件场景", "桌面檔案場景", "Desk", ThemeLayoutKind.DeskScene, ThemeMaterialKind.DeskCraft),
        new(AppVisualTheme.PostOffice, "邮局柜台", "郵局櫃檯", "Post Office", ThemeLayoutKind.PostOfficeCounter, ThemeMaterialKind.PostOfficeCraft)
    ];

    internal static ThemeEntry For(AppVisualTheme theme)
        => All.FirstOrDefault(e => e.Theme == theme) ?? All[0];

    internal static ThemeLayoutKind LayoutOf(AppVisualTheme theme) => For(theme).LayoutKind;
    internal static ThemeMaterialKind MaterialOf(AppVisualTheme theme) => For(theme).MaterialKind;

    internal static bool IsOrbitalSceneTheme(AppVisualTheme theme)
        => theme is AppVisualTheme.Satellite or AppVisualTheme.Planet or AppVisualTheme.Star or AppVisualTheme.Galaxy;
}

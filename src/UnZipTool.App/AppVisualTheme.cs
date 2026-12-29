using System.Windows;
using System.Windows.Media;

namespace UnZipTool.App;

public enum AppVisualTheme
{
    /// <summary>构成：珊瑚画布、几何文件和粗黑框；保留旧珊瑚主题配置值 0。</summary>
    Editorial,

    /// <summary>银幕视窗：灰白页面 + 深色标题 + 浅灰侧栏。</summary>
    Screen,

    /// <summary>紫电信号：深靛页面 + 深紫侧栏（默认深色）。</summary>
    Purple,

    /// <summary>
    /// 空间工作台：冰蓝 / 淡紫渐变底 + 白色半透明圆角卡片 + 底部悬浮导航
    /// （默认浅色 + 晴空蓝强调色；原枚举值不变，本值固定为 3）。
    /// </summary>
    Space = 3,

    Satellite = 4,

    Planet = 5,

    Star = 6,

    Galaxy = 7,

    Minimal = 8,

    Paper = 9,

    Desk = 10,

    PostOffice = 11,
}

/// <summary>
/// <see cref="AppVisualTheme"/> 的工作区配色模块。
///
/// 只负责「页面 / 侧栏 / 标题条 / 三张工作卡片 / 卡片圆角」以及与之配套的全局语义令牌；
/// 强调色（AccentSolidBrush、AccentTintBrush、AccentTextBrush、FocusRingBrush……）
/// 一律不动，保留用户在 <see cref="AppAccentTheme"/> 里的五色选择。
///
/// 注入方式与 <see cref="AppTheme"/> / <see cref="AppAccentTheme"/> 一致：同一批冻结画刷
/// 写进 tokens（供 StaticResource 参照）与 resources（顶层注入，压过 ModernWpf 主题字典）。
/// 每个主题、每种明暗都写出同一组键，来回切换不会残留上一个主题的资源。
///
/// 表面对比度按 WCAG AA（≥ 4.5:1）取值：深色表面用暖白文字，浅色表面用深墨文字，
/// 卡片文字不依赖强调色亮度，用户换成黄色或珊瑚强调色时照样读得清。
/// </summary>
internal static class AppVisualThemePalette
{
    // ── 工作区资源键 ──
    private const string ArchiveKey = "WorkspaceArchiveBrush";
    private const string ArchiveInkKey = "WorkspaceArchiveInkBrush";
    private const string CheckKey = "WorkspaceCheckBrush";
    private const string CheckInkKey = "WorkspaceCheckInkBrush";
    private const string AssistantKey = "WorkspaceAssistantBrush";
    private const string AssistantInkKey = "WorkspaceAssistantInkBrush";
    private const string RailKey = "WorkspaceRailBrush";
    private const string RailInkKey = "WorkspaceRailInkBrush";
    private const string CaptionKey = "WorkspaceCaptionBrush";
    private const string CaptionInkKey = "WorkspaceCaptionInkBrush";
    private const string NavSelectedKey = "WorkspaceNavSelectedBrush";
    private const string NavSelectedInkKey = "WorkspaceNavSelectedInkBrush";
    private const string CardRadiusKey = "WorkspaceCardRadius";

    // ── 3.7.4 霓虹液态玻璃材质令牌：9 主题 × 明暗全部由 GlassPalette() 从既有配色推算后写入 ──

    /// <summary>浅色表面上的深墨前景。</summary>
    private static readonly Color DarkInk = Color.FromRgb(0x15, 0x15, 0x15);

    /// <summary>深色表面上的白前景。</summary>
    private static readonly Color LightInk = Color.FromRgb(0xFF, 0xFF, 0xFF);

    /// <summary>强调色读取失败时的回退（AppAccentTheme 的珊瑚）。</summary>
    private static readonly Color CoralFallback = Color.FromRgb(0xFF, 0x64, 0x54);

    /// <summary>
    /// 应用主题：注入全部 Workspace 键与配套的全局令牌。
    /// </summary>
    /// <param name="theme">主题；非法枚举值回退 <see cref="AppVisualTheme.Editorial"/>。</param>
    /// <param name="isDark">当前是否深色。</param>
    /// <param name="tokens">DesignTokens 字典（同步写入，供 StaticResource 参照）。</param>
    /// <param name="resources">应用级资源（顶层注入，保证优先级最高）。</param>
    public static void Apply(AppVisualTheme theme, bool isDark, ResourceDictionary tokens, ResourceDictionary resources)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        ArgumentNullException.ThrowIfNull(resources);

        // 非法枚举（含强转出来的越界值）按 Editorial 处理：既不抛异常，也不留半套配色。
        if (!Enum.IsDefined(typeof(AppVisualTheme), theme))
        {
            theme = AppVisualTheme.Editorial;
        }

        var palette = theme switch
        {
            AppVisualTheme.Screen => isDark ? ScreenDark() : ScreenLight(),
            AppVisualTheme.Purple => isDark ? PurpleDark() : PurpleLight(),
            AppVisualTheme.Space => isDark ? SpaceDark() : SpaceLight(),

            //    所以"来回切换零残留"的既有保证继续成立（见 AppVisualThemeTests）。
            AppVisualTheme.Satellite => isDark ? SatelliteDark() : SatelliteLight(),
            AppVisualTheme.Planet => isDark ? PlanetDark() : PlanetLight(),
            AppVisualTheme.Star => isDark ? StarDark() : StarLight(),
            AppVisualTheme.Galaxy => isDark ? GalaxyDark() : GalaxyLight(),

            AppVisualTheme.Minimal => isDark ? MinimalDark() : MinimalLight(),

            // ── 4.0 两套工作室主题：Paper / Desk。
            //    与其它主题一样只走同一组 Workspace* 键，额外的材质令牌由
            //    MainWindow.StudioThemes 在进入场景时写入（切走时经 _referenceUndo 撤掉），
            //    因此这里不新增任何资源键，"来回切换零残留"的既有保证继续成立。
            AppVisualTheme.Paper => isDark ? PaperDark() : PaperLight(),
            AppVisualTheme.Desk => isDark ? DeskDark() : DeskLight(),

            // ── 4.0 第三套工作室主题：PostOffice 邮局柜台。
            //    同样只走这一组 Workspace* 键，额外材质令牌由 MainWindow.StudioThemes /
            //    StudioThemeTokens 在进入主题时写入（切走时撤掉），因此不新增资源键。
            AppVisualTheme.PostOffice => isDark ? PostOfficeDark() : PostOfficeLight(),

            // Editorial 以及一切未列举值：珊瑚编辑风
            _ => isDark ? EditorialDark() : EditorialLight(),
        };

        // 珊瑚主题沿用 AppTheme 原有控件调色板；其他风格覆盖完整的基底色。
        if (theme != AppVisualTheme.Editorial)
        {
            foreach (var (key, color) in GlobalTokens(palette))
            {
                Set(tokens, resources, key, color);
            }
            Set(tokens, resources, "EditorialLineBrush", palette.CardStroke);
        }

        // ② 工作区画刷：四套主题都写满同一组键，切换零残留。
        //    Editorial 主卡 = 用户强调色（读 AppAccentTheme 注入的画刷）；
        //    Screen / Purple / Space 主卡用固定色，不与强调色语义打架。
        Set(tokens, resources, ArchiveKey, palette.ArchiveIsAccent
            ? ReadColor(tokens, resources, "EditorialAccentBrush", CoralFallback) : palette.Archive);
        Set(
            tokens,
            resources,
            ArchiveInkKey,
            palette.ArchiveIsAccent
                ? ReadColor(tokens, resources, "EditorialAccentInkBrush", DarkInk)
                : palette.ArchiveInk);

        Set(tokens, resources, CheckKey, palette.Check);
        Set(tokens, resources, CheckInkKey, palette.CheckInk);
        Set(tokens, resources, AssistantKey, palette.Assistant);
        Set(tokens, resources, AssistantInkKey, palette.AssistantInk);
        Set(tokens, resources, RailKey, theme == AppVisualTheme.Editorial
            ? ReadColor(tokens, resources, "EditorialAccentBrush", CoralFallback) : palette.Rail);
        Set(tokens, resources, RailInkKey, theme == AppVisualTheme.Editorial
            ? ReadColor(tokens, resources, "EditorialAccentInkBrush", DarkInk) : palette.RailInk);
        Set(tokens, resources, CaptionKey, palette.Caption);
        Set(tokens, resources, CaptionInkKey, palette.CaptionInk);
        Set(tokens, resources, NavSelectedKey, palette.NavSelected);
        Set(tokens, resources, NavSelectedInkKey, palette.NavSelectedInk);

        tokens[CardRadiusKey] = palette.CardRadius;
        resources[CardRadiusKey] = palette.CardRadius;

        // 清简（盒与点）：全局单一强调色（靛蓝 #3D4EFF，深色 #7C89FF）。
        // 错误/成功使用各自语义色；主按钮、焦点环、当前页点和进度线统一使用靛蓝色。
        if (theme == AppVisualTheme.Minimal)
        {
            var accent = isDark ? Rgb(0x7C, 0x89, 0xFF) : Rgb(0x3D, 0x4E, 0xFF);
            var hover = isDark ? Rgb(0x93, 0x9E, 0xFF) : Rgb(0x2F, 0x3F, 0xEA);
            var pressed = isDark ? Rgb(0x6A, 0x77, 0xEA) : Rgb(0x24, 0x33, 0xD4);
            var tint = isDark ? Rgb(0x15, 0x15, 0x18) : Rgb(0xF6, 0xF6, 0xF7);
            foreach (var key in new[] { "AccentSolidBrush", "EditorialAccentBrush", "ProgressBarForegroundThemeBrush" })
                Set(tokens, resources, key, accent);
            Set(tokens, resources, "AccentHoverBrush", hover);
            Set(tokens, resources, "AccentPressedBrush", pressed);
            Set(tokens, resources, "AccentTintBrush", tint);
            Set(tokens, resources, "AccentTintBorderBrush", accent);
            Set(tokens, resources, "FocusRingBrush", accent);
            Set(tokens, resources, "TextOnAccentBrush", isDark ? Rgb(0x0C, 0x0C, 0x0E) : Rgb(0xFF, 0xFF, 0xFF));
            Set(tokens, resources, "TextControlBorderBrushFocused", accent);
            Set(tokens, resources, "SuccessBrush", isDark ? Rgb(0x6F, 0xD3, 0xA0) : Rgb(0x12, 0x80, 0x5C));
            Set(tokens, resources, "DangerBrush", isDark ? Rgb(0xFF, 0x8A, 0x80) : Rgb(0xD9, 0x2D, 0x20));
        }

        // ③ 3.7.4 霓虹液态玻璃材质：由同一份 palette **推算**出来，不另写 16 套手调色。
        //    这样"每个主题的表面/按钮跟随当前主题"只需改这一处，子窗口读应用级资源即可继承。
        ApplyGlassPalette(palette, isDark, ReadColor(tokens, resources, "EditorialAccentBrush", CoralFallback), tokens, resources);
        // ④ 主题族模板路由：工作室主题走自己的矩形 / 纸片模板，
        //    清简走平面模板，其余走霓虹液态玻璃。三者互斥，不会互相覆盖。
        var studio = theme is AppVisualTheme.Paper or AppVisualTheme.Desk or AppVisualTheme.PostOffice;
        StudioThemeTokens.Apply(theme, isDark, tokens, resources);
        foreach (var (key, flat, glass, studioKey) in new[]
                 {
                     ("ThemePrimaryTemplate", "FlatPrimaryTemplate", "GlassPrimaryTemplate",
                         theme switch
                         {
                             AppVisualTheme.Paper => "PaperPrimaryTemplate",
                             AppVisualTheme.PostOffice => "PostOfficePrimaryTemplate",
                             _ => "DeskPrimaryTemplate",
                         }),
                     ("ThemeSecondaryTemplate", "FlatSecondaryTemplate", "GlassSecondaryTemplate", "FlatSecondaryTemplate"),
                     ("ThemeNavTemplate", "FlatNavTemplate", "GlassNavTemplate",
                         theme switch
                         {
                             AppVisualTheme.Paper => "PaperNavTemplate",
                             AppVisualTheme.PostOffice => "PostOfficeNavTemplate",
                             _ => "DeskNavTemplate",
                         }),
                 })
        {
            var source = studio ? studioKey : theme == AppVisualTheme.Minimal ? flat : glass;
            if (resources[source] is { } template) resources[key] = template;
        }
    }

    /// <summary>写入并冻结渐变（同一实例注入两个字典；冻结后可跨线程共享）。</summary>
    private static void SetGradient(
        ResourceDictionary tokens,
        ResourceDictionary resources,
        string key,
        params (Color Color, double Offset)[] stops)
    {
        var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
        foreach (var (color, offset) in stops)
        {
            brush.GradientStops.Add(new GradientStop(color, offset));
        }

        brush.Freeze();
        tokens[key] = brush;
        resources[key] = brush;
    }

    /// <summary>读取共享画刷的颜色（优先应用级资源，其次 tokens）。</summary>
    private static Color ReadColor(ResourceDictionary tokens, ResourceDictionary resources, string key, Color fallback) =>
        resources[key] is SolidColorBrush fromResources ? fromResources.Color
        : tokens[key] is SolidColorBrush fromTokens ? fromTokens.Color
        : fallback;

    /// <summary>写入并冻结画刷：同一实例注入两个字典，冻结后可安全跨线程共享。</summary>
    private static void Set(ResourceDictionary tokens, ResourceDictionary resources, string key, Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();

        tokens[key] = brush;
        resources[key] = brush;
    }

    /// <summary>
    /// 与主题配套的全局令牌。键名全部取自 <see cref="AppTheme"/> 真实使用的资源键
    /// （ApplicationPageBackgroundThemeBrush / CardBackgroundFillColorDefaultBrush /
    /// CardStrokeColorDefaultBrush / DividerStrokeColorDefaultBrush / TextFillColor* /
    /// SecondaryButton* / TextControl* / AltRow* / ProgressBarTrackThemeBrush），
    /// 保证输入框、表格、次要按钮在四套主题里都有一贯且可读的底色与文字。
    ///
    /// 刻意不碰：Accent* / FocusRingBrush / TextOnAccentBrush / TextControlBorderBrushFocused /
    /// ProgressBarForegroundThemeBrush / RowHoverBrush / RowSelectedBrush /
    /// HeroBackgroundBrush / DragDashBrush / EditorialAccent* / AccentTextBrush，
    /// 它们由 AppAccentTheme 按用户选的强调色注入。
    /// </summary>
    private static Dictionary<string, Color> GlobalTokens(ThemePalette p) => new()
    {
        // 容器
        ["ApplicationPageBackgroundThemeBrush"] = p.Page,
        ["CardBackgroundFillColorDefaultBrush"] = p.Card,
        ["CardStrokeColorDefaultBrush"] = p.CardStroke,
        ["DividerStrokeColorDefaultBrush"] = p.Divider,
        ["SurfaceSunkenBrush"] = p.Sunken,

        // 文字四级阶梯
        ["TextFillColorPrimaryBrush"] = p.TextPrimary,
        ["TextFillColorSecondaryBrush"] = p.TextSecondary,
        ["TextFillColorTertiaryBrush"] = p.TextTertiary,
        ["TextFillColorDisabledBrush"] = p.TextDisabled,

        // 次要按钮四态
        ["SecondaryButtonBackground"] = p.Card,
        ["SecondaryButtonBackgroundHover"] = p.ControlHover,
        ["SecondaryButtonBackgroundPressed"] = p.ControlPressed,
        ["SecondaryButtonBackgroundDisabled"] = p.ControlDisabled,
        ["SecondaryButtonBorder"] = p.CardStroke,
        ["SecondaryButtonBorderHover"] = p.TextTertiary,
        ["SecondaryButtonBorderDisabled"] = p.Divider,
        ["SecondaryButtonForeground"] = p.TextPrimary,
        ["SecondaryButtonForegroundDisabled"] = p.TextDisabled,

        // 输入框控件级令牌
        ["TextControlBackground"] = p.ControlBackground,
        ["TextControlBackgroundPointerOver"] = p.ControlBackground,
        ["TextControlBackgroundFocused"] = p.ControlBackground,
        ["TextControlBackgroundDisabled"] = p.ControlDisabled,
        ["TextControlBorderBrush"] = p.CardStroke,
        ["TextControlBorderBrushPointerOver"] = p.TextTertiary,
        ["TextControlBorderBrushDisabled"] = p.Divider,
        ["TextControlForeground"] = p.TextPrimary,
        ["TextControlForegroundPointerOver"] = p.TextPrimary,
        ["TextControlForegroundFocused"] = p.TextPrimary,
        ["TextControlForegroundDisabled"] = p.TextDisabled,
        ["TextControlPlaceholderForeground"] = p.TextTertiary,
        ["TextControlPlaceholderForegroundPointerOver"] = p.TextTertiary,
        ["TextControlPlaceholderForegroundFocused"] = p.TextTertiary,

        // 表格斑马行（悬停/选中由强调色叠色）
        ["AltRowBrush"] = p.Sunken,

        // 进度条轨道（前景色仍由 AppAccentTheme 决定）
        ["ProgressBarTrackThemeBrush"] = p.Divider,
    };

    // ── Editorial：珊瑚编辑风（默认；与既有 AppTheme 浅色调色板同值，切换无观感变化） ──

    private static ThemePalette EditorialLight() => new(
        Page: Rgb(0xF5, 0xF4, 0xEF), Card: Rgb(0xFF, 0xFF, 0xFF), CardStroke: Rgb(0xA9, 0xA9, 0xA2),
        Divider: Rgb(0xF2, 0xF4, 0xF7), Sunken: Rgb(0xF9, 0xFA, 0xFC),
        TextPrimary: Rgb(0x15, 0x15, 0x15), TextSecondary: Rgb(0x47, 0x54, 0x67),
        TextTertiary: Rgb(0x66, 0x70, 0x85), TextDisabled: Rgb(0x98, 0xA2, 0xB3),
        ControlBackground: Rgb(0xFF, 0xFF, 0xFF), ControlHover: Rgb(0xF2, 0xF4, 0xF7),
        ControlPressed: Rgb(0xEA, 0xEC, 0xF0), ControlDisabled: Rgb(0xF7, 0xF8, 0xFA),
        Rail: Rgb(0xFF, 0xFF, 0xFF), RailInk: DarkInk,
        Caption: Rgb(0x15, 0x15, 0x15), CaptionInk: LightInk,
        NavSelected: Rgb(0x15, 0x15, 0x15), NavSelectedInk: LightInk,
        ArchiveIsAccent: true,
        Archive: CoralFallback, ArchiveInk: DarkInk,
        Check: Rgb(0xFF, 0xFF, 0xFF), CheckInk: DarkInk,
        Assistant: Rgb(0x15, 0x15, 0x15), AssistantInk: LightInk,
        CardRadius: new CornerRadius(4));

    private static ThemePalette EditorialDark() => new(
        Page: Rgb(0x1B, 0x1B, 0x1F), Card: Rgb(0x26, 0x26, 0x2B), CardStroke: Rgb(0x3A, 0x3A, 0x42),
        Divider: Rgb(0x33, 0x33, 0x3A), Sunken: Rgb(0x20, 0x20, 0x24),
        TextPrimary: Rgb(0xF2, 0xF2, 0xF5), TextSecondary: Rgb(0xC5, 0xC5, 0xCE),
        TextTertiary: Rgb(0x9A, 0x9A, 0xA5), TextDisabled: Rgb(0x6B, 0x6B, 0x76),
        ControlBackground: Rgb(0x2E, 0x2E, 0x34), ControlHover: Rgb(0x3A, 0x3A, 0x42),
        ControlPressed: Rgb(0x45, 0x45, 0x4F), ControlDisabled: Rgb(0x25, 0x25, 0x29),
        Rail: Rgb(0x17, 0x17, 0x1C), RailInk: LightInk,
        Caption: Rgb(0x15, 0x15, 0x15), CaptionInk: LightInk,
        NavSelected: Rgb(0x15, 0x15, 0x15), NavSelectedInk: LightInk,
        ArchiveIsAccent: true,
        Archive: Rgb(0x80, 0x32, 0x2A), ArchiveInk: LightInk,
        Check: Rgb(0x26, 0x26, 0x2B), CheckInk: LightInk,
        Assistant: Rgb(0x15, 0x15, 0x15), AssistantInk: LightInk,
        CardRadius: new CornerRadius(4));

    // ── Screen：银幕视窗（灰白页面、深色标题、浅灰侧栏、柔绿/柔桃/柔黄三卡，8 圆角） ──

    private static ThemePalette ScreenLight() => new(
        Page: Rgb(0xF3, 0xF4, 0xF6), Card: Rgb(0xFF, 0xFF, 0xFF), CardStroke: Rgb(0xD5, 0xD9, 0xDF),
        Divider: Rgb(0xE6, 0xE9, 0xED), Sunken: Rgb(0xEC, 0xEE, 0xF1),
        TextPrimary: Rgb(0x1C, 0x20, 0x26), TextSecondary: Rgb(0x47, 0x50, 0x5C),
        TextTertiary: Rgb(0x66, 0x70, 0x7C), TextDisabled: Rgb(0x9A, 0xA2, 0xAD),
        ControlBackground: Rgb(0xFF, 0xFF, 0xFF), ControlHover: Rgb(0xEA, 0xED, 0xF1),
        ControlPressed: Rgb(0xDF, 0xE3, 0xE8), ControlDisabled: Rgb(0xF4, 0xF5, 0xF7),
        Rail: Rgb(0xE7, 0xE8, 0xEB), RailInk: Rgb(0x1C, 0x20, 0x26),
        Caption: Rgb(0x1D, 0x21, 0x26), CaptionInk: Rgb(0xF5, 0xF6, 0xF8),
        NavSelected: Rgb(0xCF, 0xD5, 0xDD), NavSelectedInk: Rgb(0x1C, 0x20, 0x26),
        ArchiveIsAccent: false,
        Archive: Rgb(0xD7, 0xEF, 0xDF), ArchiveInk: DarkInk,
        Check: Rgb(0xFF, 0xE0, 0xCC), CheckInk: DarkInk,
        Assistant: Rgb(0xFA, 0xF0, 0xC0), AssistantInk: DarkInk,
        CardRadius: new CornerRadius(8));

    private static ThemePalette ScreenDark() => new(
        Page: Rgb(0x1A, 0x1D, 0x21), Card: Rgb(0x24, 0x28, 0x2D), CardStroke: Rgb(0x39, 0x3F, 0x47),
        Divider: Rgb(0x2E, 0x34, 0x3B), Sunken: Rgb(0x20, 0x24, 0x28),
        TextPrimary: Rgb(0xF2, 0xF4, 0xF6), TextSecondary: Rgb(0xC3, 0xC9, 0xD0),
        TextTertiary: Rgb(0x97, 0x9F, 0xA8), TextDisabled: Rgb(0x6C, 0x73, 0x7C),
        ControlBackground: Rgb(0x2B, 0x30, 0x36), ControlHover: Rgb(0x35, 0x3B, 0x42),
        ControlPressed: Rgb(0x40, 0x47, 0x4F), ControlDisabled: Rgb(0x23, 0x27, 0x2C),
        Rail: Rgb(0x12, 0x14, 0x17), RailInk: Rgb(0xE8, 0xEA, 0xED),
        Caption: Rgb(0x0F, 0x11, 0x14), CaptionInk: Rgb(0xF5, 0xF6, 0xF8),
        NavSelected: Rgb(0x33, 0x3B, 0x45), NavSelectedInk: Rgb(0xF2, 0xF4, 0xF6),
        ArchiveIsAccent: false,
        Archive: Rgb(0x1F, 0x3A, 0x2C), ArchiveInk: Rgb(0xD8, 0xEF, 0xE2),
        Check: Rgb(0x4A, 0x2E, 0x21), CheckInk: Rgb(0xF6, 0xE4, 0xD8),
        Assistant: Rgb(0x3E, 0x36, 0x1C), AssistantInk: Rgb(0xF5, 0xEF, 0xCE),
        CardRadius: new CornerRadius(8));

    // ── Purple：紫电信号（深靛页面、深紫侧栏、紫色主卡、深紫其他卡片） ──

    private static ThemePalette PurpleDark() => new(
        Page: Rgb(0x14, 0x12, 0x24), Card: Rgb(0x1F, 0x1A, 0x36), CardStroke: Rgb(0x3B, 0x32, 0x5E),
        Divider: Rgb(0x2C, 0x25, 0x47), Sunken: Rgb(0x1A, 0x16, 0x2E),
        TextPrimary: Rgb(0xF1, 0xEF, 0xFA), TextSecondary: Rgb(0xC6, 0xC0, 0xE0),
        TextTertiary: Rgb(0x9B, 0x93, 0xC0), TextDisabled: Rgb(0x6E, 0x68, 0x8F),
        ControlBackground: Rgb(0x26, 0x20, 0x40), ControlHover: Rgb(0x30, 0x28, 0x4F),
        ControlPressed: Rgb(0x3A, 0x31, 0x5F), ControlDisabled: Rgb(0x1E, 0x19, 0x34),
        Rail: Rgb(0x1D, 0x16, 0x38), RailInk: Rgb(0xEE, 0xEA, 0xFF),
        Caption: Rgb(0x12, 0x0F, 0x20), CaptionInk: Rgb(0xF1, 0xEF, 0xFA),
        NavSelected: Rgb(0x33, 0x2A, 0x55), NavSelectedInk: Rgb(0xF1, 0xEF, 0xFA),
        ArchiveIsAccent: false,
        Archive: Rgb(0x6D, 0x3F, 0xC8), ArchiveInk: LightInk,
        Check: Rgb(0x2A, 0x22, 0x48), CheckInk: Rgb(0xEA, 0xE6, 0xFA),
        Assistant: Rgb(0x33, 0x28, 0x5A), AssistantInk: Rgb(0xF1, 0xEF, 0xFA),
        CardRadius: new CornerRadius(8));

    private static ThemePalette PurpleLight() => new(
        Page: Rgb(0xEC, 0xE9, 0xF5), Card: Rgb(0xFF, 0xFF, 0xFF), CardStroke: Rgb(0xC6, 0xBE, 0xE0),
        Divider: Rgb(0xDD, 0xD8, 0xEC), Sunken: Rgb(0xE6, 0xE2, 0xF2),
        TextPrimary: Rgb(0x1B, 0x14, 0x30), TextSecondary: Rgb(0x4A, 0x40, 0x6B),
        TextTertiary: Rgb(0x6B, 0x60, 0x8C), TextDisabled: Rgb(0x9E, 0x96, 0xB8),
        ControlBackground: Rgb(0xFF, 0xFF, 0xFF), ControlHover: Rgb(0xEC, 0xE8, 0xF8),
        ControlPressed: Rgb(0xE0, 0xDA, 0xF2), ControlDisabled: Rgb(0xF2, 0xF0, 0xF9),
        Rail: Rgb(0x2A, 0x20, 0x4C), RailInk: Rgb(0xEE, 0xEA, 0xFF),
        Caption: Rgb(0x1B, 0x14, 0x30), CaptionInk: Rgb(0xF1, 0xEF, 0xFA),
        NavSelected: Rgb(0x4A, 0x39, 0x7A), NavSelectedInk: Rgb(0xEE, 0xEA, 0xFF),
        ArchiveIsAccent: false,
        Archive: Rgb(0x6D, 0x3F, 0xC8), ArchiveInk: LightInk,
        Check: Rgb(0xF0, 0xEC, 0xFB), CheckInk: Rgb(0x2A, 0x20, 0x4C),
        Assistant: Rgb(0xE6, 0xE0, 0xF8), AssistantInk: Rgb(0x2A, 0x20, 0x4C),
        CardRadius: new CornerRadius(8));

    // ── Space：空间工作台（冰蓝/淡紫渐变、白色半透明圆角卡片、淡青检查卡、暖橙助手卡） ──

    private static ThemePalette SpaceLight() => new(
        Page: Rgb(0xED, 0xF2, 0xFF), Card: Rgba(0xE6, 0xFF, 0xFF, 0xFF), CardStroke: Rgb(0xC9, 0xD8, 0xF0),
        Divider: Rgb(0xE4, 0xEC, 0xFA), Sunken: Rgb(0xE8, 0xEF, 0xFC),
        TextPrimary: Rgb(0x13, 0x20, 0x3A), TextSecondary: Rgb(0x3A, 0x4A, 0x66),
        TextTertiary: Rgb(0x5A, 0x6A, 0x86), TextDisabled: Rgb(0x93, 0xA0, 0xB8),
        ControlBackground: Rgba(0xF2, 0xFF, 0xFF, 0xFF), ControlHover: Rgb(0xEF, 0xF4, 0xFF),
        ControlPressed: Rgb(0xE3, 0xEC, 0xFC), ControlDisabled: Rgb(0xF1, 0xF5, 0xFC),
        Rail: Rgba(0xEC, 0xFF, 0xFF, 0xFF), RailInk: Rgb(0x13, 0x20, 0x3A),
        Caption: Rgb(0xEF, 0xF3, 0xFF), CaptionInk: Rgb(0x13, 0x20, 0x3A),
        NavSelected: Rgb(0xDC, 0xE6, 0xFF), NavSelectedInk: Rgb(0x1B, 0x2A, 0x4A),
        ArchiveIsAccent: false,
        Archive: Rgba(0xEA, 0xFF, 0xFF, 0xFF), ArchiveInk: Rgb(0x13, 0x20, 0x3A),
        Check: Rgba(0xE0, 0xD6, 0xF0, 0xF6), CheckInk: Rgb(0x0E, 0x3A, 0x42),
        Assistant: Rgba(0xE0, 0xFF, 0xE4, 0xC8), AssistantInk: Rgb(0x4A, 0x2A, 0x10),
        CardRadius: new CornerRadius(16));

    private static ThemePalette SpaceDark() => new(
        Page: Rgb(0x10, 0x15, 0x28), Card: Rgb(0x1B, 0x21, 0x38), CardStroke: Rgb(0x31, 0x3C, 0x60),
        Divider: Rgb(0x23, 0x2C, 0x4A), Sunken: Rgb(0x16, 0x1B, 0x30),
        TextPrimary: Rgb(0xED, 0xF1, 0xFF), TextSecondary: Rgb(0xC3, 0xCC, 0xE6),
        TextTertiary: Rgb(0x8F, 0x9C, 0xBE), TextDisabled: Rgb(0x6A, 0x75, 0x95),
        ControlBackground: Rgb(0x1E, 0x25, 0x40), ControlHover: Rgb(0x28, 0x31, 0x54),
        ControlPressed: Rgb(0x33, 0x3E, 0x68), ControlDisabled: Rgb(0x17, 0x1C, 0x32),
        Rail: Rgb(0x21, 0x28, 0x48), RailInk: Rgb(0xED, 0xF1, 0xFF),
        Caption: Rgb(0x0C, 0x10, 0x22), CaptionInk: Rgb(0xED, 0xF1, 0xFF),
        NavSelected: Rgb(0x35, 0x40, 0x6B), NavSelectedInk: Rgb(0xED, 0xF1, 0xFF),
        ArchiveIsAccent: false,
        Archive: Rgb(0x2A, 0x34, 0x57), ArchiveInk: Rgb(0xE7, 0xED, 0xFF),
        Check: Rgb(0x12, 0x30, 0x39), CheckInk: Rgb(0xCF, 0xF3, 0xF7),
        Assistant: Rgb(0x3A, 0x2A, 0x16), AssistantInk: Rgb(0xFF, 0xE2, 0xC2),
        CardRadius: new CornerRadius(16));

    //
    // 材质差异不只是换色，写在这里的是"表面感受"：
    //   · Satellite —— 冷银蓝磨砂金属：低饱和蓝灰、细描边、小圆角（12）、实心导航
    //   · Planet    —— 蓝海玻璃：高明度青蓝、半透明面板、大圆角（20）、液态导航
    //   · Star      —— 黑金工坊：暖黑底 + 香槟铜描边、最小圆角（10）、高对比文字
    //   · Galaxy    —— 深紫玻璃：靛紫半透明、最大圆角（24）、低饱和紫灰文字
    //
    // 六张"表面"（Archive / Check / Assistant / Rail / Caption / NavSelected）都同时给出
    // 底色与墨色，WCAG AA（≥4.5:1）由 AppVisualThemeTests 对**每个主题 × 明暗 × 强调色**断言。

    private static ThemePalette SatelliteLight() => new(
        Page: Rgb(0xEE, 0xF3, 0xF9), Card: Rgba(0xF7, 0xFF, 0xFF, 0xFF), CardStroke: Rgb(0xC3, 0xD2, 0xE2),
        Divider: Rgb(0xDC, 0xE6, 0xF1), Sunken: Rgb(0xE4, 0xEC, 0xF5),
        TextPrimary: Rgb(0x0F, 0x1B, 0x2A), TextSecondary: Rgb(0x3B, 0x4B, 0x60),
        TextTertiary: Rgb(0x5B, 0x6B, 0x80), TextDisabled: Rgb(0x93, 0xA2, 0xB4),
        ControlBackground: Rgba(0xF7, 0xFF, 0xFF, 0xFF), ControlHover: Rgb(0xEA, 0xF1, 0xF9),
        ControlPressed: Rgb(0xDC, 0xE7, 0xF3), ControlDisabled: Rgb(0xF2, 0xF6, 0xFA),
        Rail: Rgb(0xE8, 0xEF, 0xF7), RailInk: Rgb(0x16, 0x26, 0x3A),
        Caption: Rgb(0x16, 0x26, 0x3A), CaptionInk: Rgb(0xE8, 0xEF, 0xF7),
        NavSelected: Rgb(0x1E, 0x5F, 0xA8), NavSelectedInk: Rgb(0xFF, 0xFF, 0xFF),
        ArchiveIsAccent: false,
        Archive: Rgba(0xEA, 0xF4, 0xFF, 0xFF), ArchiveInk: Rgb(0x13, 0x24, 0x3A),
        Check: Rgba(0xDD, 0xD8, 0xF3, 0xEA), CheckInk: Rgb(0x0E, 0x3A, 0x2E),
        Assistant: Rgba(0xFB, 0xEB, 0xCC, 0xFF), AssistantInk: Rgb(0x4A, 0x31, 0x10),
        CardRadius: new CornerRadius(12));

    private static ThemePalette SatelliteDark() => new(
        Page: Rgb(0x0B, 0x12, 0x20), Card: Rgb(0x16, 0x23, 0x3A), CardStroke: Rgb(0x2B, 0x3D, 0x59),
        Divider: Rgb(0x21, 0x30, 0x4A), Sunken: Rgb(0x10, 0x1A, 0x2C),
        TextPrimary: Rgb(0xEE, 0xF4, 0xFC), TextSecondary: Rgb(0xC4, 0xD2, 0xE4),
        TextTertiary: Rgb(0x93, 0xA5, 0xBE), TextDisabled: Rgb(0x6E, 0x7F, 0x98),
        ControlBackground: Rgb(0x1C, 0x2A, 0x44), ControlHover: Rgb(0x25, 0x35, 0x54),
        ControlPressed: Rgb(0x2E, 0x40, 0x66), ControlDisabled: Rgb(0x13, 0x1D, 0x31),
        Rail: Rgb(0x10, 0x1B, 0x2E), RailInk: Rgb(0xE8, 0xF0, 0xFA),
        Caption: Rgb(0x06, 0x0C, 0x16), CaptionInk: Rgb(0xE8, 0xF0, 0xFA),
        NavSelected: Rgb(0x24, 0x55, 0x8F), NavSelectedInk: Rgb(0xF5, 0xFA, 0xFF),
        ArchiveIsAccent: false,
        Archive: Rgb(0x1B, 0x2A, 0x45), ArchiveInk: Rgb(0xE4, 0xEE, 0xFA),
        Check: Rgb(0x12, 0x35, 0x2C), CheckInk: Rgb(0xCF, 0xF3, 0xE4),
        Assistant: Rgb(0x3A, 0x2A, 0x12), AssistantInk: Rgb(0xFF, 0xE3, 0xBE),
        CardRadius: new CornerRadius(12));

    private static ThemePalette PlanetLight() => new(
        Page: Rgb(0xEA, 0xF4, 0xFB), Card: Rgba(0xE6, 0xFF, 0xFF, 0xFF), CardStroke: Rgb(0xBB, 0xD8, 0xEA),
        Divider: Rgb(0xD8, 0xE9, 0xF5), Sunken: Rgb(0xDF, 0xEF, 0xF9),
        TextPrimary: Rgb(0x0B, 0x24, 0x36), TextSecondary: Rgb(0x33, 0x57, 0x6E),
        TextTertiary: Rgb(0x55, 0x76, 0x8C), TextDisabled: Rgb(0x8F, 0xA9, 0xBA),
        ControlBackground: Rgba(0xF2, 0xFF, 0xFF, 0xFF), ControlHover: Rgb(0xE6, 0xF3, 0xFB),
        ControlPressed: Rgb(0xD6, 0xEA, 0xF7), ControlDisabled: Rgb(0xEF, 0xF7, 0xFC),
        Rail: Rgba(0xE0, 0xFF, 0xFF, 0xFF), RailInk: Rgb(0x0B, 0x24, 0x36),
        Caption: Rgb(0x0E, 0x3A, 0x55), CaptionInk: Rgb(0xF0, 0xF8, 0xFE),
        NavSelected: Rgb(0x0B, 0x6B, 0x58), NavSelectedInk: Rgb(0xEA, 0xFB, 0xF5),
        ArchiveIsAccent: false,
        Archive: Rgba(0xE6, 0xF4, 0xFE, 0xFF), ArchiveInk: Rgb(0x0B, 0x24, 0x36),
        Check: Rgba(0xD6, 0xF2, 0xE6, 0xFF), CheckInk: Rgb(0x0B, 0x44, 0x36),
        Assistant: Rgba(0xFD, 0xEB, 0xD2, 0xFF), AssistantInk: Rgb(0x4A, 0x32, 0x10),
        CardRadius: new CornerRadius(20));

    private static ThemePalette PlanetDark() => new(
        Page: Rgb(0x07, 0x1A, 0x2A), Card: Rgb(0x0F, 0x2A, 0x40), CardStroke: Rgb(0x1F, 0x4A, 0x63),
        Divider: Rgb(0x16, 0x37, 0x4C), Sunken: Rgb(0x0A, 0x22, 0x36),
        TextPrimary: Rgb(0xEA, 0xF6, 0xFD), TextSecondary: Rgb(0xBF, 0xDC, 0xEC),
        TextTertiary: Rgb(0x8F, 0xB3, 0xC7), TextDisabled: Rgb(0x6A, 0x8A, 0x9C),
        ControlBackground: Rgb(0x11, 0x30, 0x48), ControlHover: Rgb(0x18, 0x3D, 0x59),
        ControlPressed: Rgb(0x1F, 0x4B, 0x6B), ControlDisabled: Rgb(0x0C, 0x26, 0x3A),
        Rail: Rgb(0x0C, 0x24, 0x37), RailInk: Rgb(0xEA, 0xF6, 0xFD),
        Caption: Rgb(0x04, 0x12, 0x1E), CaptionInk: Rgb(0xEA, 0xF6, 0xFD),
        NavSelected: Rgb(0x0E, 0x7F, 0x68), NavSelectedInk: Rgb(0xFF, 0xFF, 0xFF),
        ArchiveIsAccent: false,
        Archive: Rgb(0x10, 0x2F, 0x46), ArchiveInk: Rgb(0xE4, 0xF4, 0xFD),
        Check: Rgb(0x0E, 0x3A, 0x33), CheckInk: Rgb(0xCF, 0xF3, 0xE6),
        Assistant: Rgb(0x3A, 0x2C, 0x16), AssistantInk: Rgb(0xFF, 0xE6, 0xC2),
        CardRadius: new CornerRadius(20));

    private static ThemePalette StarLight() => new(
        Page: Rgb(0xF7, 0xF3, 0xE9), Card: Rgb(0xFF, 0xFF, 0xFF), CardStroke: Rgb(0xD8, 0xC9, 0xA8),
        Divider: Rgb(0xED, 0xE3, 0xCE), Sunken: Rgb(0xF2, 0xEC, 0xDD),
        TextPrimary: Rgb(0x24, 0x1C, 0x0C), TextSecondary: Rgb(0x4E, 0x41, 0x26),
        TextTertiary: Rgb(0x6E, 0x5F, 0x3F), TextDisabled: Rgb(0xA2, 0x94, 0x7A),
        ControlBackground: Rgb(0xFF, 0xFF, 0xFF), ControlHover: Rgb(0xF3, 0xED, 0xDD),
        ControlPressed: Rgb(0xE9, 0xE0, 0xC8), ControlDisabled: Rgb(0xF8, 0xF5, 0xEC),
        Rail: Rgb(0x1C, 0x16, 0x0C), RailInk: Rgb(0xF5, 0xE6, 0xC4),
        Caption: Rgb(0x1C, 0x16, 0x0C), CaptionInk: Rgb(0xF5, 0xE6, 0xC4),
        NavSelected: Rgb(0x8A, 0x5F, 0x08), NavSelectedInk: Rgb(0xFF, 0xF6, 0xE0),
        ArchiveIsAccent: false,
        Archive: Rgb(0xFB, 0xF4, 0xE2), ArchiveInk: Rgb(0x24, 0x1C, 0x0C),
        Check: Rgb(0xF3, 0xE6, 0xC8), CheckInk: Rgb(0x3A, 0x2C, 0x0C),
        Assistant: Rgb(0xF7, 0xEA, 0xD2), AssistantInk: Rgb(0x4A, 0x32, 0x10),
        CardRadius: new CornerRadius(10));

    private static ThemePalette StarDark() => new(
        Page: Rgb(0x0E, 0x0D, 0x0B), Card: Rgb(0x1A, 0x17, 0x12), CardStroke: Rgb(0x3E, 0x37, 0x2A),
        Divider: Rgb(0x2A, 0x25, 0x1C), Sunken: Rgb(0x12, 0x11, 0x10),
        TextPrimary: Rgb(0xF5, 0xEF, 0xE2), TextSecondary: Rgb(0xCF, 0xC6, 0xB4),
        TextTertiary: Rgb(0xA7, 0x9C, 0x88), TextDisabled: Rgb(0x7A, 0x72, 0x64),
        ControlBackground: Rgb(0x22, 0x1E, 0x17), ControlHover: Rgb(0x2C, 0x27, 0x1E),
        ControlPressed: Rgb(0x38, 0x32, 0x26), ControlDisabled: Rgb(0x19, 0x17, 0x12),
        Rail: Rgb(0x12, 0x11, 0x10), RailInk: Rgb(0xF5, 0xEF, 0xE2),
        Caption: Rgb(0x0A, 0x09, 0x08), CaptionInk: Rgb(0xF0, 0xE6, 0xD2),
        NavSelected: Rgb(0xC0, 0x85, 0x12), NavSelectedInk: Rgb(0x14, 0x11, 0x0B),
        ArchiveIsAccent: false,
        Archive: Rgb(0x2A, 0x21, 0x16), ArchiveInk: Rgb(0xF6, 0xE9, 0xCE),
        Check: Rgb(0x37, 0x28, 0x0F), CheckInk: Rgb(0xFF, 0xE7, 0xB8),
        Assistant: Rgb(0x3A, 0x2E, 0x14), AssistantInk: Rgb(0xFF, 0xE6, 0xBC),
        CardRadius: new CornerRadius(10));

    private static ThemePalette GalaxyLight() => new(
        Page: Rgb(0xF3, 0xF0, 0xFC), Card: Rgba(0xE8, 0xFF, 0xFF, 0xFF), CardStroke: Rgb(0xC9, 0xBF, 0xE8),
        Divider: Rgb(0xE0, 0xD9, 0xF4), Sunken: Rgb(0xE9, 0xE4, 0xF8),
        TextPrimary: Rgb(0x1A, 0x10, 0x30), TextSecondary: Rgb(0x44, 0x38, 0x68),
        TextTertiary: Rgb(0x65, 0x58, 0x90), TextDisabled: Rgb(0x9C, 0x92, 0xBC),
        ControlBackground: Rgba(0xF2, 0xFF, 0xFF, 0xFF), ControlHover: Rgb(0xEC, 0xE6, 0xFA),
        ControlPressed: Rgb(0xE0, 0xD8, 0xF5), ControlDisabled: Rgb(0xF4, 0xF1, 0xFC),
        Rail: Rgba(0xE2, 0xFF, 0xFF, 0xFF), RailInk: Rgb(0x1A, 0x10, 0x30),
        Caption: Rgb(0x1B, 0x10, 0x40), CaptionInk: Rgb(0xF2, 0xED, 0xFF),
        NavSelected: Rgb(0x5B, 0x3F, 0xC4), NavSelectedInk: Rgb(0xFF, 0xFF, 0xFF),
        ArchiveIsAccent: false,
        Archive: Rgba(0xF0, 0xEA, 0xFF, 0xFF), ArchiveInk: Rgb(0x1A, 0x10, 0x30),
        Check: Rgba(0xDC, 0xF3, 0xE9, 0xFF), CheckInk: Rgb(0x0C, 0x3A, 0x2C),
        Assistant: Rgba(0xFC, 0xEB, 0xD4, 0xFF), AssistantInk: Rgb(0x4A, 0x31, 0x10),
        CardRadius: new CornerRadius(24));

    private static ThemePalette GalaxyDark() => new(
        Page: Rgb(0x0A, 0x07, 0x18), Card: Rgb(0x17, 0x11, 0x30), CardStroke: Rgb(0x33, 0x2A, 0x5C),
        Divider: Rgb(0x24, 0x1C, 0x46), Sunken: Rgb(0x10, 0x0B, 0x24),
        TextPrimary: Rgb(0xF1, 0xEC, 0xFF), TextSecondary: Rgb(0xC9, 0xBE, 0xEA),
        TextTertiary: Rgb(0x9B, 0x8E, 0xC4), TextDisabled: Rgb(0x6F, 0x64, 0x94),
        ControlBackground: Rgb(0x1D, 0x16, 0x40), ControlHover: Rgb(0x27, 0x1E, 0x52),
        ControlPressed: Rgb(0x32, 0x27, 0x66), ControlDisabled: Rgb(0x14, 0x0F, 0x2C),
        Rail: Rgb(0x0E, 0x0A, 0x22), RailInk: Rgb(0xF1, 0xEC, 0xFF),
        Caption: Rgb(0x0B, 0x07, 0x22), CaptionInk: Rgb(0xF1, 0xEC, 0xFF),
        NavSelected: Rgb(0x5B, 0x3F, 0xC4), NavSelectedInk: Rgb(0xFF, 0xFF, 0xFF),
        ArchiveIsAccent: false,
        Archive: Rgb(0x1C, 0x14, 0x40), ArchiveInk: Rgb(0xEF, 0xE9, 0xFF),
        Check: Rgb(0x10, 0x35, 0x2F), CheckInk: Rgb(0xCF, 0xF3, 0xE6),
        Assistant: Rgb(0x3A, 0x2A, 0x14), AssistantInk: Rgb(0xFF, 0xE6, 0xC0),
        CardRadius: new CornerRadius(24));

    //
    // 与其它八套的最大区别是**刻意没有材质**：没有半透明玻璃、没有渐变叠色、
    // 没有位图背景、没有动态装饰。取色只有三族：
    //   · 中性 白 / 浅灰底（深色下是中性深灰，不用任何彩底）；
    //   · 蓝 主操作与选中态（#2F6BE0 一档，深色下提亮到 #6E9BF0）；
    //   · 语义 检查绿 / 助手琥珀（只做一点点提示色，不铺满卡片）。
    //
    // 六个表面（Archive / Check / Assistant / Rail / Caption / NavSelected）
    // 的对比度仍由 AppVisualThemeTests 对**每个主题 × 明暗 × 强调色**断言，
    // 所以这里的浅色表面一律配深墨、深色表面一律配白墨。

    private static ThemePalette MinimalLight() => new(
        Page: Rgb(0xFF, 0xFF, 0xFF), Card: Rgb(0xFF, 0xFF, 0xFF), CardStroke: Rgb(0xE6, 0xE6, 0xE8),
        Divider: Rgb(0xE6, 0xE6, 0xE8), Sunken: Rgb(0xFF, 0xFF, 0xFF),
        TextPrimary: Rgb(0x0F, 0x0F, 0x10), TextSecondary: Rgb(0x6A, 0x6A, 0x70),
        TextTertiary: Rgb(0x6A, 0x6A, 0x70), TextDisabled: Rgb(0x9A, 0x9A, 0xA2),
        ControlBackground: Rgb(0xFF, 0xFF, 0xFF), ControlHover: Rgb(0xF6, 0xF6, 0xF7),
        ControlPressed: Rgb(0xE6, 0xE6, 0xE8), ControlDisabled: Rgb(0xFF, 0xFF, 0xFF),
        Rail: Rgb(0xFF, 0xFF, 0xFF), RailInk: Rgb(0x0F, 0x0F, 0x10),
        Caption: Rgb(0xFF, 0xFF, 0xFF), CaptionInk: Rgb(0x0F, 0x0F, 0x10),
        NavSelected: Rgb(0xFF, 0xFF, 0xFF), NavSelectedInk: Rgb(0x0F, 0x0F, 0x10),
        ArchiveIsAccent: false,
        Archive: Rgb(0xFF, 0xFF, 0xFF), ArchiveInk: Rgb(0x0F, 0x0F, 0x10),
        Check: Rgb(0xFF, 0xFF, 0xFF), CheckInk: Rgb(0x0F, 0x0F, 0x10),
        Assistant: Rgb(0xFF, 0xFF, 0xFF), AssistantInk: Rgb(0x0F, 0x0F, 0x10),
        CardRadius: new CornerRadius(10));

    private static ThemePalette MinimalDark() => new(
        Page: Rgb(0x0C, 0x0C, 0x0E), Card: Rgb(0x0C, 0x0C, 0x0E), CardStroke: Rgb(0x26, 0x26, 0x2B),
        Divider: Rgb(0x26, 0x26, 0x2B), Sunken: Rgb(0x0C, 0x0C, 0x0E),
        TextPrimary: Rgb(0xF2, 0xF2, 0xF3), TextSecondary: Rgb(0x9A, 0x9A, 0xA2),
        TextTertiary: Rgb(0x9A, 0x9A, 0xA2), TextDisabled: Rgb(0x55, 0x55, 0x5C),
        ControlBackground: Rgb(0x0C, 0x0C, 0x0E), ControlHover: Rgb(0x15, 0x15, 0x18),
        ControlPressed: Rgb(0x26, 0x26, 0x2B), ControlDisabled: Rgb(0x0C, 0x0C, 0x0E),
        Rail: Rgb(0x0C, 0x0C, 0x0E), RailInk: Rgb(0xF2, 0xF2, 0xF3),
        Caption: Rgb(0x0C, 0x0C, 0x0E), CaptionInk: Rgb(0xF2, 0xF2, 0xF3),
        NavSelected: Rgb(0x0C, 0x0C, 0x0E), NavSelectedInk: Rgb(0xF2, 0xF2, 0xF3),
        ArchiveIsAccent: false,
        Archive: Rgb(0x0C, 0x0C, 0x0E), ArchiveInk: Rgb(0xF2, 0xF2, 0xF3),
        Check: Rgb(0x0C, 0x0C, 0x0E), CheckInk: Rgb(0xF2, 0xF2, 0xF3),
        Assistant: Rgb(0x0C, 0x0C, 0x0E), AssistantInk: Rgb(0xF2, 0xF2, 0xF3),
        CardRadius: new CornerRadius(10));

    // ════════════ 4.0 工作室主题：纸张工作室（Paper）/ 桌面文件场景（Desk） ════════════
    //
    //
    // 与既有九套的差别在**材质语言**而不是色相：
    //   · Paper 是"印刷品"：米白纸、墨黑字、细黑分隔线、朱砂红强调，圆角几乎为零；
    //   · Desk 是"桌上的文件"：浅灰绿桌面、奶油纸面板、木托盘、彩色文件夹标签、
    //     深青绿主操作。
    //
    // 表面对比度仍按 AppVisualThemeTests 的断言取值（每个主题 × 明暗 × 强调色，
    // 六个 Workspace 表面 ≥ 4.5:1）。浅色表面一律配深墨、深色表面一律配白墨；
    // NavSelected 两套都用朱砂红 / 深青绿，配白字，深色下也换用更亮的同族色。
    //
    // 圆角：Paper 2（矩形按钮、极小圆角），Desk 10（纸张 / 卡片）。

    private static ThemePalette PaperLight() => new(
        Page: Rgb(0xF7, 0xF2, 0xE6), Card: Rgb(0xFF, 0xFD, 0xF7), CardStroke: Rgb(0xD8, 0xCF, 0xBB),
        Divider: Rgb(0xE7, 0xDF, 0xCD), Sunken: Rgb(0xF2, 0xEC, 0xDD),
        TextPrimary: Rgb(0x1A, 0x16, 0x10), TextSecondary: Rgb(0x4A, 0x42, 0x35),
        TextTertiary: Rgb(0x6E, 0x63, 0x52), TextDisabled: Rgb(0xA6, 0x9B, 0x89),
        ControlBackground: Rgb(0xFF, 0xFD, 0xF7), ControlHover: Rgb(0xF1, 0xEA, 0xD9),
        ControlPressed: Rgb(0xE7, 0xDE, 0xC9), ControlDisabled: Rgb(0xF5, 0xF0, 0xE4),
        Rail: Rgb(0xF1, 0xE7, 0xD4), RailInk: Rgb(0x2A, 0x23, 0x18),
        Caption: Rgb(0xF7, 0xF2, 0xE6), CaptionInk: Rgb(0x1A, 0x16, 0x10),
        NavSelected: Rgb(0x9E, 0x30, 0x26), NavSelectedInk: Rgb(0xFF, 0xFF, 0xFF),
        ArchiveIsAccent: false,
        Archive: Rgb(0xFF, 0xFF, 0xFF), ArchiveInk: Rgb(0x1A, 0x16, 0x10),
        Check: Rgb(0xED, 0xF5, 0xEE), CheckInk: Rgb(0x11, 0x3A, 0x22),
        Assistant: Rgb(0xFB, 0xF2, 0xE0), AssistantInk: Rgb(0x3E, 0x2C, 0x0A),
        CardRadius: new CornerRadius(2));

    private static ThemePalette PaperDark() => new(
        Page: Rgb(0x1E, 0x1A, 0x14), Card: Rgb(0x27, 0x22, 0x1A), CardStroke: Rgb(0x46, 0x3E, 0x30),
        Divider: Rgb(0x38, 0x31, 0x26), Sunken: Rgb(0x24, 0x1F, 0x18),
        TextPrimary: Rgb(0xF5, 0xF0, 0xE4), TextSecondary: Rgb(0xD2, 0xC9, 0xB9),
        TextTertiary: Rgb(0xA9, 0x9E, 0x8B), TextDisabled: Rgb(0x7A, 0x71, 0x62),
        ControlBackground: Rgb(0x2C, 0x26, 0x1D), ControlHover: Rgb(0x35, 0x2E, 0x23),
        ControlPressed: Rgb(0x40, 0x38, 0x2B), ControlDisabled: Rgb(0x22, 0x1E, 0x17),
        Rail: Rgb(0x24, 0x1F, 0x18), RailInk: Rgb(0xF2, 0xEC, 0xE0),
        Caption: Rgb(0x18, 0x15, 0x10), CaptionInk: Rgb(0xF5, 0xF0, 0xE4),
        NavSelected: Rgb(0xC2, 0x4A, 0x3A), NavSelectedInk: Rgb(0xFF, 0xFF, 0xFF),
        ArchiveIsAccent: false,
        Archive: Rgb(0x33, 0x2C, 0x22), ArchiveInk: Rgb(0xF7, 0xF2, 0xE6),
        Check: Rgb(0x16, 0x33, 0x25), CheckInk: Rgb(0xD3, 0xEF, 0xDD),
        Assistant: Rgb(0x3A, 0x2E, 0x16), AssistantInk: Rgb(0xFA, 0xE7, 0xC4),
        CardRadius: new CornerRadius(2));

    private static ThemePalette DeskLight() => new(
        Page: Rgb(0xE7, 0xED, 0xE6), Card: Rgb(0xFD, 0xFA, 0xF1), CardStroke: Rgb(0xC6, 0xD2, 0xBF),
        Divider: Rgb(0xDA, 0xE2, 0xD3), Sunken: Rgb(0xEE, 0xF3, 0xEB),
        TextPrimary: Rgb(0x1C, 0x22, 0x1D), TextSecondary: Rgb(0x44, 0x4F, 0x46),
        TextTertiary: Rgb(0x64, 0x6F, 0x66), TextDisabled: Rgb(0x9C, 0xA8, 0x9E),
        ControlBackground: Rgb(0xFF, 0xFE, 0xF8), ControlHover: Rgb(0xEE, 0xF3, 0xEA),
        ControlPressed: Rgb(0xE3, 0xEB, 0xDF), ControlDisabled: Rgb(0xF3, 0xF5, 0xF0),
        Rail: Rgb(0xD8, 0xE2, 0xD4), RailInk: Rgb(0x1E, 0x28, 0x20),
        Caption: Rgb(0xD8, 0xE2, 0xD4), CaptionInk: Rgb(0x1C, 0x22, 0x1D),
        NavSelected: Rgb(0x14, 0x5A, 0x50), NavSelectedInk: Rgb(0xFF, 0xFF, 0xFF),
        ArchiveIsAccent: false,
        Archive: Rgb(0xFD, 0xFA, 0xF1), ArchiveInk: Rgb(0x1C, 0x22, 0x1D),
        Check: Rgb(0xE9, 0xF4, 0xEE), CheckInk: Rgb(0x10, 0x33, 0x24),
        Assistant: Rgb(0xFB, 0xF2, 0xDE), AssistantInk: Rgb(0x3E, 0x2C, 0x0A),
        CardRadius: new CornerRadius(10));

    private static ThemePalette DeskDark() => new(
        Page: Rgb(0x16, 0x1B, 0x18), Card: Rgb(0x1F, 0x26, 0x21), CardStroke: Rgb(0x39, 0x44, 0x3B),
        Divider: Rgb(0x2A, 0x33, 0x2C), Sunken: Rgb(0x1A, 0x21, 0x1C),
        TextPrimary: Rgb(0xF0, 0xF4, 0xEF), TextSecondary: Rgb(0xC6, 0xD0, 0xC7),
        TextTertiary: Rgb(0x9B, 0xA6, 0x9C), TextDisabled: Rgb(0x6D, 0x77, 0x6F),
        ControlBackground: Rgb(0x26, 0x2E, 0x28), ControlHover: Rgb(0x2E, 0x38, 0x31),
        ControlPressed: Rgb(0x38, 0x44, 0x3C), ControlDisabled: Rgb(0x1B, 0x21, 0x1C),
        Rail: Rgb(0x1B, 0x22, 0x1C), RailInk: Rgb(0xEF, 0xF4, 0xEF),
        Caption: Rgb(0x12, 0x17, 0x14), CaptionInk: Rgb(0xF0, 0xF4, 0xEF),
        NavSelected: Rgb(0x1E, 0x7A, 0x6C), NavSelectedInk: Rgb(0xFF, 0xFF, 0xFF),
        ArchiveIsAccent: false,
        Archive: Rgb(0x28, 0x30, 0x29), ArchiveInk: Rgb(0xF4, 0xF1, 0xE6),
        Check: Rgb(0x16, 0x33, 0x27), CheckInk: Rgb(0xD3, 0xEF, 0xDF),
        Assistant: Rgb(0x3A, 0x2E, 0x17), AssistantInk: Rgb(0xFA, 0xE7, 0xC6),
        CardRadius: new CornerRadius(10));

    // ════════════ 4.0 第三套工作室主题：邮局柜台（PostOffice） ════════════
    //
    // 邮局柜台材质层次：
    //   · 柜台纸 = 奶白（Card / Page 都比 Paper 略暖、略黄）；
    //   · 信格木 = 胡桃木深棕，只用在导航条与分拣格（Rail / NavSelected 的对比色）；
    //   · 铭牌 = 墨绿（NavSelected / Caption 底 + 奶白字，像邮政绿铭牌）；
    //   · 邮戳 = 朱砂红（StudioAccent 由 StudioThemeTokens 注入，这里不进 Workspace* 键）。
    //
    // 圆角 2：柜台是木作 + 纸标签，直角为主，只留一点点倒角，与 Paper(2) 一致、
    // 与 Desk(10) 明显不同。六个 Workspace 表面的对比度仍按 AppVisualThemeTests
    // 的断言取值（每个主题 × 明暗 × 强调色 ≥ 4.5:1）。

    private static ThemePalette PostOfficeLight() => new(
        Page: Rgb(0xF6, 0xF0, 0xE2), Card: Rgb(0xFF, 0xFC, 0xF3), CardStroke: Rgb(0xD9, 0xC6, 0xA4),
        Divider: Rgb(0xE9, 0xDF, 0xC8), Sunken: Rgb(0xF2, 0xE9, 0xD6),
        TextPrimary: Rgb(0x1F, 0x1A, 0x12), TextSecondary: Rgb(0x4B, 0x41, 0x2F),
        TextTertiary: Rgb(0x6E, 0x62, 0x49), TextDisabled: Rgb(0xA7, 0x9B, 0x84),
        ControlBackground: Rgb(0xFF, 0xFC, 0xF3), ControlHover: Rgb(0xF1, 0xE7, 0xD2),
        ControlPressed: Rgb(0xE6, 0xDA, 0xC0), ControlDisabled: Rgb(0xF4, 0xEE, 0xE0),
        Rail: Rgb(0x6B, 0x4A, 0x2B), RailInk: Rgb(0xF6, 0xE9, 0xC8),
        Caption: Rgb(0x1B, 0x3A, 0x31), CaptionInk: Rgb(0xF2, 0xE7, 0xCA),
        NavSelected: Rgb(0x1B, 0x3A, 0x31), NavSelectedInk: Rgb(0xF6, 0xE9, 0xC8),
        ArchiveIsAccent: false,
        Archive: Rgb(0xFF, 0xFC, 0xF3), ArchiveInk: Rgb(0x1F, 0x1A, 0x12),
        Check: Rgb(0xE8, 0xF2, 0xE6), CheckInk: Rgb(0x12, 0x3A, 0x24),
        Assistant: Rgb(0xFB, 0xF0, 0xD8), AssistantInk: Rgb(0x3E, 0x2C, 0x0A),
        CardRadius: new CornerRadius(2));

    private static ThemePalette PostOfficeDark() => new(
        Page: Rgb(0x16, 0x13, 0x0D), Card: Rgb(0x1F, 0x1A, 0x12), CardStroke: Rgb(0x4A, 0x3B, 0x26),
        Divider: Rgb(0x33, 0x2A, 0x1D), Sunken: Rgb(0x1C, 0x17, 0x10),
        TextPrimary: Rgb(0xF6, 0xF0, 0xE0), TextSecondary: Rgb(0xD3, 0xC7, 0xAE),
        TextTertiary: Rgb(0xA9, 0x9C, 0x81), TextDisabled: Rgb(0x7C, 0x71, 0x60),
        ControlBackground: Rgb(0x28, 0x22, 0x17), ControlHover: Rgb(0x33, 0x2B, 0x1D),
        ControlPressed: Rgb(0x40, 0x36, 0x24), ControlDisabled: Rgb(0x1E, 0x19, 0x12),
        Rail: Rgb(0x2A, 0x21, 0x16), RailInk: Rgb(0xF1, 0xE6, 0xC8),
        Caption: Rgb(0x12, 0x24, 0x1E), CaptionInk: Rgb(0xF1, 0xE6, 0xC8),
        NavSelected: Rgb(0xC2, 0x44, 0x3A), NavSelectedInk: Rgb(0xFF, 0xFF, 0xFF),
        ArchiveIsAccent: false,
        Archive: Rgb(0x2C, 0x25, 0x19), ArchiveInk: Rgb(0xF6, 0xF0, 0xE0),
        Check: Rgb(0x15, 0x30, 0x1F), CheckInk: Rgb(0xD3, 0xEF, 0xDD),
        Assistant: Rgb(0x38, 0x2C, 0x14), AssistantInk: Rgb(0xFA, 0xE7, 0xC4),
        CardRadius: new CornerRadius(2));

    private static Color Rgb(byte r, byte g, byte b) => Color.FromRgb(r, g, b);

    /// <summary>带透明度的色值（半透明卡片用；测试只比较 RGB，故不影响对比度断言）。</summary>
    private static Color Rgba(byte a, byte r, byte g, byte b) => Color.FromArgb(a, r, g, b);

    // ════════════ 3.7.4 霓虹液态玻璃材质 ════════════
    //
    //   · 圆角胶囊 / 圆角矩形本体是**半透明玻璃**：上缘提亮、下缘压暗、内圈一道反光；
    //   · 四周**双层亮边**：外层青紫扫光 + 内层 1px 白色高光；
    //   · 选中项额外一层**霓虹泛光**（深色主题青紫双色，浅色主题克制）；
    //   · 图标是同一套玻璃描边的立体符号，不是贴一张整图当假按钮。
    //
    // 这里**不新增 16 套手调色**，而是从既有 ThemePalette 推算 —— 保证
    // 「8 主题各自独立布局 + 同一材质语言」不会互相打架，也不会出现某套主题漏写材质键。
    private static class GlassKeys
    {
        internal const string Fill = "GlassButtonFillBrush";
        internal const string Edge = "GlassButtonEdgeBrush";
        internal const string Glow = "GlassButtonGlowBrush";
        internal const string Text = "GlassButtonTextBrush";
        internal const string TextDisabled = "GlassButtonTextDisabledBrush";
        internal const string Separator = "GlassButtonSeparatorBrush";

        internal const string NeonFill = "NeonButtonFillBrush";
        internal const string NeonInk = "NeonButtonInkBrush";
        internal const string NeonStroke = "NeonButtonStrokeBrush";
        internal const string NeonStrokeHover = "NeonButtonStrokeHoverBrush";
        internal const string NeonStrokePressed = "NeonButtonStrokePressedBrush";

        internal const string DangerFill = "GlassDangerFillBrush";
        internal const string DangerStroke = "GlassDangerStrokeBrush";

        // 标题栏三键：跟随当前主题的标题条墨色，不再写死 #373737（旧值在浅色主题上是黑块）
        internal const string CaptionHover = "GlassCaptionHoverBrush";
        internal const string CaptionPressed = "GlassCaptionPressedBrush";
        internal const string CaptionClose = "GlassCaptionCloseBrush";
    }

    /// <summary>由既有主题配色推算的玻璃材质取值（键 → 颜色）。</summary>
    private static Dictionary<string, Color> GlassPalette(ThemePalette p, bool isDark, Color accent)
    {
        // 浅色主题：玻璃底就是卡片表面，稍微压一点透明度，边线用主题描边；
        // 深色主题：玻璃底在页面与卡片之间取中间值，保证白色文字仍然清晰。
        var fill = isDark
            ? Mix(p.Page, p.Card, 0.55)
            : p.Card;

        // 亮边：深色用白，浅色用描边加深一点点（浅色上纯白亮边看不见）
        var edge = isDark ? LightInk : Mix(p.CardStroke, DarkInk, 0.35);

        // 青 / 紫霓虹是"材质的颜色"而不是"用户的强调色"：
        // 强调色只作为**暖侧**混入，保留用户在 AppAccentTheme 里的选择感。
        var neonCool = isDark
            ? Rgb(0x5A, 0xE8, 0xFF)
            : Mix(Rgb(0x19, 0x8F, 0xB8), p.Card, 0.30);
        var neonWarm = isDark
            ? Mix(Rgb(0x9B, 0x6B, 0xFF), accent, 0.25)
            : Mix(Rgb(0x6D, 0x3F, 0xC8), accent, 0.35);

        return new Dictionary<string, Color>
        {
            // 玻璃底：按钮本体
            [GlassKeys.Fill] = isDark ? Rgba(0xCC, fill.R, fill.G, fill.B) : Rgba(0xF2, fill.R, fill.G, fill.B),
            [GlassKeys.Edge] = edge,
            [GlassKeys.Glow] = neonCool,
            [GlassKeys.Text] = p.TextPrimary,
            [GlassKeys.TextDisabled] = p.TextDisabled,
            [GlassKeys.Separator] = p.Divider,

            [GlassKeys.NeonFill] = isDark
                ? Rgba(0xD9, Mix(p.Card, neonCool, 0.28).R, Mix(p.Card, neonCool, 0.28).G, Mix(p.Card, neonCool, 0.28).B)
                : Rgba(0xE6, Mix(p.Card, neonCool, 0.16).R, Mix(p.Card, neonCool, 0.16).G, Mix(p.Card, neonCool, 0.16).B),
            [GlassKeys.NeonInk] = isDark ? LightInk : Rgb(0x08, 0x1A, 0x2E),
            [GlassKeys.NeonStroke] = neonCool,
            [GlassKeys.NeonStrokeHover] = isDark ? Lighten(neonCool, 0.25) : Darken(neonCool, 0.12),
            [GlassKeys.NeonStrokePressed] = isDark ? Darken(neonWarm, 0.10) : Darken(neonWarm, 0.22),

            // 危险语义（取消 / 注销）：底仍走玻璃，但描边与文字保留红，绝不被霓虹改写成"可点主操作"
            [GlassKeys.DangerFill] = isDark
                ? Rgba(0xCC, Mix(p.Card, Rgb(0xB4, 0x23, 0x18), 0.34).R, Mix(p.Card, Rgb(0xB4, 0x23, 0x18), 0.34).G, Mix(p.Card, Rgb(0xB4, 0x23, 0x18), 0.34).B)
                : Rgba(0xF2, 0xFF, 0xFF, 0xFF),
            [GlassKeys.DangerStroke] = isDark ? Rgb(0xFF, 0x8F, 0x86) : Rgb(0xD9, 0x2D, 0x20),

            // 标题栏热区：标题条本身的墨色决定悬停提亮方向（深标题条提亮、浅标题条压暗），
            // 与主题的 Caption/CaptionInk 成对推算，浅色主题不会再出现黑块。
            [GlassKeys.CaptionHover] = p.CaptionInk.R + p.CaptionInk.G + p.CaptionInk.B > 384
                ? Rgba(0x2E, 0xFF, 0xFF, 0xFF)
                : Rgba(0x24, 0x00, 0x00, 0x00),
            [GlassKeys.CaptionPressed] = p.CaptionInk.R + p.CaptionInk.G + p.CaptionInk.B > 384
                ? Rgba(0x4D, 0xFF, 0xFF, 0xFF)
                : Rgba(0x3D, 0x00, 0x00, 0x00),
            [GlassKeys.CaptionClose] = Rgb(0xC4, 0x2B, 0x1C),
        };
    }

    /// <summary>把 9 套主题的玻璃材质键一次性写进 tokens / resources。</summary>
    private static void ApplyGlassPalette(ThemePalette p, bool isDark, Color accent, ResourceDictionary tokens, ResourceDictionary resources)
    {
        var glass = GlassPalette(p, isDark, accent);
        var neonCool = glass[GlassKeys.NeonStroke];
        var neonWarm = glass[GlassKeys.NeonStrokePressed];

        foreach (var (key, color) in glass)
        {
            Set(tokens, resources, key, color);
        }

        SetGradient(tokens, resources, GlassKeys.Fill, (Lift(glass[GlassKeys.Fill], 0.16), 0), (glass[GlassKeys.Fill], 1));
        SetGradient(tokens, resources, GlassKeys.Edge, (neonCool, 0), (neonWarm, 1));
        SetGradient(tokens, resources, GlassKeys.Glow, (neonCool, 0), (neonWarm, 1));
    }

    private static Color Mix(Color a, Color b, double ratio)
    {
        var t = Math.Clamp(ratio, 0, 1);
        return Color.FromArgb(
            (byte)Math.Round(a.A + ((b.A - a.A) * t)),
            (byte)Math.Round(a.R + ((b.R - a.R) * t)),
            (byte)Math.Round(a.G + ((b.G - a.G) * t)),
            (byte)Math.Round(a.B + ((b.B - a.B) * t)));
    }

    private static Color Lift(Color color, double amount) => Mix(color, Colors.White, amount);

    private static Color Lighten(Color color, double amount) => Mix(color, Colors.White, amount);

    private static Color Darken(Color color, double amount) => Mix(color, Colors.Black, amount);

    /// <summary>一套主题（含明暗）的完整取值。</summary>
    private sealed record ThemePalette(
        Color Page,
        Color Card,
        Color CardStroke,
        Color Divider,
        Color Sunken,
        Color TextPrimary,
        Color TextSecondary,
        Color TextTertiary,
        Color TextDisabled,
        Color ControlBackground,
        Color ControlHover,
        Color ControlPressed,
        Color ControlDisabled,
        Color Rail,
        Color RailInk,
        Color Caption,
        Color CaptionInk,
        Color NavSelected,
        Color NavSelectedInk,
        bool ArchiveIsAccent,
        Color Archive,
        Color ArchiveInk,
        Color Check,
        Color CheckInk,
        Color Assistant,
        Color AssistantInk,
        CornerRadius CardRadius);
}

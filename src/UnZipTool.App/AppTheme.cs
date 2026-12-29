using System.Windows;
using System.Windows.Media;
using ModernWpf;

namespace UnZipTool.App;

/// <summary>主题偏好。</summary>
public enum AppThemeMode
{
    /// <summary>跟随 Windows 设置。</summary>
    System,

    /// <summary>始终浅色。</summary>
    Light,

    /// <summary>始终深色。</summary>
    Dark,
}

/// <summary>
/// 浅色 / 深色两套语义画刷，以及切换逻辑。
///
/// ## 为什么要往 Application.Resources 顶层注入
///
/// 这些键与 ModernWpf 的主题字典同名。字典合并时**后加入的会覆盖先加入的**，
/// 而 <c>ui:ThemeResources</c> 会把主题字典插到列表末尾 —— 只靠
/// <c>Themes/DesignTokens.xaml</c> 无法保证生效。所以注入到顶层（查找优先级最高）。
///
/// ## 为什么要在代码里再写一遍色值
///
/// DesignTokens.xaml 里是**浅色**的静态定义（供设计期与 StaticResource 参照），
/// 这里的两套字典是运行期真正生效的值。改色时两处需同步 ——
/// 这是刻意接受的重复：XAML 里的 ThemeDictionaries 在编译型 XAML（BAML）中
/// 会让 x:Key 无法作为字典键，运行时报「ResourceDictionary 对象上缺少键值」。
/// </summary>
internal static class AppTheme
{
    internal static AppAccent CurrentAccent { get; set; } = AppAccent.Coral;
    internal static AppVisualTheme CurrentVisualTheme { get; set; } = AppVisualTheme.Minimal;
    internal static AppThemeMode CurrentMode { get; private set; } = AppThemeMode.Light;
    internal static bool CurrentIsDark { get; private set; }
    /// <summary>品牌强调色（浅色下使用）。</summary>
    public const string AccentColorHex = "#4C6EF5";

    /// <summary>品牌强调色（深色下要提亮，否则在深底上发闷）。</summary>
    private const string AccentColorDarkHex = "#7B93FF";

    /// <summary>浅色调色板。</summary>
    public static IReadOnlyDictionary<string, string> Light { get; } = new Dictionary<string, string>
    {
        // 容器
        ["ApplicationPageBackgroundThemeBrush"] = "#F5F4EF",
        ["CardBackgroundFillColorDefaultBrush"] = "#FFFFFF",
        ["CardStrokeColorDefaultBrush"] = "#A9A9A2",
        ["DividerStrokeColorDefaultBrush"] = "#F2F4F7",
        ["SurfaceSunkenBrush"] = "#F9FAFC",

        // 文字四级阶梯
        ["TextFillColorPrimaryBrush"] = "#151515",
        ["TextFillColorSecondaryBrush"] = "#475467",
        ["TextFillColorTertiaryBrush"] = "#667085",
        ["TextFillColorDisabledBrush"] = "#98A2B3",
        ["TextOnAccentBrush"] = "#FFFFFF",

        // 品牌强调色
        ["AccentSolidBrush"] = AccentColorHex,
        ["AccentHoverBrush"] = "#4263EB",
        ["AccentPressedBrush"] = "#3B5BDB",
        ["AccentTintBrush"] = "#EEF1FE",
        ["AccentTintBorderBrush"] = "#DCE3FD",
        ["FocusRingBrush"] = "#A9BAFB",

        // 语义状态
        ["SuccessBrush"] = "#067647",
        ["WarningBrush"] = "#B54708",
        ["DangerBrush"] = "#D92D20",
        ["WarningTextBrush"] = "#B25000",

        // 次要按钮四态
        ["SecondaryButtonBackground"] = "#FFFFFF",
        ["SecondaryButtonBackgroundHover"] = "#F2F4F7",
        ["SecondaryButtonBackgroundPressed"] = "#EAECF0",
        ["SecondaryButtonBackgroundDisabled"] = "#F7F8FA",
        ["SecondaryButtonBorder"] = "#B9B9B0",
        ["SecondaryButtonBorderHover"] = "#98A2B3",
        ["SecondaryButtonBorderDisabled"] = "#EAECF0",
        ["SecondaryButtonForeground"] = "#344054",
        ["SecondaryButtonForegroundDisabled"] = "#98A2B3",

        // 取消按钮（危险态）
        ["DangerButtonBackground"] = "#FFFFFF",
        ["DangerButtonBackgroundHover"] = "#FEF3F2",
        ["DangerButtonBackgroundPressed"] = "#FEE4E2",
        ["DangerButtonBorder"] = "#FDA29B",
        ["DangerButtonBorderHover"] = "#F97066",
        ["DangerButtonForeground"] = "#B42318",

        // 表格行态
        ["AltRowBrush"] = "#FBFCFE",
        ["RowHoverBrush"] = "#F5F7FE",
        ["RowSelectedBrush"] = "#EEF1FE",

        // 拖拽投放区
        ["HeroBackgroundBrush"] = "#F8FAFF",
        ["DragDashBrush"] = "#93A7F2",

        // 输入框控件级令牌
        ["TextControlBackground"] = "#FFFFFF",
        ["TextControlBackgroundPointerOver"] = "#FFFFFF",
        ["TextControlBackgroundFocused"] = "#FFFFFF",
        ["TextControlBackgroundDisabled"] = "#F7F8FA",
        ["TextControlBorderBrush"] = "#B9B9B0",
        ["TextControlBorderBrushPointerOver"] = "#98A2B3",
        ["TextControlBorderBrushFocused"] = "#4C6EF5",
        ["TextControlBorderBrushDisabled"] = "#EAECF0",
        ["TextControlForeground"] = "#151515",
        ["TextControlForegroundPointerOver"] = "#151515",
        ["TextControlForegroundFocused"] = "#151515",
        ["TextControlForegroundDisabled"] = "#98A2B3",
        ["TextControlPlaceholderForeground"] = "#98A2B3",
        ["TextControlPlaceholderForegroundPointerOver"] = "#98A2B3",
        ["TextControlPlaceholderForegroundFocused"] = "#98A2B3",

        // 进度条
        ["ProgressBarForegroundThemeBrush"] = AccentColorHex,
        ["ProgressBarTrackThemeBrush"] = "#EAECF0",
    };

    /// <summary>
    /// 深色调色板。
    ///
    /// 取值原则：
    /// · **不用纯黑**（#000）做背景 —— 与 OLED 无关，纯黑配白字对比度过高、久看刺眼，
    ///   主流深色方案都用 #1C~#28 这一档；
    /// · 强调色**提亮**（#4C6EF5 → #7B93FF）：同一个蓝在深底上会显得发闷、对比度不足；
    /// · 语义色同样提亮，否则"成功/警告/危险"在深底上会糊成一团。
    /// </summary>
    public static IReadOnlyDictionary<string, string> Dark { get; } = new Dictionary<string, string>
    {
        // 容器
        ["ApplicationPageBackgroundThemeBrush"] = "#1B1B1F",
        ["CardBackgroundFillColorDefaultBrush"] = "#26262B",
        ["CardStrokeColorDefaultBrush"] = "#3A3A42",
        ["DividerStrokeColorDefaultBrush"] = "#33333A",
        ["SurfaceSunkenBrush"] = "#202024",

        // 文字四级阶梯
        ["TextFillColorPrimaryBrush"] = "#F2F2F5",
        ["TextFillColorSecondaryBrush"] = "#C5C5CE",
        ["TextFillColorTertiaryBrush"] = "#9A9AA5",
        ["TextFillColorDisabledBrush"] = "#6B6B76",
        ["TextOnAccentBrush"] = "#FFFFFF",

        // 品牌强调色（提亮）
        ["AccentSolidBrush"] = AccentColorDarkHex,
        ["AccentHoverBrush"] = "#8FA4FF",
        ["AccentPressedBrush"] = "#6A82F0",
        ["AccentTintBrush"] = "#2A3350",
        ["AccentTintBorderBrush"] = "#3D4A70",
        ["FocusRingBrush"] = "#5C6FA8",

        // 语义状态（提亮）
        ["SuccessBrush"] = "#4ADE80",
        ["WarningBrush"] = "#FBBF24",
        ["DangerBrush"] = "#F87171",
        ["WarningTextBrush"] = "#F0A860",

        // 次要按钮四态
        ["SecondaryButtonBackground"] = "#2E2E34",
        ["SecondaryButtonBackgroundHover"] = "#3A3A42",
        ["SecondaryButtonBackgroundPressed"] = "#45454F",
        ["SecondaryButtonBackgroundDisabled"] = "#252529",
        ["SecondaryButtonBorder"] = "#4A4A55",
        ["SecondaryButtonBorderHover"] = "#6E6E7A",
        ["SecondaryButtonBorderDisabled"] = "#33333A",
        ["SecondaryButtonForeground"] = "#E4E4EA",
        ["SecondaryButtonForegroundDisabled"] = "#6B6B76",

        // 取消按钮（危险态）
        ["DangerButtonBackground"] = "#2E2E34",
        ["DangerButtonBackgroundHover"] = "#3D2A2A",
        ["DangerButtonBackgroundPressed"] = "#4A3030",
        ["DangerButtonBorder"] = "#7A4A46",
        ["DangerButtonBorderHover"] = "#A85A54",
        ["DangerButtonForeground"] = "#F87171",

        // 表格行态
        ["AltRowBrush"] = "#2A2A30",
        ["RowHoverBrush"] = "#31374D",
        ["RowSelectedBrush"] = "#2A3350",

        // 拖拽投放区
        ["HeroBackgroundBrush"] = "#242A40",
        ["DragDashBrush"] = "#5A6BA8",

        // 输入框控件级令牌
        ["TextControlBackground"] = "#2E2E34",
        ["TextControlBackgroundPointerOver"] = "#33333A",
        ["TextControlBackgroundFocused"] = "#2E2E34",
        ["TextControlBackgroundDisabled"] = "#252529",
        ["TextControlBorderBrush"] = "#4A4A55",
        ["TextControlBorderBrushPointerOver"] = "#6E6E7A",
        ["TextControlBorderBrushFocused"] = AccentColorDarkHex,
        ["TextControlBorderBrushDisabled"] = "#33333A",
        ["TextControlForeground"] = "#F2F2F5",
        ["TextControlForegroundPointerOver"] = "#F2F2F5",
        ["TextControlForegroundFocused"] = "#F2F2F5",
        ["TextControlForegroundDisabled"] = "#6B6B76",
        ["TextControlPlaceholderForeground"] = "#7A7A85",
        ["TextControlPlaceholderForegroundPointerOver"] = "#7A7A85",
        ["TextControlPlaceholderForegroundFocused"] = "#7A7A85",

        // 进度条
        ["ProgressBarForegroundThemeBrush"] = AccentColorDarkHex,
        ["ProgressBarTrackThemeBrush"] = "#3A3A42",
    };

    /// <summary>
    /// 应用主题：切换 ModernWpf 的控件主题，并把对应调色板注入资源。
    /// </summary>
    /// <param name="mode">主题偏好。</param>
    /// <param name="tokens">DesignTokens 字典（同步写入，供 StaticResource 参照）。</param>
    /// <param name="appResources">应用级资源（顶层注入，保证优先级最高）。</param>
    public static void Apply(AppThemeMode mode, ResourceDictionary tokens, ResourceDictionary appResources)
    {
        CurrentMode = mode;
        ArgumentNullException.ThrowIfNull(tokens);
        ArgumentNullException.ThrowIfNull(appResources);

        // ① ModernWpf 自己的控件样式（滚动条、下拉、复选框……）
        ThemeManager.Current.ApplicationTheme = mode switch
        {
            AppThemeMode.Light => ApplicationTheme.Light,
            AppThemeMode.Dark => ApplicationTheme.Dark,

            // 跟随系统时传 null —— ModernWpf 会去读 Windows 的个性化设置
            _ => null,
        };

        // ② 强调色也随主题走：同一种蓝在深底上需要提亮
        var isDark = ResolveEffectiveTheme(mode) == ApplicationTheme.Dark;
        CurrentIsDark = isDark;
        var accentHex = CurrentVisualTheme == AppVisualTheme.Minimal
            ? isDark ? "#7C89FF" : "#3D4EFF"
            : AppAccentTheme.ColorHex(CurrentAccent);
        ThemeManager.Current.AccentColor = (Color)ColorConverter.ConvertFromString(accentHex);

        // ③ 注入语义画刷
        var palette = isDark ? Dark : Light;

        foreach (var (key, hex) in palette)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze();

            tokens[key] = brush;
            appResources[key] = brush;
        }
        AppAccentTheme.Apply(CurrentAccent, isDark, tokens, appResources);
        foreach (var (key, hex) in new Dictionary<string,string>
        {
            ["EditorialInkBrush"] = "#151515", ["EditorialWhiteBrush"] = "#FFFFFF",
            ["EditorialLineBrush"] = isDark ? "#595953" : "#888880",
        })
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze(); tokens[key] = brush; appResources[key] = brush;
        }
        AppVisualThemePalette.Apply(CurrentVisualTheme, isDark, tokens, appResources);
        ThemeSurfaces.Apply(CurrentVisualTheme, isDark, tokens, appResources);
    }

    /// <summary>
    /// 把「跟随系统」解析成实际生效的明暗。
    ///
    /// 需要在主题切换前判断，所以直接读注册表而不是问 ThemeManager ——
    /// ThemeManager 的值在我们设置之前还是旧的。
    /// </summary>
    private static ApplicationTheme ResolveEffectiveTheme(AppThemeMode mode) => mode switch
    {
        AppThemeMode.Light => ApplicationTheme.Light,
        AppThemeMode.Dark => ApplicationTheme.Dark,
        _ => IsSystemDark() ? ApplicationTheme.Dark : ApplicationTheme.Light,
    };

    /// <summary>读 Windows 的浅色/深色偏好（AppsUseLightTheme：0 = 深色）。</summary>
    public static bool IsSystemDark()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");

            return key?.GetValue("AppsUseLightTheme") is int value && value == 0;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}

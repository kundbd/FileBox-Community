using System.Windows;
using System.Windows.Media;

namespace UnZipTool.App;

/// <summary>可选的品牌强调色。</summary>
public enum AppAccent
{
    /// <summary>珊瑚红（默认）。</summary>
    Coral,

    /// <summary>品牌蓝。</summary>
    Blue,

    /// <summary>琥珀黄。</summary>
    Yellow,

    /// <summary>青绿。</summary>
    Mint,

    /// <summary>紫罗兰。</summary>
    Purple,

    Brick,
}

/// <summary>
/// 强调色配色模块：按选中的 <see cref="AppAccent"/> 生成一整套语义画刷，
/// 并同时注入 DesignTokens 字典与应用级资源（与 <see cref="AppTheme"/> 的注入方式一致，
/// 同一组键写两遍 —— 顶层注入保证优先级最高，tokens 供 StaticResource 参照）。
///
/// ## 取值原则
///
/// · 画刷一律 <c>Freeze()</c>：配色是常量，冻结后既省内存又允许跨线程共享；
/// · 浅色一侧的叠色底色用**暖白**（#FFFCF7）而不是纯白，避免大面积纯白的冷硬感；
/// · 深色一侧的叠色底色取自深色页面 / 卡片色，保证"淡淡的品牌色"在深底上不发灰、
///   也不因为混白而变成脏色；
/// · 主按钮前景按色相决定（详见 <see cref="UseDarkInk"/>）：珊瑚 / 黄 / 青绿亮度高，
///   配 <c>#151515</c> 深墨；蓝 / 紫亮度低，配白色。两种明暗主题下都保持这一对搭配，
///   对比度才不会随主题翻转而失效；
/// · <c>EditorialAccentBrush</c> 始终等于原始主色，不做明暗偏移 —— 任何时刻
///   <see cref="ColorHex"/> 返回的值与实际渲染值一致。
/// </summary>
internal static class AppAccentTheme
{
    private const string CoralHex = "#FF6454";
    private const string BlueHex = "#2563EB";
    private const string YellowHex = "#F4C542";
    private const string MintHex = "#29BDA4";
    private const string PurpleHex = "#8050CD";
    private const string BrickHex = "#B23A2C";

    /// <summary>高亮度主色（珊瑚 / 黄 / 青绿）上的前景深墨。</summary>
    private const string DarkInkHex = "#151515";

    /// <summary>低亮度主色（蓝 / 紫）上的前景白。</summary>
    private const string LightInkHex = "#FFFFFF";

    /// <summary>浅色主题的暖白底色（代替纯白，降低冷硬感）。</summary>
    private static readonly Color WarmWhite = Color.FromRgb(0xFF, 0xFC, 0xF7);

    /// <summary>深色主题页面底色（与 AppTheme.Dark 的 ApplicationPageBackgroundThemeBrush 一致）。</summary>
    private static readonly Color DarkPage = Color.FromRgb(0x1B, 0x1B, 0x1F);

    /// <summary>深色主题卡片底色（与 AppTheme.Dark 的 CardBackgroundFillColorDefaultBrush 一致）。</summary>
    private static readonly Color DarkCard = Color.FromRgb(0x26, 0x26, 0x2B);

    /// <summary>
    /// 取强调色的规范十六进制值（<c>#RRGGBB</c>，可直接交给 <c>ColorConverter</c>）。
    /// 非法枚举值回退到 <see cref="AppAccent.Coral"/>。
    /// </summary>
    /// <param name="accent">强调色。</param>
    /// <returns>形如 <c>#FF6454</c> 的色值。</returns>
    public static string ColorHex(AppAccent accent) => accent switch
    {
        AppAccent.Blue => BlueHex,
        AppAccent.Yellow => YellowHex,
        AppAccent.Mint => MintHex,
        AppAccent.Purple => PurpleHex,
        AppAccent.Brick => BrickHex,
        AppAccent.Coral => CoralHex,

        // 未定义（含强转出来的越界值）一律当珊瑚处理，避免抛出异常或渲染成透明
        _ => CoralHex,
    };

    public static string DisplayName(AppAccent accent) => accent switch
    {
        AppAccent.Blue => "晴空蓝",
        AppAccent.Yellow => "明亮黄",
        AppAccent.Mint => "青绿",
        AppAccent.Purple => "紫色",
        AppAccent.Brick => "朱砂红",
        _ => "珊瑚橙",
    };

    /// <summary>
    /// 应用强调色：生成一整套冻结画刷并注入两个字典。
    ///
    /// 调用顺序上应放在 <see cref="AppTheme"/> 的基色调色板之后 ——
    /// 这里的键与基色同键，后写入的覆盖先写入的，强调色才能真正生效。
    /// </summary>
    /// <param name="accent">强调色；非法值回退珊瑚。</param>
    /// <param name="isDark">当前是否深色主题。</param>
    /// <param name="tokens">DesignTokens 字典（同步写入，供 StaticResource 参照）。</param>
    /// <param name="appResources">应用级资源（顶层注入，保证优先级最高）。</param>
    public static void Apply(AppAccent accent, bool isDark, ResourceDictionary tokens, ResourceDictionary appResources)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        ArgumentNullException.ThrowIfNull(appResources);

        if (!Enum.IsDefined(typeof(AppAccent), accent))
        {
            accent = AppAccent.Coral;
        }

        var baseColor = Parse(ColorHex(accent));
        var ink = Parse(UseDarkInk(accent) ? DarkInkHex : LightInkHex);

        // 叠色底色：浅色走暖白，深色走卡片灰。同一个主色在两套底色上都要"淡而可辨"。
        var canvas = isDark ? DarkCard : WarmWhite;

        // 悬停 / 按下：浅色下压暗（白底上再亮就看不见了），深色下提亮（深底上再暗就糊了）。
        var hover = Blend(baseColor, Colors.Black, UseDarkInk(accent) ? 0.08 : 0.07);
        var pressed = Blend(baseColor, Colors.Black, UseDarkInk(accent) ? 0.12 : 0.20);

        // 大面积浅底 / 描边：主色只占一成左右，深色一侧保留两成，否则深底上等于没有颜色。
        var tint = Blend(baseColor, canvas, isDark ? 0.82 : 0.88);
        var tintBorder = Blend(baseColor, canvas, isDark ? 0.55 : 0.68);

        // 焦点环与输入框聚焦描边：深色下需要比主色更亮才看得出来。
        var focusRing = Blend(baseColor, isDark ? DarkPage : WarmWhite, isDark ? 0.35 : 0.50);
        var borderFocused = isDark ? Blend(baseColor, Colors.White, 0.18) : baseColor;
        var progress = isDark ? Blend(baseColor, Colors.White, 0.15) : baseColor;

        Set(tokens, appResources, "AccentSolidBrush", baseColor);
        Set(tokens, appResources, "AccentHoverBrush", hover);
        Set(tokens, appResources, "AccentPressedBrush", pressed);
        Set(tokens, appResources, "AccentTintBrush", tint);
        Set(tokens, appResources, "AccentTintBorderBrush", tintBorder);
        Set(tokens, appResources, "FocusRingBrush", focusRing);
        Set(tokens, appResources, "TextOnAccentBrush", ink);
        Set(tokens, appResources, "TextControlBorderBrushFocused", borderFocused);
        Set(tokens, appResources, "ProgressBarForegroundThemeBrush", progress);

        Set(tokens, appResources, "RowSelectedBrush", tint);
        Set(tokens, appResources, "RowHoverBrush", Blend(baseColor, canvas, isDark ? 0.88 : 0.93));
        Set(tokens, appResources, "HeroBackgroundBrush", Blend(baseColor, isDark ? DarkPage : WarmWhite, isDark ? 0.88 : 0.955));
        Set(tokens, appResources, "DragDashBrush", Blend(baseColor, isDark ? DarkPage : WarmWhite, isDark ? 0.30 : 0.42));

        // 编辑风（Editorial）主色：原样输出，保证 ColorHex 与实际渲染值一致。
        Set(tokens, appResources, "EditorialAccentBrush", baseColor);
        Set(tokens, appResources, "EditorialAccentInkBrush", ink);
        Set(tokens, appResources, "AccentTextBrush", Blend(baseColor, isDark ? Colors.White : Colors.Black, isDark ? 0.35 : 0.45));
    }

    /// <summary>
    /// 主色上的前景是否用深墨。珊瑚 / 黄 / 青绿亮度高 → 深墨；
    /// 蓝 / 紫亮度低 → 白。深色主题沿用同一判断，保证按钮文字始终压在对比度好的一侧。
    /// </summary>
    private static bool UseDarkInk(AppAccent accent) => accent switch
    {
        AppAccent.Blue or AppAccent.Purple or AppAccent.Brick => false,
        _ => true,
    };

    /// <summary>解析 <c>#RRGGBB</c> 色值。</summary>
    private static Color Parse(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    /// <summary>按 <paramref name="amount"/> 比例从 <paramref name="from"/> 混向 <paramref name="to"/>（0 = 原色，1 = 目标色）。</summary>
    private static Color Blend(Color from, Color to, double amount)
    {
        amount = Math.Clamp(amount, 0d, 1d);

        return Color.FromRgb(
            Mix(from.R, to.R, amount),
            Mix(from.G, to.G, amount),
            Mix(from.B, to.B, amount));
    }

    private static byte Mix(byte from, byte to, double amount) =>
        (byte)Math.Round(from + ((to - from) * amount), MidpointRounding.AwayFromZero);

    /// <summary>写入并冻结画刷：同一实例注入两个字典，冻结后不可变，可安全共享。</summary>
    private static void Set(ResourceDictionary tokens, ResourceDictionary appResources, string key, Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();

        tokens[key] = brush;
        appResources[key] = brush;
    }
}

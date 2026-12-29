using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace UnZipTool.App;

public partial class MainWindow
{
    /// <summary>
    /// 工作室主题的布局入口（由 <see cref="ApplyVisualLayout"/> 调用）。
    ///
    /// ① 先注入本主题的材质令牌（任何尺寸都要有，含窄屏回退与压缩 / 转换模式）；
    /// ② 再改造导航族（Paper 顶部横导航 / Desk 左侧文件夹标签）；
    /// ③ 解压模式下把真实控件重挂到本主题的宿主网格上（可逆）。
    /// </summary>
    private void ApplyStudioLayout()
    {
        if (!IsStudioTheme) return;

        var narrow = StudioNarrow;
        ApplyStudioSurfaces();

        if (VisualTheme == AppVisualTheme.Paper)
        {
            ApplyPaperStudioLayout(narrow);
        }
        else if (VisualTheme == AppVisualTheme.PostOffice)
        {
            ApplyPostOfficeLayout(narrow);
        }
        else
        {
            ApplyDeskLayout(narrow);
        }
        ApplyStudioPolish();
    }

    // ───────────────────────── 材质令牌 ─────────────────────────

    /// <summary>
    /// 给两套工作室主题注入自己的材质令牌（`Studio*`）。
    ///
    /// 写进 `Application.Resources`（顶层，压过 ModernWpf 主题字典）与 DesignTokens 字典，
    /// 与 `AppTheme` / `AppVisualThemePalette` 的注入方式一致。切走主题时
    /// `_referenceUndo` 会把这一批键删掉，不会给别的主题留下"工作室残留"。
    /// </summary>
    private void ApplyStudioSurfaces()
    {
        if (Application.Current is null || Resources.Contains(StudioAccentKey))
        {
            // 同一主题重复调用：令牌已经在位，不重复登记撤销。
            return;
        }

        var palette = VisualTheme switch
        {
            AppVisualTheme.Paper => IsDarkPaletteActive() ? PaperStudioDark() : PaperStudioLight(),
            AppVisualTheme.PostOffice => IsDarkPaletteActive() ? PostOfficeStudioDark() : PostOfficeStudioLight(),
            _ => IsDarkPaletteActive() ? DeskStudioDark() : DeskStudioLight(),
        };

        foreach (var (key, color) in palette)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            Resources[key] = brush;
        }

        _referenceUndo.Add(() =>
        {
            foreach (var key in StudioBrushKeys)
            {
                Resources.Remove(key);
            }
        });
    }

    /// <summary>
    /// 当前生效的明暗：读**已注入**的页面底色亮度，而不是重新判断用户设置。
    ///
    /// 这样「跟随系统」也能正确取到（AppTheme.Apply 已把 System 解析成实际色值），
    /// 也不会出现"令牌说深色、调色板是浅色"的错配。
    /// </summary>
    private bool IsDarkPaletteActive()
    {
        if (TryFindResource("ApplicationPageBackgroundThemeBrush") is not SolidColorBrush page)
        {
            return false;
        }

        var color = page.Color;
        var luma = (0.2126 * color.R) + (0.7152 * color.G) + (0.0722 * color.B);
        return luma < 128;
    }

    // ── 纸张工作室：米白纸 + 墨黑线 + 朱砂红 ──

    private static Dictionary<string, Color> PaperStudioLight() => new()
    {
        [StudioAccentKey] = Rgb(0xB2, 0x3A, 0x2C),
        [StudioAccentHoverKey] = Rgb(0x9E, 0x30, 0x26),
        [StudioAccentPressedKey] = Rgb(0x87, 0x27, 0x1F),
        [StudioPaperLineKey] = Rgb(0xD8, 0xCF, 0xBB),
        [StudioPaperHoverKey] = Rgb(0xF1, 0xEA, 0xD9),
        [StudioPaperPanelKey] = Rgb(0xFF, 0xFD, 0xF7),
        [StudioPaperInkKey] = Rgb(0x1A, 0x16, 0x10),
        [StudioRailTabKey] = Rgb(0xE8, 0xDE, 0xC8),
        [StudioRailTabInkKey] = Rgb(0x2A, 0x23, 0x18),
    };

    private static Dictionary<string, Color> PaperStudioDark() => new()
    {
        [StudioAccentKey] = Rgb(0xC2, 0x4A, 0x3A),
        [StudioAccentHoverKey] = Rgb(0xD3, 0x5B, 0x4A),
        [StudioAccentPressedKey] = Rgb(0x9E, 0x30, 0x26),
        [StudioPaperLineKey] = Rgb(0x46, 0x3E, 0x30),
        [StudioPaperHoverKey] = Rgb(0x35, 0x2E, 0x23),
        [StudioPaperPanelKey] = Rgb(0x27, 0x22, 0x1A),
        [StudioPaperInkKey] = Rgb(0xF5, 0xF0, 0xE4),
        [StudioRailTabKey] = Rgb(0x33, 0x2C, 0x22),
        [StudioRailTabInkKey] = Rgb(0xF2, 0xEC, 0xE0),
    };

    // ── 桌面文件场景：浅灰绿桌面 + 奶油纸 + 深青绿 ──

    private static Dictionary<string, Color> DeskStudioLight() => new()
    {
        [StudioAccentKey] = Rgb(0x14, 0x5A, 0x50),
        [StudioAccentHoverKey] = Rgb(0x0F, 0x46, 0x3F),
        [StudioAccentPressedKey] = Rgb(0x0B, 0x35, 0x30),
        [StudioPaperLineKey] = Rgb(0xD9, 0xD2, 0xBE),
        [StudioPaperHoverKey] = Rgb(0xF3, 0xEE, 0xDD),
        [StudioPaperPanelKey] = Rgb(0xFD, 0xFA, 0xF1),
        [StudioPaperInkKey] = Rgb(0x1C, 0x22, 0x1D),
        [StudioRailTabKey] = Rgb(0xD8, 0xE2, 0xD4),
        [StudioRailTabInkKey] = Rgb(0x1E, 0x28, 0x20),
    };

    private static Dictionary<string, Color> DeskStudioDark() => new()
    {
        [StudioAccentKey] = Rgb(0x1E, 0x7A, 0x6C),
        [StudioAccentHoverKey] = Rgb(0x27, 0x93, 0x83),
        [StudioAccentPressedKey] = Rgb(0x14, 0x5A, 0x50),
        [StudioPaperLineKey] = Rgb(0x3E, 0x49, 0x40),
        [StudioPaperHoverKey] = Rgb(0x2A, 0x33, 0x2C),
        [StudioPaperPanelKey] = Rgb(0x22, 0x2A, 0x24),
        [StudioPaperInkKey] = Rgb(0xF2, 0xF6, 0xF2),
        [StudioRailTabKey] = Rgb(0x26, 0x30, 0x29),
        [StudioRailTabInkKey] = Rgb(0xEF, 0xF4, 0xEF),
    };

    private static Color Rgb(byte r, byte g, byte b) => Color.FromRgb(r, g, b);

    // ── 邮局柜台：奶白柜台纸 + 胡桃木信格 + 墨绿铭牌 + 朱砂邮戳 ──
    //
    // 取值与 AppVisualThemePalette.PostOfficeLight/Dark 一一对应：
    // StudioPaperLine ↔ CardStroke、StudioPaperHover ↔ ControlHover、
    // StudioPaperPanel ↔ Card、StudioPaperInk ↔ TextPrimary、
    // StudioRailTab ↔ WorkspaceRailBrush、StudioRailTabInk ↔ WorkspaceRailInk。
    // 于是主窗口（本字典）与独立子窗口（StudioThemeTokens 注入的应用级令牌）颜色一致。

    private static Dictionary<string, Color> PostOfficeStudioLight() => new()
    {
        [StudioAccentKey] = Rgb(0xA8, 0x28, 0x1F),
        [StudioAccentHoverKey] = Rgb(0x8F, 0x20, 0x19),
        [StudioAccentPressedKey] = Rgb(0x76, 0x18, 0x12),
        [StudioPaperLineKey] = Rgb(0xD9, 0xC6, 0xA4),
        [StudioPaperHoverKey] = Rgb(0xF1, 0xE7, 0xD2),
        [StudioPaperPanelKey] = Rgb(0xFF, 0xFC, 0xF3),
        [StudioPaperInkKey] = Rgb(0x1F, 0x1A, 0x12),
        [StudioRailTabKey] = Rgb(0x6B, 0x4A, 0x2B),
        [StudioRailTabInkKey] = Rgb(0xF6, 0xE9, 0xC8),
    };

    private static Dictionary<string, Color> PostOfficeStudioDark() => new()
    {
        [StudioAccentKey] = Rgb(0xC2, 0x44, 0x3A),
        [StudioAccentHoverKey] = Rgb(0xD2, 0x5A, 0x4C),
        [StudioAccentPressedKey] = Rgb(0xA8, 0x28, 0x1F),
        [StudioPaperLineKey] = Rgb(0x4A, 0x3B, 0x26),
        [StudioPaperHoverKey] = Rgb(0x33, 0x2B, 0x1D),
        [StudioPaperPanelKey] = Rgb(0x1F, 0x1A, 0x12),
        [StudioPaperInkKey] = Rgb(0xF6, 0xF0, 0xE0),
        [StudioRailTabKey] = Rgb(0x2A, 0x21, 0x16),
        [StudioRailTabInkKey] = Rgb(0xF1, 0xE6, 0xC8),
    };
}

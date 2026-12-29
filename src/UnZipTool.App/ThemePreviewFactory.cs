using System.Windows;
using System.Windows.Media;

namespace UnZipTool.App;

internal static class ThemePreviewFactory
{
    /// <summary>预览画布逻辑尺寸（等比缩放到卡片里）。</summary>
    private const double Width = 320;

    private const double Height = 180;

    private static readonly Dictionary<(AppVisualTheme Theme, bool Dark), DrawingImage> Cache = [];

    /// <summary>取主题预览图（同一主题 + 明暗只会绘制一次）。</summary>
    internal static DrawingImage Create(AppVisualTheme theme, bool dark)
    {
        var key = (theme, dark);
        lock (Cache)
        {
            if (Cache.TryGetValue(key, out var cached))
            {
                return cached;
            }

            var image = Draw(theme, dark);
            Cache[key] = image;
            return image;
        }
    }

    /// <summary>主题预览默认取的明暗（深色主题族用深色预览，其余用浅色）。</summary>
    internal static DrawingImage Create(AppVisualTheme theme) => Create(theme, ThemeCatalog.For(theme).PreviewIsDark);

    private static DrawingImage Draw(AppVisualTheme theme, bool dark)
    {
        var c = ReadPalette(theme, dark);
        var group = new DrawingGroup();
        // ① 页面底
        group.Children.Add(Rect(0, 0, Width, Height, c.Page));

        // ② 结构：导航 / 投放 / 两张卡 / 文件表 / 输出——按布局族摆放
        switch (ThemeCatalog.LayoutOf(theme))
        {
            case ThemeLayoutKind.OrbitDock:
                group.Children.Add(Circle(72, 61, 46, c.Archive, c.NavSelected));
                group.Children.Add(Circle(72, 61, 38, c.Card, c.Stroke));
                group.Children.Add(Rect(54, 70, 36, 10, c.NavSelected));
                group.Children.Add(Rect(142, 24, 164, 34, c.Check, c.Stroke));
                group.Children.Add(Rect(142, 66, 164, 34, c.Assistant, c.Stroke));
                group.Children.Add(Rect(12, 109, 193, 46, c.Card, c.Stroke));
                group.Children.Add(Rect(214, 109, 92, 26, c.Archive, c.Stroke));
                group.Children.Add(Rect(214, 141, 92, 14, c.NavSelected));
                group.Children.Add(Dock(64, 161, 192, 14, c.Rail, c.Stroke));
                break;

            case ThemeLayoutKind.BottomGlassDock:
                group.Children.Add(Rect(16, 24, 140, 73, c.Archive, c.Stroke, -6));
                group.Children.Add(Rect(44, 38, 20, 24, Color.FromRgb(0x3B, 0x82, 0xF6)));
                group.Children.Add(Rect(72, 34, 20, 24, Color.FromRgb(0x8B, 0x5C, 0xF6)));
                group.Children.Add(Rect(100, 40, 20, 24, Color.FromRgb(0xF9, 0x78, 0x1E)));
                group.Children.Add(Rect(179, 24, 127, 30, c.Check, c.Stroke));
                group.Children.Add(Rect(179, 62, 127, 30, c.Assistant, c.Stroke));
                group.Children.Add(Rect(16, 107, 190, 47, c.Card, c.Stroke));
                group.Children.Add(Rect(214, 107, 92, 27, c.Archive, c.Stroke));
                group.Children.Add(Rect(214, 141, 92, 13, c.NavSelected));
                group.Children.Add(Dock(52, 160, 216, 16, c.Rail, c.Stroke));
                break;

            case ThemeLayoutKind.TopBarForge:
                group.Children.Add(Rect(0, 0, Width, 30, c.Rail));
                group.Children.Add(NavItems(14, 9, 52, 12, c.NavSelected, 4, horizontal: true));
                group.Children.Add(Rect(20, 44, 280, 34, c.Archive, c.Stroke));
                group.Children.Add(Rect(20, 92, 88, 44, c.Check, c.Stroke));
                group.Children.Add(Rect(116, 92, 88, 44, c.Assistant, c.Stroke));
                group.Children.Add(Rect(20, 144, 176, 26, c.Card, c.Stroke));
                group.Children.Add(Rect(212, 92, 88, 44, c.Archive, c.Stroke));
                group.Children.Add(Rect(212, 144, 88, 18, c.NavSelected));
                break;

            case ThemeLayoutKind.FloatingDockNebula:
                group.Children.Add(Rect(18, 16, 148, 80, c.Archive, c.Stroke, -6));
                group.Children.Add(Rect(180, 18, 122, 38, c.Check, c.Stroke));
                group.Children.Add(Rect(180, 62, 122, 38, c.Assistant, c.Stroke));
                group.Children.Add(Rect(64, 112, 176, 44, c.Card, c.Stroke));
                group.Children.Add(Rect(248, 108, 60, 34, c.Archive, c.Stroke));
                group.Children.Add(Rect(248, 148, 60, 14, c.NavSelected));
                group.Children.Add(Dock(96, 160, 128, 16, c.Rail, c.Stroke));
                break;

            case ThemeLayoutKind.CompactSidebar:
                var blue = dark ? Color.FromRgb(124, 137, 255) : Color.FromRgb(61, 78, 255);
                var line = dark ? Color.FromRgb(78, 80, 92) : Color.FromRgb(205, 210, 220);
                group.Children.Add(Rect(0, 0, Width, Height, c.Page, line));
                group.Children.Add(Rect(31, 9, 1, Height - 9, line));
                group.Children.Add(Rect(5, 18, 20, 15, c.Page, blue));
                for (var i = 0; i < 6; i++)
                    group.Children.Add(Rect(10, 41 + i * 17, 10, 8, line));
                group.Children.Add(Rect(44, 20, 60, 6, c.Text));
                group.Children.Add(Rect(44, 38, 264, 22, c.Page, line));
                group.Children.Add(Rect(44, 70, 196, 4, line));
                group.Children.Add(Rect(250, 67, 58, 10, c.Page, blue));
                for (var i = 0; i < 4; i++)
                    group.Children.Add(Rect(44, 90 + i * 15, 264, 2, line));
                group.Children.Add(Rect(44, 154, 156, 4, line));
                group.Children.Add(Rect(248, 148, 60, 18, blue));
                break;

            case ThemeLayoutKind.PaperStudio:
                group.Children.Add(Rect(0, 9, Width, 22, c.Rail));
                group.Children.Add(Rect(11, 39, 57, 46, c.NavSelected));
                group.Children.Add(Rect(11, 92, 57, 38, c.Card, c.Stroke));
                group.Children.Add(Rect(80, 40, 75, 7, c.Text));
                group.Children.Add(Rect(80, 57, 152, 72, c.Card, c.Stroke));
                group.Children.Add(Rect(80, 137, 72, 32, c.Check, c.Stroke));
                group.Children.Add(Rect(160, 137, 72, 32, c.Assistant, c.Stroke));
                group.Children.Add(Rect(242, 39, 68, 62, c.Archive, c.Stroke));
                group.Children.Add(Rect(242, 151, 68, 18, c.NavSelected));
                break;

            case ThemeLayoutKind.DeskScene:
                group.Children.Add(Rect(48, 14, 180, 22, Color.FromRgb(199, 164, 112)));
                group.Children.Add(Rect(52, 18, 172, 14, c.Card));
                var tabs = new[] { c.NavSelected, Color.FromRgb(225, 195, 153), Color.FromRgb(218, 170, 164),
                    Color.FromRgb(189, 208, 167), Color.FromRgb(168, 203, 199), Color.FromRgb(205, 184, 216) };
                for (var i = 0; i < tabs.Length; i++)
                    group.Children.Add(Rect(6, 45 + 17 * i, 44, 15, tabs[i], c.Stroke));
                group.Children.Add(Rect(47, 44, 181, 88, c.Card, c.Stroke));
                group.Children.Add(Rect(47, 140, 86, 28, c.Check, c.Stroke));
                group.Children.Add(Rect(141, 140, 87, 28, c.Assistant, c.Stroke));
                group.Children.Add(Rect(237, 44, 76, 64, c.Card, c.Stroke));
                group.Children.Add(Rect(237, 151, 76, 17, c.NavSelected));
                break;

            case ThemeLayoutKind.PostOfficeCounter:
                group.Children.Add(Rect(0, 0, Width, 30, c.Rail));
                for (var slot = 0; slot < 7; slot++)
                    group.Children.Add(Rect(8 + (slot * 43.5), 10, 39, 16, slot == 0 ? c.NavSelected : c.Card));
                group.Children.Add(Rect(14, 39, 70, 7, c.Text));
                group.Children.Add(Circle(292, 42, 8, c.Page, Color.FromRgb(189, 52, 36)));
                group.Children.Add(Rect(12, 54, 296, 44, c.Rail));
                group.Children.Add(Rect(15, 57, 140, 38, c.Archive));
                group.Children.Add(Rect(158, 57, 72, 38, c.Check));
                group.Children.Add(Rect(233, 57, 72, 38, c.Assistant));
                group.Children.Add(Rect(12, 106, 210, 48, c.Card, c.Stroke));
                group.Children.Add(Rect(228, 106, 80, 48, c.Card, c.Stroke));
                group.Children.Add(Rect(248, 160, 60, 14, Color.FromRgb(170, 49, 35)));
                break;

            case ThemeLayoutKind.Classic when theme == AppVisualTheme.Space:
                group.Children.Add(Rect(35, 42, 127, 66, c.Card, c.Stroke, -11));
                group.Children.Add(Rect(71, 28, 22, 24, Color.FromRgb(53, 137, 250), null, -12));
                group.Children.Add(Rect(97, 23, 22, 24, Color.FromRgb(142, 97, 242), null, -5));
                group.Children.Add(Rect(123, 27, 22, 24, Color.FromRgb(247, 145, 53), null, 5));
                group.Children.Add(Rect(176, 23, 60, 52, c.Check, c.Stroke, -5));
                group.Children.Add(Rect(244, 26, 60, 52, c.Assistant, c.Stroke, 3));
                group.Children.Add(Rect(105, 97, 134, 59, c.Card, c.Stroke, -3));
                group.Children.Add(Rect(245, 88, 60, 44, c.Card, c.Stroke, 3));
                group.Children.Add(Rect(246, 142, 60, 14, Color.FromRgb(53, 104, 230), null, 3));
                group.Children.Add(Dock(88, 162, 144, 14, c.Rail, c.Stroke));
                break;

            default:
            {
                // Classic：旧主题沿用 3.6 的构图（Screen 是顶部横导航，其余是左竖栏）
                var topNav = theme == AppVisualTheme.Screen;
                if (topNav)
                {
                    group.Children.Add(Rect(0, 0, Width, 28, c.Rail));
                    group.Children.Add(NavItems(14, 8, 44, 12, c.NavSelected, 4, horizontal: true));
                }
                else
                {
                    group.Children.Add(Rect(0, 0, 34, Height, c.Rail));
                    group.Children.Add(NavItems(6, 20, 22, 5, c.NavSelected, 4));
                }

                var left = topNav ? 24d : 46d;
                group.Children.Add(Rect(left, topNav ? 44 : 22, 128, 66, c.Archive, c.Stroke));
                group.Children.Add(Rect(left + 136, topNav ? 44 : 22, 116, 30, c.Check, c.Stroke));
                group.Children.Add(Rect(left + 136, topNav ? 80 : 58, 116, 30, c.Assistant, c.Stroke));
                group.Children.Add(Rect(left, 116, 176, 50, c.Card, c.Stroke));
                group.Children.Add(Rect(left + 184, 116, 68, 34, c.Archive, c.Stroke));
                group.Children.Add(Rect(left + 184, 156, 68, 14, c.NavSelected));
                break;
            }
        }

        group.Children.Add(Rect(0, 0, Width, 9, c.Caption));

        var image = new DrawingImage(group);
        image.Freeze();
        return image;
    }

    /// <summary>从真实调色板取预览用色（与主窗口注入的是同一批键）。</summary>
    private static PaletteColors ReadPalette(AppVisualTheme theme, bool dark)
    {
        var tokens = new ResourceDictionary();
        var resources = new ResourceDictionary();

        foreach (var (key, hex) in dark ? AppTheme.Dark : AppTheme.Light)
        {
            tokens[key] = resources[key] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        }

        AppAccentTheme.Apply(ThemeCatalog.For(theme).DefaultAccent, dark, tokens, resources);
        AppVisualThemePalette.Apply(theme, dark, tokens, resources);

        Color Read(string key) => resources[key] is SolidColorBrush brush
            ? brush.Color
            : Colors.Transparent;

        return new PaletteColors(
            Page: Read("ApplicationPageBackgroundThemeBrush"),
            Card: Read("CardBackgroundFillColorDefaultBrush"),
            Stroke: Read("CardStrokeColorDefaultBrush"),
            Rail: Read("WorkspaceRailBrush"),
            NavSelected: Read("WorkspaceNavSelectedBrush"),
            Caption: Read("WorkspaceCaptionBrush"),
            Archive: Read("WorkspaceArchiveBrush"),
            Check: Read("WorkspaceCheckBrush"),
            Assistant: Read("WorkspaceAssistantBrush"),
            Text: Read("TextFillColorPrimaryBrush"));
    }

    // ── 绘制零件 ──

    private static GeometryDrawing Rect(
        double x, double y, double width, double height, Color fill, Color? stroke = null, double angle = 0)
    {
        var geometry = new RectangleGeometry(new Rect(x, y, width, height), 5, 5);
        if (angle != 0)
        {
            geometry.Transform = new RotateTransform(angle, x + (width / 2), y + (height / 2));
        }

        // 半透明色值在缩略图上仍然成立：预览不会因为卡片半透明而看不出结构
        var drawing = new GeometryDrawing { Geometry = geometry, Brush = Frozen(fill) };
        if (stroke is { } line)
        {
            drawing.Pen = new Pen(Frozen(line), 1);
        }

        return drawing;
    }

    private static GeometryDrawing Circle(double cx, double cy, double radius, Color fill, Color stroke)
        => new()
        {
            Geometry = new EllipseGeometry(new Point(cx, cy), radius, radius),
            Brush = Frozen(fill),
            Pen = new Pen(Frozen(stroke), 1.4),
        };

    /// <summary>底部导航胶囊 / 浮动导航条。</summary>
    private static GeometryDrawing Dock(double x, double y, double width, double height, Color fill, Color stroke)
        => new()
        {
            Geometry = new RectangleGeometry(new Rect(x, y, width, height), height / 2, height / 2),
            Brush = Frozen(fill),
            Pen = new Pen(Frozen(stroke), 1),
        };

    /// <summary>导航项（竖向或横向排列），选中项用高亮色。</summary>
    private static DrawingGroup NavItems(
        double x, double y, double step, double size, Color selected, int count, bool horizontal = false)
    {
        var group = new DrawingGroup();
        for (var i = 0; i < count; i++)
        {
            group.Children.Add(Rect(
                horizontal ? x + (i * (step + 8)) : x,
                horizontal ? y : y + (i * (step + 8)),
                horizontal ? step : size,
                size,
                i == 0 ? selected : Colors.Transparent));
        }

        return group;
    }

    private static SolidColorBrush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private sealed record PaletteColors(
        Color Page, Color Card, Color Stroke, Color Rail, Color NavSelected,
        Color Caption, Color Archive, Color Check, Color Assistant, Color Text);
}

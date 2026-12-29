using System.Windows;
using System.Windows.Media;

namespace UnZipTool.App;

// Shared, static material for all work modes and owned windows. The home scene
// retains its independent composition and Galaxy animation lifecycle.
internal static class ThemeSurfaces
{
    internal static void Apply(AppVisualTheme theme, bool dark, ResourceDictionary tokens, ResourceDictionary resources)
    {
        var page = (Brush)resources["ApplicationPageBackgroundThemeBrush"];
        if (theme == AppVisualTheme.Minimal)
        {
            tokens["ThemeSurfaceBrush"] = resources["ThemeSurfaceBrush"] = page;
            return;
        }

        // 原生矢量纹理覆盖所有窗口，无需额外的位图文件。
        if (theme is AppVisualTheme.Paper or AppVisualTheme.Desk or AppVisualTheme.PostOffice)
        {
            var paper = theme != AppVisualTheme.Desk;
            tokens["ThemeSurfaceBrush"] = resources["ThemeSurfaceBrush"] = StudioTexture(page, paper, dark);
            return;
        }

        var tint = (Brush)resources["GlassButtonGlowBrush"];
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(page, null, new RectangleGeometry(new Rect(0, 0, 1600, 1000))));
        if (theme is AppVisualTheme.Space or AppVisualTheme.Planet)
        {
            var scene = theme == AppVisualTheme.Space ? ThemeSceneArtwork.Office(dark) : ThemeSceneArtwork.Tide(dark);
            var sceneBrush = new ImageBrush(scene) { Stretch = Stretch.UniformToFill, Opacity = dark ? 0.58 : 0.45 };
            group.Children.Add(new GeometryDrawing(sceneBrush, null, new RectangleGeometry(new Rect(0, 0, 1600, 1000))));
        }
        else
        {
            var wash = tint.Clone();
            wash.Opacity = dark ? 0.13 : 0.055;
            wash.Freeze();
            group.Children.Add(new GeometryDrawing(wash, null, new RectangleGeometry(new Rect(0, 0, 1600, 1000))));
        }
        group.Freeze();
        var brush = new DrawingBrush(group) { Stretch = Stretch.UniformToFill };
        brush.Freeze();
        tokens["ThemeSurfaceBrush"] = resources["ThemeSurfaceBrush"] = brush;
    }

    /// <summary>
    /// 工作室主题的程序化材质。
    ///
    /// · Paper：米白纸底 + 极淡的横向纤维 + 稀疏斑点，重复平铺 96×96；
    /// · Desk：浅灰绿桌面 + 细竖纹 + 顶部一条略深的木托盘色带（不重复，只画一次）。
    ///
    /// 两层都 <c>Freeze()</c>，不含任何文字 / 控件 / 交互元素，纯装饰。
    /// </summary>
    internal static Brush StudioTexture(Brush page, bool paper, bool dark)
    {
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(page, null, new RectangleGeometry(new Rect(0, 0, 96, 96))));

        if (paper)
        {
            // 纸纤维：两条极淡横向线 + 一点斑点，平铺后看不出重复（透明度都在 8% 以内）
            var fiber = new SolidColorBrush(Color.FromArgb(0x14, 0x6B, 0x5C, 0x42));
            var speck = new SolidColorBrush(Color.FromArgb(0x0F, 0x6B, 0x5C, 0x42));
            var fiberPen = new Pen(fiber, 0.7);
            fiberPen.Freeze();
            group.Children.Add(new GeometryDrawing(null, fiberPen,
                Geometry.Parse("M0,23 H96 M0,67 H96 M0,88 H96")));
            group.Children.Add(new GeometryDrawing(speck, null,
                Geometry.Parse("M14,41 h1.6 v1.6 h-1.6 Z M58,12 h1.4 v1.4 h-1.4 Z M77,54 h1.6 v1.6 h-1.6 Z")));
        }
        else
        {
            // 桌面：一层很淡的细竖纹（把"桌面"从纯色里拉出来），再压一条木托盘色带
            var grain = new SolidColorBrush(Color.FromArgb(0x12, 0x3A, 0x4A, 0x3C));
            var grainPen = new Pen(grain, 0.8);
            grainPen.Freeze();
            group.Children.Add(new GeometryDrawing(null, grainPen,
                Geometry.Parse("M16,0 V96 M48,0 V96 M80,0 V96")));
            var tray = new SolidColorBrush(Color.FromArgb(0x22, 0x8A, 0x6A, 0x43));
            tray.Freeze();
            group.Children.Add(new GeometryDrawing(tray, null, new RectangleGeometry(new Rect(0, 0, 96, 10))));
        }

        if (dark)
        {
            var shade = new SolidColorBrush(Color.FromArgb(0x33, 0x00, 0x00, 0x00));
            shade.Freeze();
            group.Children.Add(new GeometryDrawing(shade, null, new RectangleGeometry(new Rect(0, 0, 96, 96))));
        }

        group.Freeze();

        // Paper 平铺（纤维纹理适合重复）；Desk 平铺后木色带会变成横条，改为整体铺一次。
        var brush = new DrawingBrush(group)
        {
            Stretch = Stretch.Fill,
            Viewbox = new Rect(0, 0, 96, 96),
            ViewboxUnits = BrushMappingMode.Absolute,
            Viewport = paper ? new Rect(0, 0, 96, 96) : new Rect(0, 0, 1, 1),
            ViewportUnits = paper ? BrushMappingMode.Absolute : BrushMappingMode.RelativeToBoundingBox,
            TileMode = paper ? TileMode.Tile : TileMode.None,
        };

        brush.Freeze();
        return brush;
    }
}

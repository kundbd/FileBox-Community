using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using UnZipTool.App.Background;

namespace UnZipTool.App;

public partial class MainWindow
{
    /// <summary>背景层产出的可动画部件（非星河主题两项都是空 / null）。</summary>
    private readonly record struct OrbitalBackdrop(
        Grid Host,
        TranslateTransform? LayerDrift,
        IReadOnlyList<Background.GalaxyBackdropAnimator.Star> Stars);

    /// <summary>材质族的取色与几何预算。</summary>
    private sealed record MaterialPalette(
        Color Deep, Color Mid, Color Bright, Color Line, Color Glow, double Radius, double EffectOpacity);

    private static MaterialPalette Material(ThemeMaterialKind kind, bool dark) => kind switch
    {
        ThemeMaterialKind.BrushedSilver => new(
            Deep: dark ? Shade(0x0A, 0x13, 0x22) : Shade(0xE8, 0xF0, 0xF8),
            Mid: Shade(0x2B, 0x5C, 0x93), Bright: Shade(0x9F, 0xC6, 0xE8),
            Line: dark ? Shade(0xA8, 0xC4, 0xE0, 0x66) : Shade(0xFF, 0xFF, 0xFF, 0xCC),
            Glow: Shade(0x6F, 0xA8, 0xDC), Radius: 12, EffectOpacity: 0.24),

        ThemeMaterialKind.OceanGlass => new(
            Deep: dark ? Shade(0x04, 0x18, 0x2A) : Shade(0xE4, 0xF4, 0xFC),
            Mid: Shade(0x0E, 0x7F, 0x92), Bright: Shade(0xA8, 0xE4, 0xEF),
            Line: dark ? Shade(0xB6, 0xE6, 0xF2, 0x59) : Shade(0xFF, 0xFF, 0xFF, 0xD9),
            Glow: Shade(0x45, 0xC2, 0xE0), Radius: 20, EffectOpacity: 0.20),

        ThemeMaterialKind.BrassForge => new(
            Deep: dark ? Shade(0x0A, 0x08, 0x05) : Shade(0xF3, 0xEC, 0xDC),
            Mid: Shade(0x8A, 0x5F, 0x08), Bright: Shade(0xF2, 0xCE, 0x72),
            Line: dark ? Shade(0xE4, 0xC0, 0x78, 0x8C) : Shade(0xB8, 0x93, 0x3C, 0x99),
            Glow: Shade(0xFF, 0xC9, 0x4D), Radius: 10, EffectOpacity: 0.34),

        ThemeMaterialKind.NebulaGlass => new(
            Deep: dark ? Shade(0x08, 0x05, 0x1A) : Shade(0xEE, 0xE8, 0xFB),
            Mid: Shade(0x5B, 0x3F, 0xC4), Bright: Shade(0xC7, 0xB4, 0xFF),
            Line: dark ? Shade(0xD6, 0xC9, 0xFF, 0x5E) : Shade(0xFF, 0xFF, 0xFF, 0xD9),
            Glow: Shade(0x8A, 0x6B, 0xF0), Radius: 24, EffectOpacity: 0.26),

        // 这一项只是为了让"材质族穷举"保持完整 —— 将来若有人复用 MaterialFor，
        ThemeMaterialKind.FlatPaper => new(
            Deep: dark ? Shade(0x15, 0x17, 0x1B) : Shade(0xF7, 0xF8, 0xFA),
            Mid: Shade(0x1E, 0x5A, 0xC8), Bright: Shade(0xDC, 0xE0, 0xE6),
            Line: dark ? Shade(0x33, 0x38, 0x40) : Shade(0xDC, 0xE0, 0xE6),
            Glow: Shade(0x2F, 0x6B, 0xE0), Radius: 10, EffectOpacity: 0),

        _ => new(
            Deep: dark ? Shade(0x10, 0x15, 0x28) : Shade(0xED, 0xF2, 0xFF),
            Mid: Shade(0x5B, 0x70, 0xC3), Bright: Shade(0xC9, 0xDE, 0xFF),
            Line: Shade(0xFF, 0xFF, 0xFF, 0xCC), Glow: Shade(0x8F, 0xA9, 0xF5),
            Radius: 18, EffectOpacity: 0.20),
    };

    private static bool OrbitalPaletteIsDark() => AppTheme.CurrentIsDark;

    private static MaterialPalette MaterialFor(AppVisualTheme theme, bool dark)
        => Material(ThemeCatalog.MaterialOf(theme), dark);

    private OrbitalBackdrop BuildOrbitalBackdrop(AppVisualTheme theme)
    {
        var dark = OrbitalPaletteIsDark();
        var material = MaterialFor(theme, dark);
        var host = new Grid { IsHitTestVisible = false, ClipToBounds = true };
        host.SetResourceReference(Panel.BackgroundProperty, "ApplicationPageBackgroundThemeBrush");

        var layer = OrbitalVectorBackdrop(theme, material, dark);
        if (theme == AppVisualTheme.Planet)
            layer.Background = new ImageBrush(ThemeSceneArtwork.Tide(dark)) { Stretch = Stretch.UniformToFill };
        TranslateTransform? drift = null;
        if (theme == AppVisualTheme.Galaxy)
        {
            // Let the stars and gradient move together without exposing the panel edges.
            layer.Margin = new Thickness(-26);
            layer.RenderTransform = drift = new TranslateTransform();
            layer.CacheMode = new BitmapCache();
        }
        host.Children.Add(layer);
        host.Children.Add(OrbitalSheen(theme, material, dark));

        var stars = new List<Background.GalaxyBackdropAnimator.Star>();
        if (theme == AppVisualTheme.Galaxy)
        {
            BuildGalaxyStarfield(host, stars);
        }

        return new OrbitalBackdrop(host, drift, stars);
    }

    /// <summary>原生矢量底图包含渐变、光斑和细轨道线。</summary>
    private static Grid OrbitalVectorBackdrop(AppVisualTheme theme, MaterialPalette material, bool dark)
    {
        var host = new Grid { IsHitTestVisible = false };

        host.Children.Add(OrbitalSlope(new Point(0, 0), new Point(1, 1), material.Mid, dark ? (byte)0x4A : (byte)0x33));
        host.Children.Add(OrbitalSlope(new Point(1, 0), new Point(0, 1), material.Glow, dark ? (byte)0x38 : (byte)0x24));

        host.Children.Add(Glow(520, material.Bright.R, material.Bright.G, material.Bright.B,
            dark ? (byte)0x38 : (byte)0x66, HorizontalAlignment.Left, VerticalAlignment.Top, new Thickness(-160, -180, 0, 0)));
        host.Children.Add(Glow(640, material.Glow.R, material.Glow.G, material.Glow.B,
            dark ? (byte)0x2E : (byte)0x40, HorizontalAlignment.Right, VerticalAlignment.Bottom, new Thickness(0, 0, -180, -120)));

        host.Children.Add(new Ellipse
        {
            Width = 620, Height = 620, Stroke = Tint(material.Line.R, material.Line.G, material.Line.B, 0x3C),
            StrokeThickness = 1, HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, -220, -170, 0), IsHitTestVisible = false,
        });

        return host;
    }

    /// <summary>一层斜向半透明色纱（纯渐变，无模糊）。</summary>
    private static Rectangle OrbitalSlope(Point start, Point end, Color color, byte alpha)
    {
        var brush = new LinearGradientBrush { StartPoint = start, EndPoint = end };
        brush.GradientStops.Add(new GradientStop(Shade(color.R, color.G, color.B, alpha), 0));
        brush.GradientStops.Add(new GradientStop(Shade(color.R, color.G, color.B, 0), 1));
        brush.Freeze();

        return new Rectangle { Fill = brush, IsHitTestVisible = false };
    }

    /// <summary>材质特征层：银蓝的横向拉丝 / 蓝海的波纹 / 黑金的光晕 / 深紫的星云。</summary>
    private static Grid OrbitalSheen(AppVisualTheme theme, MaterialPalette material, bool dark)
    {
        var host = new Grid { IsHitTestVisible = false };
        var strength = dark ? (byte)0x22 : (byte)0x1C;

        switch (ThemeCatalog.MaterialOf(theme))
        {
            case ThemeMaterialKind.BrushedSilver:
                // 冷银蓝：4 条极淡的水平拉丝（金属反光），靠位置错开
                for (var i = 0; i < 4; i++)
                {
                    host.Children.Add(new Rectangle
                    {
                        Height = 1.4, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false,
                        Margin = new Thickness(0, 120 + (i * 170), 0, 0),
                        Fill = new LinearGradientBrush(Shade(material.Bright.R, material.Bright.G, material.Bright.B, 0),
                            Shade(material.Bright.R, material.Bright.G, material.Bright.B, (byte)(strength + 0x1A)), 0),
                    });
                }

                break;

            case ThemeMaterialKind.OceanGlass:
                // 蓝海：底部两道宽波纹（椭圆弧的下半段都是直线，所以用半透明宽椭圆压出弧度）
                for (var i = 0; i < 2; i++)
                {
                    host.Children.Add(new Ellipse
                    {
                        Height = 260, Width = 1500, VerticalAlignment = VerticalAlignment.Bottom,
                        Margin = new Thickness(0, 0, 0, -150 - (i * 70)), IsHitTestVisible = false,
                        Fill = new RadialGradientBrush(
                            Shade(material.Bright.R, material.Bright.G, material.Bright.B, strength),
                            Shade(material.Bright.R, material.Bright.G, material.Bright.B, 0)),
                    });
                }

                break;

            case ThemeMaterialKind.BrassForge:
                // 黑金：左侧暖光晕（像午后阳光斜射进来），不模糊、纯径向渐变
                host.Children.Add(new Ellipse
                {
                    Width = 900, Height = 900, HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(-320, -300, 0, 0),
                    IsHitTestVisible = false,
                    Fill = new RadialGradientBrush(
                        Shade(0xFF, 0xC9, 0x4D, dark ? (byte)0x30 : (byte)0x40), Shade(0xFF, 0xC9, 0x4D, 0)),
                });

                break;

            case ThemeMaterialKind.NebulaGlass:
                host.Children.Add(new Ellipse
                {
                    Width = 1100, Height = 700, HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, -260, -220),
                    IsHitTestVisible = false,
                    Fill = new RadialGradientBrush(
                        Shade(0x8A, 0x6B, 0xF0, dark ? (byte)0x3A : (byte)0x2C), Shade(0x8A, 0x6B, 0xF0, 0)),
                });

                break;
        }

        return host;
    }

    /// <summary>
    /// 星河星点：8 颗 2~5px 的星，位置写死（不随机 —— 每次进主题的星空要一样，
    /// 否则"切一次主题星空就换一遍"会让人以为界面出问题）。
    /// </summary>
    private static void BuildGalaxyStarfield(Grid host, List<Background.GalaxyBackdropAnimator.Star> stars)
    {
        (double X, double Y, double Size, double Phase, double Opacity)[] layout =
        [
            (0.08, 0.12, 4.0, 0.00, 0.72),
            (0.21, 0.31, 2.4, 0.17, 0.46),
            (0.34, 0.09, 3.2, 0.34, 0.60),
            (0.47, 0.24, 2.0, 0.51, 0.38),
            (0.62, 0.13, 4.6, 0.68, 0.78),
            (0.74, 0.35, 2.6, 0.85, 0.44),
            (0.86, 0.18, 3.4, 0.42, 0.64),
            (0.93, 0.42, 2.2, 0.76, 0.40),
        ];

        foreach (var (x, y, size, phase, opacity) in layout)
        {
            var star = new Ellipse
            {
                // 用小径向渐变做出"星芒核心 + 光晕"，避免再叠 BlurEffect
                Width = size, Height = size, IsHitTestVisible = false, Opacity = opacity,
                Fill = new RadialGradientBrush(Shade(0xFF, 0xFF, 0xFF, 0xF0), Shade(0xC7, 0xB4, 0xFF, 0x00)),
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            };

            star.Margin = new Thickness(0, 0, 0, 0);
            star.RenderTransform = new TranslateTransform();
            star.Tag = new Point(x, y);

            host.Children.Add(star);
            var light = star;
            host.SizeChanged += (_, e) =>
            {
                if (light.Tag is Point point)
                {
                    light.RenderTransform = new TranslateTransform(point.X * e.NewSize.Width, point.Y * e.NewSize.Height);
                }
            };

            stars.Add(new Background.GalaxyBackdropAnimator.Star(
                opacity => light.Opacity = opacity, phase, opacity));
        }
    }

    // ───────────────────────── 卡片表面 ─────────────────────────

    /// <summary>
    /// 按材质族给真实卡片换上表面：底色 / 描边 / 圆角 / 小范围阴影。
    ///
    /// <paramref name="radiusOverride"/>：投放区有自己的圆角预算
    /// （卫星是正圆 210、行星 22、恒星 10、星河 26），不能一律用材质圆角 ——
    /// 否则卫星的"圆形投放环"会被压回 12px 圆角，看起来就不像环形了。
    /// </summary>
    private void ApplyOrbitalCardSurface(
        Border card, AppVisualTheme theme, bool primary, double opacityScale = 1, double? radiusOverride = null)
    {
        var dark = OrbitalPaletteIsDark();
        var material = MaterialFor(theme, dark);

        Remember(card, Border.BackgroundProperty, Border.BorderBrushProperty, Border.BorderThicknessProperty,
                Border.CornerRadiusProperty, Border.PaddingProperty, UIElement.EffectProperty)
            .Set(Border.BackgroundProperty, OrbitalSurfaceBrush(material, theme, primary))
            .Set(Border.BorderBrushProperty, Tint(material.Line.R, material.Line.G, material.Line.B, material.Line.A))
            .Set(Border.BorderThicknessProperty, new Thickness(primary ? 1.4 : 1))
            .Set(Border.CornerRadiusProperty, new CornerRadius(radiusOverride ?? material.Radius))
            .Set(UIElement.EffectProperty, new DropShadowEffect
            {
                BlurRadius = primary ? 26 : 20, ShadowDepth = 8, Direction = 270,
                Opacity = material.EffectOpacity * opacityScale, Color = material.Deep,
            });
    }

    /// <summary>卡片表面画刷：主卡更实、副卡更透（四套材质的"玻璃厚度"不同）。</summary>
    private static Brush OrbitalSurfaceBrush(MaterialPalette material, AppVisualTheme theme, bool primary)
    {
        var top = primary
            ? Shade(0xFF, 0xFF, 0xFF, theme == AppVisualTheme.Satellite ? (byte)0xD0 : (byte)0xE2)
            : Shade(0xFF, 0xFF, 0xFF, theme == AppVisualTheme.Star ? (byte)0x9C : (byte)0xC4);
        // 深色材质族反转为"深底 + 亮边"，浅色族保持"亮底 + 淡彩"
        var dark = OrbitalPaletteIsDark();
        var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0.35, 1) };

        if (dark)
        {
            var upper = theme switch
            {
                AppVisualTheme.Star => Shade(0x42, 0x35, 0x25, 0xDD),
                AppVisualTheme.Galaxy => Shade(0x38, 0x39, 0x64, 0xDB),
                _ => Shade(0x24, 0x3C, 0x58, 0xEA)
            };
            brush.GradientStops.Add(new GradientStop(upper, 0));
            brush.GradientStops.Add(new GradientStop(Shade(material.Deep.R, material.Deep.G, material.Deep.B, 0xE8), 1));
        }
        else
        {
            brush.GradientStops.Add(new GradientStop(top, 0));
            brush.GradientStops.Add(new GradientStop(Shade(material.Bright.R, material.Bright.G, material.Bright.B, 0xC0), 1));
        }

        brush.Freeze();
        return brush;
    }

    // ───────────────────────── 矢量装饰 ─────────────────────────

    /// <summary>按主题铺装饰层（全部 <c>IsHitTestVisible = false</c>，绝不抢拖放与按钮的命中）。</summary>
    private void BuildOrbitalDecor(Canvas canvas, AppVisualTheme theme)
    {
        var dark = OrbitalPaletteIsDark();
        var material = MaterialFor(theme, dark);

        switch (ThemeCatalog.LayoutOf(theme))
        {
            case ThemeLayoutKind.OrbitDock:
                // 卫星：圆形投放环 + 会旋转的环轨道，见 MainWindow.SatelliteOrbit.cs。
                // 这里不再画静态轨道 —— 否则会和轨道层叠成两套同心圆，看起来像重影。
                break;

            case ThemeLayoutKind.BottomGlassDock:
                // 左上倾斜卡背后的两层玻璃叠片 + 右下海面高光
                for (var i = 2; i >= 1; i--)
                {
                    canvas.Children.Add(ReferencePlate(74 - (8 * i), 65 + (8 * i), 680, 420, -7 + (1.5 * i),
                        Shade(0xFF, 0xFF, 0xFF, (byte)(0x24 - (i * 0x08))), 0xFF, 0xFF, 0xFF, 0x4C));
                }

                canvas.Children.Add(ReferenceGlow(460, material.Bright.R, material.Bright.G, material.Bright.B, 0x36, 1080, 560));
                break;

            case ThemeLayoutKind.TopBarForge:
                // 黑金：卡片四角的铜色细角标 + 右侧暖光
                foreach (var (x, y, w, h) in new[] { (40, 292, 325, 250), (40, 568, 325, 250), (389, 292, 772, 526), (1185, 292, 315, 192) })
                {
                    canvas.Children.Add(CornerBrackets(x, y, w, h, material));
                }

                canvas.Children.Add(ReferenceGlow(520, 0xFF, 0xC9, 0x4D, 0x38, -140, 60));
                canvas.Children.Add(ReferenceGlow(380, material.Bright.R, material.Bright.G, material.Bright.B, 0x2A, 1180, 620));
                break;

            case ThemeLayoutKind.FloatingDockNebula:
                // 深紫：左上倾斜投放卡背后的叠片 + 几处静态星芒（会动的只有背景层）
                for (var i = 2; i >= 1; i--)
                {
                    canvas.Children.Add(ReferencePlate(143 - (8 * i), 24 + (8 * i), 535, 265, -6 + (1.4 * i),
                        Shade(0xFF, 0xFF, 0xFF, (byte)(0x22 - (i * 0x08))), 0xD6, 0xC9, 0xFF, 0x44));
                }

                canvas.Children.Add(ReferenceSparkle(700, 40));
                canvas.Children.Add(ReferenceSparkle(1470, 300));
                canvas.Children.Add(ReferenceSparkle(120, 830));
                canvas.Children.Add(ReferenceGlow(420, material.Bright.R, material.Bright.G, material.Bright.B, 0x34, 1040, -120));
                break;
        }
    }

    /// <summary>四角铜色角标（黑金主题的"工坊"语言）。</summary>
    private static Canvas CornerBrackets(double x, double y, double width, double height, MaterialPalette material)
    {
        var host = new Canvas { Width = width, Height = height, IsHitTestVisible = false };
        var pen = new Pen(Tint(material.Line.R, material.Line.G, material.Line.B, 0x99), 1.6);
        const double arm = 22;

        foreach (var (cx, cy, dx, dy) in new[]
                 {
                     (0d, 0d, 1d, 1d), (width, 0d, -1d, 1d), (0d, height, 1d, -1d), (width, height, -1d, -1d),
                 })
        {
            var figure = new PathFigure { StartPoint = new Point(cx, cy + (dy * arm)) };
            figure.Segments.Add(new LineSegment(new Point(cx, cy), false));
            figure.Segments.Add(new LineSegment(new Point(cx + (dx * arm), cy), false));

            var geometry = new PathGeometry();
            geometry.Figures.Add(figure);
            host.Children.Add(new Path { Data = geometry, Stroke = pen.Brush, StrokeThickness = pen.Thickness });
        }

        Canvas.SetLeft(host, x);
        Canvas.SetTop(host, y);
        return host;
    }
}

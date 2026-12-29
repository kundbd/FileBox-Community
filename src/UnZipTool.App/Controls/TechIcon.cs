using System.Collections.Concurrent;
using System.Windows;
using System.Windows.Media;

namespace UnZipTool.App.Controls;

public sealed class TechIcon : FrameworkElement
{
    public static readonly DependencyProperty BoxDotProperty=DependencyProperty.Register(nameof(BoxDot),typeof(bool),typeof(TechIcon),new FrameworkPropertyMetadata(false,FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty NavigationProperty=DependencyProperty.Register(nameof(Navigation),typeof(bool),typeof(TechIcon),new FrameworkPropertyMetadata(false,FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty SelectedProperty=DependencyProperty.Register(nameof(Selected),typeof(bool),typeof(TechIcon),new FrameworkPropertyMetadata(false,FrameworkPropertyMetadataOptions.AffectsRender));
    private static readonly DependencyProperty ProbeProperty=DependencyProperty.Register("Probe",typeof(double),typeof(TechIcon),new FrameworkPropertyMetadata(0d,FrameworkPropertyMetadataOptions.AffectsRender));
    public bool BoxDot { get=>(bool)GetValue(BoxDotProperty);set=>SetValue(BoxDotProperty,value); }
    public bool Navigation { get=>(bool)GetValue(NavigationProperty);set=>SetValue(NavigationProperty,value); }
    public bool Selected { get=>(bool)GetValue(SelectedProperty);set=>SetValue(SelectedProperty,value); }

    internal void AnimateBoxDotProbe(bool hovered)
    {
        if(!BoxDot||!Navigation)return;
        if(!SystemParameters.ClientAreaAnimation){BeginAnimation(ProbeProperty,null);SetValue(ProbeProperty,0d);InvalidateVisual();return;}
        BeginAnimation(ProbeProperty,new System.Windows.Media.Animation.DoubleAnimation(hovered?1:0,TimeSpan.FromMilliseconds(250))
            {EasingFunction=new System.Windows.Media.Animation.CubicEase {EasingMode=System.Windows.Media.Animation.EasingMode.EaseOut}});
    }
    public TechIcon()
    {
        SetResourceReference(SurfaceProperty, "GlassButtonFillBrush");
        SetResourceReference(RimProperty, "GlassButtonEdgeBrush");
        SetResourceReference(SweepProperty, "GlassButtonGlowBrush");
    }
    /// <summary>解析过的几何缓存：同一个 Kind 只 Parse 一次，避免每帧重新解析路径字符串。</summary>
    private static readonly ConcurrentDictionary<string, Geometry> GeometryCache = new(StringComparer.Ordinal);

    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(
        nameof(Kind), typeof(string), typeof(TechIcon),
        new FrameworkPropertyMetadata("Extract", FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty BackgroundProperty = DependencyProperty.Register(
        nameof(Background), typeof(Brush), typeof(TechIcon),
        new FrameworkPropertyMetadata(Brushes.Transparent, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ForegroundProperty = DependencyProperty.Register(
        nameof(Foreground), typeof(Brush), typeof(TechIcon),
        new FrameworkPropertyMetadata(Brushes.Black, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>玻璃底板填充；不设时由 Background 推一层浅色玻璃。</summary>
    public static readonly DependencyProperty SurfaceProperty = DependencyProperty.Register(
        nameof(Surface), typeof(Brush), typeof(TechIcon),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>玻璃外圈描边（默认走主题的霓虹描边令牌）。</summary>
    public static readonly DependencyProperty RimProperty = DependencyProperty.Register(
        nameof(Rim), typeof(Brush), typeof(TechIcon),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>字形描边的扫光（默认走主题的青→紫渐变令牌）。</summary>
    public static readonly DependencyProperty SweepProperty = DependencyProperty.Register(
        nameof(Sweep), typeof(Brush), typeof(TechIcon),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>字形内高光核心（默认白，给玻璃一点折射感）。</summary>
    public static readonly DependencyProperty CoreProperty = DependencyProperty.Register(
        nameof(Core), typeof(Brush), typeof(TechIcon),
        new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>false 时只画玻璃字形、不画圆角底板（横向窄导航条更轻）。</summary>
    public static readonly DependencyProperty ShowSurfaceProperty = DependencyProperty.Register(
        nameof(ShowSurface), typeof(bool), typeof(TechIcon),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FlatProperty = DependencyProperty.Register(
        nameof(Flat), typeof(bool), typeof(TechIcon),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StrokeThicknessProperty = DependencyProperty.Register(
        nameof(StrokeThickness), typeof(double), typeof(TechIcon),
        new FrameworkPropertyMetadata(1.8, FrameworkPropertyMetadataOptions.AffectsRender));

    public string Kind { get => (string)GetValue(KindProperty); set => SetValue(KindProperty, value); }

    public Brush Background { get => (Brush)GetValue(BackgroundProperty); set => SetValue(BackgroundProperty, value); }

    public Brush Foreground { get => (Brush)GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }

    public Brush? Surface { get => (Brush?)GetValue(SurfaceProperty); set => SetValue(SurfaceProperty, value); }

    public Brush? Rim { get => (Brush?)GetValue(RimProperty); set => SetValue(RimProperty, value); }

    public Brush? Sweep { get => (Brush?)GetValue(SweepProperty); set => SetValue(SweepProperty, value); }

    public Brush Core { get => (Brush)GetValue(CoreProperty); set => SetValue(CoreProperty, value); }

    public bool ShowSurface { get => (bool)GetValue(ShowSurfaceProperty); set => SetValue(ShowSurfaceProperty, value); }

    public bool Flat { get => (bool)GetValue(FlatProperty); set => SetValue(FlatProperty, value); }

    public double StrokeThickness { get => (double)GetValue(StrokeThicknessProperty); set => SetValue(StrokeThicknessProperty, value); }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);

        if (ActualWidth <= 0 || ActualHeight <= 0)
        {
            return;
        }

        if(BoxDot)
        {
            var size=Math.Min(ActualWidth,ActualHeight)/24;
            dc.PushTransform(new TranslateTransform((ActualWidth-24*size)/2,(ActualHeight-24*size)/2));
            dc.PushTransform(new ScaleTransform(size,size));
            BoxDotArtwork.Draw(dc,Kind,Foreground,TryFindResource("AccentSolidBrush") as Brush??Foreground,Navigation,Selected,(double)GetValue(ProbeProperty));
            dc.Pop();dc.Pop();return;
        }

        // 平面画法（清简）：只有一道单色字形 —— 无底板、无扫光、无泛光、无白核心。
        // 提前返回，后面那段玻璃代码一行都不执行，也省掉三次额外描边。
        if (Flat || AppTheme.CurrentVisualTheme is AppVisualTheme.Paper or AppVisualTheme.Desk)
        {
            var flatInk = Foreground;
            var flatWash = Tint(Foreground, 0.18);
            dc.PushTransform(new ScaleTransform(ActualWidth / 24, ActualHeight / 24));
            if (ShowSurface)
            {
                dc.DrawRoundedRectangle(flatWash, null, new Rect(0.5, 0.5, 23, 23), 5, 5);
            }

            dc.DrawGeometry(null, new Pen(flatInk, Math.Clamp(StrokeThickness, 1, 3))
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
                LineJoin = PenLineJoin.Round,
            }, GeometryFor(Kind));
            dc.Pop();
            return;
        }

        // 画刷没显式给值时，从应用级主题令牌取（DynamicResource 的代码等价物）。
        // 取不到就退回 Background / Foreground，保证控件单独放进测试宿主也能画出来。
        var surface = Surface ?? Resolve("GlassButtonFillBrush") ?? Tint(Background, 0.55);
        var rim = Rim ?? Resolve("GlassButtonEdgeBrush") ?? Foreground;
        var sweep = Sweep ?? Resolve("GlassButtonGlowBrush") ?? Foreground;

        dc.PushTransform(new ScaleTransform(ActualWidth / 24, ActualHeight / 24));

        if (ShowSurface)
        {
            // ① 玻璃底板：淡底 + 描边，不抢字形的注意力
            dc.DrawRoundedRectangle(surface, new Pen(rim, 1) { Thickness = 1 }, new Rect(0.5, 0.5, 23, 23), 6, 6);

            // ② 上缘内反光：一条 1px 提亮线，玻璃的厚度就是这条线给的
            var highlight = new Pen(WithAlpha(rim, 0.45), 1) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            dc.DrawLine(highlight, new Point(4.5, 2.2), new Point(19.5, 2.2));
        }

        var geometry = GeometryFor(Kind);
        var thickness = Math.Clamp(StrokeThickness, 1, 3);

        // ③ 内泛光：同色宽描边 + 低透明度。静态一层，不做动画、不做 BitmapEffect。
        var glowPen = new Pen(WithAlpha(sweep, 0.28), thickness + 1.6)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round,
        };
        dc.DrawGeometry(null, glowPen, geometry);

        // ④ 主描边：青→紫扫光
        var strokePen = new Pen(sweep, thickness)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round,
        };
        dc.DrawGeometry(null, strokePen, geometry);

        // ⑤ 内高光：细一档的白核心，坐在描边内侧，读起来像玻璃棱边折射
        var corePen = new Pen(WithAlpha(Core, 0.5), Math.Max(0.8, thickness - 1.2))
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round,
        };
        dc.DrawGeometry(null, corePen, geometry);

        dc.Pop();
    }

    /// <summary>从应用级资源取一枚画刷（主题切换后下一次重绘自动拿到新值）。</summary>
    private static Brush? Resolve(string key) => Application.Current?.TryFindResource(key) as Brush;

    /// <summary>把一枚画刷压成半透明的同色画刷（用于底板 / 泛光 / 高光）。</summary>
    private static Brush Tint(Brush? source, double alpha)
    {
        if (source is SolidColorBrush solid)
        {
            return WithAlpha(solid, alpha);
        }

        return Brushes.Transparent;
    }

    private static Brush WithAlpha(Brush source, double factor)
    {
        if (source is not SolidColorBrush solid)
        {
            return source;
        }

        var brush = new SolidColorBrush(Color.FromArgb(
            (byte)Math.Clamp(solid.Color.A * Math.Clamp(factor, 0, 1), 0, 255),
            solid.Color.R, solid.Color.G, solid.Color.B));
        brush.Freeze();
        return brush;
    }

    private static Geometry GeometryFor(string kind)
    {
        if (kind is "Desktop" or "Here" or "Open" or "Done" or "Broken" or "File")
            return BoxDotArtwork.Icons[kind.ToLowerInvariant()].Outline;
        var data = PathData(kind);
        return GeometryCache.GetOrAdd(data, static value =>
        {
            var geometry = Geometry.Parse(value);
            geometry.Freeze();
            return geometry;
        });
    }

    private static string PathData(string kind) => kind switch
    {
        "Clear" => "M6,6 L18,18 M18,6 L6,18",
        "Check" => "M12,3 L20,7 L18,17 L12,21 L6,17 L4,7 Z M8,12 L11,15 L16,9",
        "Assistant" => "M5,19 L17,7 M14,4 L20,10 M5,5 L5,9 M3,7 L7,7 M18,15 L18,21 M15,18 L21,18",
        "Lock" => "M7,10 L7,7 A5,5 0 0 1 17,7 L17,10 M5,10 L19,10 L19,21 L5,21 Z M12,14 L12,17",
        "Up" => "M12,20 L12,4 M6,10 L12,4 L18,10",
        "Refresh" => "M19,8 A8,8 0 1 0 20,15 M19,3 L19,8 L14,8",
        "Create" => "M5,8 L12,4 L19,8 L19,17 L12,21 L5,17 Z M5,8 L12,12 L19,8 M12,12 L12,21 M9,6 L16,10",
        "Document" => "M7,4 L14,4 L18,8 L18,14 M14,4 L14,8 L18,8 M7,4 L7,17 L11,17 M10,10 L13,10 M12,17 L20,17 M18,14 L21,17 L18,20",
        "Image" => "M5,5 L19,5 L19,19 L5,19 Z M5,16 L10,11 L14,15 L16,13 L19,16 M14,8 L16,8",
        "Records" => "M7,5 L18,5 L18,19 L7,19 Z M4,8 L7,8 M4,12 L7,12 M4,16 L7,16 M10,9 L15,9 M10,12 L15,12 M10,15 L13,15",
        "Appearance" => "M5,15 L5,8 L12,4 L19,8 L19,15 L12,20 Z M5,8 L12,12 L19,8 M12,12 L12,20",
        "Settings" => "M5,7 L19,7 M5,12 L19,12 M5,17 L19,17 M9,5 L9,9 M15,10 L15,14 M10,15 L10,19",
        "Browse" => "M4,8 L4,18 L20,18 L20,9 L12,9 L10,6 L4,6 Z",
        "Help" => "M5,5 L11,5 L12,7 L13,5 L19,5 L19,19 L13,19 L12,17 L11,19 L5,19 Z M12,7 L12,17",
        _ => "M5,9 L5,18 L19,18 L19,9 M5,9 L8,6 L16,6 L19,9 M12,9 L12,15 M9,12 L12,15 L15,12",
    };
}

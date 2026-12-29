using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using UnZipTool.App.Background;

namespace UnZipTool.App;

public partial class MainWindow
{
    /// <summary>轨道矢量的设计尺寸；布局时统一缩放到 480，围绕 400 的投放圆。</summary>
    private const double OrbitLayerSize = 620;
    private const double OrbitLayerExtent = 480;

    /// <summary>与投放圆共享画布圆心 (310,270)，底缘 510，文件表从 550 开始。</summary>
    private const double OrbitLayerLeft = 70;

    private const double OrbitLayerTop = 30;

    internal const string OrbitLayerTag = "SatelliteOrbitLayer";

    private GalaxyBackdropAnimator? _orbitAnimator;
    private RotateTransform? _orbitOuterSpin;
    private RotateTransform? _orbitMidSpin;
    private RotateTransform? _orbitInnerSpin;

    internal GalaxyBackdropAnimator? OrbitAnimator => _orbitAnimator;

    internal bool OrbitLayerAttached { get; private set; }

    /// <summary>
    /// 挂上轨道层并起转。由 <c>BuildSatelliteScene</c> 在重挂真实控件之后调用；
    /// 装饰与驱动器都登记进还原链，切主题时与场景一起拆净。
    /// </summary>
    private void ApplySatelliteOrbit(Canvas canvas, MaterialPalette material)
    {
        StopSatelliteOrbit();

        var layer = BuildSatelliteOrbitLayer(material);
        Canvas.SetLeft(layer, OrbitLayerLeft);
        Canvas.SetTop(layer, OrbitLayerTop);
        canvas.Children.Add(layer);
        OrbitLayerAttached = true;

        // 整层拆除：先停表（Dispose 会顺带把角度复位），再把装饰从画布摘下
        _referenceUndo.Add(() =>
        {
            StopSatelliteOrbit();
            if (ReferenceEquals(layer.Parent, canvas))
            {
                canvas.Children.Remove(layer);
            }

            OrbitLayerAttached = false;
        });

        StartSatelliteOrbit();
    }

    /// <summary>
    /// 建轨道装饰层：外环（实线 + 3 段亮弧 + 4 枚标记）、中环（24 段刻度）、内环（两段弧）。
    /// 全部 <c>IsHitTestVisible = false</c>、全部矢量（无位图、无模糊、无动画依赖）。
    /// </summary>
    private FrameworkElement BuildSatelliteOrbitLayer(MaterialPalette material)
    {
        var layer = new Grid
        {
            Width = OrbitLayerSize,
            Height = OrbitLayerSize,
            LayoutTransform = new ScaleTransform(OrbitLayerExtent / OrbitLayerSize, OrbitLayerExtent / OrbitLayerSize),
            IsHitTestVisible = false,
            Tag = OrbitLayerTag,
        };

        var center = OrbitLayerSize / 2;
        var glass = new LinearGradientBrush();
        glass.GradientStops.Add(new GradientStop(Color.FromArgb(205, 221, 253, 255), 0));
        glass.GradientStops.Add(new GradientStop(Color.FromArgb(160, 38, 155, 236), 0.35));
        glass.GradientStops.Add(new GradientStop(Color.FromArgb(210, 193, 243, 255), 0.7));
        glass.GradientStops.Add(new GradientStop(Color.FromArgb(130, 71, 149, 233), 1));
        glass.StartPoint = new Point(0, 0); glass.EndPoint = new Point(1, 1); glass.Freeze();
        layer.Children.Add(new Ellipse { Width = 574, Height = 574, Stroke = glass, StrokeThickness = 12,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false });

        // 静态底环（不转）：让"轨道"在动画关掉时也仍然存在
        layer.Children.Add(OrbitEllipse(OrbitLayerSize - 8, 1.6, material, 0x8C));
        layer.Children.Add(OrbitEllipse(OrbitLayerSize - 74, 1.2, material, 0x59));
        layer.Children.Add(OrbitEllipse(OrbitLayerSize - 150, 1, material, 0x3D));

        // 三层各自旋转：外环 +、中环 −、内环 + 但更慢（不同速才像"多轨道"）
        _orbitOuterSpin = new RotateTransform(0, center, center);
        _orbitMidSpin = new RotateTransform(0, center, center);
        _orbitInnerSpin = new RotateTransform(0, center, center);

        var outer = OrbitSpinCanvas(_orbitOuterSpin);
        var mid = OrbitSpinCanvas(_orbitMidSpin);
        var inner = OrbitSpinCanvas(_orbitInnerSpin);

        foreach (var (start, span) in new[] { (0d, 62d), (120d, 46d), (238d, 54d) })
        {
            outer.Children.Add(OrbitArc(center, (OrbitLayerSize - 8) / 2, start, span, material, 2.6, 0xC8));
        }

        for (var i = 0; i < 4; i++)
        {
            var point = OrbitPoint(center, (OrbitLayerSize - 8) / 2, i * 90);
            var marker = new Ellipse
            {
                Width = 9, Height = 9,
                Fill = FrozenBrush(Shade(material.Bright.R, material.Bright.G, material.Bright.B, 0xF0)),
                Stroke = FrozenBrush(Shade(0xFF, 0xFF, 0xFF, 0xE6)), StrokeThickness = 1.4, IsHitTestVisible = false,
            };
            Canvas.SetLeft(marker, point.X - 4.5);
            Canvas.SetTop(marker, point.Y - 4.5);
            outer.Children.Add(marker);
        }

        for (var i = 0; i < 24; i++)
        {
            var angle = i * 15;
            var from = OrbitPoint(center, (OrbitLayerSize - 74) / 2, angle);
            var to = OrbitPoint(center, ((OrbitLayerSize - 74) / 2) - 7, angle);
            mid.Children.Add(new Line
            {
                X1 = from.X, Y1 = from.Y, X2 = to.X, Y2 = to.Y,
                Stroke = FrozenBrush(Shade(material.Bright.R, material.Bright.G, material.Bright.B,
                    i % 3 == 0 ? (byte)0xAA : (byte)0x5C)),
                StrokeThickness = i % 3 == 0 ? 1.8 : 1, IsHitTestVisible = false,
            });
        }

        inner.Children.Add(OrbitArc(center, (OrbitLayerSize - 150) / 2, 40, 96, material, 2, 0x9E));
        inner.Children.Add(OrbitArc(center, (OrbitLayerSize - 150) / 2, 210, 74, material, 2, 0x7A));

        layer.Children.Add(outer);
        layer.Children.Add(mid);
        layer.Children.Add(inner);
        return layer;
    }

    /// <summary>一个同尺寸的旋转画布（只装装饰，不参与命中测试）。</summary>
    private static Canvas OrbitSpinCanvas(RotateTransform spin) => new()
    {
        Width = OrbitLayerSize,
        Height = OrbitLayerSize,
        IsHitTestVisible = false,
        RenderTransform = spin,
        RenderTransformOrigin = new Point(0, 0),
    };

    /// <summary>一道轨道弧（按圆心 + 半径 + 起止角度画，不闭合）。</summary>
    private static Path OrbitArc(double center, double radius, double startDegrees, double spanDegrees,
        MaterialPalette material, double thickness, byte alpha)
    {
        var figure = new PathFigure
        {
            StartPoint = OrbitPoint(center, radius, startDegrees),
            IsClosed = false,
            IsFilled = false,
        };

        figure.Segments.Add(new ArcSegment
        {
            Point = OrbitPoint(center, radius, startDegrees + spanDegrees),
            Size = new Size(radius, radius),
            IsLargeArc = spanDegrees > 180,
            SweepDirection = SweepDirection.Clockwise,
        });

        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);

        return new Path
        {
            Data = geometry,
            Stroke = FrozenBrush(Shade(material.Bright.R, material.Bright.G, material.Bright.B, alpha)),
            StrokeThickness = thickness,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            IsHitTestVisible = false,
        };
    }

    /// <summary>圆上一枚同心圆（描边、无填充）。</summary>
    private static Ellipse OrbitEllipse(double size, double thickness, MaterialPalette material, byte alpha) => new()
    {
        Width = size,
        Height = size,
        StrokeThickness = thickness,
        IsHitTestVisible = false,
        Stroke = FrozenBrush(Shade(material.Bright.R, material.Bright.G, material.Bright.B, alpha)),
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>极坐标 → 画布坐标（0° 在正上方，顺时针为正，与屏幕观感一致）。</summary>
    private static Point OrbitPoint(double center, double radius, double degrees)
    {
        var radians = (degrees - 90) * Math.PI / 180;
        return new Point(center + (Math.Cos(radians) * radius), center + (Math.Sin(radians) * radius));
    }

    /// <summary>冻结画刷（装饰层在构造期一次性建好，运行期只改角度）。</summary>
    private static SolidColorBrush FrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    // ───────────────────────── 启停 ─────────────────────────

    /// <summary>
    /// 起转：条件与星河完全一致（可见 / 未最小化 / 非忙碌 / 未关闭 / 未关机 / 渲染可用 /
    /// 用户开着「动态背景」开关）。任意一项不满足就停表并把三个环的角度复位。
    /// </summary>
    private void StartSatelliteOrbit()
    {
        if (_orbitOuterSpin is null)
        {
            return;
        }

        var animator = new GalaxyBackdropAnimator(new TranslateTransform(), [])
        {
            EnabledByUser = AppSettings.Load().AnimateDynamicBackground,
            ThemeIsGalaxy = true,
            WindowVisible = IsVisible,
            WindowMinimized = WindowState == WindowState.Minimized,
            IsBusy = _viewModel.IsBusy,
            RenderCapable = SystemParameters.ClientAreaAnimation,
            AngleSink = ApplyOrbitAngle,
        };

        _orbitAnimator = animator;
        SynchronizeGalaxyWindowState();
        ApplyOrbitAngle(animator.Angle);

        AppSettings.Saved += OnBackdropSettingsSaved;
    }

    /// <summary>把驱动器算出的角度写进三个环（中环反向、内环半速，做出"多轨道"层次）。</summary>
    private void ApplyOrbitAngle(double angle)
    {
        if (_orbitOuterSpin is { } outer)
        {
            outer.Angle = angle;
        }

        if (_orbitMidSpin is { } mid)
        {
            mid.Angle = -angle * 1.6;
        }

        if (_orbitInnerSpin is { } inner)
        {
            inner.Angle = angle * 0.55;
        }
    }

    /// <summary>整层停掉轨道旋转并解绑（切主题 / 关闭 / 重建场景都会走）。</summary>
    private void StopSatelliteOrbit()
    {
        if (_orbitAnimator is not { } animator)
        {
            ApplyOrbitAngle(0);
            return;
        }

        AppSettings.Saved -= OnBackdropSettingsSaved;
        animator.MarkClosing();
        animator.Dispose();
        _orbitAnimator = null;
        ApplyOrbitAngle(0);
    }

    internal double OrbitAngle => _orbitAnimator?.Angle ?? 0;
}

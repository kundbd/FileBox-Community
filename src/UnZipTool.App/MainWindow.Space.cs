using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace UnZipTool.App;

/// <summary>
/// 空间工作台（<see cref="AppVisualTheme.Space"/>）的背景与装饰绘制。
///
/// ## 为什么自成一文件
///
/// 这套主题的背景是**渐变 + 光斑 + 轨道装饰**，不是换几个画刷就能表达的。
/// 所以这里用代码画一层纯矢量的「背板」，插到 <c>EditorialShell</c> 最底层：
///
/// · 不新增任何图片资源（全是 Geometry / Shape，无位图依赖，单文件发布同样成立）；
/// · 不用 <c>BlurEffect</c> / <c>DropShadowEffect</c>（大模糊会明显吃 GPU / 内存），
///   层次靠半透明圆形叠色做出来；
/// · 整层 <c>IsHitTestVisible = false</c>：装饰绝不抢拖放区与按钮的命中测试；
/// · 只登记一个宿主 Grid，切走时整层移除 —— 可完全还原，不留残影。
/// </summary>
public partial class MainWindow
{
    private Grid? _spaceBackdrop;

    /// <summary>
    /// 主内容区下方还有几行（仅空间工作台会新增底部导航行）。
    ///
    /// <c>RowsThatFit</c> 用它把底部导航占掉的高度从「可放几行」里扣掉；
    /// 其它主题没有额外行，返回 0，行为与之前完全一致。
    /// </summary>
    private double ShellBottomReserveHeight
    {
        get
        {
            var reserve = 0d;
            for (var i = Grid.GetRow(MainGrid) + 1; i < EditorialShell.RowDefinitions.Count; i++)
            {
                reserve += EditorialShell.RowDefinitions[i].ActualHeight;
            }

            return reserve;
        }
    }

    /// <summary>挂上空间背板（已挂过则只更新跨行数，避免重复插入）。</summary>
    private void ApplySpaceArtwork()
    {
        // 工作台场景已有独立的矢量背景和布局，不再叠加拼贴渐变。
        if (ReferenceSceneActive)
        {
            return;
        }

        _spaceBackdrop ??= BuildSpaceBackdrop();

        if (!ReferenceEquals(_spaceBackdrop.Parent, EditorialShell))
        {
            Grid.SetRow(_spaceBackdrop, 0);
            Grid.SetColumn(_spaceBackdrop, 0);
            Grid.SetColumnSpan(_spaceBackdrop, 2);
            EditorialShell.Children.Insert(0, _spaceBackdrop);
        }

        // 底部导航行是 ApplyVisualLayout 后加进来的，行数按当前实际值跟随
        Grid.SetRowSpan(_spaceBackdrop, Math.Max(1, EditorialShell.RowDefinitions.Count));

        // 贴着真实控件的拼贴层（玻璃叠片 / 折角纸 / 错位底板）
        ApplySpaceScene();
    }

    /// <summary>整层移除（切到其它主题时调用）。</summary>
    private void RestoreSpaceArtwork()
    {
        // 参考场景先把真实控件搬回原父容器原索引，再让 Snapshot 还原 DP 值。
        RestoreReferenceScene();

        if (_spaceBackdrop?.Parent is Panel panel)
        {
            panel.Children.Remove(_spaceBackdrop);
        }

        // 拼贴层是贴着控件的独立元素，和背板一样整层摘下
        RestoreSpaceScene();
    }

    /// <summary>
    /// 冰蓝 / 淡紫的斜向层次 + 光斑 + 轨道装饰。
    ///
    /// 底色走 <c>DynamicResource</c> 取主题页面色，两层斜向渐变与光斑都是**半透明叠色** ——
    /// 于是浅色下是冰蓝淡紫渐变，深色下自动变成深靛上的极光感，
    /// 用户在「关于」页切换明暗后不需要重建这一层也不会留下旧底色。
    /// </summary>
    private static Grid BuildSpaceBackdrop()
    {
        var host = new Grid { IsHitTestVisible = false, ClipToBounds = true };
        host.SetResourceReference(Panel.BackgroundProperty, "ApplicationPageBackgroundThemeBrush");

        // 淡紫（左上 → 右下）与冰蓝（右上 → 左下）：两个方向各一层，交界处自然过渡
        host.Children.Add(Sheen(new Point(0, 0), new Point(1, 1), 0x7C, 0x6B, 0xE8, 0x26));
        host.Children.Add(Sheen(new Point(1, 0), new Point(0, 1), 0x35, 0xC2, 0xE0, 0x1E));

        // 两枚无模糊光斑：靠半透明圆叠色分层次，代价只有一次填充
        host.Children.Add(Glow(380, 0xC9, 0xDE, 0xFF, 0x55, HorizontalAlignment.Left, VerticalAlignment.Top, new Thickness(-120, -140, 0, 0)));
        host.Children.Add(Glow(470, 0xDD, 0xD2, 0xFF, 0x42, HorizontalAlignment.Right, VerticalAlignment.Bottom, new Thickness(0, 0, -150, -70)));

        // 细轨道：把「工作台」的空间感做出来，但保持清爽
        host.Children.Add(new Ellipse
        {
            Width = 540, Height = 540, Stroke = Tint(0x9F, 0xB6, 0xE8, 0x40), StrokeThickness = 1,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, -190, -160, 0), IsHitTestVisible = false,
        });
        host.Children.Add(new Ellipse
        {
            Width = 300, Height = 300, Stroke = Tint(0xB9, 0xA9, 0xEE, 0x38), StrokeThickness = 1,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(-90, 0, 0, -110), IsHitTestVisible = false,
        });

        return host;
    }

    /// <summary>一层斜向的半透明色纱（从纯色渐隐到全透明）。</summary>
    private static Rectangle Sheen(Point start, Point end, byte r, byte g, byte b, byte alpha)
    {
        var brush = new LinearGradientBrush { StartPoint = start, EndPoint = end };
        brush.GradientStops.Add(new GradientStop(Shade(r, g, b, alpha), 0));
        brush.GradientStops.Add(new GradientStop(Shade(r, g, b, 0x00), 1));
        brush.Freeze();

        return new Rectangle { Fill = brush, IsHitTestVisible = false };
    }

    /// <summary>圆形光斑（无模糊：纯半透明填充）。</summary>
    private static Ellipse Glow(
        double size, byte r, byte g, byte b, byte alpha,
        HorizontalAlignment horizontal, VerticalAlignment vertical, Thickness margin) => new()
        {
            Width = size, Height = size, Fill = SoftGlow(r, g, b, alpha),
            HorizontalAlignment = horizontal, VerticalAlignment = vertical,
            Margin = margin, IsHitTestVisible = false,
        };

    private static Brush SoftGlow(byte r, byte g, byte b, byte alpha)
    {
        var brush = new RadialGradientBrush();
        brush.GradientStops.Add(new GradientStop(Shade(r, g, b, alpha), 0));
        brush.GradientStops.Add(new GradientStop(Shade(r, g, b, (byte)(alpha / 3)), 0.55));
        brush.GradientStops.Add(new GradientStop(Shade(r, g, b, 0), 1));
        brush.Freeze();
        return brush;
    }

    /// <summary>冻结的纯色画刷（可安全共享，无变更通知开销）。</summary>
    private static SolidColorBrush Tint(byte r, byte g, byte b, byte alpha = 0xFF)
    {
        var brush = new SolidColorBrush(Shade(r, g, b, alpha));
        brush.Freeze();
        return brush;
    }

    /// <summary>带透明度的色值。</summary>
    private static Color Shade(byte r, byte g, byte b, byte alpha = 0xFF) => Color.FromArgb(alpha, r, g, b);
}

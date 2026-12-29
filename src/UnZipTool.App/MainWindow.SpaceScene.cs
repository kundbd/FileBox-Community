using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace UnZipTool.App;

public partial class MainWindow
{
    /// <summary>装饰铺张程度：窗口越大越敢摆。</summary>
    private enum SpaceSceneTier
    {
        /// <summary>矮窗口（高度 &lt; 760）：只留最必要的骨架，角度最小。</summary>
        Compact = 0,

        /// <summary>中等窗口：有倾斜、有错位，但不放折角纸与玻璃。</summary>
        Room = 1,

        /// <summary>宽屏（≥ 1100x760）：完整拼贴。</summary>
        Wide = 2,
    }

    private sealed record SpaceDecor(FrameworkElement Element, SpaceSceneTier MinTier, Panel Host);

    private readonly List<SpaceDecor> _spaceDecor = [];
    private bool _spaceDecorBuilt;

    internal const string SpaceSceneTag = "SpaceScene";

    /// <summary>中心旋转原点：所有倾斜都绕自身中心，包围盒扩张最小。</summary>
    private static readonly Point SpacePivot = new(0.5, 0.5);

    private static readonly Dictionary<double, RotateTransform> SpaceTilts = [];

    /// <summary>冻结并缓存倾斜角（同一个角度只建一个 Freezable，可跨元素共享）。</summary>
    private static RotateTransform Tilt(double angle)
    {
        if (!SpaceTilts.TryGetValue(angle, out var transform))
        {
            transform = new RotateTransform(angle);
            transform.Freeze();
            SpaceTilts[angle] = transform;
        }

        return transform;
    }

    private SpaceSceneTier CurrentSpaceSceneTier =>
        IsWideWorkspace ? SpaceSceneTier.Wide : IsCompactWindow ? SpaceSceneTier.Compact : SpaceSceneTier.Room;

    private (double Height, double BottomGap, double Angle) SpaceDragMetrics() => CurrentSpaceSceneTier switch
    {
        SpaceSceneTier.Wide => (132, 30, -1.6),
        SpaceSceneTier.Room => (96, 26, -1.2),
        _ => (36, 12, -0.6),
    };

    private void ApplySpaceSceneLayout()
    {
        var tier = CurrentSpaceSceneTier;
        var (dragHeight, dragGap, dragAngle) = SpaceDragMetrics();

        // ① 主拖放卡：宽屏只占左列（右侧留给折角纸叠与输出卡），窄窗口铺满整行。
        //    圆角放大到 18 与玻璃叠片同源，倾斜 -1.6° 起 —— 这一条就是
        //    「去掉原先不做任何倾斜 / 变换的限制」。
        Remember(DragArea, Grid.ColumnSpanProperty, Border.CornerRadiusProperty, Border.PaddingProperty,
                FrameworkElement.HeightProperty, FrameworkElement.MarginProperty,
                FrameworkElement.RenderTransformProperty, FrameworkElement.RenderTransformOriginProperty)
            .Set(Grid.ColumnSpanProperty, tier == SpaceSceneTier.Wide ? 1 : 2)
            .Set(Border.CornerRadiusProperty, new CornerRadius(18))
            .Set(Border.PaddingProperty, new Thickness(0))
            .Set(FrameworkElement.HeightProperty, dragHeight)
            .Set(FrameworkElement.MarginProperty, new Thickness(0, 4, 0, dragGap))
            .Set(FrameworkElement.RenderTransformProperty, Tilt(dragAngle))
            .Set(FrameworkElement.RenderTransformOriginProperty, SpacePivot);
        Remember(DragDash, Controls.DashedRoundedRectangle.CornerRadiusProperty)
            .Set(Controls.DashedRoundedRectangle.CornerRadiusProperty, 18d);

        // ② 打开栏：列宽不再等分（左宽右窄），三张卡各自错位 + 轻微倾斜。
        //    比例不对称才是「空间感」的来源；等分列宽会让三张卡在大窗口下
        //    又变回整齐的目录卡片。
        Remember(EditorialHero.ColumnDefinitions[0], ColumnDefinition.WidthProperty)
            .Set(ColumnDefinition.WidthProperty, Star(tier == SpaceSceneTier.Wide ? 2.95 : 2.4));
        Remember(EditorialHero.ColumnDefinitions[1], ColumnDefinition.WidthProperty)
            .Set(ColumnDefinition.WidthProperty, Star(tier == SpaceSceneTier.Wide ? 1.62 : 1.6));
        Remember(EditorialHero.ColumnDefinitions[2], ColumnDefinition.WidthProperty)
            .Set(ColumnDefinition.WidthProperty, Star(tier == SpaceSceneTier.Wide ? 2.28 : 2.0));

        // 三张卡的错位：检查卡**上提**（负上边距）成为右上角、助手卡**下压右挪**，
        // 打开卡垫在左边把行撑住。负边距让错位不额外吃掉行高 —— 这是「高低错落」
        // 不需要新增 Grid 行的原因，也是宽屏下文件列表仍能显示 5 行的原因。
        //
        // 紧凑档同时把卡的上下内边距收小（-8）：错位如果不能落在「行高不变」的
        // 余量里，就会被底部导航与状态栏挤掉 —— 640 高的窗口没有多余空间。
        var (archiveMargin, checkMargin, assistantMargin) = tier switch
        {
            SpaceSceneTier.Wide => (new Thickness(0, 0, 18, 0), new Thickness(0, -14, 12, 16), new Thickness(20, 22, 0, -8)),
            SpaceSceneTier.Room => (new Thickness(0, 0, 14, 0), new Thickness(0, -10, 10, 12), new Thickness(14, 16, 0, -6)),
            _ => (new Thickness(0, 0, 12, 0), new Thickness(0, -6, 8, 6), new Thickness(10, 6, 0, 0)),
        };
        var tiltScale = tier == SpaceSceneTier.Wide ? 1 : tier == SpaceSceneTier.Room ? 0.75 : 0.6;
        var cardPadding = tier == SpaceSceneTier.Compact ? new Thickness(10, 6, 10, 6) : (Thickness?)null;
        ApplySpaceCard(EditorialArchiveCard, archiveMargin, -1.2 * tiltScale, cardPadding);
        ApplySpaceCard(EditorialCheckCard, checkMargin, -2.0 * tiltScale, cardPadding);
        ApplySpaceCard(EditorialAssistantCard, assistantMargin, 2.0 * tiltScale, cardPadding);

        ApplySpacePortal();

        // ③ 底部浮动导航：整体 -0.5° 轻轻歪一点。
        Remember(EditorialRail, FrameworkElement.RenderTransformProperty, FrameworkElement.RenderTransformOriginProperty)
            .Set(FrameworkElement.RenderTransformProperty, Tilt(-0.5))
            .Set(FrameworkElement.RenderTransformOriginProperty, SpacePivot);
    }

    private void ApplySpaceCard(Border card, Thickness margin, double angle, Thickness? padding = null)
    {
        Remember(card, FrameworkElement.MarginProperty, FrameworkElement.RenderTransformProperty,
                FrameworkElement.RenderTransformOriginProperty)
            .Set(FrameworkElement.MarginProperty, margin)
            .Set(FrameworkElement.RenderTransformProperty, Tilt(angle))
            .Set(FrameworkElement.RenderTransformOriginProperty, SpacePivot);

        if (padding is not null)
        {
            Remember(card, Border.PaddingProperty).Set(Border.PaddingProperty, padding.Value);
        }
    }

    private static GridLength Star(double weight) => new(weight, GridUnitType.Star);

    // ─────────────────────────────────────────────────────────────
    // ─────────────────────────────────────────────────────────────

    private void ApplySpaceScene()
    {
        BuildSpaceDecorOnce();
        AttachSpaceDecor();
        var tier = CurrentSpaceSceneTier;
        ArrangeSpacePortalDecor();
        foreach (var decor in _spaceDecor)
        {
            decor.Element.Visibility = _viewModel.IsExtractMode && !_viewModel.IsBusy && tier >= decor.MinTier
                ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    /// <summary>整体摘下（切到其它主题、或下一轮重排前调用）。</summary>
    private void RestoreSpaceScene()
    {
        RestoreSpacePortal();
        foreach (var decor in _spaceDecor)
        {
            if (decor.Element.Parent is Panel panel)
            {
                panel.Children.Remove(decor.Element);
            }
        }
    }

    private void AttachSpaceDecor()
    {
        // 倒序插到最前：列表里靠前的元素最终画在更底层（玻璃在卡后面）
        for (var i = _spaceDecor.Count - 1; i >= 0; i--)
        {
            var decor = _spaceDecor[i];
            if (decor.Element.Parent is null)
            {
                decor.Host.Children.Insert(0, decor.Element);
            }
        }
    }

    private void BuildSpaceDecorOnce()
    {
        if (_spaceDecorBuilt)
        {
            return;
        }

        _spaceDecorBuilt = true;
        var dragGrid = (Panel)DragArea.Child;

        // ① 主拖放卡背后的两片透明玻璃：-5° / -2.6° 错位叠放。
        //    只靠半透明填充 + 细描边分层次，不用 BlurEffect（模糊明显吃 GPU）。
        _spaceDecor.Add(new SpaceDecor(
            GlassPlate(new Thickness(30, 30, 32, 0), 112, -5.0, Tint(0xFF, 0xFF, 0xFF, 0x18), Tint(0x9F, 0xB6, 0xE8, 0x46), row: 3, column: 0),
            SpaceSceneTier.Wide, MainGrid));
        _spaceDecor.Add(new SpaceDecor(
            GlassPlate(new Thickness(56, 46, 10, 0), 100, -2.6, Tint(0xFF, 0xFF, 0xFF, 0x12), Tint(0xB9, 0xA9, 0xEE, 0x3C), row: 3, column: 0),
            SpaceSceneTier.Wide, MainGrid));

        // ② 折角纸（中上、主卡右侧）：ZIP / RAR / 7Z 三种彩色，矢量自绘
        _spaceDecor.Add(new SpaceDecor(PaperCluster(), SpaceSceneTier.Wide, MainGrid));

        // ③ 文件列表与输出卡下面的错位底板：让「真实控件」看起来是压在一叠玻璃上
        _spaceDecor.Add(new SpaceDecor(
            GlassPlate(new Thickness(14, 16, -8, -10), double.NaN, -1.1, Tint(0xFF, 0xFF, 0xFF, 0x10), Tint(0x9F, 0xB6, 0xE8, 0x33), row: 4, column: 0),
            SpaceSceneTier.Room, MainGrid));
        _spaceDecor.Add(new SpaceDecor(
            GlassPlate(new Thickness(-6, 26, 10, -12), double.NaN, 1.6, Tint(0xDD, 0xD2, 0xFF, 0x14), Tint(0xB9, 0xA9, 0xEE, 0x33), row: 4, column: 1),
            SpaceSceneTier.Wide, MainGrid));

        // ④ 主卡内部：左侧折角纸小样 + 右侧轨道圈，填掉「大卡中间只有一行字」的空洞
        _spaceDecor.Add(new SpaceDecor(DragTrayDecor(), SpaceSceneTier.Wide, dragGrid));
    }

    /// <summary>
    /// 透明玻璃片。固定高度 + 对齐 + 边距定位（宽度交给 Grid 拉伸），
    /// 因此不依赖 <c>ActualWidth</c>，不会引起测量反馈。
    /// </summary>
    private static Border GlassPlate(Thickness margin, double height, double angle, Brush fill, Brush stroke,
        int? row = null, int? column = null)
    {
        var stretch = double.IsNaN(height);
        var plate = new Border
        {
            Margin = margin,
            CornerRadius = new CornerRadius(20),
            Background = fill,
            BorderBrush = stroke,
            BorderThickness = new Thickness(1),
            IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = stretch ? VerticalAlignment.Stretch : VerticalAlignment.Top,
            RenderTransform = Tilt(angle),
            RenderTransformOrigin = SpacePivot,
            Tag = SpaceSceneTag,
        };

        if (!stretch)
        {
            plate.Height = height;
        }

        if (row is not null)
        {
            Grid.SetRow(plate, row.Value);
        }

        if (column is not null)
        {
            Grid.SetColumn(plate, column.Value);
        }

        return plate;
    }

    /// <summary>
    /// 中上方的 ZIP / RAR / 7Z 彩色折角纸：三张纸各自角度不同，压在一块半透明玻璃上。
    /// 画布固定 226×128，宽屏时落在主 Grid 右列 —— 主拖放卡右侧的留白里。
    /// </summary>
    private static FrameworkElement PaperCluster()
    {
        var canvas = new Canvas
        {
            Width = 226,
            Height = 128,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 12, 6, 0),
            IsHitTestVisible = false,
            RenderTransform = Tilt(-3.0),
            RenderTransformOrigin = SpacePivot,
            Tag = SpaceSceneTag,
        };
        Grid.SetRow(canvas, 3);
        Grid.SetColumn(canvas, 1);

        var glass = new Border
        {
            Width = 206,
            Height = 112,
            CornerRadius = new CornerRadius(18),
            Background = Tint(0xFF, 0xFF, 0xFF, 0x14),
            BorderBrush = Tint(0xC9, 0xDE, 0xFF, 0x3A),
            BorderThickness = new Thickness(1),
            RenderTransform = Tilt(1.6),
            RenderTransformOrigin = SpacePivot,
            IsHitTestVisible = false,
        };
        Canvas.SetLeft(glass, 10);
        Canvas.SetTop(glass, 8);
        canvas.Children.Add(glass);

        canvas.Children.Add(Paper(8, 30, 86, 64, -9, Tint(0x58, 0x95, 0xFF), Tint(0x9C, 0xBC, 0xFF), Brushes.White, "ZIP"));
        canvas.Children.Add(Paper(74, 10, 88, 66, 4, Tint(0x99, 0x6A, 0xEC), Tint(0xCD, 0xAE, 0xFF), Brushes.White, "RAR"));
        canvas.Children.Add(Paper(132, 38, 86, 62, -2, Tint(0xFF, 0xA1, 0x62), Tint(0xFF, 0xCB, 0x9F), Brushes.White, "7Z"));

        // 拼贴编号：把「这是空间工作台的拼贴层」说清楚，也让右下角不空
        var caption = new TextBlock
        {
            Text = "SPACE / COLLAGE 01—03",
            FontSize = 8.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = Tint(0x4C, 0x5C, 0x9E, 0xB8),
            RenderTransform = Tilt(-3.0),
            RenderTransformOrigin = SpacePivot,
            IsHitTestVisible = false,
        };
        Canvas.SetLeft(caption, 20);
        Canvas.SetTop(caption, 104);
        canvas.Children.Add(caption);
        return canvas;
    }

    /// <summary>一张带折角的「纸」：正文 + 折角三角 + 格式标签。</summary>
    private static FrameworkElement Paper(double left, double top, double width, double height, double angle,
        Brush body, Brush fold, Brush ink, string label)
    {
        var notch = Math.Min(20, height * 0.36);
        var sheet = new Grid
        {
            Width = width,
            Height = height,
            IsHitTestVisible = false,
            RenderTransform = Tilt(angle),
            RenderTransformOrigin = SpacePivot,
            Tag = SpaceSceneTag,
        };

        sheet.Children.Add(new Path { Data = SheetGeometry(width, height, notch), Fill = body, Stroke = ink, StrokeThickness = 1, Opacity = 0.96 });
        sheet.Children.Add(new Path { Data = FoldGeometry(width, notch), Fill = fold });
        if (label.Length > 0)
        {
            sheet.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 13,
                FontWeight = FontWeights.Bold,
                Foreground = ink,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(8, 0, 0, 7),
                IsHitTestVisible = false,
            });
        }

        Canvas.SetLeft(sheet, left);
        Canvas.SetTop(sheet, top);
        return sheet;
    }

    /// <summary>纸张轮廓：右上角切掉一块（用 PathGeometry 而不是字符串，避开区域小数分隔符差异）。</summary>
    private static Geometry SheetGeometry(double width, double height, double notch)
    {
        var figure = new PathFigure { StartPoint = new Point(0, 0), IsClosed = true, IsFilled = true };
        figure.Segments.Add(new LineSegment(new Point(width - notch, 0), true));
        figure.Segments.Add(new LineSegment(new Point(width, notch), true));
        figure.Segments.Add(new LineSegment(new Point(width, height), true));
        figure.Segments.Add(new LineSegment(new Point(0, height), true));

        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        geometry.Freeze();
        return geometry;
    }

    private static Geometry FoldGeometry(double width, double notch)
    {
        var figure = new PathFigure { StartPoint = new Point(width, notch), IsClosed = true, IsFilled = true };
        figure.Segments.Add(new LineSegment(new Point(width - notch, 0), true));
        figure.Segments.Add(new LineSegment(new Point(width - notch, notch), true));

        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        geometry.Freeze();
        return geometry;
    }

    /// <summary>
    /// 主拖放卡内部的小装饰：左边一叠迷你折角纸、右边一圈虚线轨道。
    /// 卡本身 <c>ClipToBounds=true</c>，所以这些不会溢出卡外。
    /// </summary>
    private static Grid DragTrayDecor()
    {
        var host = new Grid
        {
            IsHitTestVisible = false,
            Margin = new Thickness(16, 0, 16, 0),
            Tag = SpaceSceneTag,
        };

        var papers = new Canvas
        {
            Width = 62,
            Height = 44,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            RenderTransform = Tilt(-5),
            RenderTransformOrigin = SpacePivot,
        };
        papers.Children.Add(Paper(0, 10, 30, 26, 6, Tint(0xE8, 0xF1, 0xFF, 0xD0), Tint(0xBF, 0xD6, 0xFF, 0xD0), Tint(0x1D, 0x4E, 0xD8, 0xD0), string.Empty));
        papers.Children.Add(Paper(16, 6, 30, 26, -3, Tint(0xF3, 0xEC, 0xFF, 0xD0), Tint(0xDC, 0xCB, 0xFF, 0xD0), Tint(0x6D, 0x28, 0xD9, 0xD0), string.Empty));
        papers.Children.Add(Paper(30, 12, 30, 26, 2, Tint(0xE6, 0xFA, 0xF6, 0xD8), Tint(0xB8, 0xEE, 0xDF, 0xD8), Tint(0x0F, 0x76, 0x6E, 0xD8), string.Empty));
        host.Children.Add(papers);

        var orbit = new Ellipse
        {
            Width = 58,
            Height = 58,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Stroke = Tint(0x9F, 0xB6, 0xE8, 0x55),
            StrokeThickness = 1,
            IsHitTestVisible = false,
        };
        orbit.StrokeDashArray.Add(3);
        orbit.StrokeDashArray.Add(4);
        host.Children.Add(orbit);
        return host;
    }
}

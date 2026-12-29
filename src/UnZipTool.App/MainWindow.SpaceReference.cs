using System.Windows;
using UnZipTool.App.ViewModels;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace UnZipTool.App;

public partial class MainWindow
{
    internal const double ReferenceSceneWidth = 1536;
    internal const double ReferenceSceneHeight = 880;

    private Grid? _referenceSceneHost;
    private Canvas? _referenceSceneCanvas;

    /// <summary>拖放高亮结束后要还原的卡面（见 <c>SetDragHighlight</c>）。</summary>
    private Brush? _referenceDragCardBackground;

    private readonly List<(FrameworkElement Element, Panel Parent, int Index)> _referenceReparent = [];
    private readonly List<Action> _referenceUndo = [];

    /// <summary>
    /// 参考场景只在「空间主题 + 宽屏 + 解压模式 + 不在解压中」时接管内容区。
    /// 窄窗口 / 其它主题 / 压缩转换模式 / 解压进行中，全部继续走 3.5 的稳定布局。
    /// </summary>
    internal bool ReferenceSceneActive =>
        VisualTheme == AppVisualTheme.Space && IsLoaded && IsWideWorkspace
        && _viewModel.IsExtractMode && !_viewModel.IsBusy;

    // ───────────────────────────── 构建 ─────────────────────────────

    private void ApplyReferenceSceneLayout()
    {
        RestoreReferenceScene();

        var host = _referenceSceneHost ??= new Grid { ClipToBounds = true };
        if (!ReferenceEquals(host.Parent, EditorialShell))
        {
            Grid.SetRow(host, 1);
            Grid.SetColumn(host, 0);
            Grid.SetColumnSpan(host, 2);
            EditorialShell.Children.Add(host);
        }

        host.Children.Clear();
        host.Children.Add(new Rectangle { Fill = ReferenceBackdropBrush(), IsHitTestVisible = false });

        var canvas = new Canvas { Width = ReferenceSceneWidth, Height = ReferenceSceneHeight };
        _referenceSceneCanvas = canvas;
        host.Children.Add(new Viewbox { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.Both, Child = canvas });

        // 主内容整块折叠：这一屏的定位完全由画布坐标决定，不再读 MainGrid 的行列。
        Remember(MainGrid, VisibilityProperty).Set(VisibilityProperty, Visibility.Collapsed);

        BuildReferenceDecor(canvas);
        BuildReferenceCards(canvas);
        BuildReferenceText(canvas);
        PolishReferenceScene(canvas);
        BuildReferenceGallery();

        // 底部的玻璃导航条与内容区共用同一幅矢量背景。
        // 单独一个 partial（MainWindow.SpaceLiquidDock.cs），全部改动走 Remember / _referenceUndo，
        // 与这一屏的其它重挂一样可整层还原。
        ApplySpaceLiquidDock(host);
    }

    /// <summary>按当前配色选择工作台场景，铺满内容行。</summary>
    private static Brush ReferenceBackdropBrush()
        => new ImageBrush(ThemeSceneArtwork.Office(AppTheme.CurrentIsDark)) { Stretch = Stretch.UniformToFill };

    private void BuildReferenceDecor(Canvas canvas)
    {
        // 两枚无模糊光斑：只在冰蓝底上分层次，不用全屏 BlurEffect。
        canvas.Children.Add(ReferenceGlow(520, 0xFF, 0xFF, 0xFF, 0x66, -140, -180));
        canvas.Children.Add(ReferenceGlow(620, 0xC9, 0xDE, 0xFF, 0x4A, 1050, 470));

        for (var i = 2; i >= 1; i--)
        {
            canvas.Children.Add(ReferencePlate(260 - (18 * i), 180 + (12 * i), 560, 335, -12 + (1.6 * i),
                Shade(0xFF, 0xFF, 0xFF, (byte)(0x28 - (i * 0x08))), 0xFF, 0xFF, 0xFF, 0x59));
        }

        canvas.Children.Add(ReferenceSparkle(438, 46));
    }

    /// <summary>真实卡片 + 漂浮图标的摆放（顺序即 Z 序）。</summary>
    private void BuildReferenceCards(Canvas canvas)
    {
        // ① 主拖放玻璃卡 (260,180) 560×335 -12°（真实控件，事件与绑定不动）
        PlaceInReferenceScene(DragArea, 260, 180, 560, 335, -12, GlassSurface(0.20));
        DragAreaGlass();

        // ② 3D 文件图标：浮在主卡之上，(330,50) 380×210
        var floatArt = ReferenceArchiveFloat();
        Canvas.SetLeft(floatArt, 330);
        Canvas.SetTop(floatArt, 50);
        canvas.Children.Add(floatArt);

        // ③ 检查卡 / 助手卡 / 输出卡
        PlaceInReferenceScene(EditorialCheckCard, 865, 55, 290, 280, -5, GlassSurface(0.20));
        PlaceInReferenceScene(EditorialAssistantCard, 1180, 80, 280, 280, 3, GlassSurface(0.20));
        PlaceInReferenceScene(EditorialOutputPane, 1185, 383, 290, 312, 3, GlassSurface(0.20));
        Remember(EditorialOutputNumber, VisibilityProperty).Set(VisibilityProperty, Visibility.Collapsed);
        Remember(EditorialOutputHeading, MarginProperty).Set(MarginProperty, new Thickness(0, 0, 0, 12));
        DecorateCheckCard();
        DecorateAssistantCard();

        // 文件卡公用同一坐标原点，错开的背片不应越过右侧输出面板。
        const double galleryX = 495, galleryY = 485;
        for (var i = 4; i >= 1; i--)
        {
            canvas.Children.Add(ReferencePlate(galleryX + (5 * i), galleryY + (8 * i), 650, 320, -3 + (0.8 * i),
                Shade(0xFF, 0xFF, 0xFF, (byte)(0x30 - (i * 0x04))), 0xFF, 0xFF, 0xFF, 0x55));
        }

        PlaceInReferenceScene(ArchiveContentCard, galleryX, galleryY, 650, 320, -3, null);
        Remember(ArchiveContentCard, Border.CornerRadiusProperty, Border.PaddingProperty)
            .Set(Border.CornerRadiusProperty, new CornerRadius(24))
            .Set(Border.PaddingProperty, new Thickness(0));

        // ⑤ 真实「开始解压」按钮 (1200,755) 280×65 +5°
        PlaceInReferenceScene(ExtractSelectedButton, 1193, 710, 280, 46, 3, null, 20);
        Remember(ExtractSelectedButton, Control.TemplateProperty, Control.PaddingProperty)
            .Set(Control.TemplateProperty, (ControlTemplate)FindResource("GlassSecondaryTemplate"))
            .Set(Control.PaddingProperty, new Thickness(0));
        PlaceInReferenceScene(ExtractStartButton, 1196, 770, 280, 62, 3, null, 20);
        Remember(ExtractStartButton, ContentControl.ContentProperty, Control.FontSizeProperty, Control.PaddingProperty)
            .Set(ContentControl.ContentProperty, ButtonLabel("开始解压", 18))
            .Set(Control.FontSizeProperty, 18d)
            .Set(Control.PaddingProperty, new Thickness(0));

        // ⑥ 小提示卡 (45,220) 180×180 -7° 与格式贴片 (110,640) 220×120 -14°
        canvas.Children.Add(ReferenceHintCard());
        canvas.Children.Add(ReferenceFormatSticker());

        //    放进一个满宽的透明容器再右对齐，宽度随内容变化也不会溢出画布
        var headerHost = new Grid { Width = ReferenceSceneWidth, Height = 52, IsHitTestVisible = true };
        Canvas.SetLeft(headerHost, 0);
        Canvas.SetTop(headerHost, 14);
        canvas.Children.Add(headerHost);
        PlaceInReferenceScene(EditorialHeaderActions, 0, 0, double.NaN, double.NaN, 0, null, 30);
        canvas.Children.Remove(EditorialHeaderActions);
        Remember(EditorialHeaderActions, MarginProperty).Set(MarginProperty, new Thickness(0, 0, 26, 0));
        EditorialHeaderActions.HorizontalAlignment = HorizontalAlignment.Right;
        EditorialHeaderActions.VerticalAlignment = VerticalAlignment.Center;
        Remember(EditorialHeaderActions, StackPanel.OrientationProperty)
            .Set(StackPanel.OrientationProperty, Orientation.Horizontal);
        headerHost.Children.Add(EditorialHeaderActions);
    }

    /// <summary>
    /// 标题与副标题：**新 TextBlock**，原来的 header 标题留在折叠的 MainGrid 里。
    /// </summary>
    private void BuildReferenceText(Canvas canvas)
    {
        canvas.Children.Add(ReferenceText("空间工作台", 44, FontWeights.Bold, 80, 50, 320, AppTheme.CurrentIsDark ? Brushes.White : Tint(0x1B, 0x2A, 0x4A)));
        canvas.Children.Add(ReferenceText("把压缩包放进来，让文件更有序", 18, FontWeights.Normal, 82, 110, 260, AppTheme.CurrentIsDark ? Brushes.AliceBlue : Tint(0x3A, 0x4A, 0x6B)));
    }

    // ───────────────────────── 真实控件的重挂 ─────────────────────────

    /// <summary>
    /// 把一个真实控件从原父容器搬到画布上。
    /// 记录原父容器与原索引（还原时按原位置插回），DP 值交给 Snapshot 还原。
    /// </summary>
    private void PlaceInReferenceScene(FrameworkElement element, double left, double top,
        double width, double height, double angle, Effect? effect, int? zIndex = null)
    {
        if (element.Parent is not Panel source || _referenceSceneCanvas is null
            || _referenceReparent.Any(entry => ReferenceEquals(entry.Element, element)))
        {
            return;
        }

        _referenceReparent.Add((element, source, source.Children.IndexOf(element)));
        source.Children.Remove(element);

        var snapshot = Remember(element, WidthProperty, HeightProperty, HorizontalAlignmentProperty, VerticalAlignmentProperty,
                RenderTransformProperty, RenderTransformOriginProperty, UIElement.EffectProperty, Panel.ZIndexProperty,
                MarginProperty, Canvas.LeftProperty, Canvas.TopProperty)
            .Set(MarginProperty,new Thickness(0))
            .Set(RenderTransformProperty, Tilt(angle)).Set(RenderTransformOriginProperty, SpacePivot)
            .Set(HorizontalAlignmentProperty, HorizontalAlignment.Left)
            .Set(VerticalAlignmentProperty, VerticalAlignment.Top)
            .Set(UIElement.EffectProperty, effect).Set(Panel.ZIndexProperty, zIndex ?? 0);

        if (!double.IsNaN(width))
        {
            snapshot.Set(WidthProperty, width);
        }

        if (!double.IsNaN(height))
        {
            snapshot.Set(HeightProperty, height);
        }

        Canvas.SetLeft(element, left);
        Canvas.SetTop(element, top);
        _referenceSceneCanvas.Children.Add(element);
    }

    /// <summary>拆掉参考场景：先把真实控件搬回原父容器的原索引，再撤销新增元素与宿主层。</summary>
    private void RestoreReferenceScene()
    {
        // 定时器继续跑会对着已经脱离可视化树的图层写属性。
        StopOrbitalBackdrop();

        for (var i = _referenceReparent.Count - 1; i >= 0; i--)
        {
            var (element, parent, index) = _referenceReparent[i];
            if (element.Parent is Panel current)
            {
                current.Children.Remove(element);
            }

            parent.Children.Insert(Math.Clamp(index, 0, parent.Children.Count), element);
        }

        _referenceReparent.Clear();

        // 场景宿主整层摘掉：必须在执行 _referenceUndo 之前做，
        // 否则后续撤销动作会对着已经脱离可视化树的图层写属性。
        // （Studio 场景用自己的宿主，登记在 _referenceUndo 里，本行对它是空操作。）
        if (_referenceSceneHost?.Parent is Panel sceneHost)
        {
            sceneHost.Children.Remove(_referenceSceneHost);
        }

        _referenceSceneHost = null;
        _referenceSceneCanvas = null;

        for (var i = _referenceUndo.Count - 1; i >= 0; i--)
        {
            _referenceUndo[i]();
        }

        _referenceUndo.Clear();
        _referenceDragCardBackground = null;
    }

    // ───────────────────────── 卡片内容扩展 ─────────────────────────

    private void DecorateCheckCard()
    {
        if (ExpandCard(EditorialCheckCard, "检查压缩包结构", "检测文件完整性", "识别潜在风险") is null)
        {
            return;
        }

        Remember(EditorialCheckButton, ContentControl.ContentProperty, HorizontalAlignmentProperty, MarginProperty)
            .Set(ContentControl.ContentProperty, Localization.Get("开始检查"))
            .Set(HorizontalAlignmentProperty, HorizontalAlignment.Left)
            .Set(MarginProperty, new Thickness(0, 10, 0, 0));
    }

    /// <summary>助手卡：同样扩展三条（智能分类 / 提取指定文件 / 按需整理），命令沿用。</summary>
    private void DecorateAssistantCard()
    {
        if (ExpandCard(EditorialAssistantCard, "智能分类文件", "提取指定文件", "按需整理文件") is null)
        {
            return;
        }

        Remember(EditorialAssistantButton, VerticalAlignmentProperty).Set(VerticalAlignmentProperty, VerticalAlignment.Bottom);
    }

    /// <summary>
    /// 把功能卡的一行副标题换成「圆形图标 + 三条带勾说明」。
    /// 原来的副标题与右侧装饰图收起（可还原），右列宽度归零，给 290 宽的卡腾出文字宽度。
    /// </summary>
    private Grid? ExpandCard(Border card, params string[] items)
    {
        if (card.Child is not Grid grid)
        {
            return null;
        }

        // 右列（宽屏时 90px 的装饰图列）在参考场景里归零
        if (grid.ColumnDefinitions.Count > 1)
        {
            Remember(grid.ColumnDefinitions[1], ColumnDefinition.WidthProperty)
                .Set(ColumnDefinition.WidthProperty, new GridLength(0));
        }

        var header = grid.Children.OfType<StackPanel>().FirstOrDefault();
        var glyph = header?.Children.OfType<Controls.TechIcon>().FirstOrDefault();
        if (header is not null && glyph is not null)
        {
            var icon = new Border
            {
                Width = 30, Height = 30, CornerRadius = new CornerRadius(15), Margin = new Thickness(0, 0, 9, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Background = new SolidColorBrush(Shade(0x2F, 0xA3, 0x6B)),
            };
            header.Children.Insert(0, icon);
            _referenceUndo.Add(() => header.Children.Remove(icon));
            Remember(glyph, VisibilityProperty).Set(VisibilityProperty, Visibility.Collapsed);
        }

        // 原来的副标题与卡片装饰图让位给三条说明
        foreach (var child in grid.Children.OfType<FrameworkElement>().Where(c => c is TextBlock or Image).ToArray())
        {
            Remember(child, VisibilityProperty).Set(VisibilityProperty, Visibility.Collapsed);
        }

        var bullets = new StackPanel { Margin = new Thickness(0, 4, 0, 4) };
        if (card == EditorialCheckCard)
        {
            var style = new Style(typeof(StackPanel));
            var trigger = new System.Windows.Data.Binding(nameof(MainViewModel.HasArchiveCheckResult));
            style.Triggers.Add(new DataTrigger { Binding = trigger, Value = true,
                Setters = { new Setter(VisibilityProperty, Visibility.Collapsed) } });
            bullets.Style = style;
        }
        foreach (var item in items)
        {
            var line = new TextBlock { FontSize = 12, Margin = new Thickness(0, 3, 0, 3), TextTrimming = TextTrimming.CharacterEllipsis };
            line.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
            line.Inlines.Add(new System.Windows.Documents.Run("✓  ") { Foreground = Tint(0x2F, 0xA3, 0x6B), FontWeight = FontWeights.Bold });
            line.Inlines.Add(new System.Windows.Documents.Run(Localization.Get(item)));
            bullets.Children.Add(line);
        }

        Grid.SetRow(bullets, 1);
        Grid.SetColumn(bullets, 0);
        Grid.SetColumnSpan(bullets, 2);
        grid.Children.Add(bullets);
        _referenceUndo.Add(() => grid.Children.Remove(bullets));
        return grid;
    }

    // ───────────────────────── 装饰零件 ─────────────────────────

    /// <summary>半透明白-冰蓝玻璃面：白色细描边 + 有限小范围阴影（不是整屏模糊）。</summary>
    private static Effect GlassSurface(double shadowOpacity) => new DropShadowEffect
    {
        BlurRadius = 24, ShadowDepth = 7, Direction = 270, Opacity = shadowOpacity,
        Color = Shade(0x2C, 0x3E, 0x6E),
    };

    /// <summary>主拖放卡的玻璃面 + 记录「拖放高亮结束后要还原的卡面」。</summary>
    private Brush DragAreaGlass()
    {
        var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0.7, 1) };
        if (AppTheme.CurrentIsDark)
        {
            brush.GradientStops.Add(new GradientStop(Shade(0x2A, 0x3A, 0x62, 0xF2), 0));
            brush.GradientStops.Add(new GradientStop(Shade(0x15, 0x20, 0x3F, 0xEE), 1));
        }
        else
        {
            brush.GradientStops.Add(new GradientStop(Shade(0xFF, 0xFF, 0xFF, 0xEC), 0));
            brush.GradientStops.Add(new GradientStop(Shade(0xED, 0xF3, 0xFF, 0xE2), 0.55));
            brush.GradientStops.Add(new GradientStop(Shade(0xE3, 0xE9, 0xFD, 0xE8), 1));
        }
        brush.Freeze();

        Remember(DragArea, Border.CornerRadiusProperty, Border.BorderBrushProperty, Border.BorderThicknessProperty,
                Border.BackgroundProperty, Border.PaddingProperty)
            .Set(Border.CornerRadiusProperty, new CornerRadius(28))
            .Set(Border.BorderBrushProperty, new SolidColorBrush(Shade(0xFF, 0xFF, 0xFF, 0xCC)))
            .Set(Border.BorderThicknessProperty, new Thickness(1))
            .Set(Border.BackgroundProperty, brush)
            .Set(Border.PaddingProperty, new Thickness(0));

        Remember(DragDash, MarginProperty, Controls.DashedRoundedRectangle.CornerRadiusProperty)
            .Set(MarginProperty, new Thickness(16))
            .Set(Controls.DashedRoundedRectangle.CornerRadiusProperty, 18d);

        if (DragArea.Child is Grid drop)
        {
            foreach (var child in drop.Children.OfType<FrameworkElement>().Where(c => !ReferenceEquals(c, DragDash)).ToArray())
            {
                Remember(child, VisibilityProperty).Set(VisibilityProperty, Visibility.Collapsed);
            }

            var content = ReferenceDragContent();
            drop.Children.Add(content);
            _referenceUndo.Add(() => drop.Children.Remove(content));
        }

        _referenceDragCardBackground = brush;
        return brush;
    }

    /// <summary>主卡内部：矢量云上传图标 + 标题 22 + 副标题 14 + 胶囊「选择文件」260×50。</summary>
    private UIElement ReferenceDragContent()
    {
        var panel = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };

        panel.Children.Add(new Path
        {
            Data = Geometry.Parse("M24,63 C10,63 8,42 23,38 C25,15 61,13 70,36 C92,31 100,61 80,65 M51,77 L51,43 M39,56 L51,43 L64,56"),
            Stroke = AppTheme.CurrentIsDark ? Brushes.LightBlue : Tint(0x5B, 0x70, 0xC3), StrokeThickness = 3.7,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
            Width = 116, Height = 84, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center,
            IsHitTestVisible = false,
        });

        panel.Children.Add(new TextBlock
        {
            Text = "拖入压缩包，开始解压", FontSize = 22, FontWeight = FontWeights.Bold,
            Foreground = AppTheme.CurrentIsDark ? Brushes.White : Tint(0x1B, 0x2A, 0x4A), Margin = new Thickness(0, 14, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
        });

        panel.Children.Add(new TextBlock
        {
            Text = "支持 ZIP / RAR / 7Z / 其它常见格式", FontSize = 14,
            Foreground = AppTheme.CurrentIsDark ? Brushes.AliceBlue : Tint(0x44, 0x55, 0x72), Margin = new Thickness(0, 8, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
        });

        var choose = new Button { Width = 260, Height = 50, Margin = new Thickness(0, 18, 0, 0), FontSize = 15 };
        choose.SetResourceReference(StyleProperty, "PrimaryButton");
        choose.Content = ButtonLabel("选择文件", 15);
        choose.Click += (sender, e) => { e.Handled = true; BrowseArchiveButton_Click(sender, e); };
        panel.Children.Add(choose);

        return panel;
    }

    /// <summary>按钮内容：文案（保留原按钮的所有绑定与命令）。</summary>
    private static UIElement ButtonLabel(string text, double fontSize)
        => new TextBlock { Text = Localization.Get(text), FontSize = fontSize, VerticalAlignment = VerticalAlignment.Center };

    /// <summary>Three folded sheets on a shared orbit, with native text at every DPI.</summary>
    private static UIElement ReferenceArchiveFloat()
    {
        var canvas = new Canvas { Width = 380, Height = 210, IsHitTestVisible = false };
        var ring = new Ellipse
        {
            Width = 365, Height = 102, StrokeThickness = 3,
            Stroke = new LinearGradientBrush(Shade(0x95, 0xBC, 0xFF, 0x66), Shade(0xA4, 0x67, 0xF7), 30),
            RenderTransform = Tilt(-12), RenderTransformOrigin = SpacePivot
        };
        Canvas.SetLeft(ring, 7);
        Canvas.SetTop(ring, 44);
        canvas.Children.Add(ring);

        void Sheet(string label, double x, double y, double angle, Color start, Color end)
        {
            var tile = new Grid
            {
                Width = 92, Height = 108, RenderTransform = Tilt(angle), RenderTransformOrigin = SpacePivot,
                Effect = GlassSurface(0.23)
            };
            var page = Geometry.Parse("M14 1H59L91 33V94Q91 107 78 107H14Q1 107 1 94V14Q1 1 14 1Z");
            tile.Children.Add(new Path
            {
                Data = page, Fill = new SolidColorBrush(end), RenderTransform = new TranslateTransform(0, 4)
            });
            tile.Children.Add(new Path
            {
                Data = page, Fill = new LinearGradientBrush(start, end, 58),
                Stroke = Tint(0xFF, 0xFF, 0xFF, 0x9D), StrokeThickness = 1.5
            });
            tile.Children.Add(new Path
            {
                Data = Geometry.Parse("M59 1L91 33V40L63 31Q57 28 59 1Z"), Fill = Tint(0x21, 0x22, 0x80, 0x40)
            });
            tile.Children.Add(new Path
            {
                Data = Geometry.Parse("M59 1L91 33H71Q59 33 59 21Z"),
                Fill = new LinearGradientBrush(Colors.White, start, 45), Stroke = Brushes.White, StrokeThickness = 0.8
            });
            tile.Children.Add(new TextBlock
            {
                Text = label, FontSize = 27, FontWeight = FontWeights.Bold,
                FontFamily = new FontFamily("Segoe UI"), Foreground = Brushes.White,
                Margin = new Thickness(0, 16, 0, 0), HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            });
            Canvas.SetLeft(tile, x);
            Canvas.SetTop(tile, y);
            canvas.Children.Add(tile);
        }
        Sheet("ZIP", 31, 70, -16, Shade(0x77, 0xD3, 0xFF), Shade(0x14, 0x5C, 0xEC));
        Sheet("RAR", 142, 23, -7, Shade(0xCB, 0x93, 0xFF), Shade(0x78, 0x35, 0xE3));
        Sheet("7Z", 254, 29, 9, Shade(0xFF, 0xCC, 0x64), Shade(0xEE, 0x66, 0x12));
        canvas.Children.Add(new Path
        {
            Data = Geometry.Parse("M10 131C7 208 375 114 370 62"),
            Stroke = new LinearGradientBrush(Shade(0x8A, 0x97, 0xFF), Colors.White, 8),
            StrokeThickness = 2.6, StrokeEndLineCap = PenLineCap.Round
        });
        canvas.Children.Add(ReferenceSparkle(105, 17));
        canvas.Children.Add(ReferenceSparkle(325, 127));
        return canvas;
    }

    /// <summary>主卡 / 文件卡背后的错位玻璃片（纯装饰）。</summary>
    private static Border ReferencePlate(double left, double top, double width, double height, double angle, Color fill, byte r, byte g, byte b, byte alpha)
    {
        var plate = new Border
        {
            Width = width, Height = height, CornerRadius = new CornerRadius(26),
            Background = new SolidColorBrush(fill), BorderBrush = new SolidColorBrush(Shade(r, g, b, alpha)),
            BorderThickness = new Thickness(1), RenderTransform = Tilt(angle), RenderTransformOrigin = SpacePivot,
            IsHitTestVisible = false, Tag = "SpaceReferencePlate",
        };
        Canvas.SetLeft(plate, left);
        Canvas.SetTop(plate, top);
        return plate;
    }

    private static Ellipse ReferenceGlow(double size, byte r, byte g, byte b, byte alpha, double left, double top)
    {
        var glow = new Ellipse { Width = size, Height = size, Fill = SoftGlow(r, g, b, alpha), IsHitTestVisible = false };
        Canvas.SetLeft(glow, left);
        Canvas.SetTop(glow, top);
        return glow;
    }

    private static FrameworkElement ReferenceSparkle(double left, double top)
    {
        var sparkle = new Path
        {
            Data = Geometry.Parse("M0,9 L2.6,2.6 L9,0 L2.6,-2.6 L0,-9 L-2.6,-2.6 L-9,0 L-2.6,2.6 Z"),
            Fill = Tint(0x6E, 0x8F, 0xF5), IsHitTestVisible = false,
        };
        Canvas.SetLeft(sparkle, left);
        Canvas.SetTop(sparkle, top);
        return sparkle;
    }

    /// <summary>左下「小提示」卡：内容是真实操作指引，不是假文件信息。</summary>
    private FrameworkElement ReferenceHintCard()
    {
        var card = new Border
        {
            Width = 180, Height = 180, CornerRadius = new CornerRadius(20),
            Background = new LinearGradientBrush(Shade(0xFF, 0xFF, 0xFF, 0xE8), Shade(0xF2, 0xF6, 0xFF, 0xDC), 60),
            BorderBrush = new SolidColorBrush(Shade(0xFF, 0xFF, 0xFF, 0xCC)), BorderThickness = new Thickness(1),
            Padding = new Thickness(14), RenderTransform = Tilt(-7), RenderTransformOrigin = SpacePivot,
            Effect = GlassSurface(0.14), IsHitTestVisible = false,
        };
        var panel = new StackPanel();
        panel.Children.Add(StickerText("小提示", 17, FontWeights.Bold, 0x23, 0x32, 0x4A));
        panel.Children.Add(StickerText("你可以直接拖拽多个压缩包到这里，也可以从文件夹批量导入。", 16, FontWeights.Normal, 0x44, 0x55, 0x72));
        card.Child = panel;
        Canvas.SetLeft(card, 45);
        Canvas.SetTop(card, 220);
        return card;
    }

    /// <summary>下方「支持格式」贴片：列的是真实支持的格式。</summary>
    private FrameworkElement ReferenceFormatSticker()
    {
        var card = new Border
        {
            Width = 220, Height = 120, CornerRadius = new CornerRadius(18),
            Background = new LinearGradientBrush(Shade(0xFF, 0xFF, 0xFF, 0xEE), Shade(0xEE, 0xF4, 0xFF, 0xE2), 60),
            BorderBrush = new SolidColorBrush(Shade(0xFF, 0xFF, 0xFF, 0xCC)), BorderThickness = new Thickness(1),
            Padding = new Thickness(14), RenderTransform = Tilt(-14), RenderTransformOrigin = SpacePivot,
            Effect = GlassSurface(0.14), IsHitTestVisible = false,
        };
        var panel = new StackPanel();
        panel.Children.Add(StickerText("支持格式", 17, FontWeights.SemiBold, 0x23, 0x32, 0x4A));
        var chips = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        chips.Children.Add(FormatChip("ZIP", 0x3B, 0x82, 0xF6));
        chips.Children.Add(FormatChip("RAR", 0x8B, 0x5C, 0xF6));
        chips.Children.Add(FormatChip("7Z", 0xF9, 0x78, 0x1E));
        panel.Children.Add(chips);
        card.Child = panel;
        Canvas.SetLeft(card, 110);
        Canvas.SetTop(card, 640);
        return card;
    }

    private static FrameworkElement FormatChip(string label, byte r, byte g, byte b)
        => new Border
        {
            Width = 48, Height = 34, CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 0, 8, 0),
            Background = new SolidColorBrush(Shade(r, g, b)),
            Child = new TextBlock { Text = label, FontSize = 12, FontWeight = FontWeights.Bold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };

    private static TextBlock StickerText(string text, double size, FontWeight weight, byte r, byte g, byte b)
        => new()
        {
            Text = text, FontSize = size, FontWeight = weight, Foreground = Tint(r, g, b),
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 4),
        };

    private TextBlock ReferenceText(string text, double size, FontWeight weight, double left, double top, double maxWidth, Brush brush)
    {
        var block = new TextBlock { Text = Localization.Get(text), FontFamily = FontFamily, FontSize = size, FontWeight = weight,
            Foreground = brush, IsHitTestVisible = false };
        // 译文长度会变化，右侧需留给悬浮的文件图标。
        block.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        if (block.DesiredSize.Width > maxWidth) block.FontSize *= maxWidth / block.DesiredSize.Width;
        Canvas.SetLeft(block, left);
        Canvas.SetTop(block, top);
        return block;
    }
}

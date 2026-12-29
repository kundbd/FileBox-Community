using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Effects;
using UnZipTool.App.Background;

namespace UnZipTool.App;

public partial class MainWindow
{
    internal bool IsOrbitalSceneTheme => ThemeCatalog.IsOrbitalSceneTheme(VisualTheme);

    /// <summary>星河动态背景驱动器；只有星河场景存在，其它主题恒为 <see langword="null"/>。</summary>
    private GalaxyBackdropAnimator? _galaxyBackdrop;

    internal bool OrbitalSceneActive =>
        IsOrbitalSceneTheme && IsLoaded && IsWideWorkspace
        && _viewModel.IsExtractMode && !_viewModel.IsBusy;

    internal bool SceneActive => ReferenceSceneActive || OrbitalSceneActive || StudioSceneActive;

    // ───────────────────────────── 入口 ─────────────────────────────

    private void ApplyOrbitalLayout()
    {
        if (!IsOrbitalSceneTheme)
        {
            return;
        }

        ApplyOrbitalRail();
        ApplyOrbitalMaterial();

        if (OrbitalSceneActive)
        {
            ApplyOrbitalScene();
        }
    }

    private void ApplyOrbitalMaterial()
    {
        var material = MaterialFor(VisualTheme, OrbitalPaletteIsDark());

        foreach (var card in new FrameworkElement[]
                 {
                     EditorialArchiveCard, EditorialCheckCard, EditorialAssistantCard, EditorialOutputPane, DragArea,
                 })
        {
            Remember(card, Border.CornerRadiusProperty)
                .Set(Border.CornerRadiusProperty, new CornerRadius(material.Radius));
        }

        Remember(MainGrid, MarginProperty)
            .Set(MarginProperty, VisualTheme == AppVisualTheme.Satellite
                ? new Thickness(16, 12, 16, 10)
                : new Thickness(20, 16, 20, 10));
    }

    // ───────────────────────── 导航族 ─────────────────────────

    /// <summary>按主题把左侧竖栏改造成各自的结构位置。</summary>
    private void ApplyOrbitalRail()
        => ApplyOrbitalHorizontalRail(atTop: ThemeCatalog.LayoutOf(VisualTheme) == ThemeLayoutKind.TopBarForge);

    /// <summary>
    /// 横向导航：复用真实 <c>EditorialRail</c> 整条（DockPanel 里两个 StackPanel 转横向），
    /// 位置在上（插入首行，学银幕视窗的顶部导航）或在下（追加末行，学空间工作台的底部导航）。
    /// </summary>
    private void ApplyOrbitalHorizontalRail(bool atTop)
    {
        var bar = new RowDefinition { Height = GridLength.Auto };

        if (atTop)
        {
            EditorialShell.RowDefinitions.Insert(1, bar);
            _layoutRestore.Add(() => EditorialShell.RowDefinitions.Remove(bar));
        }
        else
        {
            EditorialShell.RowDefinitions.Add(bar);
            _layoutRestore.Add(() => EditorialShell.RowDefinitions.Remove(bar));
        }

        // 原来的 78px / 92px 竖栏让位给内容
        Remember(EditorialShell.ColumnDefinitions[0], ColumnDefinition.WidthProperty)
            .Set(ColumnDefinition.WidthProperty, new GridLength(0));

        var radius = atTop ? new CornerRadius(0) : new CornerRadius(18);
        var thickness = atTop ? new Thickness(0, 0, 0, 1) : new Thickness(0);
        var margin = atTop ? new Thickness(18, 4, 18, 4) : new Thickness(18, 6, 18, 12);

        Remember(EditorialRail, Grid.RowProperty, Grid.ColumnProperty, Grid.ColumnSpanProperty,
                Border.BorderThicknessProperty, Border.CornerRadiusProperty, MarginProperty, Border.PaddingProperty,
                HorizontalAlignmentProperty, MaxWidthProperty)
            .Set(Grid.RowProperty, atTop ? 1 : 2).Set(Grid.ColumnProperty, 0).Set(Grid.ColumnSpanProperty, 2)
            .Set(Border.BorderThicknessProperty, thickness).Set(Border.CornerRadiusProperty, radius)
            .Set(MarginProperty, margin).Set(Border.PaddingProperty, new Thickness(10, 4, 10, 4))
            .Set(HorizontalAlignmentProperty, HorizontalAlignment.Center).Set(MaxWidthProperty, 1200d);

        if (atTop)
        {
            // 顶部导航时 MainGrid 落到下一行，整条横跨（与银幕视窗一致）
            Remember(MainGrid, Grid.RowProperty, Grid.ColumnProperty, Grid.ColumnSpanProperty, MarginProperty)
                .Set(Grid.RowProperty, 2).Set(Grid.ColumnProperty, 0).Set(Grid.ColumnSpanProperty, 2);
        }

        Remember(EditorialRailDock, DockPanel.LastChildFillProperty, MarginProperty)
            .Set(DockPanel.LastChildFillProperty, false).Set(MarginProperty, new Thickness(0));
        Remember(EditorialRailModes, StackPanel.OrientationProperty, DockPanel.DockProperty, MarginProperty, VerticalAlignmentProperty)
            .Set(StackPanel.OrientationProperty, Orientation.Horizontal).Set(DockPanel.DockProperty, Dock.Left)
            .Set(MarginProperty, new Thickness(0)).Set(VerticalAlignmentProperty, VerticalAlignment.Center);
        Remember(EditorialRailBottom, StackPanel.OrientationProperty, DockPanel.DockProperty, MarginProperty, VerticalAlignmentProperty)
            .Set(StackPanel.OrientationProperty, Orientation.Horizontal).Set(DockPanel.DockProperty, Dock.Right)
            .Set(MarginProperty, new Thickness(0)).Set(VerticalAlignmentProperty, VerticalAlignment.Center);
        foreach (var text in EditorialRailBottom.Children.OfType<TextBlock>())
        {
            Remember(text, VisibilityProperty).Set(VisibilityProperty, Visibility.Collapsed);
        }

        foreach (var tab in new[] { ExtractModeTab, CreateModeTab, ConvertModeTab, ImageModeTab })
        {
            LayoutNavButton(tab, 96, 34, 12, 70);
        }

        LayoutNavButton(ProcessingRecordsButton, 100, 34, 12, 74);
        LayoutNavButton(AppearanceButton, 82, 34, 12, 56);
        LayoutNavButton(SettingsAboutButton, 112, 34, 12, 86);
    }

    // ───────────────────────── 场景 ─────────────────────────

    /// <summary>建画布并按主题摆真实控件。</summary>
    private void ApplyOrbitalScene()
    {
        var theme = VisualTheme;
        var material = MaterialFor(theme, OrbitalPaletteIsDark());
        var canvas = BeginOrbitalScene(theme, material);

        BuildOrbitalDecor(canvas, theme);

        switch (theme)
        {
            case AppVisualTheme.Satellite:
                BuildSatelliteScene(canvas, material);
                break;
            case AppVisualTheme.Planet:
                BuildPlanetScene(canvas, material);
                break;
            case AppVisualTheme.Star:
                BuildStarScene(canvas, material);
                break;
            default:
                BuildGalaxyScene(canvas, material);
                break;
        }

        CompactOrbitalControls();
    }

    /// <summary>
    /// 建场景宿主：背景层 + 1536×880 画布交给 Viewbox 均匀缩放 + 折叠 MainGrid。
    /// 与空间工作台共用 <c>_referenceSceneHost</c> / <c>_referenceSceneCanvas</c>，
    /// 于是 <see cref="RestoreReferenceScene"/> 一套还原逻辑同时覆盖两族主题。
    /// </summary>
    private Canvas BeginOrbitalScene(AppVisualTheme theme, MaterialPalette material)
    {
        RestoreReferenceScene();

        var host = _referenceSceneHost ??= new Grid { ClipToBounds = true };

        if (!ReferenceEquals(host.Parent, EditorialShell))
        {
            // 卫星是"左竖导航 + 右侧内容"，宿主只占第 1 列；
            // 恒星上面多了一行顶部横导航，宿主落到第 2 行；其余两套横跨整行。
            var row = theme == AppVisualTheme.Star ? 2 : 1;
            Grid.SetRow(host, row);
            Grid.SetColumn(host, 0);
            Grid.SetColumnSpan(host, 2);
            EditorialShell.Children.Add(host);
        }

        host.Children.Clear();

        var backdrop = BuildOrbitalBackdrop(theme);
        host.Children.Add(backdrop.Host);

        var canvas = new Canvas { Width = ReferenceSceneWidth, Height = ReferenceSceneHeight };
        _referenceSceneCanvas = canvas;
        host.Children.Add(new Viewbox { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.Both, Child = canvas });

        // 这一屏的定位完全由画布坐标决定，不再读 MainGrid 的行列
        Remember(MainGrid, VisibilityProperty).Set(VisibilityProperty, Visibility.Collapsed);

        // 星河：只有它有时间轴。其余主题 backdrop.LayerDrift 为 null，永远静止。
        StopOrbitalBackdrop();
        if (backdrop.LayerDrift is { } drift)
        {
            var animator = new GalaxyBackdropAnimator(drift, backdrop.Stars)
            {
                EnabledByUser = AppSettings.Load().AnimateDynamicBackground,
                ThemeIsGalaxy = true,
                WindowVisible = IsVisible,
                WindowMinimized = WindowState == WindowState.Minimized,
                IsBusy = _viewModel.IsBusy,
            };

            _galaxyBackdrop = animator;
            SynchronizeGalaxyWindowState();
            animator.Evaluate();

            // 启动/恢复也要复核一次：设置面板可能在场景之外改过开关
            AppSettings.Saved += OnBackdropSettingsSaved;
        }

        return canvas;
    }

    /// <summary>用户开关变化时立即生效（设置面板与主窗可能同时存在）。</summary>
    private void OnBackdropSettingsSaved(AppSettings settings)
    {
        if (_galaxyBackdrop is { } animator)
        {
            animator.EnabledByUser = settings.AnimateDynamicBackground;
            animator.Evaluate();
        }

        // 卫星的轨道旋转与星河共用「动态背景」开关：关掉即停表并复位，
        // 但**不销毁驱动器**（用户可能马上又打开）。
        if (_orbitAnimator is { } orbit)
        {
            orbit.EnabledByUser = settings.AnimateDynamicBackground;
            orbit.Evaluate();
        }
    }

    /// <summary>整层停掉动态背景并解绑（切主题 / 关闭 / 重建场景都会走）。</summary>
    private void StopOrbitalBackdrop()
    {
        // 卫星的轨道旋转与星河背景一样属于"场景级动态装饰"：宿主层马上要被拆掉，
        // 必须先停表再拆，否则定时器会对着已脱离可视化树的图层写属性。
        StopSatelliteOrbit();

        if (_galaxyBackdrop is not { } animator)
        {
            return;
        }

        AppSettings.Saved -= OnBackdropSettingsSaved;
        animator.MarkClosing();
        animator.Dispose();
        _galaxyBackdrop = null;
    }

    internal GalaxyBackdropAnimator? GalaxyBackdrop => _galaxyBackdrop;

    /// <summary>窗口状态 / 忙碌状态变化时复核动态背景（幂等，可随便调）。</summary>
    internal void RefreshGalaxyBackdrop()
    {
        SynchronizeGalaxyWindowState();
    }

    // ───────────────────── 真实控件的摆放 ─────────────────────

    /// <summary>把卡片摆到画布上并套上材质表面（顺序：先重挂，再改表面，还原顺序才正确）。</summary>
    private Border PlaceOrbitalCard(
        Border card, double left, double top, double width, double height,
        double angle, AppVisualTheme theme, bool primary, double opacityScale = 1)
    {
        PlaceInReferenceScene(card, left, top, width, height, angle, null, 0);
        ApplyOrbitalCardSurface(card, theme, primary, opacityScale);
        return card;
    }

    private void AddOrbitalHeaderActions(Canvas canvas)
    {
        var headerHost = new Grid { Width = ReferenceSceneWidth, Height = 52, IsHitTestVisible = true };
        Canvas.SetLeft(headerHost, 0);
        Canvas.SetTop(headerHost, 6);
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

    // ── 卫星：下方导航 + 左上圆形投放环 + 右上两横卡 + 底部宽表与右输出 ──

    private void BuildSatelliteScene(Canvas canvas, MaterialPalette material)
    {
        OrbitalDragSurface(circular: true, horizontal: false, radius: 200, material);
        PlaceInReferenceScene(DragArea, 110, 70, 400, 400, 0, null, 0);
        ApplyOrbitalCardSurface(DragArea, AppVisualTheme.Satellite, primary: true, radiusOverride: 200);

        // 右上两张横向卡（宽 960，高 160，纵向叠放），说明文本沿用空间工作台的口径
        PlaceOrbitalCard(EditorialCheckCard, 702, 96, 761, 159, 0, AppVisualTheme.Satellite, primary: false);

        PlaceOrbitalCard(EditorialAssistantCard, 702, 282, 761, 159, 0, AppVisualTheme.Satellite, primary: false);

        // 底部宽文件表 + 右侧输出与解压
        PlaceOrbitalCard(ArchiveContentCard, 26, 550, 1018, 310, 0, AppVisualTheme.Satellite, primary: true);
        PlaceOrbitalCard(EditorialOutputPane, 1065, 550, 442, 180, 0, AppVisualTheme.Satellite, primary: false);
        PlaceOrbitalAction(new Rect(1065, 754, 442, 44), new Rect(1065, 802, 442, 58), AppVisualTheme.Satellite);

        // 轨道航站 v2：保留原圆形投放环，在它外圈加会缓慢旋转的环轨道，
        // 中央图标与文字静止不动（见 MainWindow.SatelliteOrbit.cs）。
        ApplySatelliteOrbit(canvas, material);

        // 底部半透明玻璃导航（30~34 DIP）：与行星 / 星河同一套液态玻璃实现，
        // 于是生命周期（最小化 / 隐藏 / 切主题即拆）与那两套完全一致。
        ApplySpaceLiquidDock(_referenceSceneHost!);
    }

    // ── 行星：左上倾斜投放 + 中下表 + 右侧两卡与输出 + 底部液态玻璃导航 ──

    private void BuildPlanetScene(Canvas canvas, MaterialPalette material)
    {
        OrbitalDragSurface(circular: false, horizontal: false, radius: 22, material);
        PlaceInReferenceScene(DragArea, 74, 65, 680, 420, -7, null, 0);
        ApplyOrbitalCardSurface(DragArea, AppVisualTheme.Planet, primary: true, radiusOverride: 22);

        // 格式标签和星环均由 WPF 绘制，不拦截拖放事件。
        var floatArt = new Viewbox
        {
            Width = 400, Height = 180, Stretch = Stretch.Uniform, IsHitTestVisible = false,
            Child = ReferenceArchiveFloat(),
        };
        Canvas.SetLeft(floatArt, 190);
        Canvas.SetTop(floatArt, 85);
        canvas.Children.Add(floatArt);

        PlaceOrbitalCard(EditorialCheckCard, 1015, 100, 480, 140, 0, AppVisualTheme.Planet, primary: false);

        PlaceOrbitalCard(EditorialAssistantCard, 1015, 260, 480, 140, 0, AppVisualTheme.Planet, primary: false);

        PlaceOrbitalCard(ArchiveContentCard, 70, 530, 992, 320, 0, AppVisualTheme.Planet, primary: true);
        PlaceOrbitalCard(EditorialOutputPane, 1085, 457, 417, 190, 0, AppVisualTheme.Planet, primary: false);
        PlaceOrbitalAction(new Rect(1085, 670, 417, 44), new Rect(1085, 732, 417, 64), AppVisualTheme.Planet);
        ApplySpaceLiquidDock(_referenceSceneHost!);
    }

    // ── 恒星：顶部横导航 + 上部横投放 + 左下两卡 + 下中表 + 右输出 ──

    private void BuildStarScene(Canvas canvas, MaterialPalette material)
    {
        OrbitalDragSurface(circular: false, horizontal: true, radius: 10, material);
        PlaceInReferenceScene(DragArea, 40, 50, 1460, 212, 0, null, 0);
        ApplyOrbitalCardSurface(DragArea, AppVisualTheme.Star, primary: true, radiusOverride: 10);

        PlaceOrbitalCard(EditorialCheckCard, 40, 292, 325, 250, 0, AppVisualTheme.Star, primary: false);

        PlaceOrbitalCard(EditorialAssistantCard, 40, 568, 325, 250, 0, AppVisualTheme.Star, primary: false);

        PlaceOrbitalCard(ArchiveContentCard, 389, 292, 772, 526, 0, AppVisualTheme.Star, primary: true);
        PlaceOrbitalCard(EditorialOutputPane, 1185, 292, 315, 192, 0, AppVisualTheme.Star, primary: false);
        PlaceOrbitalAction(new Rect(1185, 504, 315, 54), new Rect(1185, 576, 315, 68), AppVisualTheme.Star);
    }

    // ── 星河：左上倾斜投放 + 右上两卡 + 居中宽表 + 右下输出 + 底部浮动导航 ──

    private void BuildGalaxyScene(Canvas canvas, MaterialPalette material)
    {
        OrbitalDragSurface(circular: false, horizontal: false, radius: 26, material);
        PlaceInReferenceScene(DragArea, 143, 24, 535, 265, -6, null, 0);
        ApplyOrbitalCardSurface(DragArea, AppVisualTheme.Galaxy, primary: true, radiusOverride: 26);

        PlaceOrbitalCard(EditorialCheckCard, 942, 96, 287, 160, 0, AppVisualTheme.Galaxy, primary: false);

        PlaceOrbitalCard(EditorialAssistantCard, 1250, 96, 267, 160, 0, AppVisualTheme.Galaxy, primary: false);

        PlaceOrbitalCard(ArchiveContentCard, 95, 350, 1005, 390, 0, AppVisualTheme.Galaxy, primary: true);
        PlaceOrbitalCard(EditorialOutputPane, 1142, 393, 360, 200, 0, AppVisualTheme.Galaxy, primary: false);
        PlaceOrbitalAction(new Rect(1142, 610, 360, 44), new Rect(1142, 670, 360, 70), AppVisualTheme.Galaxy);
        ApplySpaceLiquidDock(_referenceSceneHost!);
    }

    /// <summary>「仅解压选中」+「开始解压」两个**真实按钮**的位置（沿用原命令与事件）。</summary>
    private void PlaceOrbitalAction(Rect secondary, Rect primary, AppVisualTheme theme)
    {
        PlaceInReferenceScene(ExtractSelectedButton, secondary.X, secondary.Y, secondary.Width, secondary.Height, 0, null, 6);
        Remember(ExtractSelectedButton, Control.FontSizeProperty, Control.PaddingProperty)
            .Set(Control.FontSizeProperty, 13d).Set(Control.PaddingProperty, new Thickness(0));

        PlaceInReferenceScene(ExtractStartButton, primary.X, primary.Y, primary.Width, primary.Height, 0, null, 6);
        Remember(ExtractStartButton, ContentControl.ContentProperty, Control.FontSizeProperty, Control.PaddingProperty)
            .Set(ContentControl.ContentProperty, ButtonLabel("开始解压", 17))
            .Set(Control.FontSizeProperty, 17d)
            .Set(Control.PaddingProperty, new Thickness(0));

        // 主按钮用材质描边色包一层边，在深色玻璃 / 金属上也有清晰的边界感
        var material = MaterialFor(theme, OrbitalPaletteIsDark());
        Remember(ExtractStartButton, Border.BorderBrushProperty, Border.BorderThicknessProperty, Border.CornerRadiusProperty)
            .Set(Border.BorderBrushProperty, Tint(material.Line.R, material.Line.G, material.Line.B, material.Line.A))
            .Set(Border.BorderThicknessProperty, new Thickness(1.4))
            .Set(Border.CornerRadiusProperty, new CornerRadius(material.Radius));
    }

    // ───────────────────── 投放区（真实拖放 + 选择文件） ─────────────────────

    /// <summary>
    /// 把真实投放区改成主题的形状：
    /// 圆形（卫星）/ 倾斜玻璃卡（行星、星河）/ 横向长条（恒星）。
    ///
    /// 原来的提示文字收起（可还原），换成"云上传图标 + 标题 + 副标题 + 选择文件"；
    /// 拖放（<c>AllowDrop</c>）、点击打开文件对话框（<c>MouseLeftButtonUp</c>）、
    /// 拖动进入 / 离开的高亮全部**沿用控件自带的事件**，一个都没动。
    /// </summary>
    private void OrbitalDragSurface(bool circular, bool horizontal, double radius, MaterialPalette material)
    {
        var theme = VisualTheme;
        var dark = OrbitalPaletteIsDark();

        var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0.4, 1) };
        if (dark)
        {
            brush.GradientStops.Add(new GradientStop(Shade(0xFF, 0xFF, 0xFF, 0x1A), 0));
            brush.GradientStops.Add(new GradientStop(Shade(material.Deep.R, material.Deep.G, material.Deep.B, 0xC8), 0.6));
            brush.GradientStops.Add(new GradientStop(Shade(0x00, 0x00, 0x00, 0xB4), 1));
        }
        else
        {
            brush.GradientStops.Add(new GradientStop(Shade(0xFF, 0xFF, 0xFF, theme == AppVisualTheme.Satellite ? (byte)0xE0 : (byte)0xF0), 0));
            brush.GradientStops.Add(new GradientStop(Shade(material.Bright.R, material.Bright.G, material.Bright.B, 0x88), 1));
        }

        brush.Freeze();

        Remember(DragArea, Border.CornerRadiusProperty, Border.BorderBrushProperty, Border.BorderThicknessProperty,
                Border.BackgroundProperty, Border.PaddingProperty)
            .Set(Border.CornerRadiusProperty, new CornerRadius(radius))
            .Set(Border.BorderBrushProperty, Tint(material.Line.R, material.Line.G, material.Line.B, material.Line.A))
            .Set(Border.BorderThicknessProperty, new Thickness(circular ? 6 : 1.4))
            .Set(Border.BackgroundProperty, brush)
            .Set(Border.PaddingProperty, new Thickness(circular ? 26 : 0));

        Remember(DragDash, MarginProperty, Controls.DashedRoundedRectangle.CornerRadiusProperty)
            .Set(MarginProperty, new Thickness(circular ? 8 : 14))
            .Set(Controls.DashedRoundedRectangle.CornerRadiusProperty, circular ? radius - 6 : Math.Max(6d, radius - 6));

        if (DragArea.Child is Grid drop)
        {
            foreach (var child in drop.Children.OfType<FrameworkElement>()
                         .Where(c => !ReferenceEquals(c, DragDash)).ToArray())
            {
                Remember(child, VisibilityProperty).Set(VisibilityProperty, Visibility.Collapsed);
            }

            var content = OrbitalDragContent(horizontal);
            drop.Children.Add(content);
            _referenceUndo.Add(() => drop.Children.Remove(content));
        }

        _referenceDragCardBackground = brush;
    }

    /// <summary>投放区内部内容：云上传图标 + 标题 + 副标题 + 真实的「选择文件」按钮。</summary>
    private UIElement OrbitalDragContent(bool horizontal)
    {
        var dark = OrbitalPaletteIsDark();
        var ink = dark ? Brushes.White : Tint(0x11, 0x35, 0x63);
        var icon = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M24,63 C10,63 8,42 23,38 C25,15 61,13 70,36 C92,31 100,61 80,65 M51,77 L51,43 M39,56 L51,43 L64,56"),
            Stroke = ink, StrokeThickness = 3.6,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
            Width = 104, Height = 76, Stretch = Stretch.Uniform, IsHitTestVisible = false,
        };

        var title = new TextBlock
        {
            Text = "拖入压缩包", FontSize = 21, FontWeight = FontWeights.Bold,
            Foreground = ink,
        };

        var subtitle = new TextBlock
        {
            Text = "支持 ZIP / RAR / 7Z 等常见格式", FontSize = 13,
            Foreground = ink, Opacity = 0.85, Margin = new Thickness(0, 6, 0, 0),
        };

        var choose = new Button { Width = 200, Height = 46, Margin = new Thickness(0, 14, 0, 0), FontSize = 15 };
        choose.Style = OrbitalCapsuleStyle();
        choose.Content = ButtonLabel("选择文件", 15);
        choose.Click += (sender, e) => { e.Handled = true; BrowseArchiveButton_Click(sender, e); };

        if (horizontal)
        {
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18, 0, 18, 0) };
            text.Children.Add(title);
            text.Children.Add(subtitle);

            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            icon.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(icon);
            row.Children.Add(text);
            choose.Margin = new Thickness(0);
            choose.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(choose);
            return row;
        }

        var panel = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        if (VisualTheme == AppVisualTheme.Planet) { panel.Margin = new Thickness(0, 140, 0, 0); icon.Height = 32; }
        if (VisualTheme == AppVisualTheme.Galaxy) icon.Height = 40;
        panel.Children.Add(icon);
        title.HorizontalAlignment = HorizontalAlignment.Center;
        title.Margin = new Thickness(0, 12, 0, 0);
        panel.Children.Add(title);
        subtitle.HorizontalAlignment = HorizontalAlignment.Center;
        panel.Children.Add(subtitle);
        choose.HorizontalAlignment = HorizontalAlignment.Center;
        panel.Children.Add(choose);
        return panel;
    }
}

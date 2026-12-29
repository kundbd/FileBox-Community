using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace UnZipTool.App;

public partial class MainWindow
{
    internal const string LiquidDockTagPrefix = "SpaceLiquidDock";

    private const double LiquidDockCornerRadius = 40;

    /// <summary>导航项高亮的胶囊圆角。</summary>
    private const double LiquidDockPillRadius = 16;

    /// <summary>背景取样的模糊半径：只覆盖导航条这一小块，静态、有界。</summary>
    private const double LiquidDockBlurRadius = 16;

    /// <summary>取样层向外溢出的边距：让模糊边缘落在圆角裁剪之外，胶囊内部被模糊背景铺满。</summary>
    private const double LiquidDockBlurBleed = 22;

    /// <summary>取样区域相对真实底图放大的比例（折射 / 放大感）。</summary>
    private const double LiquidDockSampleGrow = 0.06;

    /// <summary>底部背景层向上多铺一点，接缝藏在内容行的背景下面。</summary>
    private const double LiquidDockBackdropOverlap = 16;

    private static readonly Thickness LiquidDockRailPadding = new(14, 6, 14, 6);

    // 玻璃是浅色背景上的浅色面板：墨色固定用参考场景的深墨，深色模式也不会白字白底。
    private static readonly Color LiquidDockInkColor = Color.FromRgb(0x15, 0x25, 0x46);
    private static readonly Color LiquidDockSelectedInkColor = Color.FromRgb(0x1B, 0x2A, 0x4A);
    private static readonly Color LiquidDockSelectedColor = Color.FromArgb(0x5E, 0x6F, 0xA8, 0xF7);
    private static readonly Color LiquidDockHoverColor = Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF);

    private static readonly SolidColorBrush LiquidDockHoverBrush = Frozen(LiquidDockHoverColor);
    private static readonly SolidColorBrush LiquidDockShadowFill = Frozen(Color.FromArgb(0x0D, 0xFF, 0xFF, 0xFF));

    private static ControlTemplate? _liquidDockNavTemplate;
    private static ControlTemplate? _liquidDockRailButtonTemplate;

    private Canvas? _liquidDockDecor;
    private Grid? _liquidDockLayout;
    private Grid? _liquidDockCapsule;
    private Grid? _liquidDockSceneClip;
    private Border? _liquidDockScene;
    private Rectangle? _liquidDockRim;
    private Rectangle? _liquidDockBackdrop;
    private Grid? _liquidDockSceneHost;
    private SizeChangedEventHandler? _liquidDockGeometryHandler;
    private readonly List<FrameworkElement> _liquidDockGeometrySources = [];
    private readonly List<(Rectangle Layer, double Inset)> _liquidDockLayers = [];
    private readonly List<(string Key, object? Value)> _liquidDockResourceRestore = [];
    private (Rect Rail, Rect Backdrop) _liquidDockCropKey = (Rect.Empty, Rect.Empty);
    private bool _liquidDockActive;

    internal int LiquidDockBuildCount { get; private set; }

    // ───────────────────────────── 构建 ─────────────────────────────

    /// <summary>
    /// 挂上玻璃导航（参考场景专用）。必须在 <c>EditorialShell</c> 的第 2 行
    /// （空间主题的底部导航行）已经存在、且参考场景画布已经建好之后调用。
    /// </summary>
    private void ApplySpaceLiquidDock(Grid sceneHost)
    {
        if (_liquidDockActive)
        {
            return;
        }

        // ① 底部导航行的背景延续：只负责「背景铺到导航行后面」这一件事。
        //    ZIndex = -1：永远在真实导航条与内容行之下，不参与命中测试。
        var backdrop = new Rectangle
        {
            IsHitTestVisible = false,
            Tag = LiquidDockTagPrefix + "Backdrop",
            Margin = new Thickness(0, -LiquidDockBackdropOverlap, 0, 0),
        };
        Panel.SetZIndex(backdrop, -1);
        Grid.SetRow(backdrop, 2);
        Grid.SetColumn(backdrop, 0);
        Grid.SetColumnSpan(backdrop, 2);
        EditorialShell.Children.Add(backdrop);
        _liquidDockBackdrop = backdrop;

        // ② 真实 DockPanel 外面套一层 Grid：装饰画布在底层，真实导航控件在上层。
        //    装饰画布 0×0 —— 不参与导航条的测量，所以条宽仍然由真实按钮决定。
        var capsule = BuildLiquidDockCapsule();
        var decor = new Canvas { Width = 0, Height = 0, HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false, Tag = LiquidDockTagPrefix + "Decor" };
        decor.Children.Add(capsule);

        var layout = new Grid { Tag = LiquidDockTagPrefix + "Layout" };
        layout.Children.Add(decor);
        EditorialRail.Child = null; // 一个元素只能有一个父级：先摘下真实 DockPanel
        layout.Children.Add(EditorialRailDock);
        EditorialRail.Child = layout;

        _liquidDockDecor = decor;
        _liquidDockCapsule = capsule;
        _liquidDockLayout = layout;

        // ③ 导航条本体让位：底色交给玻璃层，圆角 / 内边距按胶囊收一次
        // 让工具条始终位于工作区之上。切换主题后，折叠的 MainGrid 可能仍保留上次布局的视觉边界。
        Remember(EditorialRail, Border.BackgroundProperty, Border.CornerRadiusProperty, Border.PaddingProperty, Panel.ZIndexProperty)
            .Set(Panel.ZIndexProperty, 1)
            .Set(Border.BackgroundProperty, Brushes.Transparent)
            .Set(Border.CornerRadiusProperty, new CornerRadius(LiquidDockCornerRadius))
            .Set(Border.PaddingProperty, LiquidDockRailPadding);

        // ④ 玻璃上的墨色与选中色：与玻璃背景的明暗同步。
        OverrideLiquidDockResource("WorkspaceRailInkBrush", AppTheme.CurrentIsDark ? Brushes.White : Frozen(LiquidDockInkColor));
        OverrideLiquidDockResource("WorkspaceNavSelectedInkBrush", AppTheme.CurrentIsDark ? Brushes.White : Frozen(LiquidDockSelectedInkColor));
        OverrideLiquidDockResource("WorkspaceNavSelectedBrush", Frozen(LiquidDockSelectedColor));

        // ⑤ 导航项只换模板：命令、Click / Checked 事件、GroupName 一个都不动
        foreach (var button in new ButtonBase[] { ExtractModeTab, CreateModeTab, ConvertModeTab, ImageModeTab })
        {
            Remember(button, Control.TemplateProperty).Set(Control.TemplateProperty, LiquidDockNavTemplate());
        }

        foreach (var button in new ButtonBase[] { ProcessingRecordsButton, AppearanceButton, SettingsAboutButton })
        {
            Remember(button, Control.TemplateProperty).Set(Control.TemplateProperty, LiquidDockRailButtonTemplate());
        }

        // ⑥ 取景：尺寸真的变了才重算（同一个处理函数挂在导航条 / 场景 / 底部背景层上），没有计时器
        _liquidDockGeometryHandler = (_, _) => UpdateSpaceLiquidDockGeometry();
        foreach (var source in new FrameworkElement[] { EditorialRail, sceneHost, backdrop })
        {
            source.SizeChanged += _liquidDockGeometryHandler;
            _liquidDockGeometrySources.Add(source);
        }

        _liquidDockSceneHost = sceneHost;

        _liquidDockActive = true;
        LiquidDockBuildCount++;

        // 整层拆除按登记逆序执行：先拆玻璃导航，再移除参考场景宿主
        _referenceUndo.Add(RestoreSpaceLiquidDock);
        UpdateSpaceLiquidDockGeometry();
    }

    /// <summary>胶囊各层：全部纯装饰、全部不参与命中测试。顺序即 Z 序（阴影在最底）。</summary>
    private Grid BuildLiquidDockCapsule()
    {
        var capsule = new Grid { Tag = LiquidDockTagPrefix + "Capsule", IsHitTestVisible = false, ClipToBounds = false };

        // ① 阴影：只作用于这一小块背景；填充几乎全透明，视觉上是柔和投影而不是深色块
        var shadow = new Rectangle
        {
            Fill = LiquidDockShadowFill,
            RadiusX = LiquidDockCornerRadius,
            RadiusY = LiquidDockCornerRadius,
            IsHitTestVisible = false,
            Effect = new DropShadowEffect
            {
                BlurRadius = 30, ShadowDepth = 9, Direction = 270, Opacity = 0.28,
                Color = Color.FromRgb(0x26, 0x32, 0x4C), RenderingBias = RenderingBias.Performance,
            },
        };
        capsule.Children.Add(shadow);
        _liquidDockLayers.Add((shadow, 0));

        // ② 背景取样：内容取「导航条正下方」那块原图（由 UpdateSpaceLiquidDockGeometry 换算），
        var scene = new Border
        {
            Margin = new Thickness(-LiquidDockBlurBleed),
            IsHitTestVisible = false,
            Effect = new BlurEffect { Radius = LiquidDockBlurRadius, KernelType = KernelType.Gaussian, RenderingBias = RenderingBias.Performance },
        };
        var sceneClip = new Grid { IsHitTestVisible = false, ClipToBounds = false };
        sceneClip.Children.Add(scene);
        capsule.Children.Add(sceneClip);
        _liquidDockScene = scene;
        _liquidDockSceneClip = sceneClip;

        // ③ 淡色纱：把背景压亮一点，深墨文字与图标在玻璃上依然清晰
        capsule.Children.Add(new Rectangle
        {
            RadiusX = LiquidDockCornerRadius,
            RadiusY = LiquidDockCornerRadius,
            IsHitTestVisible = false,
            Fill = AppTheme.CurrentIsDark
                ? VerticalFade((Color.FromArgb(0xBB, 0x32, 0x32, 0x60), 0), (Color.FromArgb(0xDD, 0x13, 0x13, 0x30), 1))
                : VerticalFade((Color.FromArgb(0x4D, 0xFF, 0xFF, 0xFF), 0), (Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF), 0.46), (Color.FromArgb(0x26, 0xE4, 0xEC, 0xFF), 1)),
        });

        // ④ 外沿的一道极细冷色暗线：浅色背景上玻璃的轮廓靠它才读得出来
        var outerEdge = new Rectangle
        {
            RadiusX = LiquidDockCornerRadius,
            RadiusY = LiquidDockCornerRadius,
            StrokeThickness = 1,
            IsHitTestVisible = false,
            Stroke = Frozen(Color.FromArgb(0x21, 0x3B, 0x4C, 0x6E)),
        };
        capsule.Children.Add(outerEdge);
        _liquidDockLayers.Add((outerEdge, -1));

        var rim = new Rectangle
        {
            RadiusX = LiquidDockCornerRadius,
            RadiusY = LiquidDockCornerRadius,
            StrokeThickness = 1.5,
            IsHitTestVisible = false,
            Stroke = VerticalFade((Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF), 0), (Color.FromArgb(0xB3, 0xFF, 0xFF, 0xFF), 0.34), (Color.FromArgb(0x94, 0xFF, 0xFF, 0xFF), 0.74), (Color.FromArgb(0xA6, 0xFF, 0xFF, 0xFF), 1)),
        };
        capsule.Children.Add(rim);
        _liquidDockRim = rim;
        _liquidDockLayers.Add((rim, 0));

        // ⑥ 内圈细边（double edge）：与外圈一起构成玻璃的厚度
        var innerRim = new Rectangle
        {
            RadiusX = LiquidDockCornerRadius,
            RadiusY = LiquidDockCornerRadius,
            StrokeThickness = 1,
            IsHitTestVisible = false,
            Stroke = VerticalFade((Color.FromArgb(0x4D, 0xFF, 0xFF, 0xFF), 0), (Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF), 1)),
        };
        capsule.Children.Add(innerRim);
        _liquidDockLayers.Add((innerRim, 2.6));

        // ⑦ 最内层的折射带：一圈很淡的内嵌线，玻璃因此不是一块平板
        var innerBand = new Rectangle
        {
            RadiusX = LiquidDockCornerRadius,
            RadiusY = LiquidDockCornerRadius,
            StrokeThickness = 1,
            IsHitTestVisible = false,
            Stroke = Frozen(Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF)),
        };
        capsule.Children.Add(innerBand);
        _liquidDockLayers.Add((innerBand, 6.5));

        // ⑧ 顶部高光条 + 底部反光带（固定尺寸的小装饰，不随尺寸重算）
        capsule.Children.Add(new Rectangle
        {
            Height = 1.6, RadiusX = 1, RadiusY = 1,
            Margin = new Thickness(22, 3, 22, 0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false,
            Fill = HorizontalFade((Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 0), (Color.FromArgb(0xE6, 0xFF, 0xFF, 0xFF), 0.5), (Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 1)),
        });

        capsule.Children.Add(new Rectangle
        {
            Height = 13, RadiusX = 7, RadiusY = 7,
            Margin = new Thickness(14, 0, 14, 5),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Bottom,
            IsHitTestVisible = false,
            Fill = VerticalFade((Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 0), (Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF), 1)),
        });

        return capsule;
    }

    // ───────────────────────── 尺寸 / 取景 ─────────────────────────

    /// <summary>
    /// 让玻璃跟随真实几何：胶囊铺满导航条本体、圆角随高度收敛、背景取样按需重算。
    /// 只在尺寸或位置真的变了时重算取样（差值判断，没有计时器、没有动画）。
    /// </summary>
    private void UpdateSpaceLiquidDockGeometry()
    {
        if (!_liquidDockActive || _liquidDockSceneHost is not { } host || _liquidDockCapsule is not { } capsule)
        {
            return;
        }

        var railWidth = EditorialRail.ActualWidth;
        var railHeight = EditorialRail.ActualHeight;
        var hostWidth = host.ActualWidth;
        var hostHeight = host.ActualHeight;
        if (railWidth < 1 || railHeight < 1 || hostWidth < 1 || hostHeight < 1)
        {
            return;
        }

        // 胶囊 = 导航条本体的矩形（Border 的 padding 用画布负偏移吃掉）
        var padding = EditorialRail.Padding;
        Canvas.SetLeft(capsule, -padding.Left);
        Canvas.SetTop(capsule, -padding.Top);
        capsule.Width = railWidth;
        capsule.Height = railHeight;

        var radius = Math.Max(2, Math.Min(LiquidDockCornerRadius, Math.Min(railWidth, railHeight) / 2));
        if (_liquidDockSceneClip is { } sceneClip)
        {
            sceneClip.Clip = new RectangleGeometry(new Rect(0, 0, railWidth, railHeight), radius, radius);
        }

        foreach (var (layer, inset) in _liquidDockLayers)
        {
            var layerRadius = Math.Max(2, radius - inset);
            layer.RadiusX = layerRadius;
            layer.RadiusY = layerRadius;
            layer.Margin = new Thickness(inset);
        }

        Rect railBounds;
        try
        {
            railBounds = BoundsInHost(EditorialRail, host);
        }
        catch (InvalidOperationException)
        {
            return; // 还没接进同一棵视觉树
        }

        var key = (Rail: Rounded(railBounds), Backdrop: Rounded(BackdropBounds(host)));
        if (key == _liquidDockCropKey)
        {
            return; // 尺寸没变：不重算取样，也不重设画刷
        }

        var image = VisualTheme switch
        {
            AppVisualTheme.Space => ThemeSceneArtwork.Office(AppTheme.CurrentIsDark),
            AppVisualTheme.Planet => ThemeSceneArtwork.Tide(AppTheme.CurrentIsDark),
            _ => null
        };
        var backdropApplied = UpdateLiquidDockBackdrop(image, host);
        var sceneApplied = UpdateLiquidDockSceneSample(image, host);

        // 两层都拿到了取样才记下这次几何：尺寸事件可能早于另一层完成排版，留一次重算机会
        if (backdropApplied && sceneApplied)
        {
            _liquidDockCropKey = key;
        }
    }

    /// <summary>底部背景层在场景宿主里的矩形（还没排版时返回空矩形）。</summary>
    private Rect BackdropBounds(Grid host)
    {
        if (_liquidDockBackdrop is not { } backdrop || backdrop.ActualWidth < 1 || backdrop.ActualHeight < 1)
        {
            return Rect.Empty;
        }

        try
        {
            return BoundsInHost(backdrop, host);
        }
        catch (InvalidOperationException)
        {
            return Rect.Empty;
        }
    }

    /// <summary>
    /// 把元素换算到场景宿主坐标系。导航条与底部背景层都是宿主的**兄弟节点**，
    /// 不能直接 <c>TransformToAncestor(host)</c>（会抛「不是祖先」），
    /// 所以先各自换算到共同父级，再减去宿主的原点。
    /// </summary>
    private static Rect BoundsInHost(FrameworkElement element, Grid host)
    {
        var frame = VisualTreeHelper.GetParent(host) as FrameworkElement ?? host;
        var elementBounds = element.TransformToAncestor(frame).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
        var hostBounds = host.TransformToAncestor(frame).TransformBounds(new Rect(0, 0, host.ActualWidth, host.ActualHeight));
        return new Rect(elementBounds.X - hostBounds.X, elementBounds.Y - hostBounds.Y, elementBounds.Width, elementBounds.Height);
    }

    private static Rect Rounded(Rect rect) => rect.IsEmpty ? Rect.Empty :
        new(Math.Round(rect.X, 1), Math.Round(rect.Y, 1), Math.Round(rect.Width, 1), Math.Round(rect.Height, 1));

    /// <summary>延续内容区域的矢量场景。布局完成之前暂用渐变填充。</summary>
    private bool UpdateLiquidDockBackdrop(ImageSource? image, Grid host)
    {
        if (_liquidDockBackdrop is not { } backdrop)
        {
            return false;
        }

        if (image is not null && TrySceneSample(backdrop, host, image, sample: false, out var normalized))
        {
            backdrop.Fill = new ImageBrush(image)
            {
                ViewboxUnits = BrushMappingMode.RelativeToBoundingBox,
                Viewbox = normalized,
                Stretch = Stretch.Fill,
                AlignmentX = AlignmentX.Left,
                AlignmentY = AlignmentY.Top,
            };
            return true;
        }

        if (image is not null)
        {
            return false; // 背景在，但这一层还没排版好：下次尺寸事件再算
        }

        backdrop.Fill = AppTheme.CurrentIsDark
            ? VerticalFade((Color.FromRgb(0x1A, 0x1C, 0x37), 0), (Color.FromRgb(0x0D, 0x11, 0x24), 1))
            : VerticalFade((Color.FromRgb(0xC7, 0xD7, 0xF4), 0), (Color.FromRgb(0xD8, 0xE4, 0xFA), 0.5), (Color.FromRgb(0xE8, 0xF2, 0xFF), 1));
        return true;
    }

    /// <summary>胶囊里的背景取样：与底部延续层同一套映射，只是再多一点放大（折射）。返回是否已写出画刷。</summary>
    private bool UpdateLiquidDockSceneSample(ImageSource? image, Grid host)
    {
        if (_liquidDockScene is not { } scene)
        {
            return false;
        }

        if (image is not null && TrySceneSample(EditorialRail, host, image, sample: true, out var normalized))
        {
            scene.Background = new ImageBrush(image)
            {
                ViewboxUnits = BrushMappingMode.RelativeToBoundingBox,
                Viewbox = normalized,
                Stretch = Stretch.Fill,
                AlignmentX = AlignmentX.Left,
                AlignmentY = AlignmentY.Top,
            };
            return true;
        }

        if (image is not null)
        {
            return false;
        }

        scene.Background = AppTheme.CurrentIsDark
            ? VerticalFade((Color.FromRgb(0x35, 0x42, 0x6A), 0), (Color.FromRgb(0x1A, 0x20, 0x42), 1))
            : VerticalFade((Color.FromRgb(0xF2, 0xF6, 0xFF), 0), (Color.FromRgb(0xE2, 0xEA, 0xFA), 1));
        return true;
    }

    /// <summary>
    /// 把元素在 <paramref name="host"/> 里的矩形，换算成底图（UniformToFill，居中）上的归一化取样区域。
    /// 取样越出图片下边缘时按边缘夹住：接缝处的像素保持连续，多出来的部分由边缘拉伸补足。
    /// </summary>
    private static bool TrySceneSample(FrameworkElement element, Grid host, ImageSource image, bool sample, out Rect normalized)
    {
        normalized = Rect.Empty;
        var imageWidth = image.Width;
        var imageHeight = image.Height;
        var hostWidth = host.ActualWidth;
        var hostHeight = host.ActualHeight;
        if (imageWidth < 2 || imageHeight < 2 || hostWidth < 2 || hostHeight < 2
            || element.ActualWidth < 1 || element.ActualHeight < 1)
        {
            return false;
        }

        Rect bounds;
        try
        {
            bounds = BoundsInHost(element, host);
        }
        catch (InvalidOperationException)
        {
            return false;
        }

        // 与 ReferenceBackdropBrush() 的 UniformToFill + Center 完全同一套映射
        var scale = Math.Max(hostWidth / imageWidth, hostHeight / imageHeight);
        var offsetX = (hostWidth - (imageWidth * scale)) / 2;
        var offsetY = (hostHeight - (imageHeight * scale)) / 2;

        var x = (bounds.X - offsetX) / scale;
        var y = (bounds.Y - offsetY) / scale;
        var width = bounds.Width / scale;
        var height = bounds.Height / scale;

        if (sample)
        {
            // 取样比真实位置略大一点并轻微下移：玻璃下面像被放大折射过
            var growX = width * LiquidDockSampleGrow;
            var growY = height * LiquidDockSampleGrow;
            x -= growX / 2;
            y -= (growY / 2) - (height * 0.03);
            width += growX;
            height += growY;
        }

        // Tall windows can expose the very bottom of the scene. Keep a strip under the dock.
        y = Math.Clamp(y, 0, Math.Max(0, imageHeight - height));
        var visible = Rect.Intersect(new Rect(x, y, width, height), new Rect(0, 0, imageWidth, imageHeight));
        if (visible.Width < 1 || visible.Height < 1)
        {
            return false;
        }

        normalized = new Rect(visible.X / imageWidth, visible.Y / imageHeight, visible.Width / imageWidth, visible.Height / imageHeight);
        return true;
    }
    // ───────────────────────────── 还原 ─────────────────────────────

    /// <summary>整层拆掉：先摘事件，再把真实 DockPanel 放回 Border，最后丢装饰与资源覆盖。</summary>
    private void RestoreSpaceLiquidDock()
    {
        if (_liquidDockGeometryHandler is not null)
        {
            foreach (var source in _liquidDockGeometrySources)
            {
                source.SizeChanged -= _liquidDockGeometryHandler;
            }

            _liquidDockGeometryHandler = null;
        }

        _liquidDockGeometrySources.Clear();
        _liquidDockSceneHost = null;

        if (_liquidDockBackdrop?.Parent is Panel shell)
        {
            shell.Children.Remove(_liquidDockBackdrop);
        }

        _liquidDockBackdrop = null;

        if (_liquidDockLayout is not null && ReferenceEquals(EditorialRail.Child, _liquidDockLayout))
        {
            _liquidDockLayout.Children.Remove(EditorialRailDock);
            EditorialRail.Child = null;
            EditorialRail.Child = EditorialRailDock;
        }

        _liquidDockLayout = null;
        _liquidDockDecor = null;
        _liquidDockCapsule = null;
        _liquidDockSceneClip = null;
        _liquidDockScene = null;
        _liquidDockRim = null;
        _liquidDockLayers.Clear();

        foreach (var (key, value) in _liquidDockResourceRestore)
        {
            if (value is null)
            {
                EditorialRail.Resources.Remove(key);
            }
            else
            {
                EditorialRail.Resources[key] = value;
            }
        }

        _liquidDockResourceRestore.Clear();
        _liquidDockCropKey = (Rect.Empty, Rect.Empty);
        _liquidDockActive = false;
    }

    /// <summary>只在导航条范围内覆盖资源键，并记下原值（没有则记 null = 还原时删掉）。</summary>
    private void OverrideLiquidDockResource(string key, object value)
    {
        _liquidDockResourceRestore.Add((key, EditorialRail.Resources.Contains(key) ? EditorialRail.Resources[key] : null));
        EditorialRail.Resources[key] = value;
    }

    // ───────────────────────── 导航项模板 ─────────────────────────

    private static ControlTemplate LiquidDockNavTemplate() => _liquidDockNavTemplate ??= (ControlTemplate)Application.Current.FindResource("GlassNavTemplate");

    private static ControlTemplate LiquidDockRailButtonTemplate() => _liquidDockRailButtonTemplate ??= (ControlTemplate)Application.Current.FindResource("GlassRailTemplate");

    /// <summary>
    /// 导航项模板：只有「圆角胶囊底色 + 居中内容」。选中 / 悬停 / 键盘焦点 / 禁用
    /// 四种状态照旧触发，只是底色从白色实心块换成半透明淡蓝与半透明白。
    /// 命令、事件、分组都在控件上，模板不碰。
    /// </summary>
    private static ControlTemplate BuildLiquidDockTemplate(bool selectable)
    {
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(LiquidDockPillRadius));
        border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        border.SetValue(Border.SnapsToDevicePixelsProperty, true);

        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        content.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        content.SetValue(FrameworkElement.MarginProperty, new Thickness(0));
        border.AppendChild(content);

        var template = new ControlTemplate(selectable ? typeof(RadioButton) : typeof(Button)) { VisualTree = border };

        if (selectable)
        {
            var selected = new Trigger { Property = ToggleButton.IsCheckedProperty, Value = true };
            selected.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension("WorkspaceNavSelectedBrush")));
            selected.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension("WorkspaceNavSelectedInkBrush")));
            template.Triggers.Add(selected);
        }

        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Control.BackgroundProperty, LiquidDockHoverBrush));
        template.Triggers.Add(hover);

        if (selectable)
        {
            // 悬停选中项时仍然是淡蓝胶囊（后声明的触发器优先），不会看起来像丢了选中态
            var hoverSelected = new MultiTrigger
            {
                Conditions = { new Condition(UIElement.IsMouseOverProperty, true), new Condition(ToggleButton.IsCheckedProperty, true) },
            };
            hoverSelected.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension("WorkspaceNavSelectedBrush")));
            hoverSelected.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension("WorkspaceNavSelectedInkBrush")));
            template.Triggers.Add(hoverSelected);
        }

        var focused = new Trigger { Property = UIElement.IsKeyboardFocusedProperty, Value = true };
        focused.Setters.Add(new Setter(Control.BackgroundProperty,
            selectable ? new DynamicResourceExtension("WorkspaceNavSelectedBrush") : (object)LiquidDockHoverBrush));
        template.Triggers.Add(focused);

        var disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
        disabled.Setters.Add(new Setter(UIElement.OpacityProperty, 0.55));
        template.Triggers.Add(disabled);

        return template;
    }

    internal IReadOnlyList<string> SpaceLiquidDockSelfCheck()
    {
        var problems = new List<string>();
        if (!_liquidDockActive)
        {
            problems.Add("空间参考场景下玻璃导航没有挂上。");
            return problems;
        }

        if (LiquidDockBuildCount < 1)
        {
            problems.Add("玻璃导航构建计数为 0。");
        }

        // ① 导航条本体不能再有不透明底色（用户看到的「平铺白条」）
        if (EditorialRail.Background is not SolidColorBrush { Color.A: 0 } and not null)
        {
            problems.Add("导航条本体仍带不透明底色。");
        }

        // ② 底部导航行必须真的铺着背景层，并且在真实控件之下
        if (_liquidDockBackdrop is not { } backdrop || backdrop.Parent is not Panel)
        {
            problems.Add("底部导航行没有背景延续层。");
        }
        else
        {
            if (Panel.GetZIndex(backdrop) >= 0)
            {
                problems.Add("背景延续层没有压在真实导航条之下。");
            }

            if (Grid.GetRow(backdrop) != 2 || backdrop.IsHitTestVisible)
            {
                problems.Add("背景延续层所在行或命中测试不符合预期。");
            }

            if (backdrop.Fill is not ImageBrush { Viewbox.Width: > 0, Viewbox.Height: > 0 })
            {
                problems.Add("背景延续层未取得矢量场景："
                    + $"fill={(backdrop.Fill?.GetType().Name ?? "null")}，"
                    + $"backdrop={backdrop.ActualWidth:0.#}×{backdrop.ActualHeight:0.#}，"
                    + $"host={_liquidDockSceneHost?.ActualWidth:0.#}×{_liquidDockSceneHost?.ActualHeight:0.#}。");
            }
        }

        // ③ 装饰整层不参与命中测试
        if (_liquidDockDecor is not { IsHitTestVisible: false })
        {
            problems.Add("装饰画布缺失或可被命中。");
        }

        foreach (var node in Descendants(_liquidDockCapsule))
        {
            if (node is UIElement { IsHitTestVisible: true })
            {
                problems.Add("玻璃装饰里有可命中的元素：" + node.GetType().Name);
                break;
            }
        }

        // ④ 胶囊几何跟随导航条本体
        if (_liquidDockCapsule is { } capsule)
        {
            var railBounds=EditorialRail.TransformToAncestor(this).TransformBounds(new Rect(EditorialRail.RenderSize));
            var glassBounds=capsule.TransformToAncestor(this).TransformBounds(new Rect(capsule.RenderSize));
            if(Math.Abs(railBounds.Left-glassBounds.Left)>1.5 || Math.Abs(railBounds.Top-glassBounds.Top)>1.5)
                problems.Add("玻璃胶囊与真实导航的位置不一致。");
            if (Math.Abs(capsule.Width - EditorialRail.ActualWidth) > 1.5 || Math.Abs(capsule.Height - EditorialRail.ActualHeight) > 1.5)
            {
                problems.Add($"胶囊没有铺满导航条：胶囊 {capsule.Width:0.#}×{capsule.Height:0.#}，导航条 {EditorialRail.ActualWidth:0.#}×{EditorialRail.ActualHeight:0.#}。");
            }

            if (EditorialRail.ActualWidth < 520 || EditorialRail.ActualWidth > 700
                || EditorialRail.ActualHeight < 68 || EditorialRail.ActualHeight > 92)
            {
                problems.Add($"玻璃导航尺寸超出参考区间（期望约 580–650 × 72–84）：{EditorialRail.ActualWidth:0.#}×{EditorialRail.ActualHeight:0.#}。");
            }
        }

        // ⑤ 取样画刷必须用现有缓存里的冻结底图（不新建位图、不做屏幕抓取）
        var cached = ThemeSceneArtwork.Office(AppTheme.CurrentIsDark);
        if (_liquidDockScene?.Background is not ImageBrush { Viewbox.Width: > 0 } sceneBrush
            || !ReferenceEquals(sceneBrush.ImageSource, cached)
            || _liquidDockBackdrop?.Fill is not ImageBrush lower
            || !ReferenceEquals(lower.ImageSource, cached))
        {
            problems.Add("玻璃取样与导航底部未使用同一幅缓存场景。");
        }

        // ⑥ 亮边
        if (_liquidDockRim is not { StrokeThickness: > 0 } rim || rim.Stroke is null)
        {
            problems.Add("玻璃缺少亮边。");
        }

        // ⑦ 真实导航控件既能点、也真的在命中测试最上面
        foreach (var button in new ButtonBase[] { ExtractModeTab, CreateModeTab, ConvertModeTab, ImageModeTab, ProcessingRecordsButton, AppearanceButton, SettingsAboutButton })
        {
            if (!button.IsVisible || !button.IsEnabled || !button.IsHitTestVisible || button.ActualWidth < 1 || button.ActualHeight < 1)
            {
                problems.Add($"导航项不可用：{button.Name}。");
                continue;
            }

            var center = button.TransformToAncestor(this).Transform(new Point(button.ActualWidth / 2, button.ActualHeight / 2));
            var hit = VisualTreeHelper.HitTest(this, center)?.VisualHit;
            var input = InputHitTest(center) as DependencyObject;
            if (hit is null || !IsWithin(hit, button) || input is null || !IsWithin(input, button))
            {
                problems.Add($"导航项被装饰挡住或点不到：{button.Name}。");
            }
        }

        // ⑧ 选中态：胶囊圆角 + 半透明淡蓝（圆角从套用后的模板 Border 上读，不是只比模板实例）
        foreach (var tab in new[] { ExtractModeTab, CreateModeTab, ConvertModeTab, ImageModeTab })
        {
            var pill = Descendants(tab).OfType<Border>().FirstOrDefault(border => border.Name == "Rim" && border.CornerRadius.TopLeft >= LiquidDockPillRadius);
            if (pill is null)
            {
                problems.Add($"导航项不是胶囊模板：{tab.Name}。");
                break;
            }
        }

        var selectedPill = Descendants(ExtractModeTab).OfType<Border>().FirstOrDefault(border => border.Name == "Rim");
        if (ExtractModeTab.IsChecked != true || selectedPill is null
            || !ReferenceEquals(selectedPill.Background, FindResource("NeonButtonFillBrush")))
        {
            problems.Add("选中指示没有使用当前主题的玻璃胶囊材质。");
        }

        return problems;
    }

    /// <summary>
    /// 还原断言（切到其它主题后调用）：导航条必须回到主题的原样、装饰必须清干净、
    /// 资源覆盖必须撤掉。没有残留才算通过。
    /// </summary>
    internal IReadOnlyList<string> SpaceLiquidDockRestorationSelfCheck()
    {
        var problems = new List<string>();
        if (LiquidDockBuildCount < 1)
        {
            problems.Add("本次自检没有走到玻璃导航（无法证明还原）。");
        }

        if (_liquidDockActive || _liquidDockLayout is not null || _liquidDockBackdrop is not null || _liquidDockDecor is not null)
        {
            problems.Add("玻璃导航拆层不完整：仍有句柄存活。");
        }

        if (!ReferenceEquals(EditorialRail.Child, EditorialRailDock))
        {
            problems.Add("真实导航 DockPanel 没有放回导航条。");
        }

        if (EditorialRail.Background is not SolidColorBrush { Color.A: > 0 })
        {
            problems.Add("导航条底色没有还原成主题画刷。");
        }

        if (_liquidDockResourceRestore.Count > 0)
        {
            problems.Add("导航条资源覆盖没有还原。");
        }

        foreach (var key in new[] { "WorkspaceRailInkBrush", "WorkspaceNavSelectedInkBrush", "WorkspaceNavSelectedBrush" })
        {
            if (EditorialRail.Resources.Contains(key))
            {
                problems.Add("导航条仍留着资源覆盖：" + key);
            }
        }

        foreach (var node in Descendants(this))
        {
            if (node is FrameworkElement { Tag: string tag } && tag.StartsWith(LiquidDockTagPrefix, StringComparison.Ordinal))
            {
                problems.Add("界面仍留着玻璃装饰：" + tag);
                break;
            }
        }

        return problems;
    }

    // ───────────────────────── 小工具 ─────────────────────────

    private static bool IsWithin(DependencyObject? node, DependencyObject ancestor)
    {
        while (node is not null)
        {
            if (ReferenceEquals(node, ancestor))
            {
                return true;
            }

            node = node is Visual ? VisualTreeHelper.GetParent(node) : null;
        }

        return false;
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject? root)
    {
        if (root is null)
        {
            yield break;
        }

        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var node in Descendants(child))
            {
                yield return node;
            }
        }
    }

    private static SolidColorBrush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static LinearGradientBrush VerticalFade(params (Color Color, double Offset)[] stops) => Fade(new Point(0, 0), new Point(0, 1), stops);

    private static LinearGradientBrush HorizontalFade(params (Color Color, double Offset)[] stops) => Fade(new Point(0, 0), new Point(1, 0), stops);

    private static LinearGradientBrush Fade(Point start, Point end, (Color Color, double Offset)[] stops)
    {
        var brush = new LinearGradientBrush { StartPoint = start, EndPoint = end };
        foreach (var (color, offset) in stops)
        {
            brush.GradientStops.Add(new GradientStop(color, offset));
        }

        brush.Freeze();
        return brush;
    }
}

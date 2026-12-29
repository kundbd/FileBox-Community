using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;

namespace UnZipTool.App;

/// <summary>
/// 4.0 工作室主题（Paper 纸张工作室 / Desk 桌面文件场景）的**共用零件**。
///
/// 这里只放两套主题都要用的东西：材质令牌键、真实控件重挂、纯装饰矩形 / 文字标签、
/// 以及读主题画刷的兜底。构图本身分别写在 `MainWindow.StudioPaper.cs` 与
/// `MainWindow.StudioDesk.cs` 里 —— 两份版式没有任何共用结构，
/// 混在一个文件里只会让"哪套主题改了哪一行"看不出来。
/// </summary>
public partial class MainWindow
{
    // ── 材质令牌键：运行期由 ApplyStudioSurfaces 注入，切走时整批删除 ──

    internal const string StudioAccentKey = "StudioAccentBrush";
    internal const string StudioAccentHoverKey = "StudioAccentHoverBrush";
    internal const string StudioAccentPressedKey = "StudioAccentPressedBrush";
    internal const string StudioPaperLineKey = "StudioPaperLineBrush";
    internal const string StudioPaperHoverKey = "StudioPaperHoverBrush";
    internal const string StudioPaperPanelKey = "StudioPaperPanelBrush";
    internal const string StudioPaperInkKey = "StudioPaperInkBrush";
    internal const string StudioRailTabKey = "StudioRailTabBrush";
    internal const string StudioRailTabInkKey = "StudioRailTabInkBrush";

    internal static readonly string[] StudioBrushKeys =
    [
        StudioAccentKey, StudioAccentHoverKey, StudioAccentPressedKey, StudioPaperLineKey,
        StudioPaperHoverKey, StudioPaperPanelKey, StudioPaperInkKey, StudioRailTabKey, StudioRailTabInkKey,
    ];

    // ── 主题判定 ──

    /// <summary>当前主题是否是 4.0 的工作室主题（Paper / Desk / PostOffice）。</summary>
    internal bool IsStudioTheme => VisualTheme is AppVisualTheme.Paper or AppVisualTheme.Desk or AppVisualTheme.PostOffice;

    internal bool StudioSceneActive =>
        VisualTheme is (AppVisualTheme.Paper or AppVisualTheme.Desk) && IsLoaded && _viewModel.IsExtractMode && !_viewModel.IsBusy;

    private bool StudioNarrow => !IsWideWorkspace;

    // ── 场景宿主 ──

    /// <summary>
    /// 建立工作室场景宿主：整层挂在 `EditorialShell` 第 1 行、横跨两列，
    /// 同时把 `MainGrid` 整块折叠（场景的定位不再读它的行列结构）。
    ///
    /// 所有改动都走 `Remember` / `_referenceUndo`，
    /// 由既有 `RestoreSpaceArtwork` → `RestoreReferenceScene` 整层还原。
    /// </summary>
    private Grid CreateStudioHost()
    {
        var host = new Grid { ClipToBounds = true };
        host.SetResourceReference(Panel.BackgroundProperty, "ThemeSurfaceBrush");

        // 邮局柜台把信格导航整条插在第 1 行，内容宿主落在第 2 行（与 Paper 同）。
        Grid.SetRow(host, VisualTheme is AppVisualTheme.Paper or AppVisualTheme.PostOffice ? 2 : 1);
        Grid.SetColumn(host, 0);
        Grid.SetColumnSpan(host, 2);
        EditorialShell.Children.Add(host);

        _referenceUndo.Add(() =>
        {
            if (host.Parent is Panel panel)
            {
                panel.Children.Remove(host);
            }

        });

        Remember(MainGrid, VisibilityProperty, FrameworkElement.MarginProperty)
            .Set(VisibilityProperty, Visibility.Collapsed)
            .Set(FrameworkElement.MarginProperty, new Thickness(0));

        return host;
    }

    // ── 真实控件重挂 ──

    private void StudioReparent(FrameworkElement element, Panel destination, int row, int column,
        int rowSpan = 1, int columnSpan = 1)
    {
        if (ReferenceEquals(element.Parent, destination) || element.Parent is not Panel source)
        {
            return;
        }

        _referenceReparent.Add((element, source, source.Children.IndexOf(element)));
        Remember(element, Grid.RowProperty, Grid.ColumnProperty, Grid.RowSpanProperty, Grid.ColumnSpanProperty);
        source.Children.Remove(element);

        Grid.SetRow(element, row);
        Grid.SetColumn(element, column);
        Grid.SetRowSpan(element, rowSpan);
        Grid.SetColumnSpan(element, columnSpan);
        destination.Children.Add(element);
    }

    /// <summary>
    /// 把控件在**原容器**里的行列跨度恢复成 1（可逆）。
    ///
    /// 为什么需要：`Grid.SetRowSpan` 是本地值，离开原容器后不会自动复位。
    /// `ArchiveContentCard` 原在 `MainGrid` 第 4 行，而 `EditorialHero` 原在
    /// 第 2 行且 `EditorialOutputPane` 在第 4 行 —— 若不复位，卡片搬进新宿主后
    /// 会带着上一个容器的跨度继续拉伸，把真实内容推偏。
    /// </summary>
    private void StudioResetSpan(FrameworkElement element)
    {
        Remember(element, Grid.RowSpanProperty, Grid.ColumnSpanProperty)
            .Set(Grid.RowSpanProperty, 1)
            .Set(Grid.ColumnSpanProperty, 1);
    }

    /// <summary>
    /// 主操作行（「仅解压选中 / 浏览目录 / 解压到桌面 / 解压到此处」所在的那条 Border）。
    ///
    /// 从按钮的父链向上找**无名 Border**（操作行在 XAML 里没有 x:Name，
    /// 而卡片 / 面板都有名字），这样不必依赖 `MainGrid.Children` 的索引 ——
    /// 索引会随 XAML 调整漂移，父链不会。
    /// </summary>
    private Border ExtractActionRow()
    {
        DependencyObject? current = ExtractSelectedButton;
        while (current is not null)
        {
            current = VisualTreeHelper.GetParent(current) ?? LogicalTreeHelper.GetParent(current);
            if (current is Border { Name.Length: 0 } row)
            {
                return row;
            }
        }

        throw new InvalidOperationException("主操作行缺失");
    }

    internal const string StudioDecorTag = "StudioDecor";

    // ── 装饰零件（一律不参与命中测试） ──

    /// <summary>一枚实色矩形装饰：不投影、不渐变，符合两套主题的纸 / 桌面材质。</summary>
    private static Rectangle StudioRect(Brush fill, double width, double height, double radius = 0, Brush? stroke = null)
    {
        var rect = new Rectangle
        {
            Width = width,
            Height = height,
            Fill = fill,
            IsHitTestVisible = false,
            RadiusX = radius,
            RadiusY = radius,
        };

        if (stroke is not null)
        {
            rect.Stroke = stroke;
            rect.StrokeThickness = 1;
        }

        return rect;
    }

    /// <summary>
    /// 一枚真实文字标签（说明文字，不是图片）。
    ///
    /// 文案来源与 XAML 完全一致：中文原文既是显示值也是资源键，
    /// 这里把它绑成 `DynamicResource` 而不是直写 `Text` ——
    /// 英文 / 繁中下会跟着语言包一起切换，也不会被 `ThemeText.Localize`
    /// 当成"未翻译的中文标签"。
    /// </summary>
    private TextBlock StudioLabel(string text, double size, Brush ink, FontWeight? weight = null)
    {
        var label = new TextBlock
        {
            FontSize = size,
            FontWeight = weight ?? FontWeights.Normal,
            Foreground = ink,
            IsHitTestVisible = false,
        };

        if (!string.IsNullOrEmpty(text))
        {
            if (Application.Current?.TryFindResource(text) is string)
                label.SetResourceReference(TextBlock.TextProperty, text);
            else label.Text = text;
        }

        return label;
    }

    /// <summary>
    /// 程序化创建的文案：**有语言包就用语言包**，没有就按当前语言给中文 / 英文原文。
    ///
    /// 为什么不是直接写中文：`ThemeSurfacesSelfTest` 会在英文语言下检查真实界面上
    /// 还有没有中文残留，直写的中文会被判成"漏翻译"。这里与全项目的约定一致 ——
    /// 能查到资源键就走资源，查不到的少量装饰文案随语言切换原文。
    /// </summary>
    private static string StudioText(string key, string english)
        => Application.Current?.TryFindResource(key) is string ? key
        : Localization.IsChinese ? key : english;

    /// <summary>
    /// 把导航项内容改成"图标 + 单行标签"的紧凑排布。
    /// 与既有 `LayoutNavButton` 的差异只在排版：命令 / 事件 / 文案资源一个字都不改。
    /// </summary>
    private void StudioNavContent(ButtonBase item, double iconSize, double gap, double fontSize, bool wrap)
    {
        if (item.Content is not StackPanel panel)
        {
            return;
        }

        Remember(panel, StackPanel.OrientationProperty, FrameworkElement.HorizontalAlignmentProperty)
            .Set(StackPanel.OrientationProperty, Orientation.Horizontal)
            .Set(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);

        foreach (var icon in panel.Children.OfType<Controls.TechIcon>())
        {
            Remember(icon, FrameworkElement.WidthProperty, FrameworkElement.HeightProperty,
                    FrameworkElement.MarginProperty, FrameworkElement.VerticalAlignmentProperty, Controls.TechIcon.ForegroundProperty)
                .Set(FrameworkElement.WidthProperty, iconSize)
                .Set(FrameworkElement.HeightProperty, iconSize)
                .Set(FrameworkElement.MarginProperty, new Thickness(0, 0, gap, 0))
                .Set(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            icon.SetBinding(Controls.TechIcon.ForegroundProperty, new System.Windows.Data.Binding("Foreground") { Source = item });
        }

        foreach (var label in panel.Children.OfType<TextBlock>())
        {
            Remember(label, TextBlock.FontSizeProperty, FrameworkElement.MarginProperty,
                    TextBlock.TextWrappingProperty, TextBlock.TextTrimmingProperty,
                    FrameworkElement.HorizontalAlignmentProperty, FrameworkElement.VerticalAlignmentProperty,
                    FrameworkElement.MaxWidthProperty, TextBlock.ForegroundProperty)
                .Set(TextBlock.FontSizeProperty, fontSize)
                .Set(FrameworkElement.MarginProperty, new Thickness(0))
                .Set(TextBlock.TextWrappingProperty, wrap ? TextWrapping.Wrap : TextWrapping.NoWrap)
                .Set(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis)
                .Set(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Left)
                .Set(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center)
                .Set(FrameworkElement.MaxWidthProperty, wrap ? 104d : 132d);
            label.SetBinding(TextBlock.ForegroundProperty,new System.Windows.Data.Binding("Foreground") { Source=item });
        }
    }

    /// <summary>
    /// 主操作与次要操作按钮统一到工作室主题的模板与尺寸。
    /// 只换模板 / 高度 / 字号，`Command`、`Click`、`AutomationProperties` 全部保留。
    /// </summary>
    private void StudioActionButtons(string primaryTemplate, double primaryHeight, double primaryFont)
    {
        Remember(ExtractStartButton, FrameworkElement.StyleProperty, Control.TemplateProperty,
                FrameworkElement.HeightProperty, FrameworkElement.MinHeightProperty,
                Control.FontSizeProperty, Control.PaddingProperty,
                FrameworkElement.HorizontalAlignmentProperty)
            .Set(FrameworkElement.StyleProperty, null)
            .Set(Control.TemplateProperty, FindResource(primaryTemplate))
            .Set(FrameworkElement.HeightProperty, primaryHeight)
            .Set(FrameworkElement.MinHeightProperty, primaryHeight)
            .Set(Control.FontSizeProperty, primaryFont)
            .Set(Control.PaddingProperty, new Thickness(16, 0, 16, 0))
            .Set(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Stretch);
        ExtractStartButton.SetResourceReference(Control.ForegroundProperty, "TextOnAccentBrush");

        var secondary = new List<Button>(ExtractActionSecondaryButtons()) { ExtractSelectedButton };
        foreach (var button in secondary)
        {
            Remember(button, FrameworkElement.HeightProperty, FrameworkElement.MinHeightProperty,
                    FrameworkElement.StyleProperty, Control.TemplateProperty, Control.PaddingProperty)
                .Set(FrameworkElement.HeightProperty, 30d)
                .Set(FrameworkElement.MinHeightProperty, 30d)
                .Set(FrameworkElement.StyleProperty, null)
                .Set(Control.TemplateProperty, FindResource("FlatSecondaryTemplate"))
                .Set(Control.PaddingProperty, new Thickness(10, 0, 10, 0));
        }
    }

    /// <summary>
    /// 文件检查 / 助手卡在这两套主题里的紧凑形态：
    /// 圆角与描边收成纸的规格，右侧装饰图列归零（窄栏里图片只会把真实文字挤出去）。
    /// </summary>
    private void CompactStudioUtilityCard(Border card, CornerRadius radius, Thickness padding)
    {
        Remember(card, Border.CornerRadiusProperty, Border.PaddingProperty, Border.BorderThicknessProperty,
                Border.BorderBrushProperty, Border.BackgroundProperty, UIElement.EffectProperty)
            .Set(Border.CornerRadiusProperty, radius)
            .Set(Border.PaddingProperty, padding)
            .Set(Border.BorderThicknessProperty, new Thickness(1))
            .Set(Border.BorderBrushProperty, StudioBrush(StudioPaperLineKey))
            .Set(Border.BackgroundProperty, StudioBrush(StudioPaperPanelKey))
            .Set(UIElement.EffectProperty, null);

        if (card.Child is not Grid grid)
        {
            return;
        }

        for (var index = 1; index < grid.ColumnDefinitions.Count; index++)
        {
            Remember(grid.ColumnDefinitions[index], ColumnDefinition.WidthProperty)
                .Set(ColumnDefinition.WidthProperty, new GridLength(0));
        }

        foreach (var graphic in grid.Children.OfType<Image>())
        {
            Remember(graphic, FrameworkElement.VisibilityProperty)
                .Set(FrameworkElement.VisibilityProperty, Visibility.Collapsed);
        }
    }

    /// <summary>读一枚应用级主题画刷（读不到返回透明，绝不抛异常）。</summary>
    private Brush StudioBrush(string key) => TryFindResource(key) as Brush ?? Brushes.Transparent;
}

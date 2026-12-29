using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;

namespace UnZipTool.App;

public partial class MainWindow
{
    /// <summary>纸张工作室的导航与材质（任何尺寸都执行，含窄屏回退）。</summary>
    private void ApplyPaperStudioLayout(bool narrow)
    {
        ApplyPaperStudioNavigation(narrow);

        if (!StudioSceneActive)
        {
            // 压缩 / 转换模式或忙碌态：保留 3.6 的行列结构，只把导航与材质换成纸张语言。
            return;
        }

        ApplyPaperStudioScene(narrow);
    }

    // ───────────────────────── 导航 ─────────────────────────

    /// <summary>顶部横导航：整条 `EditorialRail` 横过来，底下压一条墨黑细分隔线。</summary>
    private void ApplyPaperStudioNavigation(bool narrow)
    {
        var bar = new RowDefinition { Height = GridLength.Auto };
        EditorialShell.RowDefinitions.Insert(1, bar);
        _layoutRestore.Add(() => EditorialShell.RowDefinitions.Remove(bar));

        Remember(EditorialShell.ColumnDefinitions[0], ColumnDefinition.WidthProperty)
            .Set(ColumnDefinition.WidthProperty, new GridLength(0));
        Remember(EditorialRail, Grid.RowProperty, Grid.ColumnProperty, Grid.ColumnSpanProperty,
                Border.BackgroundProperty, Border.BorderBrushProperty, Border.BorderThicknessProperty,
                Border.CornerRadiusProperty, Border.PaddingProperty, FrameworkElement.MarginProperty,
                FrameworkElement.MinHeightProperty)
            .Set(Grid.RowProperty, 1)
            .Set(Grid.ColumnProperty, 0)
            .Set(Grid.ColumnSpanProperty, 2)
            .Set(Border.BackgroundProperty, StudioBrush(StudioPaperPanelKey))
            .Set(Border.BorderBrushProperty, StudioBrush(StudioPaperLineKey))
            .Set(Border.BorderThicknessProperty, new Thickness(0, 0, 0, 1))
            .Set(Border.CornerRadiusProperty, new CornerRadius(0))
            .Set(Border.PaddingProperty, narrow ? new Thickness(10, 0, 10, 0) : new Thickness(22, 0, 22, 0))
            .Set(FrameworkElement.MarginProperty, new Thickness(0))
            .Set(FrameworkElement.MinHeightProperty, 46d);

        // 主内容整体下移一行，让出顶部的真实导航条
        Remember(MainGrid, Grid.RowProperty, Grid.ColumnProperty, Grid.ColumnSpanProperty,
                FrameworkElement.MarginProperty)
            .Set(Grid.RowProperty, 2)
            .Set(Grid.ColumnProperty, 0)
            .Set(Grid.ColumnSpanProperty, 2)
            .Set(FrameworkElement.MarginProperty, narrow
                ? new Thickness(14, 10, 14, 8)
                : new Thickness(26, 14, 26, 10));

        Remember(EditorialRailDock, DockPanel.LastChildFillProperty, FrameworkElement.MarginProperty)
            .Set(DockPanel.LastChildFillProperty, true)
            .Set(FrameworkElement.MarginProperty, new Thickness(0));
        Remember(EditorialRailModes, StackPanel.OrientationProperty, DockPanel.DockProperty,
                FrameworkElement.MarginProperty, FrameworkElement.VerticalAlignmentProperty,
                FrameworkElement.HorizontalAlignmentProperty)
            .Set(StackPanel.OrientationProperty, Orientation.Horizontal)
            .Set(DockPanel.DockProperty, Dock.Left)
            .Set(FrameworkElement.MarginProperty, new Thickness(0))
            .Set(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Stretch)
            .Set(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Left);
        Remember(EditorialRailBottom, StackPanel.OrientationProperty, DockPanel.DockProperty,
                FrameworkElement.MarginProperty, FrameworkElement.VerticalAlignmentProperty,
                FrameworkElement.HorizontalAlignmentProperty)
            .Set(StackPanel.OrientationProperty, Orientation.Horizontal)
            .Set(DockPanel.DockProperty, Dock.Right)
            .Set(FrameworkElement.MarginProperty, new Thickness(0))
            .Set(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Stretch)
            .Set(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Right);

        foreach (var text in EditorialRailBottom.Children.OfType<TextBlock>())
        {
            Remember(text, FrameworkElement.VisibilityProperty)
                .Set(FrameworkElement.VisibilityProperty, Visibility.Collapsed);
        }

        var navWidth = narrow ? 88d : 106d;
        foreach (var tab in new ButtonBase[] { ExtractModeTab, CreateModeTab, ConvertModeTab, ImageModeTab })
        {
            Remember(tab, FrameworkElement.StyleProperty, Control.TemplateProperty, FrameworkElement.WidthProperty,
                    FrameworkElement.HeightProperty, FrameworkElement.MarginProperty, Control.PaddingProperty, Control.ForegroundProperty)
                .Set(FrameworkElement.StyleProperty, null)
                .Set(Control.TemplateProperty, FindResource("PaperNavTemplate"))
                .Set(FrameworkElement.WidthProperty, navWidth)
                .Set(FrameworkElement.HeightProperty, 46d)
                .Set(FrameworkElement.MarginProperty, new Thickness(0))
                .Set(Control.PaddingProperty, new Thickness(4, 0, 4, 0));
            tab.SetResourceReference(Control.ForegroundProperty, StudioPaperInkKey);
            StudioNavContent(tab, 16, narrow ? 5 : 7, narrow ? 11 : 12, false);
        }

        foreach (var button in new ButtonBase[] { ProcessingRecordsButton, AppearanceButton, SettingsAboutButton })
        {
            Remember(button, FrameworkElement.StyleProperty, Control.TemplateProperty, FrameworkElement.WidthProperty,
                    FrameworkElement.HeightProperty, FrameworkElement.MarginProperty, Control.PaddingProperty,
                    Control.ForegroundProperty)
                .Set(FrameworkElement.StyleProperty, null)
                .Set(Control.TemplateProperty, FindResource("PaperRailTemplate"))
                .Set(FrameworkElement.WidthProperty, navWidth)
                .Set(FrameworkElement.HeightProperty, 46d)
                .Set(FrameworkElement.MarginProperty, new Thickness(0))
                .Set(Control.PaddingProperty, new Thickness(4, 0, 4, 0))
                .Set(Control.ForegroundProperty, StudioBrush(StudioPaperInkKey));
            StudioNavContent(button, 16, narrow ? 5 : 7, narrow ? 11 : 12, false);
        }
    }

    // ───────────────────────── 场景 ─────────────────────────

    /// <summary>
    /// 纸张工作室的场景版式。真实控件重挂到自适应行列上：
    /// 左栏（导入）固定宽，中央文件列表吃满剩余宽度，右栏（输出 + 开始解压）固定上限，
    /// 于是窄窗口下先压中央列表、再把栏宽收到窄档，输出永远不会被挤出窗口。
    /// </summary>
    private void ApplyPaperStudioScene(bool narrow)
    {
        var host = CreateStudioHost();
        var root = new Grid { ClipToBounds = true };
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });          // 正文区
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });          // 主操作
        host.Children.Add(root);

        var railWidth = narrow ? 196d : 246d;
        var sideWidth = narrow ? 250d : 288d;
        var margin = narrow ? new Thickness(14, 12, 14, 8) : new Thickness(26, 16, 26, 10);

        var body = new Grid { Margin = margin };
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(railWidth) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(sideWidth) });
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(narrow ? 100 : 152) });   // 杂志报头
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });   // 文件列表
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });   // 紧凑工具条
        Grid.SetRowSpan(body, 2);
        root.Children.Add(body);

        // ① 报头：标题 + 一行副标题 + 右侧真实操作区（沿用 XAML 里的 EditorialHeader 本体）
        StylePaperStudioHeader(narrow);
        StudioReparent(EditorialHeader, body, 0, 1);

        // ② 左栏：真实的压缩包卡片（红色导入按钮 + 压缩包名 / 容量 / 类型 / 修改时间）
        StudioReparent(EditorialHero, body, 0, 0, 3, 1);
        Remember(EditorialHero, FrameworkElement.MarginProperty, FrameworkElement.VerticalAlignmentProperty,
                Grid.ColumnSpanProperty)
            .Set(FrameworkElement.MarginProperty, new Thickness(0, 0, narrow ? 12 : 18, 0))
            .Set(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Top);
        StylePaperImportCard(narrow);

        // ③ 中央：真实的文件列表（DataGrid 的表头 / 选中 / 批量全在）
        StudioReparent(ArchiveContentCard, body, 1, 1);
        StylePaperFileCard();

        // ④ 中央下方：紧凑的真实工具按钮（文件检查 / 文件助手），不挤占文件列表
        var utility = new Grid { Margin = new Thickness(0, 10, 0, 0) };
        utility.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        utility.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(utility, 2);
        Grid.SetColumn(utility, 1);
        body.Children.Add(utility);

        StudioReparent(EditorialCheckCard, utility, 0, 0);
        StudioReparent(EditorialAssistantCard, utility, 0, 1);
        Remember(EditorialCheckCard, FrameworkElement.MarginProperty)
            .Set(FrameworkElement.MarginProperty, new Thickness(0, 0, 6, 0));
        Remember(EditorialAssistantCard, FrameworkElement.MarginProperty)
            .Set(FrameworkElement.MarginProperty, new Thickness(6, 0, 0, 0));
        CompactStudioUtilityCard(EditorialCheckCard, new CornerRadius(2), new Thickness(12, 9, 12, 9));
        CompactStudioUtilityCard(EditorialAssistantCard, new CornerRadius(2), new Thickness(12, 9, 12, 9));

        // ⑤ 右栏：真实的输出设置 + 解压选项（真实 CheckBox）+ 朱砂红开始解压
        var side = new Grid { Margin = new Thickness(narrow ? 12 : 20, 0, 0, 0) };
        side.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });   // 输出设置
        side.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });   // 开始解压
        Grid.SetColumn(side, 2);
        Grid.SetRowSpan(side, 3);
        body.Children.Add(side);
        StudioReparent(EditorialOutputPane, side, 0, 0);
        StylePaperOutputPane(narrow);

        var actionRow = ExtractActionRow();
        StudioReparent(actionRow, side, 1, 0);
        Remember(actionRow, FrameworkElement.VerticalAlignmentProperty, FrameworkElement.MarginProperty)
            .Set(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Bottom)
            .Set(FrameworkElement.MarginProperty, new Thickness(0));
        Remember(EditorialOutputPane, FrameworkElement.MarginProperty, FrameworkElement.VerticalAlignmentProperty)
            .Set(FrameworkElement.MarginProperty, new Thickness(0))
            .Set(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Top);

    }

    /// <summary>
    /// 报头：把 XAML 里的 `EditorialHeader`（已经是"一行小字 + 一行说明 + 大标题"的
    /// 竖向 StackPanel）直接改成纸张排版 —— 大标题 34 / 窄屏 23，副标题一行，
    /// 底部压一条墨黑细线。只改字号 / 边距 / 分隔线，文字来源与绑定不动。
    /// </summary>
    private void StylePaperStudioHeader(bool narrow)
    {
        Remember(EditorialHeader, FrameworkElement.MarginProperty, DockPanel.LastChildFillProperty,
                FrameworkElement.MinHeightProperty)
            .Set(FrameworkElement.MarginProperty, new Thickness(0))
            .Set(DockPanel.LastChildFillProperty, true)
            .Set(FrameworkElement.MinHeightProperty, narrow ? 58d : 76d);

        Remember(EditorialWorkspaceTitle, TextBlock.FontSizeProperty, TextBlock.FontWeightProperty,
                FrameworkElement.MarginProperty)
            .Set(TextBlock.FontSizeProperty, narrow ? 23d : 34d)
            .Set(TextBlock.FontWeightProperty, FontWeights.Bold)
            .Set(FrameworkElement.MarginProperty, new Thickness(0, 2, 0, 0));

        // 文案沿用既有语言包键（中英双语都有），不是新加的硬编码中文。
        if (EditorialHeader.Children.OfType<StackPanel>().FirstOrDefault() is { } titleStack)
        {
            var lead = StudioLabel("把压缩包放进来，让文件更有序", narrow ? 12 : 13,
                StudioBrush(StudioPaperInkKey));
            lead.Opacity = 0.72;
            lead.Margin = new Thickness(0, 4, 0, 0);
            titleStack.Children.Add(lead);
            _referenceUndo.Add(() => titleStack.Children.Remove(lead));
        }

        // 报头内容仍是 XAML 里的那个真实 StackPanel（一行小字 + 大标题），
        // 只改外边距：左边对齐到 26 / 窄屏 14，与下方正文栏同一条竖线。
        if (EditorialHeader.Children.OfType<StackPanel>().FirstOrDefault() is { } headerStack)
        {
            Remember(headerStack, FrameworkElement.MarginProperty, FrameworkElement.VerticalAlignmentProperty)
                .Set(FrameworkElement.MarginProperty, narrow
                    ? new Thickness(14, 6, 0, 6)
                    : new Thickness(26, 10, 0, 10))
                .Set(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        }

        // 这里只把它对齐到与正文栏同一条右边线。
        Remember(EditorialHeaderActions, FrameworkElement.MarginProperty)
            .Set(FrameworkElement.MarginProperty, narrow
                ? new Thickness(0, 0, 14, 0)
                : new Thickness(0, 0, 26, 0));

        // 用一条真实的 1px Border 画分隔线（纯装饰、不参与命中测试，也不覆盖任何控件位置）。
        var rule = new Border
        {
            Name = "PaperStudioHeaderRule",
            Tag = StudioDecorTag,
            Height = 1,
            BorderBrush = StudioBrush(StudioPaperLineKey),
            BorderThickness = new Thickness(0, 1, 0, 0),
            VerticalAlignment = VerticalAlignment.Bottom,
            IsHitTestVisible = false,
        };
        DockPanel.SetDock(rule, Dock.Bottom);
        EditorialHeader.Children.Add(rule);
        _referenceUndo.Add(() => EditorialHeader.Children.Remove(rule));
    }

    private void StylePaperImportCard(bool narrow)
    {
        Remember(EditorialHero, FrameworkElement.MarginProperty)
            .Set(FrameworkElement.MarginProperty, new Thickness(0, 0, narrow ? 12 : 18, 0));

        Remember(EditorialArchiveCard, Border.CornerRadiusProperty, Border.BorderThicknessProperty,
                Border.BorderBrushProperty, Border.BackgroundProperty, Border.PaddingProperty,
                UIElement.EffectProperty)
            .Set(Border.CornerRadiusProperty, new CornerRadius(2))
            .Set(Border.BorderThicknessProperty, new Thickness(1))
            .Set(Border.BorderBrushProperty, StudioBrush(StudioPaperLineKey))
            .Set(Border.BackgroundProperty, StudioBrush(StudioPaperPanelKey))
            .Set(Border.PaddingProperty, new Thickness(0))
            .Set(UIElement.EffectProperty, null);

        if (EditorialArchiveCard.Child is not Grid grid)
        {
            return;
        }

        // 右列的宽屏装饰图归零：窄栏里图片只会把真实路径与按钮挤出去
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

        Remember(EditorialArchiveActions, FrameworkElement.MarginProperty, WrapPanel.OrientationProperty)
            .Set(FrameworkElement.MarginProperty, new Thickness(14, 10, 14, 0))
            .Set(WrapPanel.OrientationProperty, Orientation.Vertical);

        Remember(ArchivePathBox, FrameworkElement.MarginProperty, Control.PaddingProperty)
            .Set(FrameworkElement.MarginProperty, new Thickness(14, 8, 14, 0))
            .Set(Control.PaddingProperty, new Thickness(32, 0, 8, 0));

        var browse = FindPaperBrowseButton();
        if (browse is not null)
        {
            Remember(browse, FrameworkElement.StyleProperty, Control.TemplateProperty,
                    FrameworkElement.WidthProperty, FrameworkElement.HeightProperty, Control.PaddingProperty,
                    FrameworkElement.HorizontalAlignmentProperty, FrameworkElement.MarginProperty, Control.ForegroundProperty)
                .Set(FrameworkElement.StyleProperty, null)
                .Set(Control.TemplateProperty, FindResource("PaperPrimaryTemplate"))
                .Set(FrameworkElement.WidthProperty, double.NaN)
                .Set(FrameworkElement.HeightProperty, narrow ? 40d : 46d)
                .Set(Control.PaddingProperty, new Thickness(14, 0, 14, 0))
                .Set(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Stretch)
                .Set(FrameworkElement.MarginProperty, new Thickness(14, 0, 14, 0));
            browse.SetResourceReference(Control.ForegroundProperty, "TextOnAccentBrush");
        }
    }

    /// <summary>
    /// 左栏里真正的「浏览压缩包」按钮（既有 `BrowseArchiveButton_Click` 事件，不换命令）。
    ///
    /// 按位置取（`EditorialArchiveActions` 的第 2 个按钮）而不是按文案匹配 ——
    /// 英文语言下 `AutomationProperties.Name` 会被语言包换成 "Browse archive"，
    /// 按中文匹配会在英文界面直接失效。
    /// </summary>
    private Button? FindPaperBrowseButton()
    {
        var browse = EditorialArchiveActions.Children.OfType<Button>().ElementAtOrDefault(1);
        if (browse is not null)
        {
            return browse;
        }

        foreach (var child in EditorialArchiveActions.Children.OfType<Button>())
        {
            if (AutomationNameOf(child).Contains("压缩包", StringComparison.Ordinal)
                || AutomationNameOf(child).Contains("archive", StringComparison.OrdinalIgnoreCase))
            {
                return child;
            }
        }

        return null;
    }

    private static string AutomationNameOf(DependencyObject element)
        => System.Windows.Automation.AutomationProperties.GetName(element) ?? string.Empty;

    /// <summary>中央文件卡：纸底 + 墨线 + 极小圆角，DataGrid 顶到卡片边。</summary>
    private void StylePaperFileCard()
    {
        Remember(ArchiveContentCard, Border.CornerRadiusProperty, Border.BorderThicknessProperty,
                Border.BorderBrushProperty, Border.BackgroundProperty, Border.PaddingProperty,
                UIElement.EffectProperty)
            .Set(Border.CornerRadiusProperty, new CornerRadius(2))
            .Set(Border.BorderThicknessProperty, new Thickness(1))
            .Set(Border.BorderBrushProperty, StudioBrush(StudioPaperLineKey))
            .Set(Border.BackgroundProperty, StudioBrush(StudioPaperPanelKey))
            .Set(Border.PaddingProperty, new Thickness(0))
            .Set(UIElement.EffectProperty, null);

        Remember(ArchiveTitleToolbar, FrameworkElement.MarginProperty)
            .Set(FrameworkElement.MarginProperty, new Thickness(18, 12, 18, 8));
        Remember(ArchiveBrowserToolbar, FrameworkElement.MarginProperty)
            .Set(FrameworkElement.MarginProperty, new Thickness(18, 0, 18, 8));
        Remember(EntriesGrid, Control.BackgroundProperty, DataGrid.RowBackgroundProperty)
            .Set(Control.BackgroundProperty, Brushes.Transparent)
            .Set(DataGrid.RowBackgroundProperty, Brushes.Transparent);
    }

    private void StylePaperOutputPane(bool narrow)
    {
        Remember(EditorialOutputPane, Border.CornerRadiusProperty, Border.BorderThicknessProperty,
                Border.BorderBrushProperty, Border.BackgroundProperty, Border.PaddingProperty,
                FrameworkElement.MarginProperty, UIElement.EffectProperty, FrameworkElement.MinWidthProperty,
                FrameworkElement.VisibilityProperty)
            .Set(Border.CornerRadiusProperty, new CornerRadius(2))
            .Set(Border.BorderThicknessProperty, new Thickness(1, 0, 0, 0))
            .Set(Border.BorderBrushProperty, StudioBrush(StudioAccentKey))
            .Set(Border.BackgroundProperty, Brushes.Transparent)
            .Set(Border.PaddingProperty, new Thickness(narrow ? 10 : 16, 0, 0, 0))
            .Set(FrameworkElement.MarginProperty, new Thickness(0))
            .Set(UIElement.EffectProperty, null)
            .Set(FrameworkElement.MinWidthProperty, 0d)

            // 输出面板的可见性在 XAML 里绑着 IsWideWorkspace：窄窗口下必须显式打开，
            // 否则"输出不可挤到窗口外"会退化成"输出直接消失"。
            .Set(FrameworkElement.VisibilityProperty, Visibility.Visible);

        Remember(EditorialOutputPath, FrameworkElement.HeightProperty, Control.PaddingProperty)
            .Set(FrameworkElement.HeightProperty, 30d)
            .Set(Control.PaddingProperty, new Thickness(9, 0, 9, 0));

        if (narrow)
        {
            // 窄档下输出面板的字号整体收一档，避免 250 宽里出现截断
            foreach (var text in DescendantsOf(EditorialOutputPane).OfType<TextBlock>())
            {
                if (text.FontSize > 15)
                {
                    Remember(text, TextBlock.FontSizeProperty).Set(TextBlock.FontSizeProperty, 15d);
                }
            }
        }

        StudioActionButtons("PaperPrimaryTemplate", narrow ? 40 : 46, narrow ? 13 : 15);
    }
}

using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.ComponentModel;

namespace UnZipTool.App;

public partial class MainWindow
{
    private bool _minimalCompleted;
    private string? _minimalCompletedArchive;
    private Action? _updateMinimalGlyph;
    private void ApplyMinimalLayout()
    {
        if (!MinimalLayoutActive)
        {
            return;
        }

        var wide = MinimalWideTier;

        ApplyMinimalRail(wide);
        ApplyMinimalSurfaces();
        ApplyMinimalSpacing(wide);
        ApplyMinimalDropBar(wide);
        ApplyMinimalActions(wide);
        ApplyMinimalCaption();
        ApplyMinimalUtilityStrip();
        ApplyMinimalTypographyAndLists();
        ApplyBoxDotIntegration();

        // 清简是**平面**主题：图标一律切成单色画法（无玻璃底板 / 无青紫扫光 / 无内泛光）。
        // 走 Remember 登记，切走时连"原本是 SetResourceReference 还是类默认值"一起还原。
        foreach (var icon in DescendantsOf(this).OfType<Controls.TechIcon>().ToArray())
        {
            Remember(icon, Controls.TechIcon.FlatProperty, Controls.TechIcon.ShowSurfaceProperty,
                    Controls.TechIcon.ForegroundProperty, Controls.TechIcon.BoxDotProperty)
                .Set(Controls.TechIcon.BoxDotProperty, true)
                .Set(Controls.TechIcon.FlatProperty, true)
                .Set(Controls.TechIcon.ShowSurfaceProperty, false);

            if (icon.ReadLocalValue(Controls.TechIcon.ForegroundProperty) != DependencyProperty.UnsetValue)
                continue;
            System.Windows.Data.BindingOperations.SetBinding(icon, Controls.TechIcon.ForegroundProperty,
                new System.Windows.Data.Binding("Foreground") { RelativeSource = new System.Windows.Data.RelativeSource(
                    System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(Control), 1) });
        }
    }

    // ───────────────────────── 导航 ─────────────────────────

    private void ApplyMinimalRail(bool wide)
    {
        Remember(EditorialShell.ColumnDefinitions[0], ColumnDefinition.WidthProperty)
            .Set(ColumnDefinition.WidthProperty, new GridLength(wide ? MinimalRailWidthWide : MinimalRailWidthNarrow));

        // 104px 纯文字栏。背景与页面一致，只用右侧 1px 线划分区域。
        Remember(EditorialRail, Border.BackgroundProperty, Border.BorderBrushProperty, Border.BorderThicknessProperty,
                Border.PaddingProperty)
            .Set(Border.BackgroundProperty, ResourceBrush("WorkspaceRailBrush"))
            .Set(Border.BorderBrushProperty, ResourceBrush("CardStrokeColorDefaultBrush"))
            .Set(Border.BorderThicknessProperty, new Thickness(0, 0, 1, 0))
            .Set(Border.PaddingProperty, new Thickness(0));

        // 单选式模式按钮：FlatNavStyle + 32 DIP
        foreach (var tab in new[] { ExtractModeTab, CreateModeTab, ConvertModeTab, ImageModeTab })
        {
            Remember(tab, FrameworkElement.StyleProperty, Control.TemplateProperty)
                .Set(FrameworkElement.StyleProperty, FindResource("FlatNavStyle"))
                .Set(Control.TemplateProperty, FindResource("BoxDotNavTemplate"));
            LayoutMinimalNavItem(tab, wide);
            StackIconAndLabel(tab, wide);
        }

        foreach (var button in new[] { ProcessingRecordsButton, AppearanceButton, SettingsAboutButton })
        {
            Remember(button, FrameworkElement.StyleProperty, Control.TemplateProperty, Control.ForegroundProperty)
                .Set(FrameworkElement.StyleProperty, FindResource("BoxDotSecondaryButton"))
                .Set(Control.TemplateProperty, FindResource("BoxDotRailTemplate"))
                .Set(Control.ForegroundProperty, ResourceBrush("WorkspaceRailInkBrush"));
            LayoutMinimalNavItem(button, wide);
            StackIconAndLabel(button, wide);
        }

        foreach (var text in EditorialRailBottom.Children.OfType<TextBlock>())
        {
            Remember(text, VisibilityProperty).Set(VisibilityProperty, Visibility.Collapsed);
        }

        // 导航条内部的两个 StackPanel 保持竖向：清简是左竖栏，不是底部横条
        Remember(EditorialRailDock, DockPanel.LastChildFillProperty)
            .Set(DockPanel.LastChildFillProperty, true);
        Remember(EditorialRailModes, StackPanel.OrientationProperty, FrameworkElement.MarginProperty)
            .Set(StackPanel.OrientationProperty, Orientation.Vertical)
            .Set(FrameworkElement.MarginProperty, new Thickness(0, 36, 0, 0));
        Remember(EditorialRailBottom, StackPanel.OrientationProperty, FrameworkElement.MarginProperty)
            .Set(StackPanel.OrientationProperty, Orientation.Vertical)
            .Set(FrameworkElement.MarginProperty, new Thickness(0, 0, 0, 24));
    }

    private void StackIconAndLabel(ButtonBase item, bool wide)
    {
        if (item.Content is not StackPanel panel)
        {
            return;
        }

        Remember(panel, StackPanel.OrientationProperty, FrameworkElement.HorizontalAlignmentProperty)
            .Set(StackPanel.OrientationProperty, Orientation.Vertical)
            .Set(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);

        foreach (var icon in panel.Children.OfType<Controls.TechIcon>())
        {
            Remember(icon, FrameworkElement.WidthProperty, FrameworkElement.HeightProperty,
                    FrameworkElement.MarginProperty, FrameworkElement.HorizontalAlignmentProperty,
                    FrameworkElement.VisibilityProperty)
                .Set(FrameworkElement.WidthProperty, 28d)
                .Set(FrameworkElement.HeightProperty, 28d)
                .Set(FrameworkElement.MarginProperty, new Thickness(0))
                .Set(FrameworkElement.VisibilityProperty, Visibility.Visible)
                .Set(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        }

        foreach (var label in panel.Children.OfType<TextBlock>())
        {
            Remember(label, TextBlock.FontSizeProperty, FrameworkElement.MarginProperty,
                    TextBlock.TextWrappingProperty, TextBlock.TextTrimmingProperty,
                    FrameworkElement.VisibilityProperty, FrameworkElement.HorizontalAlignmentProperty)
                .Set(TextBlock.FontSizeProperty, 12d)
                .Set(FrameworkElement.MarginProperty, new Thickness(0,4,0,0))
                .Set(TextBlock.TextWrappingProperty, TextWrapping.NoWrap)
                .Set(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis)
                .Set(FrameworkElement.VisibilityProperty, Visibility.Visible)
                .Set(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        }
    }

    // ───────────────────────── 表面 ─────────────────────────

    private void ApplyMinimalSurfaces()
    {
        var stroke = ResourceBrush("CardStrokeColorDefaultBrush");

        foreach (var border in MainGridSurfaceCards())
        {
            Remember(border, Border.CornerRadiusProperty, UIElement.EffectProperty, Border.BorderThicknessProperty,
                    Border.BorderBrushProperty, Border.BackgroundProperty)
                .Set(Border.CornerRadiusProperty, new CornerRadius(MinimalCardRadius))
                .Set(UIElement.EffectProperty, null)
                .Set(Border.BorderThicknessProperty, new Thickness(0, 0, 0, 1))
                .Set(Border.BorderBrushProperty, stroke)
                .Set(Border.BackgroundProperty, ResourceBrush("CardBackgroundFillColorDefaultBrush"));
        }

        // 投放条：平面底（不用渐变、不用位图）
        Remember(DragArea, Border.CornerRadiusProperty, Border.BorderThicknessProperty, Border.BorderBrushProperty,
                Border.BackgroundProperty, UIElement.EffectProperty)
            .Set(Border.CornerRadiusProperty, new CornerRadius(16))
            .Set(Border.BorderThicknessProperty, new Thickness(0))
            .Set(Border.BorderBrushProperty, Brushes.Transparent)
            .Set(Border.BackgroundProperty, ResourceBrush("ApplicationPageBackgroundThemeBrush"))
            .Set(UIElement.EffectProperty, null);

        // 短投放条自己是虚线描边（DashedRoundedRectangle），跟着圆角一起收
        Remember(DragDash, FrameworkElement.MarginProperty, Controls.DashedRoundedRectangle.CornerRadiusProperty,
                Controls.DashedRoundedRectangle.StrokeProperty, Controls.DashedRoundedRectangle.StrokeDashArrayProperty)
            .Set(FrameworkElement.MarginProperty, new Thickness(0))
            .Set(Controls.DashedRoundedRectangle.CornerRadiusProperty, 16d)
            .Set(Controls.DashedRoundedRectangle.StrokeProperty, ResourceBrush("CardStrokeColorDefaultBrush"));

        Remember(EditorialOutputPane, Border.CornerRadiusProperty, UIElement.EffectProperty,
                Border.BorderThicknessProperty, Border.BorderBrushProperty, Border.PaddingProperty)
            .Set(Border.CornerRadiusProperty, new CornerRadius(MinimalCardRadius))
            .Set(UIElement.EffectProperty, null)
            .Set(Border.BorderThicknessProperty, new Thickness(1, 0, 0, 0))
            .Set(Border.BorderBrushProperty, stroke)
            .Set(Border.PaddingProperty, new Thickness(24, 16, 0, 0));

        // 大文件列表：卡片内边距压到 0，让 DataGrid 顶到卡片边（"大列表"的观感来源）
        Remember(ArchiveContentCard, Border.PaddingProperty, UIElement.EffectProperty)
            .Set(Border.PaddingProperty, new Thickness(0))
            .Set(UIElement.EffectProperty, null);

        // 其它工作页原本大量使用圆角灰底卡片。清简中把它们压回纯白平面，
        // 分区只保留 1px 线；所有改动仍走 Snapshot，切走主题会完整恢复。
        foreach (var border in DescendantsOf(MainGrid).OfType<Border>())
        {
            Remember(border, Border.CornerRadiusProperty, UIElement.EffectProperty)
                .Set(Border.CornerRadiusProperty, new CornerRadius(
                    Math.Min(MinimalCardRadius, border.CornerRadius.TopLeft)))
                .Set(UIElement.EffectProperty, null);
        }
    }

    private void ApplyMinimalActions(bool wide)
    {
        Remember(ExtractStartButton, FrameworkElement.StyleProperty)
            .Set(FrameworkElement.StyleProperty, FindResource("BoxDotPrimaryButton"));
        Remember(ExtractStartButton, FrameworkElement.HeightProperty, FrameworkElement.MinHeightProperty,
                Control.PaddingProperty)
            .Set(FrameworkElement.HeightProperty, MinimalPrimaryHeight)
            .Set(FrameworkElement.MinHeightProperty, MinimalPrimaryHeight)
            .Set(Control.PaddingProperty, new Thickness(24, 0, 24, 0));

        Remember(ExtractSelectedButton, FrameworkElement.StyleProperty)
            .Set(FrameworkElement.StyleProperty, FindResource("BoxDotSecondaryButton"));
        Remember(ExtractSelectedButton, FrameworkElement.HeightProperty, FrameworkElement.MinHeightProperty)
            .Set(FrameworkElement.HeightProperty, MinimalButtonHeight)
            .Set(FrameworkElement.MinHeightProperty, MinimalButtonHeight);

        foreach (var button in ExtractActionSecondaryButtons())
        {
            Remember(button, FrameworkElement.HeightProperty, FrameworkElement.MinHeightProperty,
                    FrameworkElement.StyleProperty, VisibilityProperty)
                .Set(FrameworkElement.HeightProperty, MinimalButtonHeight)
                .Set(FrameworkElement.MinHeightProperty, MinimalButtonHeight)
                .Set(FrameworkElement.StyleProperty, FindResource("BoxDotSecondaryButton"))
                .Set(VisibilityProperty, Visibility.Visible);
        }

        // 压缩、文档和图片页沿用同一视觉语法：每页只有 PrimaryButton 是朱红实心。
        var primaryStyle = FindResource("PrimaryButton");
        foreach (var button in DescendantsOf(MainGrid).OfType<Button>()
                     .Where(button => ReferenceEquals(button.Style, primaryStyle)).ToArray())
        {
            Remember(button, FrameworkElement.StyleProperty, FrameworkElement.HeightProperty,
                    FrameworkElement.MinHeightProperty, Control.PaddingProperty)
                .Set(FrameworkElement.StyleProperty, FindResource("BoxDotPrimaryButton"))
                .Set(FrameworkElement.HeightProperty, MinimalPrimaryHeight)
                .Set(FrameworkElement.MinHeightProperty, MinimalPrimaryHeight)
                .Set(Control.PaddingProperty, new Thickness(24, 0, 24, 0));
        }
    }

    /// <summary>主操作行里除「仅解压选中 / 解压到此处」之外的次要按钮。</summary>
    private IEnumerable<Button> ExtractActionSecondaryButtons()
    {
        foreach (var name in new[] { "BrowseOutputButton", "ExtractDesktopButton" })
        {
            if (FindName(name) is Button button)
            {
                yield return button;
            }
        }
    }

    /// <summary>把七个功能入口和四个主工作页统一到同一套文字、列表和输入控件节奏。</summary>
    private void ApplyMinimalTypographyAndLists()
    {
        if (MainGrid.Children.OfType<Border>().FirstOrDefault(b => Grid.GetRow(b) == 11)?.Child is DockPanel statusBar)
            foreach (var icon in statusBar.Children.OfType<Controls.TechIcon>())
                Remember(icon, VisibilityProperty).Set(VisibilityProperty, Visibility.Collapsed);

        Remember(EditorialWorkspaceTitle, TextBlock.FontSizeProperty, TextBlock.FontWeightProperty,
                TextBlock.LineHeightProperty)
            .Set(TextBlock.FontSizeProperty, 32d)
            .Set(TextBlock.FontWeightProperty, FontWeights.Light)
            .Set(TextBlock.LineHeightProperty, 38d);

        if (EditorialHeader.Children.OfType<StackPanel>().FirstOrDefault() is { } heading)
        {
            foreach (var cap in heading.Children.OfType<TextBlock>().Where(t => !ReferenceEquals(t, EditorialWorkspaceTitle)))
            {
                Remember(cap, TextBlock.FontSizeProperty, TextBlock.FontWeightProperty,
                        FrameworkElement.MarginProperty)
                    .Set(TextBlock.FontSizeProperty, 12d)
                    .Set(TextBlock.FontWeightProperty, FontWeights.Normal)
                    .Set(FrameworkElement.MarginProperty, new Thickness(0, 0, 0, 4));
            }
        }

        foreach (var grid in DescendantsOf(MainGrid).OfType<DataGrid>())
        {
            Remember(grid, DataGrid.RowHeightProperty, Control.BackgroundProperty,
                    DataGrid.HorizontalGridLinesBrushProperty, DataGrid.GridLinesVisibilityProperty,
                    Control.BorderThicknessProperty)
                .Set(DataGrid.RowHeightProperty, 44d)
                .Set(Control.BackgroundProperty, ResourceBrush("ApplicationPageBackgroundThemeBrush"))
                .Set(DataGrid.HorizontalGridLinesBrushProperty, ResourceBrush("DividerStrokeColorDefaultBrush"))
                .Set(DataGrid.GridLinesVisibilityProperty, DataGridGridLinesVisibility.Horizontal)
                .Set(Control.BorderThicknessProperty, new Thickness(0));
            Remember(grid, Control.FontSizeProperty).Set(Control.FontSizeProperty, 14d);
        }

        foreach (var input in DescendantsOf(MainGrid).OfType<TextBox>())
        {
            Remember(input, Control.BackgroundProperty, Control.BorderThicknessProperty,
                    Control.BorderBrushProperty)
                .Set(Control.BackgroundProperty, ResourceBrush("ApplicationPageBackgroundThemeBrush"))
                .Set(Control.BorderThicknessProperty, new Thickness(0, 0, 0, 1))
                .Set(Control.BorderBrushProperty, ResourceBrush("DividerStrokeColorDefaultBrush"));
        }

    }

    /// <summary>清简的标题条：纯白（深色下中性深灰），品牌块与三键不变。</summary>
    private void ApplyMinimalCaption()
    {
        if (EditorialShell.Children.OfType<Border>().FirstOrDefault() is not { } caption)
        {
            return;
        }

        Remember(caption, Border.BackgroundProperty, Border.BorderBrushProperty, Border.BorderThicknessProperty)
            .Set(Border.BackgroundProperty, ResourceBrush("WorkspaceCaptionBrush"))
            .Set(Border.BorderBrushProperty, ResourceBrush("CardStrokeColorDefaultBrush"))
            .Set(Border.BorderThicknessProperty, new Thickness(0, 0, 0, 1));

        var captionImage = EditorialCaptionDock?.Children
            .OfType<StackPanel>()
            .SelectMany(sp => sp.Children.OfType<Image>())
            .FirstOrDefault()
            ?? DescendantsOf(caption).OfType<Image>().FirstOrDefault();

        if (captionImage is not null)
        {
            Remember(captionImage, Image.SourceProperty)
                .Set(Image.SourceProperty, Controls.BoxDotAppIcon.GetOrCreate());
        }
    }

    // ───────────────────────── 辅助 ─────────────────────────

    /// <summary>读一枚应用级主题画刷（读不到返回透明，绝不抛异常）。</summary>
    private Brush ResourceBrush(string key) => TryFindResource(key) as Brush ?? Brushes.Transparent;

    /// <summary>可视化树遍历（清简用它把所有图标切成平面画法）。</summary>
    private static IEnumerable<FrameworkElement> DescendantsOf(DependencyObject root)
    {
        var pending = new Stack<DependencyObject>();
        var visited = new HashSet<DependencyObject>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (!visited.Add(current)) continue;
            if (!ReferenceEquals(current, root) && current is FrameworkElement element) yield return element;
            foreach (var child in LogicalTreeHelper.GetChildren(current).OfType<DependencyObject>()) pending.Push(child);
            if (current is not Visual && current is not System.Windows.Media.Media3D.Visual3D) continue;
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(current); i++) pending.Push(VisualTreeHelper.GetChild(current, i));
        }
    }
}

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Markup;
using UnZipTool.App.ViewModels;

namespace UnZipTool.App;

public partial class MainWindow
{
    private double _orbitalCheckResultMaxHeight = 72;

    internal Button? OrbitalOutputBrowse { get; private set; }
    private void CompactOrbitalControls()
    {
        RehostControl(EditorialHeaderActions, EditorialCaptionDock);
        EditorialCaptionDock.Children.Remove(EditorialHeaderActions);
        EditorialCaptionDock.Children.Insert(1, EditorialHeaderActions);
        Remember(EditorialHeaderActions, DockPanel.DockProperty, MarginProperty, System.Windows.Shell.WindowChrome.IsHitTestVisibleInChromeProperty)
            .Set(DockPanel.DockProperty, Dock.Right).Set(MarginProperty, new Thickness(0, 0, 20, 0))
            .Set(System.Windows.Shell.WindowChrome.IsHitTestVisibleInChromeProperty, true);
        CompactOrbitalFunction(EditorialCheckCard, EditorialCheckButton, "文件检查", "扫描压缩包，检查文件完整性", true, installCheckResult: true);
        CompactOrbitalFunction(EditorialAssistantCard, EditorialAssistantButton, "文件助手", "解压后的文件管理与整理", false);
        var original = EditorialOutputPane.Child;
        var browse = ((StackPanel)((ScrollViewer)original).Content).Children.OfType<Button>().Single();
        OrbitalOutputBrowse = browse;
        _referenceUndo.Add(() => OrbitalOutputBrowse = null);
        var output = new StackPanel();
        EditorialOutputPane.Child = output;
        _referenceUndo.Add(() => EditorialOutputPane.Child = original);
        output.Children.Add(new TextBlock { Text = "输出位置", FontSize = 21, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 16) });
        RehostControl(EditorialOutputPath, output);
        Remember(EditorialOutputPath, HeightProperty, MarginProperty, Control.FontSizeProperty)
            .Set(HeightProperty, 42d).Set(MarginProperty, new Thickness(0)).Set(Control.FontSizeProperty, 14d);
        RehostControl(browse, output);
        Remember(browse, MarginProperty, HeightProperty, HorizontalAlignmentProperty, Control.FontSizeProperty, StyleProperty)
            .Set(MarginProperty, new Thickness(0, 12, 0, 0)).Set(HeightProperty, 38d).Set(Control.FontSizeProperty, 13d)
            .Set(HorizontalAlignmentProperty, HorizontalAlignment.Stretch).Set(StyleProperty, OrbitalCapsuleStyle(true));
        Remember(EditorialOutputPane, Border.PaddingProperty).Set(Border.PaddingProperty, new Thickness(18));
        Remember(ArchiveContentCard, Border.PaddingProperty).Set(Border.PaddingProperty, new Thickness(10));
        Remember(ExtractStartButton, StyleProperty).Set(StyleProperty, OrbitalCapsuleStyle());
        Remember(ExtractSelectedButton, StyleProperty).Set(StyleProperty, OrbitalCapsuleStyle(secondary: true));
    }

    private void RehostControl(FrameworkElement control, Panel target)
    {
        if (control.Parent is not Panel parent) throw new InvalidOperationException("Missing control parent");
        var index = parent.Children.IndexOf(control);
        parent.Children.Remove(control);
        target.Children.Add(control);
        _referenceUndo.Add(() =>
        {
            target.Children.Remove(control);
            parent.Children.Insert(Math.Min(index, parent.Children.Count), control);
        });
    }

    private void CompactOrbitalFunction(
        Border card, Button button, string title, string description, bool check,
        bool installCheckResult = false)
    {
        var original = card.Child;
        var wide = card.Width >= 400;
        var root = new Grid();
        card.Child = root;
        _referenceUndo.Add(() => card.Child = original);
        Remember(card, Border.PaddingProperty).Set(Border.PaddingProperty, new Thickness(18));
        var heading = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var icon = new Border { Width = 46, Height = 46, CornerRadius = new CornerRadius(14), Margin = new Thickness(0, 0, 12, 0),
            Background = check ? Tint(0x2D, 0xC3, 0xA7) : VisualTheme == AppVisualTheme.Star ? Tint(0xDA, 0xA7, 0x3D) : Tint(0x79, 0x69, 0xE8),
            Child = new System.Windows.Shapes.Path { Data = Geometry.Parse(check
                    ? "M20 3 L34 8 V20 Q34 30 20 36 Q6 30 6 20 V8 Z M12 19 L18 25 L28 14"
                    : "M8 31 L30 9 M6 13 H14 M10 9 V17 M25 28 H33 M29 24 V32 M22 3 V9 M19 6 H25"),
                Stroke = Brushes.White, StrokeThickness = 2, Width = 27, Height = 27, Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
        heading.Children.Add(icon);
        heading.Children.Add(new TextBlock { Text = title, FontSize = 20, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center });
        if (wide)
        {
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.ColumnDefinitions.Add(new ColumnDefinition());
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var copy = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            copy.Children.Add(heading);
            copy.Children.Add(new TextBlock { Text = description, FontSize = 13, Margin = new Thickness(58, 8, 0, 0), Opacity = 0.85,
                Style = check ? ResultCollapseStyle() : null });
            root.Children.Add(copy);
            RehostControl(button, root);
            Remember(button, Grid.ColumnProperty, Grid.RowProperty, Grid.ColumnSpanProperty, MarginProperty, WidthProperty, HeightProperty,
                HorizontalAlignmentProperty, VerticalAlignmentProperty, ContentControl.ContentProperty, Control.FontSizeProperty, StyleProperty)
                .Set(Grid.ColumnProperty, 1).Set(Grid.RowProperty, 0).Set(Grid.ColumnSpanProperty, 1)
                .Set(MarginProperty, new Thickness(10, 0, 0, 0)).Set(WidthProperty, 42d).Set(HeightProperty, 48d)
                .Set(HorizontalAlignmentProperty, HorizontalAlignment.Center).Set(VerticalAlignmentProperty, VerticalAlignment.Center)
                .Set(ContentControl.ContentProperty, "›").Set(Control.FontSizeProperty, 28d).Set(StyleProperty, OrbitalCapsuleStyle(true));
            if (check) InstallCheckResultPanel(root, Grid.RowProperty, 1, 32);
        }
        else
        {
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            icon.Width = icon.Height = 35; icon.CornerRadius = new CornerRadius(10);
            root.Children.Add(heading);
            var copy = new TextBlock { Text = description, FontSize = 12, TextWrapping = TextWrapping.Wrap, Opacity = 0.85,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 8, 0, 8) };
            Grid.SetRow(copy, 1); root.Children.Add(copy);
            if (check)
            {
                // 结果出现时收起说明（Auto 行不占位，长结果由面板内部滚动）
                copy.Style = ResultCollapseStyle();
            }

            RehostControl(button, root);
            Remember(button, Grid.ColumnProperty, Grid.RowProperty, Grid.ColumnSpanProperty, WidthProperty, HeightProperty, MarginProperty,
                HorizontalAlignmentProperty, VerticalAlignmentProperty, ContentControl.ContentProperty, StyleProperty)
                .Set(Grid.ColumnProperty, 0).Set(Grid.RowProperty, 4).Set(Grid.ColumnSpanProperty, 1)
                .Set(WidthProperty, double.NaN).Set(HeightProperty, 32d).Set(MarginProperty, new Thickness(0))
                .Set(HorizontalAlignmentProperty, HorizontalAlignment.Stretch).Set(VerticalAlignmentProperty, VerticalAlignment.Bottom)
                .Set(ContentControl.ContentProperty, check ? "开始检查  ›" : "查看分类建议  ›").Set(StyleProperty, OrbitalCapsuleStyle(true));
            if (check)
            {
                InstallCheckResultPanel(root, Grid.RowProperty, 2, double.PositiveInfinity);
            }
        }
    }

    private Style ResultCollapseStyle()
    {
        var trigger = new DataTrigger
        {
            Binding = new System.Windows.Data.Binding(nameof(MainViewModel.HasArchiveCheckResult))
            {
                Source = DataContext,
            },
            Value = true,
        };
        trigger.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Collapsed));
        return new Style(typeof(TextBlock)) { Triggers = { trigger } };
    }

    private void InstallCheckResultPanel(Grid root, DependencyProperty rowProperty, int row, double maxHeight)
    {
        RehostControl(EditorialCheckResultPanel, root);
        Remember(EditorialCheckResultPanel, Grid.RowProperty, Grid.ColumnProperty, Grid.ColumnSpanProperty)
            .Set(Grid.RowProperty, row).Set(Grid.ColumnProperty, 0).Set(Grid.ColumnSpanProperty, 2);

        // 卡片高度固定 → 结果区必须有硬上限，超出交给 ScrollViewer 滚动。
        // 上限设在 ScrollViewer 而不是 TextBlock 上：Auto 行不会自动给文本封顶。
        // 走 Remember：退出场景时上限必须还原，否则普通布局里也会被限制成 72。
        Remember(EditorialCheckResultScroll, MaxHeightProperty).Set(MaxHeightProperty,
            double.IsPositiveInfinity(maxHeight) ? _orbitalCheckResultMaxHeight : maxHeight);

        Remember(EditorialCheckResultPanel, MarginProperty).Set(MarginProperty, new Thickness(0, 4, 0, 4));
    }

    private Style OrbitalCapsuleStyle(bool secondary = false)
        => (Style)FindResource(secondary ? "SecondaryButton" : "PrimaryButton");
}

using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
namespace UnZipTool.App;

public partial class MainWindow
{
    internal FrameworkElement? MinimalCheckHost { get; private set; }
    // Replace the decorative three-card hero with two real compact tools.
    // Rehost the existing result panel, so check details remain accessible.
    private void ApplyMinimalUtilityStrip()
    {
        if (!_viewModel.IsExtractMode) return;
        Remember(EditorialHero, VisibilityProperty).Set(VisibilityProperty, Visibility.Collapsed);
        var tools = new Grid { Margin = new Thickness(0, 6, 0, 4), Tag = "MinimalUtilityPanel" };
        MinimalCheckHost = tools;
        tools.RowDefinitions.Add(new RowDefinition { Height = new GridLength(32) });
        tools.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        tools.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        tools.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetRow(tools, 3); Grid.SetColumnSpan(tools, 2);
        Remember(DragArea, Grid.RowProperty).Set(Grid.RowProperty, 2);
        MainGrid.Children.Add(tools);
        _referenceUndo.Add(() => { MainGrid.Children.Remove(tools); MinimalCheckHost = null; });
        var pathRow = new Grid { Margin = new Thickness(0, 0, 0, 4) };
        pathRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pathRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumnSpan(pathRow, 3);
        tools.RowDefinitions.Insert(0, new RowDefinition { Height = GridLength.Auto });
        tools.Children.Add(pathRow);
        if (ArchivePathBox.Parent is Grid pathHost)
        {
            RehostControl(pathHost, pathRow);
            Remember(pathHost, Grid.RowProperty, Grid.ColumnProperty, Grid.ColumnSpanProperty)
                .Set(Grid.RowProperty, 0).Set(Grid.ColumnProperty, 0).Set(Grid.ColumnSpanProperty, 1);
        }
        RehostControl(EditorialArchiveActions, pathRow);
        Remember(EditorialArchiveActions, Grid.RowProperty, Grid.ColumnProperty, Grid.ColumnSpanProperty, MarginProperty)
            .Set(Grid.RowProperty, 0).Set(Grid.ColumnProperty, 1).Set(Grid.ColumnSpanProperty, 1)
            .Set(MarginProperty, new Thickness(16, 0, 0, 0));
        RehostControl(EditorialCheckButton, tools);
        RehostControl(EditorialAssistantButton, tools);
        foreach (var (button, column) in new[] { (EditorialCheckButton, 0), (EditorialAssistantButton, 2) })
            Remember(button, Grid.RowProperty, Grid.ColumnProperty, Grid.ColumnSpanProperty,
                    HeightProperty, MinHeightProperty, MarginProperty, Control.PaddingProperty, StyleProperty)
                .Set(Grid.RowProperty, 1).Set(Grid.ColumnProperty, column).Set(Grid.ColumnSpanProperty, 1)
                .Set(HeightProperty, 32d).Set(MinHeightProperty, 32d)
                .Set(MarginProperty, new Thickness(0, 0, 20, 0)).Set(Control.PaddingProperty, new Thickness(0))
                .Set(StyleProperty, FindResource("BoxDotTextButton"));
        // Results share the fixed-height tool row. Expanded details scroll in place
        // and cannot steal height from the archive browser.
        InstallCheckResultPanel(tools, Grid.RowProperty, 1, 28);
        Remember(EditorialCheckResultPanel, Grid.ColumnProperty, Grid.ColumnSpanProperty)
            .Set(Grid.ColumnProperty, 1).Set(Grid.ColumnSpanProperty, 1);
        Remember(EditorialCheckResultPanel, MarginProperty).Set(MarginProperty, new Thickness(0, 0, 16, 0));
        var result = new Grid { Height = 32 };
        result.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        result.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        EditorialCheckResultPanel.Children.Add(result);
        _referenceUndo.Add(() => EditorialCheckResultPanel.Children.Remove(result));
        RehostControl(EditorialCheckResultScroll, result);
        RehostControl(EditorialCheckDetailsButton, result);
        Remember(EditorialCheckResultScroll, VerticalAlignmentProperty).Set(VerticalAlignmentProperty, VerticalAlignment.Center);
        Remember(EditorialCheckDetailsButton, Grid.ColumnProperty, HeightProperty, MinHeightProperty, MarginProperty, StyleProperty)
            .Set(Grid.ColumnProperty, 1).Set(HeightProperty, 32d).Set(MinHeightProperty, 32d)
            .Set(MarginProperty, new Thickness(12, 0, 0, 0));
        var detailStyle = new Style(typeof(Button), (Style)FindResource("BoxDotTextButton"));
        detailStyle.Setters.Add(new Setter(ContentControl.ContentProperty, Localization.Get("详情")));
        var expanded = new DataTrigger { Binding = new Binding(nameof(_viewModel.ArchiveCheckDetailsExpanded)), Value = true };
        expanded.Setters.Add(new Setter(ContentControl.ContentProperty, Localization.Get("收起")));
        detailStyle.Triggers.Add(expanded);
        EditorialCheckDetailsButton.Style = detailStyle;
    }
}

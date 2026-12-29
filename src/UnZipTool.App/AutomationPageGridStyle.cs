using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace UnZipTool.App;

internal static class AutomationPageGridStyle
{
    internal static void Apply(DataGrid grid)
    {
        grid.RowBackground = Brushes.Transparent;
        grid.AlternatingRowBackground = Brushes.Transparent;
        grid.SetResourceReference(Control.ForegroundProperty, "TextFillColorPrimaryBrush");
        grid.SetResourceReference(Control.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
        foreach (var type in new[] { typeof(DataGridRow), typeof(DataGridCell), typeof(System.Windows.Controls.Primitives.DataGridColumnHeader) })
        {
            var style = new Style(type);
            style.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension("TextFillColorPrimaryBrush")));
            style.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension("CardBackgroundFillColorDefaultBrush")));
            grid.Resources[type] = style;
        }
        foreach (var column in grid.Columns.OfType<DataGridTextColumn>())
        {
            var text = new Style(typeof(TextBlock));
            text.Setters.Add(new Setter(TextBlock.ForegroundProperty, new DynamicResourceExtension("TextFillColorPrimaryBrush")));
            text.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
            text.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(6, 8, 6, 8)));
            column.ElementStyle = text;
        }
    }
}

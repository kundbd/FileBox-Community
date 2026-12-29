using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace UnZipTool.App;

// Applies the same plain surfaces to the native history/settings windows.
internal static class MinimalWindowStyle
{
    internal static void Apply(Window window)
    {
        if (AppTheme.CurrentVisualTheme != AppVisualTheme.Minimal) return;
        if (window is AboutWindow about)
        {
            about.SettingsView.ApplyMinimalAppIcon();
        }
        window.SetResourceReference(Control.BackgroundProperty, "ApplicationPageBackgroundThemeBrush");
        window.SetResourceReference(Control.ForegroundProperty, "TextFillColorPrimaryBrush");
        window.FontSize = 14;
        window.UpdateLayout();
        ApplyContent(window);
    }
    internal static void ApplyPage(FrameworkElement page)
    {
        if (AppTheme.CurrentVisualTheme != AppVisualTheme.Minimal) return;
        page.SetResourceReference(Control.BackgroundProperty, "ApplicationPageBackgroundThemeBrush");
        page.SetResourceReference(Control.ForegroundProperty, "TextFillColorPrimaryBrush");
        ApplyContent(page);
    }
    private static void ApplyContent(FrameworkElement window)
    {
        foreach (var element in Walk(window).OfType<FrameworkElement>().Where(e => e.TemplatedParent is null))
        {
            if (element is Border border)
            {
                if (border.Name == "ProductLogoBorder")
                {
                    continue;
                }
                border.CornerRadius = new CornerRadius(0);
                border.Effect = null;
                if (ReferenceEquals(border.Style, window.TryFindResource("CardStyle")))
                {
                    border.BorderThickness = new Thickness(0);
                    border.SetResourceReference(Border.BackgroundProperty, "ApplicationPageBackgroundThemeBrush");
                }
            }
            if (element is RadioButton radio && ReferenceEquals(radio.Style, window.TryFindResource("SegmentTab")))
            {
                radio.Template = (ControlTemplate)window.FindResource("BoxDotNavTemplate");
                radio.Padding = new Thickness(12, 0, 12, 0);
                radio.Height = 44;
            }
            if (element is Button button)
            {
                var primary = ReferenceEquals(button.Style, window.TryFindResource("PrimaryButton"));
                button.SetResourceReference(FrameworkElement.StyleProperty, primary ? "BoxDotPrimaryButton" : "BoxDotSecondaryButton");
                button.Height = button.MinHeight = primary ? 46 : 44;
            }
            if (element is TextBox input)
            {
                input.BorderThickness = new Thickness(0, 0, 0, 1);
                input.SetResourceReference(Control.BackgroundProperty, "ApplicationPageBackgroundThemeBrush");
            }
            if (element is DataGrid grid)
            {
                grid.RowHeight = 44;
                grid.BorderThickness = new Thickness(0);
                grid.SetResourceReference(Control.BackgroundProperty, "ApplicationPageBackgroundThemeBrush");
            }
            if (element is Controls.TechIcon icon)
            {
                icon.BoxDot = true;
                icon.Navigation = false;
                icon.Flat = true;
                icon.ShowSurface = false;
                icon.StrokeThickness = 1.75;
            }
        }
    }
    private static IEnumerable<DependencyObject> Walk(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        { var child = VisualTreeHelper.GetChild(root, i); yield return child; foreach (var nested in Walk(child)) yield return nested; }
    }
}

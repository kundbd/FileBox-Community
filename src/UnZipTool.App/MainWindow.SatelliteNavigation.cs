using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
namespace UnZipTool.App;

public partial class MainWindow
{
    private void ApplySatelliteNavigation()
    {
        var fill = new LinearGradientBrush(Color.FromArgb(205, 216, 240, 255), Color.FromArgb(185, 88, 145, 194), 90);
        fill.Freeze();
        Remember(EditorialRail, Border.BackgroundProperty, Border.BorderBrushProperty,
            Border.BorderThicknessProperty, Border.CornerRadiusProperty, Border.PaddingProperty)
            .Set(Border.BackgroundProperty, fill)
            .Set(Border.BorderBrushProperty, new SolidColorBrush(Color.FromArgb(180, 167, 229, 255)))
            .Set(Border.BorderThicknessProperty, new Thickness(1))
            .Set(Border.CornerRadiusProperty, new CornerRadius(32))
            .Set(Border.PaddingProperty, new Thickness(8, 4, 8, 4));
        var width = Math.Min(120, Math.Max(84, (ActualWidth - 122) / 7));
        foreach (var button in new ButtonBase[] { ExtractModeTab, CreateModeTab, ConvertModeTab, ImageModeTab,
                     ProcessingRecordsButton, AppearanceButton, SettingsAboutButton })
        {
            LayoutNavButton(button, width, 62, 11, width - 12);
            Remember(button, Control.PaddingProperty).Set(Control.PaddingProperty, new Thickness(2));
            if (button.Content is not StackPanel panel) continue;
            Remember(panel, StackPanel.OrientationProperty).Set(StackPanel.OrientationProperty, Orientation.Vertical);
            foreach (var icon in panel.Children.OfType<Controls.TechIcon>())
                Remember(icon, WidthProperty, HeightProperty, MarginProperty)
                    .Set(WidthProperty, 32d).Set(HeightProperty, 32d).Set(MarginProperty, new Thickness(0, 0, 0, 3));
        }
    }
}

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace UnZipTool.App;

public partial class MainWindow
{
    public static readonly DependencyProperty VisualThemeProperty = DependencyProperty.Register(
        nameof(VisualTheme), typeof(AppVisualTheme), typeof(MainWindow), new PropertyMetadata(AppVisualTheme.Minimal));

    public AppVisualTheme VisualTheme => (AppVisualTheme)GetValue(VisualThemeProperty);

    private void EditorialMinimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void EditorialMaximize_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void EditorialClose_Click(object sender, RoutedEventArgs e) => Close();

    private void AccentPicker_Click(object sender, RoutedEventArgs e) => ShowThemePage();

    internal void SetVisualTheme(AppVisualTheme theme)
    {
        if (!Enum.IsDefined(theme)) throw new ArgumentOutOfRangeException(nameof(theme));
        var selection=CaptureFileSelections();
        App.ApplyVisualTheme(theme);
        SetValue(VisualThemeProperty, AppTheme.CurrentVisualTheme);
        RefreshVisualLayout();
        RestoreFileSelections(selection);

        if (!App.SuppressUserStateWrites)
        {
            var settings = AppSettings.Load();
            settings.VisualTheme = AppTheme.CurrentVisualTheme;
            settings.Theme = AppTheme.CurrentMode;
            settings.Accent = AppTheme.CurrentAccent;
            settings.Save();
        }
    }

    internal void SetAccent(AppAccent accent)
    {
        App.ApplyAccent(accent);
        RefreshVisualLayout();
        DragDash.SetResourceReference(Controls.DashedRoundedRectangle.StrokeProperty, "DragDashBrush");
        _defaultDashStroke = TryFindResource("DragDashBrush") as Brush;
        if (!App.SuppressUserStateWrites)
        {
            var settings = AppSettings.Load();
            settings.Accent = AppTheme.CurrentAccent;
            settings.Save();
        }
    }
}

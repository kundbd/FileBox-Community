using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace UnZipTool.App;

/// <summary>Theme selection stays inside the native window, alongside the current work session.</summary>
internal sealed class ThemeGallery : UserControl
{
    private readonly MainWindow _owner;
    private readonly WrapPanel _themes = new();
    private readonly WrapPanel _accents = new();
    internal Action? RequestBack { get; init; }

    internal ThemeGallery(MainWindow owner)
    {
        _owner = owner;
        var body = new StackPanel { Margin = new Thickness(24, 20, 16, 24) };
        var heading = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 0, 0, 12) };
        var back = new Button { MinWidth = 112, Height = 40 };
        back.SetResourceReference(StyleProperty, "SecondaryButton");
        back.SetResourceReference(ContentControl.ContentProperty, "返回工作区");
        back.Click += (_, _) => RequestBack?.Invoke();
        DockPanel.SetDock(back, Dock.Right);
        heading.Children.Add(back);
        var title = new TextBlock { FontSize = 30, FontWeight = FontWeights.Light };
        title.SetResourceReference(TextBlock.TextProperty, "主题");
        heading.Children.Add(title);
        body.Children.Add(heading);
        body.Children.Add(_accents);
        body.Children.Add(_themes);
        Content = new ScrollViewer
        {
            Content = body,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        SizeChanged += (_, _) => ResizeTiles();
    }

    private void ResizeTiles()
    {
        var width = Math.Max(200, ActualWidth - 64);
        var columns = Math.Max(1, (int)(width / 240));
        _themes.ItemWidth = Math.Min(340, Math.Floor(width / columns));
    }

    internal void Rebuild()
    {
        _themes.Children.Clear();
        _accents.Children.Clear();
        foreach (var entry in ThemeCatalog.All)
        {
            var current = entry.Theme == AppTheme.CurrentVisualTheme;
            var tile = new StackPanel();
            tile.Children.Add(new Image
            {
                Source = ThemePreviewFactory.Create(entry.Theme),
                Height = 104,
                Stretch = Stretch.Uniform,
                Margin = new Thickness(0, 4, 0, 8)
            });
            var name = new TextBlock
            {
                Text = (current ? "✓  " : "") + entry.DisplayName,
                HorizontalAlignment = HorizontalAlignment.Center,
                FontWeight = current ? FontWeights.SemiBold : FontWeights.Normal,
                FontSize = 14
            };
            tile.Children.Add(name);
            var button = new Button
            {
                Content = tile, Margin = new Thickness(0, 0, 12, 12),
                MinHeight = 160, Height = 160,
                Padding = new Thickness(8),
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                ToolTip = Localization.Get(current ? "当前使用" : "应用主题")
            };
            button.SetResourceReference(StyleProperty, "SecondaryButton");
            if (current)
            {
                button.SetResourceReference(Control.BorderBrushProperty, "AccentSolidBrush");
                button.BorderThickness = new Thickness(2);
            }
            AutomationProperties.SetAutomationId(button, "Theme_" + entry.Theme);
            AutomationProperties.SetName(button, entry.DisplayName +
                (current ? " · " + Localization.Get("当前使用") : ""));
            button.Click += (_, _) =>
            {
                RequestBack?.Invoke();
                if (!current) _owner.SetVisualTheme(entry.Theme);
            };
            _themes.Children.Add(button);
        }
        ResizeTiles();
        if (AppTheme.CurrentVisualTheme == AppVisualTheme.Minimal) return;
        var label = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 16) };
        label.SetResourceReference(TextBlock.TextProperty, "强调配色");
        _accents.Children.Add(label);
        foreach (var accent in Enum.GetValues<AppAccent>())
        {
            var color = (Color)ColorConverter.ConvertFromString(AppAccentTheme.ColorHex(accent));
            var swatch = new Ellipse
            {
                Width = 23, Height = 23, Fill = new SolidColorBrush(color),
                StrokeThickness = AppTheme.CurrentAccent == accent ? 2 : 0
            };
            swatch.SetResourceReference(Shape.StrokeProperty, "TextFillColorPrimaryBrush");
            var picker = new Button
            {
                Width = 42, MinWidth = 0, Height = 40, Padding = new Thickness(2),
                Margin = new Thickness(0, 0, 8, 16), Content = swatch,
                ToolTip = Localization.Get(AppAccentTheme.DisplayName(accent))
            };
            picker.SetResourceReference(StyleProperty, "SecondaryButton");
            AutomationProperties.SetName(picker, (string)picker.ToolTip);
            picker.Click += (_, _) => { _owner.SetAccent(accent); Rebuild(); };
            _accents.Children.Add(picker);
        }
    }
}

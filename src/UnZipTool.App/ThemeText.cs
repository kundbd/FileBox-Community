using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace UnZipTool.App;

internal static class ThemeText
{
    private static bool _installed;
    private static ResourceDictionary? _languageDictionary;
    private static Dictionary<string, string> _englishKeys = [];
    internal static void Install()
    {
        if (_installed) return;
        _installed = true;
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
            new RoutedEventHandler((sender, _) =>
            {
                if (sender is Window window && (window.GetType().Assembly == typeof(App).Assembly || window.Owner is MainWindow))
                {
                    if (!window.AllowsTransparency) window.SetResourceReference(Control.BackgroundProperty, "ThemeSurfaceBrush");
                    window.SetResourceReference(Control.ForegroundProperty, "TextFillColorPrimaryBrush");
                    Localize(window);
                }
            }));
    }

    internal static void Localize(DependencyObject root)
    {
        if (root is FrameworkElement { Name: "ArchiveContentCard" or "EntriesGrid" }) return;
        if (root is FrameworkElement element)
        {
            if (element is TextBlock text) Convert(element, TextBlock.TextProperty);
            if (element is ContentControl content) Convert(element, ContentControl.ContentProperty);
            if (element is HeaderedContentControl header) Convert(element, HeaderedContentControl.HeaderProperty);
            if (element is Window window) Convert(element, Window.TitleProperty);
            Convert(element, FrameworkElement.ToolTipProperty);
        }
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
            Localize(VisualTreeHelper.GetChild(root, index));
    }

    private static void Convert(FrameworkElement element, DependencyProperty property)
    {
        // Only exact known UI labels; never translate bindings, file names or document content.
        if (BindingOperations.IsDataBound(element, property) || element.ReadLocalValue(property) is not string key) return;
        if (!key.Any(c => c >= '\u4e00' && c <= '\u9fff'))
        {
            if (Localization.IsChinese) return;
            var language = Application.Current?.Resources.MergedDictionaries
                .FirstOrDefault(d => d.Source?.OriginalString.Contains("/Localization/Strings.", StringComparison.Ordinal) == true);
            if (!ReferenceEquals(language, _languageDictionary))
            {
                _languageDictionary = language; _englishKeys = [];
                if (language is not null)
                    foreach (var resourceKey in language.Keys.OfType<string>())
                        if (language[resourceKey] is string value && resourceKey.Any(c => c >= '\u4e00' && c <= '\u9fff'))
                            _englishKeys.TryAdd(value, resourceKey);
            }
            if (!_englishKeys.TryGetValue(key, out var sourceKey)) return;
            key = sourceKey;
        }
        if (Application.Current?.TryFindResource(key) is string)
            element.SetResourceReference(property, key);
    }
}

public partial class MainWindow
{
    private void OnWorkspaceLanguageChanged(object? sender, EventArgs e)
    {
        _viewModel?.RefreshLocalizedUi();
        RefreshArchiveColumnLabels();
        if (!IsLoaded) return;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            RefreshVisualLayout();
        }));
    }

    private void RefreshArchiveColumnLabels()
    {
        // DataGridColumn is outside the logical tree; its resource reference can retain the old dictionary.
        var keys=new[] { "文件名", "大小", "修改时间" };
        for(var i=0;i<Math.Min(keys.Length,EntriesGrid.Columns.Count);i++)
            EntriesGrid.Columns[i].Header=Localization.Get(keys[i]);
    }
}

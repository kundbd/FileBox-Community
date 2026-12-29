using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using UnZipTool.App;
using UnZipTool.App.ViewModels;
using UnZipTool.Core.Models;
using UnZipTool.Core.Services;
using FileBoxApp = UnZipTool.App.App;
using Localization = UnZipTool.App.Localization;

namespace UnZipTool.Tests;

[Collection("WPF window")]
public sealed class WorkspaceAppearanceTests
{
    private static void OnUi(Action check) => WpfTestApplication.Invoke(() =>
    {
        var isolated = AppSettings.UseIsolatedDefaults;
        var language = Localization.Preference;
        var theme = AppTheme.CurrentVisualTheme;
        var mode = AppTheme.CurrentMode;
        var accent = AppTheme.CurrentAccent;
        try
        {
            AppSettings.UseIsolatedDefaults = true;
            FileBoxApp.EnsureDesignResources(Application.Current);
            check();
        }
        finally
        {
            AppTheme.CurrentVisualTheme = theme;
            AppTheme.CurrentAccent = accent;
            FileBoxApp.ApplyTheme(mode);
            Localization.Apply(language);
            AppSettings.UseIsolatedDefaults = isolated;
        }
    });

    [Fact]
    public void ArchivePathFollowsBothThemeBrushesAfterSwitch() => OnUi(() =>
    {
        var window = new MainWindow();
        try
        {
            Assert.IsType<DrawingImage>(Assert.IsType<Image>(window.FindName("CaptionBrand")).Source);
            var input = Assert.IsType<TextBox>(window.FindName("ArchivePathBox"));
            var placeholder = Assert.IsType<TextBlock>(window.FindName("ArchivePathPlaceholder"));
            foreach (var theme in Enum.GetValues<AppVisualTheme>())
            foreach (var mode in new[] { AppThemeMode.Dark, AppThemeMode.Light })
            {
                AppTheme.CurrentVisualTheme = theme;
                FileBoxApp.ApplyTheme(mode);
                Assert.Equal(ColorOf(window.FindResource("TextControlForeground")), ColorOf(input.Foreground));
                Assert.Equal(ColorOf(window.FindResource("TextControlBackground")), ColorOf(input.Background));
                Assert.Equal(ColorOf(window.FindResource("TextFillColorSecondaryBrush")), ColorOf(placeholder.Foreground));
            }
        }
        finally { window.Close(); }

        static Color ColorOf(object brush) => Assert.IsType<SolidColorBrush>(brush).Color;
    });

    [Fact]
    public void EnglishAboutPageHasOneProductNameAndOneVersion() => OnUi(() =>
    {
        Localization.Apply(AppLanguage.English);
        var about = new SettingsView();
        Assert.Equal("FileBox Community Edition", Assert.IsType<TextBlock>(about.FindName("ProductTitle")).Text);
        Assert.Equal(AppVersion.Display, Assert.IsType<TextBlock>(about.FindName("ProductVersion")).Text);
    });

    [Fact]
    public void TargetPickerKeepsItsSelectionWhenLabelsChange() => OnUi(() =>
    {
        var window = new MainWindow
        {
            ShowInTaskbar = false, ShowActivated = false, Opacity = 0,
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000, Top = -10000,
        };
        try
        {
            Localization.Apply(AppLanguage.ChineseSimplified);
            window.Show();
            var vm = Assert.IsType<MainViewModel>(window.DataContext);
            var picker = Assert.IsType<ComboBox>(window.FindName("ConversionTargetBox"));
            vm.IsConvertMode = true;
            Pump();
            Assert.Equal(0, picker.SelectedIndex);
            vm.AvailableConvertTargets.Add(ConvertItem.LocalizeTarget(DocumentTargets.Get(DocumentTargetFormat.Txt)));
            picker.SelectedIndex = 1;
            Pump();
            foreach (var language in new[] { AppLanguage.English, AppLanguage.ChineseTraditional, AppLanguage.ChineseSimplified })
            {
                Localization.Apply(language);
                Pump();
                Assert.Equal(DocumentTargetFormat.Txt, vm.ConvertTarget);
                Assert.Equal(1, picker.SelectedIndex);
                Assert.Equal(vm.SelectedConvertTarget, picker.SelectedItem);
                Assert.Equal(
                    Localization.Get(DocumentTargets.Get(DocumentTargetFormat.Txt).DisplayName),
                    Assert.IsType<DocumentTarget>(picker.SelectedItem).DisplayName);
            }
        }
        finally { window.Close(); Pump(); }

        static void Pump() =>
            Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);
    });

    [Theory]
    [InlineData(ConverterEngine.LibreOffice)]
    [InlineData(ConverterEngine.MicrosoftOffice)]
    [InlineData(ConverterEngine.None)]
    public void ConversionOptionsRefreshWithTheLanguage(ConverterEngine engine) => OnUi(() =>
    {
        Localization.Apply(AppLanguage.ChineseSimplified);
        var converter = new DocumentConverter(new ConverterEngineRegistry(
            engine == ConverterEngine.None ? [] : [new PreviewEngine(engine)]));
        var vm = new MainViewModel(converter: converter);
        Assert.Equal(DocumentTargetFormat.Pdf, vm.SelectedConvertTarget?.Format);
        vm.AddConvertFiles(["example.docx", "photo.jpg"]);
        if (engine != ConverterEngine.None) vm.ConvertTarget = DocumentTargetFormat.Txt;
        vm.IsConvertMode = true;
        var selected = vm.ConvertTarget;
        var outputs = vm.ConvertItems.Select(item => item.OutputName).ToArray();

        Localization.Apply(AppLanguage.English);
        vm.RefreshLocalizedUi();

        Assert.Equal(selected, vm.SelectedConvertTarget?.Format);
        Assert.Equal(outputs, vm.ConvertItems.Select(item => item.OutputName));
        AssertEnglish(vm.ConversionEngineStatusText);
        AssertEnglish(vm.ConvertTargetHint);
        AssertEnglish(vm.StatusText);
        Assert.All(vm.ConvertItems, item =>
        {
            AssertEnglish(item.StatusText);
            AssertEnglish(item.KindText);
        });
        Assert.All(vm.AvailableConvertTargets, item =>
        {
            AssertEnglish(item.DisplayName);
            AssertEnglish(item.Hint);
        });
        foreach (var format in ImageFormats.All)
        {
            vm.SelectedImageFormat = format;
            AssertEnglish(vm.ImageFormatSummary);
            AssertEnglish(vm.SelectedImageFormatOption!.DisplayName);
        }

        Localization.Apply(AppLanguage.ChineseTraditional);
        vm.RefreshLocalizedUi();
        Assert.Equal(selected, vm.SelectedConvertTarget?.Format);
        Assert.Equal("檔案盒子", Localization.Get("文件盒子"));
        Assert.Contains("檔案盒子", Localization.Get("在右键菜单中显示 文件盒子"));
        Assert.Contains("轉換", vm.ConvertItems.Last().StatusText);

        static void AssertEnglish(string text)
        {
            Assert.False(string.IsNullOrWhiteSpace(text));
            Assert.DoesNotMatch(@"[\u4e00-\u9fff]", text);
        }
    });

    private sealed class PreviewEngine(ConverterEngine kind) : IConverterEngine
    {
        public ConverterEngine Kind => kind;
        public bool IsAvailable => true;
        public string UnavailableReason => string.Empty;
        public Task ConvertAsync(ConvertOptions options, CancellationToken cancellationToken)
            => throw new InvalidOperationException("Changing the language must not start conversion.");
    }
}

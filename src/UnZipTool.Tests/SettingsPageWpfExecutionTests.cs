using System;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using UnZipTool.App;
using UnZipTool.App.Background;
using UnZipTool.App.Help;
using Localization = UnZipTool.App.Localization;
using UnZipTool.App.ViewModels;

namespace UnZipTool.Tests;
using Xunit;
[Collection("WPF window")]
public sealed class SettingsPageWpfExecutionTests
{

    private static void EnsureWpfResources()
    {
        var app = Application.Current!;
        if (app.Resources.MergedDictionaries.Count == 0)
        {
            app.Resources.MergedDictionaries.Add(new ModernWpf.ThemeResources());
            app.Resources.MergedDictionaries.Add(new ModernWpf.Controls.XamlControlsResources());
            UnZipTool.App.App.EnsureDesignResources(app);
        }

        UnZipTool.App.Localization.Apply(AppLanguage.System);
    }

    /// <summary>在专属 UI 线程上执行，并把断言失败原样带回测试线程。</summary>
    private static void OnUi(Action<SettingsView> check, string? persisted = null)
    {
        using var scope = new IsolatedSettings();
        if (persisted is not null) File.WriteAllText(AppSettings.FilePath, persisted);
        WpfTestApplication.Invoke(() =>
        {
            EnsureWpfResources();
            var page = new SettingsView();
            var window = new Window
            {
                Width = 1024, Height = 740, Content = page, ShowInTaskbar = false,
                ShowActivated = false, WindowStartupLocation = WindowStartupLocation.CenterScreen
            };
            try
            {
                window.Show();
                PumpIdle();
                window.UpdateLayout();
                check(page);
            }
            finally { window.Close(); Pump(); }
        });
    }
    [Fact]
    public void SearchMatchesTranslatedStepsAndEveryHelpParagraphHasAResource() => OnUi(_ =>
    {
        var texts = HelpCatalog.Categories.Select(c => c.Title)
            .Concat(HelpCatalog.Articles.SelectMany(a => new[] { a.Title, a.Summary }.Concat(a.Steps).Concat(a.Limitations)))
            .Distinct().ToArray();
        var original = Localization.Preference;
        try
        {
            foreach (var language in new[] { AppLanguage.ChineseSimplified, AppLanguage.ChineseTraditional, AppLanguage.English })
            {
                Localization.Apply(language);
                foreach (var text in texts)
                {
                    Assert.True(Application.Current.TryFindResource(text) is string { Length: > 0 }, $"{language}: {text}");
                    if (language == AppLanguage.English)
                        Assert.DoesNotMatch(@"[\u4e00-\u9fff]", Localization.Get(text));
                }

                var article = HelpCatalog.Articles.Single(a => a.Id == "create-sfx");
                var match = Localization.Get(article.Steps[1]);
                Assert.Contains(article, HelpCatalog.Search(match, "create"));
            }
        }
        finally { Localization.Apply(original); }
    });

    [Fact]
    public void CloseAndHelpWindowsLoadTheirOwnIconResources() => OnUi(_ =>
    {
        foreach (Window window in new Window[] { new CloseChoiceWindow(), new HelpCenterWindow() })
        {
            window.ShowActivated = false;
            window.ShowInTaskbar = false;
            try
            {
                window.Show();
                PumpIdle();
                Assert.NotNull(window.Icon);
                Assert.True(window.IsVisible && window.ActualHeight > 50);
                if (window is CloseChoiceWindow)
                    Assert.True(Assert.IsType<Button>(window.FindName("ExitButton")).IsVisible);
            }
            finally { window.Close(); }
        }
    });

    [Fact]
    public void ClosingOrExitingFromTrayCannotInterruptForegroundWrites() => OnUi(_ =>
    {
        var model = new MainViewModel { IsBusy = true };
        var window = new Window { ShowActivated = false, ShowInTaskbar = false, DataContext = model };
        var tray = new Tray();
        var warnings = 0;
        var exits = 0;
        new AppSettings { CloseBehavior = CloseBehavior.ExitDirectly }.Save();
        using var lifetime = new AppLifetimeController(window, new FileAppSettingsStore(),
            () => tray, new CloseChoicePrompt(), (_, _) => warnings++, () => { }, () => exits++);
        window.Show();
        lifetime.Start();
        try
        {
            window.Close();
            Assert.True(window.IsVisible);
            tray.Exit();
            Assert.True(window.IsVisible);
            Assert.False(lifetime.IsExiting);
            Assert.Equal(0, exits);
            Assert.Equal(2, warnings);
            model.IsBusy = false;
            tray.Exit();
            Assert.Equal(1, exits);
            Assert.False(window.IsVisible);
        }
        finally { model.IsBusy = false; if (window.IsVisible) window.Close(); }
    });

    private sealed class Tray : ITrayIconHost
    {
        public bool IsCreated => true;
        public event Action? OpenRequested { add { } remove { } }
        public event Action? HelpRequested { add { } remove { } }
        public event Action? ExitRequested;
        public void Exit() => ExitRequested?.Invoke();
        public void Dispose() { }
    }

    [Theory]
    [InlineData("GitHubButton")]
    [InlineData("IssuesButton")]
    [InlineData("CheckUpdatesButton")]
    public void CommunityActionsAreVisibleAndDoNotStartOnLoad(string button)
        => OnUi(view =>
        {
            var element = Assert.IsType<Button>(view.FindName(button));
            Assert.True(element.IsVisible && element.IsEnabled && element.ActualWidth > 0);
            Assert.False(File.Exists(AppSettings.FilePath));
        });

    [Fact]
    public void SettingsViewLoadsInARealWindowAndLaysOut() => OnUi(view =>
    {
        view.SelectSettingsPane();
        PumpIdle();
        view.UpdateLayout();
        var status = Assert.IsType<TextBlock>(view.FindName("EngineChoiceStatus"));
        Assert.Contains("Stable", status.Text);
        Assert.True(status.IsVisible && status.ActualWidth > 0 && status.ActualHeight > 0);
        var dark = Assert.IsType<RadioButton>(view.FindName("ThemeDarkRadio"));
        Assert.True(dark.IsVisible && dark.IsEnabled && dark.ActualHeight > 0);
        Assert.True(view.ActualWidth > 0 && view.ActualHeight > 0);
    });

    [Fact]
    public void ThemeChoiceIsPersistedLocally() => OnUi(view =>
    {
        view.SelectSettingsPane();
        var dark = Assert.IsType<RadioButton>(view.FindName("ThemeDarkRadio"));
        dark.IsChecked = true;
        PumpIdle();
        Assert.Equal(AppThemeMode.Dark, AppSettings.Load().Theme);
        Assert.True(dark.IsChecked);
        Assert.IsType<RadioButton>(view.FindName("ThemeLightRadio")).IsChecked = true;
    });

    [Fact]
    public void InvalidStoredPreferenceFallsBackToDefaults() => OnUi(view =>
    {
        view.SelectSettingsPane();
        Assert.True(Assert.IsType<RadioButton>(view.FindName("ThemeLightRadio")).IsChecked);
        Assert.Equal(AppVisualTheme.Minimal, AppSettings.Load().VisualTheme);
    }, "{ bad json");

    [Fact]
    public void LicenseIsReadableOffline() => OnUi(view =>
    {
        var open = Assert.IsType<Button>(view.FindName("LicenseButton"));
        open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var pane = Assert.IsType<ScrollViewer>(view.FindName("TermsPane"));
        Assert.True(pane.IsVisible);
        Assert.Contains("MIT License", Assert.IsType<TextBlock>(pane.Content).Text);
    });

    /// <summary>把 Dispatcher 队列排空到 Idle，确保 Loaded 等延迟回调已经执行。</summary>
    private static void PumpIdle()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,
            new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    /// <summary>抽干 Dispatcher 队列，让布局与事件真正落地。</summary>
    private static void Pump()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background,
            new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    /// <summary>隔离的 settings.json，避免碰到使用者真实配置。</summary>
    private sealed class IsolatedSettings : IDisposable
    {
        private readonly string? _previous = AutoExtractStore.DataDirectoryOverride;

        public IsolatedSettings()
        {
            Directory = Path.Combine(Path.GetTempPath(), "filebox-uiwin-" + Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(Directory);
            AutoExtractStore.DataDirectoryOverride = Directory;

        }

        public string Directory { get; }

        public void Dispose()
        {
            AutoExtractStore.DataDirectoryOverride = _previous;
            try { System.IO.Directory.Delete(Directory, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}

[CollectionDefinition("WPF window", DisableParallelization = true)]
public sealed class WindowCollection;

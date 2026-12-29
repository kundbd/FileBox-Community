using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace UnZipTool.App;

public partial class SettingsView : UserControl
{
    private Action? _requestBack;

    /// <summary>页面返回回调（在主窗口页模式下返回工作区）。</summary>
    internal Action? RequestBack
    {
        get => _requestBack;
        set
        {
            _requestBack = value;
            UpdateCloseButtonText();
        }
    }

    private bool _isPageMode;

    /// <summary>是否处于页模式（独立页面由侧栏切换，不显示关闭按钮）。</summary>
    public bool IsPageMode
    {
        get => _isPageMode;
        set
        {
            _isPageMode = value;
            UpdateCloseButtonText();
        }
    }

    /// <summary>当前显示的是哪份文档（供"导出"按钮判断）。</summary>
    private enum Pane
    {
        Info,
        Privacy,
        Terms,
        Settings,
    }

    private Pane _current = Pane.Info;

    /// <summary>
    /// 为 true 时忽略勾选框的 Checked/Unchecked 回调。
    ///
    /// 刷新状态时要用代码改 IsChecked，那会触发事件 → 再去写注册表 →
    /// 又会刷新状态，形成无意义的写入循环。
    /// </summary>
    private bool _suppressShellToggle;

    /// <summary>为 true 时忽略主题单选项的事件（初始化时用，避免把默认值当成用户选择存下来）。</summary>
    private bool _suppressThemeToggle;

    /// <summary>同上，用于语言单选项。</summary>
    private bool _suppressLanguageToggle;

    public SettingsView()
    {
        InitializeComponent();
        RefreshInfo();
        // 主题与语言单选项同步到已保存的偏好
        InitializeThemeUi();
        InitializeLanguageUi();

        UpdateCloseButtonText();

        Loaded += (_, _) =>
        {
            if (AppTheme.CurrentVisualTheme == AppVisualTheme.Minimal)
            {
                ProductTitle.FontSize = 21;
                ProductTitle.FontWeight = FontWeights.Light;
                ApplyMinimalAppIcon();
            }
        };
    }

    internal void ApplyMinimalAppIcon()
    {
        if (ProductLogoBorder is null) return;
        ProductLogoBorder.Background = System.Windows.Media.Brushes.Transparent;
        ProductLogoBorder.BorderThickness = new Thickness(0);
        ProductLogoBorder.CornerRadius = new CornerRadius(0);
        ProductLogoBorder.Child = new System.Windows.Controls.Image
        {
            Source = Controls.BoxDotAppIcon.GetOrCreate(),
            Width = 38,
            Height = 38,
            Stretch = System.Windows.Media.Stretch.Uniform,
        };
    }

    /// <summary>让主题内的“设置 / 关于”入口直接落到真实设置页。</summary>
    internal void SelectSettingsPane()
    {
        if (SettingsTab is not null)
        {
            SettingsTab.IsChecked = true;
        }
    }

    private void UpdateCloseButtonText()
    {
        if (CloseButtonText is null)
        {
            return;
        }

        CloseButton.Visibility = _isPageMode || _requestBack != null
            ? Visibility.Collapsed : Visibility.Visible;
        CloseButtonText.Text = Localization.Get("关闭");
    }

    // ───────────────────────── 标签切换 ─────────────────────────

    private void InfoTab_Checked(object sender, RoutedEventArgs e) => Show(Pane.Info);

    private void PrivacyTab_Checked(object sender, RoutedEventArgs e) => Show(Pane.Privacy);

    private void TermsTab_Checked(object sender, RoutedEventArgs e) => Show(Pane.Terms);

    private void SettingsTab_Checked(object sender, RoutedEventArgs e)
    {
        Show(Pane.Settings);
        RefreshShellIntegrationStatus();

        // 关闭行为与通知开关可能在帮助中心里被改过，切回来时重新读一次。
        BackgroundSettings?.Reload();
    }

    // ─────────────────────────────────────────────────────────────
    // 外观：主题切换
    // ─────────────────────────────────────────────────────────────

    private void Theme_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressThemeToggle || ThemeSystemRadio is null)
        {
            return;
        }

        var mode = ThemeDarkRadio.IsChecked == true ? AppThemeMode.Dark
            : ThemeLightRadio.IsChecked == true ? AppThemeMode.Light
            : AppThemeMode.System;

        App.ApplyTheme(mode);
        (Window.GetWindow(this) as MainWindow)?.RefreshVisualLayout();

        var settings = AppSettings.Load();
        settings.Theme = AppTheme.CurrentMode;
        settings.Save();
    }

    private void Language_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressLanguageToggle || LangSystemRadio is null)
        {
            return;
        }

        var language = LangEnglishRadio.IsChecked == true ? AppLanguage.English
            : LangTraditionalRadio.IsChecked == true ? AppLanguage.ChineseTraditional
            : LangChineseRadio.IsChecked == true ? AppLanguage.ChineseSimplified
            : AppLanguage.System;

        Localization.Apply(language);
        RefreshInfo();
        RefreshShellIntegrationStatus();

        var settings = AppSettings.Load();
        settings.Language = language;
        settings.Save();

        UpdateCloseButtonText();
    }

    private void InitializeLanguageUi()
    {
        if (LangSystemRadio is null)
        {
            return;
        }

        _suppressLanguageToggle = true;
        try
        {
            switch (AppSettings.Load().Language)
            {
                case AppLanguage.English:
                    LangEnglishRadio.IsChecked = true;
                    break;

                case AppLanguage.ChineseTraditional:
                    LangTraditionalRadio.IsChecked = true;
                    break;

                case AppLanguage.ChineseSimplified:
                    LangChineseRadio.IsChecked = true;
                    break;

                default:
                    LangSystemRadio.IsChecked = true;
                    break;
            }
        }
        finally
        {
            _suppressLanguageToggle = false;
        }
    }

    private void InitializeThemeUi()
    {
        if (ThemeSystemRadio is null)
        {
            return;
        }

        _suppressThemeToggle = true;
        try
        {
            switch (AppSettings.Load().Theme)
            {
                case AppThemeMode.Dark:
                    ThemeDarkRadio.IsChecked = true;
                    break;

                case AppThemeMode.Light:
                    ThemeLightRadio.IsChecked = true;
                    break;

                default:
                    ThemeSystemRadio.IsChecked = true;
                    break;
            }
        }
        finally
        {
            _suppressThemeToggle = false;
        }
    }

    // ─────────────────────────────────────────────────────────────
    // 右键菜单集成（设置页）
    // ─────────────────────────────────────────────────────────────

    private void ShellIntegration_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressShellToggle || ShellIntegrationCheckBox?.IsChecked is not bool wanted) return;
        try
        {
            if (wanted) ShellIntegration.Install(Environment.ProcessPath ?? string.Empty);
            else ShellIntegration.UninstallForExecutable(Environment.ProcessPath);
        }
        catch (Exception ex) when (IsShellFailure(ex))
        {
            var title = Localization.Get("文件资源管理器右键菜单");
            var message = Localization.Get("未能完成右键菜单操作。请检查注册表权限后重试。") + "\n\n" + ex.Message;
            if (Window.GetWindow(this) is { } owner)
                MessageBox.Show(owner, message, title, MessageBoxButton.OK, MessageBoxImage.Warning);
            else
                MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        RefreshShellIntegrationStatus();
    }

    private static bool IsShellFailure(Exception error) => error is UnauthorizedAccessException
        or System.Security.SecurityException or IOException or ArgumentException or NotSupportedException;

    private void RefreshShellIntegrationStatus()
    {
        if (ShellIntegrationCheckBox is null || ShellIntegrationStatus is null) return;
        _suppressShellToggle = true;
        try
        {
            var status = ShellIntegration.GetStatus(Environment.ProcessPath);
            ShellIntegrationCheckBox.IsEnabled = true;
            ShellIntegrationCheckBox.IsChecked = status is ShellIntegration.Status.Enabled or ShellIntegration.Status.Partial;
            ShellIntegrationStatus.Text = status switch
            {
                ShellIntegration.Status.Enabled => Localization.Get("当前状态：已启用。在压缩包上点右键即可看到。"),
                ShellIntegration.Status.Partial => Localization.Get("部分菜单指向当前程序。取消勾选后重新勾选即可修复。"),
                ShellIntegration.Status.Other => Localization.Get("已有其他位置或不完整的菜单记录。勾选后将使用当前程序。"),
                _ => Localization.Get("当前状态：未启用。")
            };
        }
        catch (Exception ex) when (IsShellFailure(ex))
        {
            ShellIntegrationCheckBox.IsChecked = null;
            ShellIntegrationCheckBox.IsEnabled = false;
            ShellIntegrationStatus.Text = Localization.Get("无法读取右键菜单设置，请检查注册表权限。");
        }
        finally
        {
            _suppressShellToggle = false;
        }
    }

    private void Show(Pane pane)
    {
        if (PrivacyPane is null || TermsPane is null || InfoPane is null || ExportButton is null)
        {
            return;
        }

        _current = pane;

        InfoPane.Visibility = pane == Pane.Info ? Visibility.Visible : Visibility.Collapsed;
        PrivacyPane.Visibility = pane == Pane.Privacy ? Visibility.Visible : Visibility.Collapsed;
        TermsPane.Visibility = pane == Pane.Terms ? Visibility.Visible : Visibility.Collapsed;

        if (SettingsPane is not null)
        {
            SettingsPane.Visibility = pane == Pane.Settings ? Visibility.Visible : Visibility.Collapsed;
        }

        ExportButton.Visibility = pane is Pane.Privacy or Pane.Terms ? Visibility.Visible : Visibility.Collapsed;
    }

    // ───────────────────────── 操作 ─────────────────────────

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        if (_requestBack is not null)
        {
            _requestBack.Invoke();
            return;
        }

        Window.GetWindow(this)?.Close();
    }

    private const string ProjectUrl = "https://github.com/kundbd/FileBox-Community";

    private void Repository_Click(object sender, RoutedEventArgs e) => OpenProjectPage(ProjectUrl);
    private void Issues_Click(object sender, RoutedEventArgs e) => OpenProjectPage(ProjectUrl + "/issues");
    private void CheckUpdates_Click(object sender, RoutedEventArgs e) => OpenProjectPage(ProjectUrl + "/releases");
    private void License_Click(object sender, RoutedEventArgs e) => TermsTab.IsChecked = true;

    private static void OpenProjectPage(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            MessageBox.Show(Localization.Get("浏览器未能打开，请手动访问") + "\n" + url, "FileBox");
        }
    }

    private static string PrivacyText => Localization.Get("本地数据与网络说明");
    private static string LicenseText
    {
        get
        {
            using var input = typeof(SettingsView).Assembly.GetManifestResourceStream("FileBox.License")
                ?? throw new InvalidOperationException("Missing LICENSE.");
            using var reader = new StreamReader(input);
            return reader.ReadToEnd() + "\n" + Localization.Get("第三方组件保留各自许可。完整声明见发行包中的 THIRD_PARTY_NOTICES 和 licenses 目录。");
        }
    }

    private static TextBlock Document(string value) => new()
    {
        Text = value, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(20),
        LineHeight = 24, IsHitTestVisible = false
    };

    private void RefreshInfo()
    {
        ProductTitle.Text = Localization.Get("文件盒子社区版");
        ProductVersion.Text = Localization.IsChinese
            ? "FileBox Community Edition  ·  " + AppVersion.Display
            : AppVersion.Display;
        PrivacyPane.Content = Document(PrivacyText);
        TermsPane.Content = Document(LicenseText);
    }

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        var (fileName, title, content) = _current switch
        {
            Pane.Privacy => ("FileBox-Privacy.txt", Localization.Get("隐私政策"), PrivacyText),
            Pane.Terms => ("FileBox-LICENSE.txt", Localization.Get("开源许可"), LicenseText),
            _ => (string.Empty, string.Empty, string.Empty),
        };

        if (fileName.Length == 0)
        {
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = title,
            FileName = fileName,
            Filter = "文本文件|*.txt|所有文件|*.*",
            DefaultExt = ".txt",
        };

        var owner = Window.GetWindow(this);
        var result = owner is not null ? dialog.ShowDialog(owner) : dialog.ShowDialog();
        if (result != true)
        {
            return;
        }

        try
        {
            File.WriteAllText(dialog.FileName, content, new System.Text.UTF8Encoding(true));

            var successMsg = $"已保存到：\n{dialog.FileName}";
            if (owner is not null)
            {
                MessageBox.Show(
                    owner,
                    successMsg,
                    "导出成功",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            else
            {
                MessageBox.Show(
                    successMsg,
                    "导出成功",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            var failMsg = $"保存失败：{ex.Message}";
            if (owner is not null)
            {
                MessageBox.Show(
                    owner,
                    failMsg,
                    "导出失败",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
            else
            {
                MessageBox.Show(
                    failMsg,
                    "导出失败",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }
    }
}

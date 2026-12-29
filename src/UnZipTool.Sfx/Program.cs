using System.IO;
using System.Windows;
using System.Windows.Controls;
using UnZipTool.Core.Services;

namespace UnZipTool.Sfx;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var executable = Environment.ProcessPath!;
        if (args.Length != 0)
        {
            if (args.Length is not (2 or 4) || args[0] != "--extract") return 2;
            string? password = null;
            if (args.Length == 4)
            {
                if (args[2] != "--password-env" || string.IsNullOrWhiteSpace(args[3])) return 2;
                password = Environment.GetEnvironmentVariable(args[3]);
                if (string.IsNullOrEmpty(password)) return 2;
            }

            try
            {
                SelfExtractingArchive.ExtractAsync(executable, args[1], password).GetAwaiter().GetResult();
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex.Message);
                return 1;
            }
        }

        if (Environment.GetEnvironmentVariable("FILEBOX_SOFTWARE_RENDERING") == "1")
            System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        var app = new Application();
        return app.Run(new ExtractWindow(executable));
    }
}

internal sealed class ExtractWindow : Window
{
    private static string T(string simplified, string traditional, string english)
    {
        string culture = System.Globalization.CultureInfo.CurrentUICulture.Name;
        if (!culture.StartsWith("zh", StringComparison.OrdinalIgnoreCase)) return english;
        return culture is "zh-TW" or "zh-HK" or "zh-MO" or "zh-Hant" ? traditional : simplified;
    }

    private void ShowLicenses(object sender, RoutedEventArgs args)
    {
        const string prefix = "FileBox.Licenses.";
        var assembly = typeof(Program).Assembly;
        var notices = new System.Text.StringBuilder();
        foreach (string name in assembly.GetManifestResourceNames()
            .Where(name => name.StartsWith(prefix, StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            using var source = assembly.GetManifestResourceStream(name)!;
            using var text = new StreamReader(source);
            notices.AppendLine(name[prefix.Length..]).AppendLine().AppendLine(text.ReadToEnd()).AppendLine();
        }

        new Window
        {
            Owner = this, Title = "FileBox · Licenses", Width = 675, Height = 480,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new TextBox
            {
                IsReadOnly = true, Text = notices.ToString(), Padding = new Thickness(15),
                TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            }
        }.ShowDialog();
    }

    private readonly TextBox _destination = new() { Height = 32, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly PasswordBox _password = new() { Height = 32, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly ProgressBar _progress = new() { Height = 8, Minimum = 0, Maximum = 100, Margin = new Thickness(0, 15, 0, 12) };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Text = T("选择空文件夹后开始解压；加密文件需要密码。", "請選擇空資料夾。加密檔案需要密碼。", "Choose an empty folder. Encrypted archives need a password.") };
    private readonly Button _start = new() { Content = T("开始解压", "開始解壓縮", "Extract"), MinWidth = 110, Height = 36 };
    private readonly Button _cancel = new() { Content = T("取消", "取消", "Cancel"), MinWidth = 85, Height = 36, Margin = new Thickness(10, 0, 0, 0), IsEnabled = false };
    private CancellationTokenSource? _cts;

    internal ExtractWindow(string executable)
    {
        Title = T("文件盒子 · 自解压", "檔案盒子 · 自解壓縮", "FileBox · Self-extracting archive"); Width = 540; Height = 365; MinWidth = 480; MinHeight = 350;
        WindowStartupLocation = WindowStartupLocation.CenterScreen; FontFamily = new System.Windows.Media.FontFamily("Microsoft YaHei UI"); FontSize = 13;
        var panel = new StackPanel { Margin = new Thickness(24) };
        Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        panel.Children.Add(new TextBlock { Text = T("解压到", "解壓縮至", "Extract to"), Margin = new Thickness(0, 0, 0, 8) });
        var row = new DockPanel(); var browse = new Button { Content = T("选择目录", "選擇資料夾", "Browse"), MinWidth = 85, Margin = new Thickness(10, 0, 0, 0) };
        DockPanel.SetDock(browse, Dock.Right); row.Children.Add(browse); row.Children.Add(_destination); panel.Children.Add(row);
        _destination.Text = Path.Combine(Path.GetDirectoryName(executable)!, Path.GetFileNameWithoutExtension(executable));
        browse.Click += (_, _) => { var dialog = new Microsoft.Win32.OpenFolderDialog { Title = T("选择空的解压目录", "選擇空的解壓縮資料夾", "Choose an empty folder") }; if (dialog.ShowDialog(this) == true) _destination.Text = dialog.FolderName; };
        panel.Children.Add(new TextBlock { Text = T("密码（没有密码可留空）", "密碼（沒有密碼可留空）", "Password (optional)"), Margin = new Thickness(0, 14, 0, 8) }); panel.Children.Add(_password);
        panel.Children.Add(_progress); panel.Children.Add(_status);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 18, 0, 0) };
        var licenseButton = new Button
        {
            Content = T("许可", "授權條款", "Licenses"), Margin = new Thickness(0, 0, 24, 0), MinWidth = 80
        };
        licenseButton.Click += ShowLicenses;
        buttons.Children.Add(licenseButton);
        buttons.Children.Add(_start); buttons.Children.Add(_cancel); panel.Children.Add(buttons);
        panel.Children.Add(new TextBlock { Text = T("由文件盒子创建 · 解压后不会自动运行包内程序", "由檔案盒子建立 · 解壓縮後不會自動執行程式", "FileBox does not run extracted files."), Foreground = System.Windows.Media.Brushes.Gray, Margin = new Thickness(0, 14, 0, 0) });
        _cancel.Click += (_, _) => _cts?.Cancel();
        Closing += (_, e) => { if (_cts is not null) { e.Cancel = true; _cts.Cancel(); _status.Text = T("正在取消，请稍候再关闭。", "正在取消，請稍候再關閉。", "Cancelling. Please wait before closing."); } };
        _start.Click += async (_, _) =>
        {
            if (_start.Content as string == T("关闭", "關閉", "Close")) { Close(); return; }
            _cts = new CancellationTokenSource(); _start.IsEnabled = browse.IsEnabled = _destination.IsEnabled = _password.IsEnabled = false; _cancel.IsEnabled = true;
            var password = string.IsNullOrEmpty(_password.Password) ? null : _password.Password;
            var destination = _destination.Text; _password.Clear();
            try
            {
                _status.Text = T("正在检查并解压…", "正在檢查並解壓縮…", "Checking and extracting…");
                await Task.Run(() => SelfExtractingArchive.ExtractAsync(executable, destination, password,
                    new Progress<double>(p => Dispatcher.BeginInvoke(() => _progress.Value = p)), _cts.Token));
                _status.Text = T("解压完成：", "解壓縮完成：", "Extracted to: ") + destination; _start.Content = T("关闭", "關閉", "Close");
            }
            catch (OperationCanceledException) { _status.Text = T("已取消，原有文件未修改。", "已取消，原有檔案未修改。", "Cancelled. Existing files were kept."); }
            catch (Exception e) { _status.Text = T("未完成解压：", "未完成解壓縮：", "Extraction failed: ") + e.Message; }
            finally { _cts.Dispose(); _cts = null; _cancel.IsEnabled = false; _start.IsEnabled = browse.IsEnabled = _destination.IsEnabled = _password.IsEnabled = true; }
        };
    }
}

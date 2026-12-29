using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace UnZipTool.App;

internal sealed class CompressionPasswordWindow : Window
{
    private readonly PasswordBox _password = new(), _confirm = new();
    private readonly TextBox _plain = new() { Visibility = Visibility.Collapsed }, _plainConfirm = new() { Visibility = Visibility.Collapsed };
    private readonly TextBlock _hint = new() { TextWrapping = TextWrapping.Wrap }, _error = new() { Foreground = Brushes.Firebrick };
    private bool _shown;
    internal string? Password { get; private set; }
    internal CompressionPasswordWindow(string? current)
    {
        Title = "设置 ZIP 密码"; Width = 460; SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Brushes.White; Foreground = Brushes.Black; FontFamily = new FontFamily("Microsoft YaHei UI");
        var panel = new StackPanel { Margin = new Thickness(24) }; Content = panel;
        panel.Children.Add(new TextBlock { Text = "设置密码（可选）", FontSize = 20, FontWeight = FontWeights.SemiBold });
        panel.Children.Add(new TextBlock { Text = "留空生成普通 ZIP。密码不保存，忘记后无法恢复。", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 12) });
        AddField(panel, "密码", _password, _plain); AddField(panel, "确认密码", _confirm, _plainConfirm);
        _password.Password = _confirm.Password = current ?? "";
        var show = new CheckBox { Content = "显示密码", Margin = new Thickness(0, 12, 0, 12) };
        show.Checked += (_, _) => ShowPassword(true); show.Unchecked += (_, _) => ShowPassword(false);
        panel.Children.Add(show); panel.Children.Add(_hint);
        panel.Children.Add(new TextBlock { Text = "AES-256 加密，需要支持 AES 的解压工具。ZIP 内文件名仍可见。", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 12) });
        panel.Children.Add(_error);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var clear = new Button { Content = "清除密码", Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 0, 8, 0) };
        clear.Click += (_, _) => { Password = null; DialogResult = true; };
        var save = new Button { Content = "确定", Padding = new Thickness(20, 8, 20, 8), IsDefault = true };
        save.Click += (_, _) =>
        {
            var value = _shown ? _plain.Text : _password.Password;
            if (value != (_shown ? _plainConfirm.Text : _confirm.Password)) { _error.Text = "两次密码不同，请重新确认。"; return; }
            Password = value.Length == 0 ? null : value; DialogResult = true;
        };
        buttons.Children.Add(clear); buttons.Children.Add(save); panel.Children.Add(buttons);
        _password.PasswordChanged += (_, _) => UpdateHint(); _plain.TextChanged += (_, _) => UpdateHint(); UpdateHint();
        Closed += (_, _) => { _password.Clear(); _confirm.Clear(); _plain.Clear(); _plainConfirm.Clear(); };
    }
    private static void AddField(Panel parent, string label, PasswordBox password, TextBox plain)
    {
        parent.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 8, 0, 5) });
        password.Height = plain.Height = 36; password.VerticalContentAlignment = plain.VerticalContentAlignment = VerticalAlignment.Center;
        parent.Children.Add(password); parent.Children.Add(plain);
    }
    private void ShowPassword(bool show)
    {
        if (show) { _plain.Text = _password.Password; _plainConfirm.Text = _confirm.Password; _password.Clear(); _confirm.Clear(); }
        else { _password.Password = _plain.Text; _confirm.Password = _plainConfirm.Text; _plain.Clear(); _plainConfirm.Clear(); }
        _shown = show;
        _password.Visibility = _confirm.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        _plain.Visibility = _plainConfirm.Visibility = show ? Visibility.Visible : Visibility.Collapsed; UpdateHint();
    }
    private void UpdateHint()
    {
        var text = _shown ? _plain.Text : _password.Password;
        _hint.Text = text.Length == 0 ? "未设置密码" : text.Length < 12 ? "密码较短，建议使用至少 12 位且不常见的组合。" : "长度足够；仍请避免姓名、日期和常用词。";
    }
}

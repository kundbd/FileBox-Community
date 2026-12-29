using System.IO;
using System.Windows;
using System.Windows.Input;

namespace UnZipTool.App;

/// <summary>
/// 压缩包密码输入框。
///
/// ## 为什么需要明文切换
///
/// <see cref="System.Windows.Controls.PasswordBox"/> 只能显示圆点，
/// 密码里含中文、大小写混排或特殊符号时，用户很难确认有没有打错 ——
/// 而"密码明明是对的却打不开"是最让人恼火的一类问题。
/// 提供一个「显示密码」开关，让用户能自己核对。
///
/// ## 为什么错误提示里的措辞有讲究
///
/// SharpCompress 对「密码错误」和「完全没提供密码」抛的是**同一个异常**，
/// 程序无法区分。所以第一次失败只能提示"需要密码"，第二次才敢说"密码不正确" ——
/// 否则用户第一次打开就会被误告"密码错了"，而他根本没输过。
/// </summary>
public partial class PasswordPromptWindow : Window
{
    /// <summary>用户输入的密码；取消时为 <see langword="null"/>。</summary>
    public string? Password { get; private set; }

    /// <summary>
    /// 构造。
    /// </summary>
    /// <param name="archivePath">压缩包路径（显示文件名，让用户确认是哪一个）。</param>
    /// <param name="isRetry">是否是上次密码不对之后的重试。</param>
    public PasswordPromptWindow(string archivePath, bool isRetry)
    {
        InitializeComponent();

        ArchiveNameText.Text = isRetry
            ? $"密码不正确，请重新输入：\n{Path.GetFileName(archivePath)}"
            : $"解压前需要提供密码：\n{Path.GetFileName(archivePath)}";

        if (isRetry)
        {
            ErrorText.Text = "上次输入的密码无法解开这个压缩包。请检查大小写、输入法状态，或确认密码来源。";
            ErrorText.Visibility = Visibility.Visible;
        }

        // 窗口显示后把焦点给密码框，用户可以直接开始打字
        Loaded += (_, _) => PasswordInput.Focus();
    }

    private void ShowPassword_Changed(object sender, RoutedEventArgs e)
    {
        var show = ShowPasswordCheck.IsChecked == true;

        if (show)
        {
            // 切到明文时把已输入的内容带过去，不然用户要重打一遍
            PasswordPlain.Text = PasswordInput.Password;
            PasswordPlain.Visibility = Visibility.Visible;
            PasswordInput.Visibility = Visibility.Collapsed;
            PasswordPlain.Focus();
            PasswordPlain.CaretIndex = PasswordPlain.Text.Length;
        }
        else
        {
            PasswordInput.Password = PasswordPlain.Text;
            PasswordInput.Visibility = Visibility.Visible;
            PasswordPlain.Visibility = Visibility.Collapsed;
            PasswordInput.Focus();
        }
    }

    /// <summary>明文框有输入时，让「确定」按钮跟着可用。</summary>
    private void PasswordPlain_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        => ConfirmButton.IsEnabled = true;

    private void PasswordInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            Confirm_Click(sender, e);
        }
    }

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        var value = ShowPasswordCheck.IsChecked == true ? PasswordPlain.Text : PasswordInput.Password;

        // 空密码不当作有效输入：用户按了确定却什么都没填，多半是还没输完
        if (string.IsNullOrEmpty(value))
        {
            ErrorText.Text = "请输入密码。";
            ErrorText.Visibility = Visibility.Visible;

            if (ShowPasswordCheck.IsChecked == true)
            {
                PasswordPlain.Focus();
            }
            else
            {
                PasswordInput.Focus();
            }

            return;
        }

        Password = value;
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        Password = null;
        DialogResult = false;
    }
}

using System.Windows;
using UnZipTool.App.Services;
using System.Windows.Input;

namespace UnZipTool.App.Background;

/// <summary>
/// 关闭主窗口时的三选询问（保留在后台 / 退出程序 / 取消 + 记住）。
///
/// 只用 Esc / Enter / 按钮结束，不用 <c>DialogResult</c>：
/// 调用方真正需要的是"选了哪一个 + 有没有勾记住"，
/// 一个 <see cref="CloseChoiceResult"/> 比一个三态 <c>bool?</c> 更不容易理解错。
/// </summary>
public partial class CloseChoiceWindow : Window
{
    /// <summary>创建询问窗。</summary>
    public CloseChoiceWindow()
    {
        InitializeComponent();

        // Esc 一律等于「取消」：这是唯一不可逆后果都没有的选择。
        PreviewKeyDown += OnPreviewKeyDown;
    }

    /// <summary>
    /// 用户的选择；窗口关闭前默认是「取消」（点 X 关窗也算取消）。
    ///
    /// 可见性是 internal：结果类型 <see cref="CloseChoiceResult"/> 是内部实现细节，
    /// 而窗口类本身必须是 public（XAML 生成的另一半分部类就是 public）。
    /// </summary>
    internal CloseChoiceResult Result { get; private set; } = new(CloseChoice.Cancel, false);

    private void Keep_Click(object sender, RoutedEventArgs e) => Complete(CloseChoice.KeepInBackground);

    private void Exit_Click(object sender, RoutedEventArgs e) => Complete(CloseChoice.Exit);

    private void Cancel_Click(object sender, RoutedEventArgs e) => Complete(CloseChoice.Cancel);

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape)
        {
            return;
        }

        e.Handled = true;
        Complete(CloseChoice.Cancel);
    }

    private void Complete(CloseChoice choice)
    {
        Result = new CloseChoiceResult(choice, RememberCheck?.IsChecked == true);
        Close();
    }
}

/// <summary>生产实现：真的弹出 <see cref="CloseChoiceWindow"/>。</summary>
internal sealed class CloseChoicePrompt : ICloseChoicePrompt
{
    /// <inheritdoc />
    public CloseChoiceResult Prompt(Window owner)
    {
        try
        {
            var window = new CloseChoiceWindow { Owner = owner };
            window.ShowDialog();
            return window.Result;
        }
        catch (Exception ex)
        {
            CrashDiagnostics.Write(ex, "close-dialog");
            var decision = MessageBox.Show(owner, Localization.Get("无法显示关闭选项。要彻底退出文件盒子吗？"),
                "FileBox", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
            return new CloseChoiceResult(decision == MessageBoxResult.Yes ? CloseChoice.Exit : CloseChoice.Cancel, false);
        }
    }
}

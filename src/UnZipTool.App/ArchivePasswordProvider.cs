namespace UnZipTool.App;

/// <summary>
/// 向用户索取压缩包密码。
///
/// ## 为什么做成接口注入
///
/// 「弹一个输入框」是视图职责，ViewModel 不该直接做（那样也没法单元测试）。
/// 做成接口后：
/// · 生产环境由主窗口实现（弹出 <see cref="PasswordPromptWindow"/>）；
/// · 测试里注入一个假实现，就能验证"遇到加密包会请求密码并在拿到后重试"。
///
/// 声明为 public 是因为它挂在公开的 <c>MainViewModel.PasswordProvider</c> 上 ——
/// 公开成员的参数类型不能是 internal（CS0053）。
/// </summary>
public interface IArchivePasswordProvider
{
    /// <summary>
    /// 请求密码。
    /// </summary>
    /// <param name="archivePath">出问题的压缩包路径。</param>
    /// <param name="isRetry">
    /// 是否是上一次密码不正确之后的重试。
    ///
    /// 之所以需要这个标志：底层对"密码错误"和"完全没给密码"抛的是同一个异常，
    /// 程序无法区分。所以第一次只能说"需要密码"，第二次才敢说"密码不正确"——
    /// 否则用户第一次打开就会被误告"密码错了"，而他根本没输过。
    /// </param>
    /// <returns>用户输入的密码；取消返回 <see langword="null"/>。</returns>
    string? RequestPassword(string archivePath, bool isRetry);
}

/// <summary>
/// 本次运行期间的密码缓存。
///
/// 用户解开一个加密包后，接下来往往会：
/// · 双击包内文件预览（每次预览都是一次单条目解压）
/// · 在批量解压里处理同一个包
/// 每次都重新问一遍密码很烦人。这里按压缩包路径记住密码，**只在本次运行内有效**
/// （不落盘 —— 密码写文件是另一类风险，而用户的预期也是"关掉就忘"）。
/// </summary>
internal sealed class ArchivePasswordCache
{
    private readonly Dictionary<string, string> _passwords = new(StringComparer.OrdinalIgnoreCase);

    public string? Get(string archivePath)
        => _passwords.TryGetValue(archivePath, out var password) ? password : null;

    public void Remember(string archivePath, string password)
    {
        if (!string.IsNullOrEmpty(password))
        {
            _passwords[archivePath] = password;
        }
    }

    public void Forget(string archivePath) => _passwords.Remove(archivePath);

    public void Clear() => _passwords.Clear();
}

namespace UnZipTool.App;

/// <summary>一次"重新确认压缩密码"的请求。</summary>
/// <param name="IsRetry">
/// 是否是失败后的重试。
///
/// 加密压缩的密码**不保存**用于重试；重试必须重新弹框确认。
/// 这个标志让视图可以给出"上次的密码没有保留，请重新输入"这类措辞。
/// </param>
public sealed record CompressionPasswordRequest(bool IsRetry);

/// <summary>用户对"重新确认压缩密码"的答复。</summary>
/// <param name="Confirmed">
/// 用户是否确认继续。<see langword="false"/>（关闭窗口 / 取消）时重试必须中止，
/// 绝不能拿一个"空密码"继续，那会产出未加密的压缩包。
/// </param>
/// <param name="Password">确认后的密码；空表示用户明确选择不加密。</param>
public sealed record CompressionPasswordResponse(bool Confirmed, string? Password);

/// <summary>
/// 压缩密码的重新确认入口，由视图注入（与 <c>IArchivePasswordProvider</c> 同一套模式）。
///
/// ## 为什么单独开一个接口
///
/// 解压的密码可以按包在本次运行内缓存（同一个包不重复问）；**压缩密码不可以**：
/// 压缩产物是用户要分发出去的敏感文件，"用哪个密码"必须由用户在每次实际写入前确认。
/// 所以"仅重试失败"遇到加密压缩时重新询问，而不是复用上一次输入的值。
///
/// 声明为 public 是因为它挂在公开的 <c>MainViewModel.CompressionPasswordProvider</c> 上 ——
/// 公开成员的参数类型不能是 internal（CS0053）。
/// </summary>
public interface ICompressionPasswordProvider
{
    /// <summary>请求用户重新确认压缩密码。</summary>
    CompressionPasswordResponse RequestCompressionPassword(CompressionPasswordRequest request);
}

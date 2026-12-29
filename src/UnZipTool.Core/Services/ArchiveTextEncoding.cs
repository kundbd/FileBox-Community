using System.Text;
using SharpCompress.Readers;

namespace UnZipTool.Core.Services;

/// <summary>
/// 压缩包内文件名的编码自动识别。
///
/// ## 为什么需要这个
///
/// zip / 7z / rar 里的文件名字节，可能用三种方式编码，而压缩包本身**不一定告诉你**用了哪种：
///
/// | 情形 | 字节内容 | UTF-8 标志位 | 不处理会怎样 |
/// |---|---|---|---|
/// | 规范 UTF-8 | UTF-8 字节 | 已设置 | 正常 |
/// | **老工具打的包** | **GBK 字节** | **未设置** | **解出乱码文件名** |
/// | **畸形 UTF-8** | **UTF-8 字节** | **未设置** | **解出乱码文件名** |
///
/// 第三行是实测发现的：Windows PowerShell 5.1 的 <c>Compress-Archive</c> 就会写出
/// 「UTF-8 字节 + 标志位为 0」的包。合规读取器若严格按「无标志位 → 用本地代码页」解，
/// 会把它读成乱码。
///
/// 第二行是中文用户的常见痛点：旧版 WinRAR 与国内压缩软件多用 GBK 存文件名。
///
/// ## 策略：先严格试 UTF-8，失败再退回 GBK
///
/// 这个顺序能同时解决上面三种情形，且**不需要读取标志位**：
///
/// - 规范 UTF-8 → 严格解码成功 → 正确
/// - 畸形 UTF-8（有字节、无标志）→ 严格解码成功 → 正确
/// - GBK 字节 → 严格解码**失败**（GBK 双字节几乎必然构成非法 UTF-8 序列）→ 退回 GBK → 正确
///
/// 依赖的性质：GBK 的中文字节序列极少同时是合法 UTF-8，因此「严格 UTF-8 失败」
/// 可以作为「这不是 UTF-8」的可靠信号。
///
/// 代价：GBK 名字会走一次异常路径。所以下面加了 ASCII 快路径 —— 压缩包里
/// 绝大多数条目是纯 ASCII 名，那些既不会抛异常也不会进 GBK 分支。
/// </summary>
internal static class ArchiveTextEncoding
{
    public static ICSharpCode.SharpZipLib.Zip.StringCodec CreateZipCodec()
        => ICSharpCode.SharpZipLib.Zip.StringCodec.FromEncoding(new AdaptiveZipNameEncoding());
    private sealed class AdaptiveZipNameEncoding : UTF8Encoding
    {
        public override string GetString(byte[] bytes, int index, int count) => DecodeEntryName(bytes, index, count);
        public override int GetCharCount(byte[] bytes, int index, int count) => GetString(bytes,index,count).Length;
        public override int GetChars(byte[] bytes, int byteIndex, int byteCount, char[] chars, int charIndex)
        {
            var value=GetString(bytes,byteIndex,byteCount); value.CopyTo(0,chars,charIndex,value.Length); return value.Length;
        }
    }
    /// <summary>GBK 代码页。</summary>
    private const int GbkCodePage = 936;

    /// <summary>
    /// 严格 UTF-8：遇到非法字节序列抛 <see cref="DecoderFallbackException"/>。
    /// 用它来"问一句这是不是合法 UTF-8"。
    /// </summary>
    private static readonly Encoding StrictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>宽松 UTF-8：非法序列替换为 U+FFFD，绝不抛异常（最终兜底）。</summary>
    private static readonly Encoding LenientUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: false);

    /// <summary>GBK 编码器；注册失败时为 <see langword="null"/>。</summary>
    private static readonly Encoding? Gbk;

    static ArchiveTextEncoding()
    {
        try
        {
            // .NET Core 起传统代码页需显式注册；注册是幂等的，重复调用无副作用
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            Gbk = Encoding.GetEncoding(GbkCodePage);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            // 极端环境（裁剪过的运行时缺少该 provider）下不阻断软件：
            // 退化为"只认 UTF-8"，GBK 名字会显示乱码，但软件仍可用。
            Gbk = null;
        }
    }

    /// <summary>
    /// 构造带智能文件名解码的读取选项，供
    /// <c>ArchiveFactory.OpenArchive(…)</c> 与 <c>ReaderFactory.OpenReader(…)</c> 使用。
    /// </summary>
    /// <param name="password">
    /// 加密压缩包的密码；<see langword="null"/> 表示未提供。
    ///
    /// 密码为空时读取未加密的包完全不受影响；若包确实加密，
    /// SharpCompress 会在真正读取条目内容时抛 <c>CryptographicException</c>
    /// （列目录通常仍能成功，因为 zip 的中央目录不加密）。
    /// </param>
    public static ReaderOptions CreateReaderOptions(string? password = null)
    {
        var options = new ReaderOptions
        {
            Password = string.IsNullOrEmpty(password) ? null : password,
            ArchiveEncoding = new SharpCompress.Common.ArchiveEncoding
            {
                // CustomDecoder 接收文件名的**原始字节**，由我们决定怎么解。
                // 这是唯一能在"标志位不可信"时拿到正确结果的切入点。
                CustomDecoder = (bytes, offset, length, _) => DecodeEntryName(bytes, offset, length)
            }
        };

        if (!string.IsNullOrEmpty(password))
        {
            // 中文密码：老压缩包可能用 GBK 编码存密码。
            // 文件名解码我们做了自动识别，密码这里同样按 GBK 兜底 ——
            // 否则用中文密码的包会"密码明明对却打不开"。
            if (Gbk is not null)
            {
                options.ArchiveEncoding.Password = Gbk;
            }
        }

        return options;
    }

    /// <summary>
    /// 解码条目名。签名与 <c>ArchiveEncoding.CustomDecoder</c> 一致
    /// （<c>Func&lt;byte[], int, int, string&gt;</c>）。
    ///
    /// **本方法不抛异常** —— 解压/列目录不该因为一个奇怪的文件名而整体失败。
    /// </summary>
    public static string DecodeEntryName(byte[] bytes, int index, int count)
    {
        if (bytes is null || count <= 0)
        {
            return string.Empty;
        }

        // 快路径：纯 ASCII。压缩包里绝大多数条目走这里，零异常开销。
        // ASCII 同时也是合法 UTF-8，所以结果与下面的严格解码一致。
        if (IsPureAscii(bytes, index, count))
        {
            return LenientUtf8.GetString(bytes, index, count);
        }

        // 严格 UTF-8：合法则说明名字本来就是 UTF-8（含"有 UTF-8 字节但标志位为 0"的畸形包）
        try
        {
            return StrictUtf8.GetString(bytes, index, count);
        }
        catch (DecoderFallbackException)
        {
            // 不是合法 UTF-8 → 按 GBK 解（国内老压缩包的常见编码）
        }

        if (Gbk is not null)
        {
            try
            {
                return Gbk.GetString(bytes, index, count);
            }
            catch (DecoderFallbackException)
            {
                // GBK 也有解不了的字节（罕见）→ 落到下面的兜底
            }
        }

        // 兜底：宽松 UTF-8，非法字节显示为替换字符，但绝不抛异常
        return LenientUtf8.GetString(bytes, index, count);
    }

    private static bool IsPureAscii(byte[] bytes, int index, int count)
    {
        var end = index + count;
        for (var i = index; i < end; i++)
        {
            if (bytes[i] >= 0x80)
            {
                return false;
            }
        }

        return true;
    }
}

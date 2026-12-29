using System.Text;

namespace UnZipTool.Tests;

/// <summary>
/// 构造"文件名用指定编码"的最小 ZIP 压缩包，用于测试文件名编码自动识别。
///
/// ## 为什么不直接用 ZipFile.CreateFromDirectory
///
/// .NET 的 <c>System.IO.Compression</c> 只会写 UTF-8 名字（需要时设置 UTF-8 标志位），
/// 无法产出 **GBK 字节 + 标志位为 0** 这种老压缩包的形态 —— 而那正是要测的目标。
/// 所以这里手工拼 ZIP 结构，完全控制文件名字节。
///
/// ## 为什么只支持 stored（不压缩）
///
/// 本辅助类只关心文件名怎么存，不关心数据怎么压。stored 模式下数据原样写入，
/// 省掉压缩库，也让字节布局完全可预期。
/// </summary>
internal static class ZipTestBuilder
{
    /// <summary>GBK 代码页；静态构造时注册。</summary>
    private static readonly Encoding Gbk;

    static ZipTestBuilder()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Gbk = Encoding.GetEncoding(936);
    }

    /// <summary>
    /// 生成一个单条目 ZIP。
    /// </summary>
    /// <param name="entryName">条目名（按 <paramref name="nameEncoding"/> 编码后写入）。</param>
    /// <param name="content">条目内容（原样存储）。</param>
    /// <param name="nameEncoding">文件名使用的编码；默认 GBK。</param>
    /// <param name="setUtf8Flag">是否设置通用标志位的第 11 位（UTF-8 标志）。</param>
    public static byte[] Build(
        string entryName,
        string content = "hello",
        Encoding? nameEncoding = null,
        bool setUtf8Flag = false)
    {
        var nameBytes = (nameEncoding ?? Gbk).GetBytes(entryName);
        var dataBytes = Encoding.UTF8.GetBytes(content);
        var crc = Crc32(dataBytes);

        using var ms = new MemoryStream();
        var w = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);

        const ushort flags = 0;
        var generalPurposeFlags = (ushort)(setUtf8Flag ? flags | 0x0800 : flags);

        // ——— 本地文件头 ———
        w.Write(0x04034b50u);                    // 签名
        w.Write((ushort)20);                     // 解压所需版本
        w.Write(generalPurposeFlags);            // 通用标志位
        w.Write((ushort)0);                      // 压缩方法 0 = stored
        w.Write((ushort)0);                      // 修改时间
        w.Write((ushort)0);                      // 修改日期
        w.Write(crc);                            // CRC32
        w.Write((uint)dataBytes.Length);         // 压缩后大小
        w.Write((uint)dataBytes.Length);         // 原始大小
        w.Write((ushort)nameBytes.Length);       // 文件名长度
        w.Write((ushort)0);                      // 扩展字段长度
        w.Write(nameBytes);                      // 文件名
        w.Write(dataBytes);                      // 数据

        var localHeaderSize = 30 + nameBytes.Length;
        var cdOffset = localHeaderSize + dataBytes.Length;

        // ——— 中央目录 ———
        w.Write(0x02014b50u);                    // 签名
        w.Write((ushort)20);                     // 创建版本
        w.Write((ushort)20);                     // 解压所需版本
        w.Write(generalPurposeFlags);
        w.Write((ushort)0);                      // 压缩方法
        w.Write((ushort)0);                      // 修改时间
        w.Write((ushort)0);                      // 修改日期
        w.Write(crc);
        w.Write((uint)dataBytes.Length);
        w.Write((uint)dataBytes.Length);
        w.Write((ushort)nameBytes.Length);
        w.Write((ushort)0);                      // 扩展字段长度
        w.Write((ushort)0);                      // 注释长度
        w.Write((ushort)0);                      // 起始磁盘号
        w.Write((ushort)0);                      // 内部属性
        w.Write(0u);                             // 外部属性
        w.Write((uint)0);                        // 本地文件头偏移
        w.Write(nameBytes);

        var cdSize = 46 + nameBytes.Length;

        // ——— 中央目录结束记录 ———
        w.Write(0x06054b50u);
        w.Write((ushort)0);                      // 当前磁盘号
        w.Write((ushort)0);                      // 中央目录起始磁盘号
        w.Write((ushort)1);                      // 本磁盘条目数
        w.Write((ushort)1);                      // 总条目数
        w.Write((uint)cdSize);
        w.Write((uint)cdOffset);
        w.Write((ushort)0);                      // 注释长度

        w.Flush();
        return ms.ToArray();
    }

    /// <summary>把生成的 ZIP 写入临时文件，返回路径。调用方负责删除。</summary>
    public static string WriteTemp(
        string entryName,
        string content = "hello",
        Encoding? nameEncoding = null,
        bool setUtf8Flag = false)
    {
        var path = Path.Combine(Path.GetTempPath(), $"uzt-zipenc-{Guid.NewGuid():N}.zip");
        File.WriteAllBytes(path, Build(entryName, content, nameEncoding, setUtf8Flag));
        return path;
    }

    /// <summary>标准 CRC-32（IEEE 802.3），ZIP 用的那个。</summary>
    private static uint Crc32(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data)
        {
            crc ^= b;
            for (var i = 0; i < 8; i++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
            }
        }

        return ~crc;
    }
}

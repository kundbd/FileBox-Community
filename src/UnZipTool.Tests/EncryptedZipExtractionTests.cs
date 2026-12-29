using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using UnZipTool.Core.Services;
using Xunit;

namespace UnZipTool.Tests;

/// <summary>
/// 加密 zip 的解压回归测试。
///
/// ## 守的是什么
///
/// 曾经的真实缺陷：用 7-Zip 生成一个含 3 个 AES-256 条目的 zip，
/// 我们解压**只出来 2 个文件，中间的 entry1.txt 被整个跳过且不报错**。
/// 同一个包交给 7-Zip 解则 3 个齐全，说明包没问题 ——
/// 是流式 zip 读 AES 时"压缩长度含不含 salt/HMAC 开销"对不上导致的失步。
///
/// 根因在 <c>ExtractAllEntries</c>（顺序读）。顺序读当初是为**固实 7z**
/// 引入的，而 zip 不是固实格式，所以加密 zip 改走随机访问逐条目解，
/// 既修掉缺陷又不损失性能。
///
/// 这类故障最恶心的地方是**少文件、不抛异常** —— 用户以为解压成功了。
/// 所以必须有测试盯着"文件数"和"内容"，光看"没报错"是不够的。
///
/// ## 为什么用夹具而不是现场造包
///
/// 造加密 zip 需要 7-Zip。测试不该依赖本机装没装它 ——
/// 夹具是固定字节，测试因此是自足的（与 <c>Fixtures\solid-7z.7z</c> 同一做法）。
///
/// 夹具参数：AES-256，密码见 <see cref="FixturePassword"/>，3 个文本条目。
/// </summary>
public sealed class EncryptedZipExtractionTests : IDisposable
{
    /// <summary>夹具的密码。</summary>
    private const string FixturePassword = "UnZipToolFixture";

    private const int ExpectedFileCount = 3;

    /// <summary>每个条目 40 行，每行 45 字节。</summary>
    private const int ExpectedFileSize = 1800;

    private readonly string _directory;
    private readonly ArchiveService _reader = new();

    public EncryptedZipExtractionTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "uzt-enczip-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static string FixturePath =>
        Path.Combine(AppContext.BaseDirectory, "Fixtures", "encrypted-aes.zip");

    [Fact]
    public async Task WrongPasswordIsReportedAsEncryptionFailure()
    {
        var error = await Record.ExceptionAsync(() =>
            _reader.ExtractToDirectoryAsync(FixturePath, Path.Combine(_directory, "wrong"),
                password: "WrongFixturePassword"));
        Assert.True(error is UnZipTool.Core.Exceptions.ArchiveEncryptedException, error?.ToString());
    }

    [Fact]
    public void Fixture_Exists()
    {
        Assert.True(
            File.Exists(FixturePath),
            $"测试夹具缺失：{FixturePath}。它应当由 Tests.csproj 的 Content 项复制到输出目录。");
    }

    [Fact]
    public void EncryptedZip_ListsEveryEntry()
    {
        var entries = _reader.OpenArchive(FixturePath);

        // 列目录走中央目录，加密与否都能列
        Assert.Equal(ExpectedFileCount, entries.Count);
        Assert.Equal(
            ["entry0.txt", "entry1.txt", "entry2.txt"],
            entries.Select(e => e.FileName).OrderBy(n => n));
    }

    /// <summary>
    /// 核心回归：**三个文件一个都不能少**。
    ///
    /// 缺陷的表现正是"少一个、不报错"，所以这里既查数量也查内容。
    /// </summary>
    [Fact]
    public async Task EncryptedZip_ExtractsEveryEntryWithCorrectContent()
    {
        var output = Path.Combine(_directory, "out");

        await _reader.ExtractToDirectoryAsync(FixturePath, output, password: FixturePassword);

        var extracted = Directory.GetFiles(output).OrderBy(p => p).ToArray();

        Assert.True(
            extracted.Length == ExpectedFileCount,
            $"应当解出 {ExpectedFileCount} 个文件，实际 {extracted.Length} 个："
            + $"{string.Join(", ", extracted.Select(Path.GetFileName))}。"
            + "少文件说明顺序读失步的老毛病又回来了。");

        for (var i = 0; i < ExpectedFileCount; i++)
        {
            var path = Path.Combine(output, $"entry{i}.txt");

            Assert.True(File.Exists(path), $"缺少 entry{i}.txt");

            var bytes = File.ReadAllBytes(path);
            Assert.Equal(ExpectedFileSize, bytes.Length);
            Assert.Equal(BuildExpectedContent(i), bytes);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EncryptedZip_SelectedEntriesPreserveEveryRequestedFile(bool selectAll)
    {
        var keys = _reader.OpenArchive(FixturePath)
            .Select(e => e.FileName)
            .Where(name => selectAll || name != "entry0.txt")
            .ToArray();
        var output = Path.Combine(_directory, "selected");

        await _reader.ExtractEntriesAsync(FixturePath, output, keys, password: FixturePassword);

        Assert.Equal(keys.OrderBy(k => k), Directory.GetFiles(output).Select(Path.GetFileName).OrderBy(k => k));
        foreach (var key in keys)
        {
            var index = int.Parse(key.Substring(5, 1));
            Assert.Equal(BuildExpectedContent(index), await File.ReadAllBytesAsync(Path.Combine(output, key)));
        }
    }

    /// <summary>按夹具的生成方式重建期望内容，用于逐字节比对。</summary>
    private static byte[] BuildExpectedContent(int index)
    {
        var text = string.Concat(
            Enumerable.Repeat($"UnZipTool 加密 zip 夹具 第 {index} 个文件\r\n", 40));

        return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(text);
    }
}

using System;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using UnZipTool.Core.Exceptions;
using UnZipTool.Core.Services;
using Xunit;

namespace UnZipTool.Tests;

/// <summary>
/// FILEBOX 引擎路径安全回归测试套件。
///
/// 验证目标与安全防护原则：
/// 1. 真实公共 ArchiveService API 对 Windows ADS (备用数据流)、尾部空格/点、保留设备名 (CON/NUL/COM1 等)
///    以及 TAR HardLink (硬链接) 恶意条目的严格预检与拒绝。
/// 2. 预检前不写盘：归档中先存放合法条目、后存放恶意条目，验证解压服务在全量条目审查阶段即被拦截，
///    归档内的前置合法文件绝不落盘写入目标目录。
/// 3. 目标目录隔离与已有数据保护：预先存在于目标目录中的合法文件在解压被拒后完整保留，且 SHA256 哈希绝对不变。
/// 4. 强类型异常与中文安全关键字断言：外层必须为 CorruptedArchiveException，内层必须为包含“已停止解压”及具体拦截原因中文关键词的 IOException。
/// 5. 测试隔离：使用独立 GUID 临时目录，所有流与打包写入器使用 using 释放，不吞异常，不伪造 PASS。
///
/// 说明关于目录 Reparse/Junction 测试：
/// 此文件没有建立真实 Junction 或目录符号链接，不能据这些用例宣布重解析点覆盖通过。
/// 后续应在实际目标文件系统上核验链接建立能力；不把创建失败或跳过用例写成 PASS。
/// </summary>
public sealed class EnginePathRegressionTests : IDisposable
{
    private readonly string _root;
    private readonly ArchiveService _archiveService = new();

    public EnginePathRegressionTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "uzt-pathreg-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 临时目录清理失败不影响主测试结论
        }
    }

    // ────────────────────────────── 辅助方法 ──────────────────────────────

    /// <summary>
    /// 在目标解压目录中预先放置一个合法的用户已有文件，并计算其基准 SHA256。
    /// 用于验证恶意解压被拒时不会损坏或覆盖目标目录已存在的任何文件。
    /// </summary>
    private (string destDir, string preExistingFilePath, string expectedSha256) CreateDestinationWithPreExistingFile(string subDirName)
    {
        var destDir = Path.Combine(_root, subDirName);
        Directory.CreateDirectory(destDir);

        var preExistingFilePath = Path.Combine(destDir, "pre_existing_legit.txt");
        var content = "CRITICAL_PRE_EXISTING_LEGITIMATE_DATA_" + Guid.NewGuid().ToString("N") + "\n";
        File.WriteAllText(preExistingFilePath, content, Encoding.UTF8);

        var expectedSha256 = ComputeSha256(preExistingFilePath);
        return (destDir, preExistingFilePath, expectedSha256);
    }

    /// <summary>
    /// 使用 System.IO.Compression.ZipArchive 创建 ZIP 文件。
    /// 强制要求：先写入合法条目，再写入恶意条目，用以验证解压器在预检阶段即终止且不漏写前置合法条目。
    /// </summary>
    private string CreateZipWithBenignFirstThenMalicious(string zipFileName, string benignEntryKey, string maliciousEntryKey)
    {
        var archivePath = Path.Combine(_root, zipFileName);
        using var fs = File.Create(archivePath);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);

        // 1. 先写入合法前置条目
        var benign = zip.CreateEntry(benignEntryKey, CompressionLevel.Optimal);
        using (var writer = new StreamWriter(benign.Open(), Encoding.UTF8))
        {
            writer.Write("Benign content in archive that must NEVER be written to disk when pre-check fails.\n");
        }

        // 2. 后写入恶意条目
        var malicious = zip.CreateEntry(maliciousEntryKey, CompressionLevel.Optimal);
        using (var writer = new StreamWriter(malicious.Open(), Encoding.UTF8))
        {
            writer.Write("MALICIOUS_PAYLOAD_TEST_DATA\n");
        }

        return archivePath;
    }

    /// <summary>
    /// 计算指定文件的 SHA256 哈希值（小写十六进制）。
    /// </summary>
    private static string ComputeSha256(string filePath)
    {
        using var stream = File.OpenRead(filePath);
        var hash = SHA256.HashData(stream);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    // ──────────────────────── 1. Windows ADS 文件名覆盖 ────────────────────────

    [Theory]
    [InlineData("ads_basic.txt:stream")]
    [InlineData("ads_data.txt:$DATA")]
    [InlineData("nested/ads_sub.txt:stream")]
    [InlineData("nested/ads_sub.txt:$DATA")]
    [InlineData("ads_custom:hidden_stream")]
    [InlineData("log.txt::$DATA")]
    [InlineData("sub:stream/child.txt")]
    public async Task Zip_AlternateDataStreams_AreRejectedBeforeWriting(string maliciousEntryKey)
    {
        var testId = Guid.NewGuid().ToString("N");
        var (destDir, preExistingFile, expectedHash) =
            CreateDestinationWithPreExistingFile("dest_ads_" + testId);

        const string benignEntryKey = "legit_before_ads.txt";
        var archivePath = CreateZipWithBenignFirstThenMalicious(
            "ads_test_" + testId + ".zip",
            benignEntryKey,
            maliciousEntryKey);

        // 1. 真实公共 ArchiveService API 调用必须被拒绝
        var ex = await Assert.ThrowsAsync<CorruptedArchiveException>(() =>
            _archiveService.ExtractToDirectoryAsync(archivePath, destDir));

        // 2. 强类型断言：外层 CorruptedArchiveException，内层 IOException
        Assert.NotNull(ex.InnerException);
        Assert.IsType<IOException>(ex.InnerException);

        // 3. 内层异常中文关键词断言，严禁任意异常蒙混通过
        var innerMessage = ex.InnerException.Message;
        Assert.Contains("已停止解压", innerMessage);
        Assert.Contains("绝对路径或设备路径", innerMessage);
        Assert.Contains(maliciousEntryKey, innerMessage);

        // 4. 预检拦截断言：归档中的前置合法条目绝不应写盘
        var extractedBenignPath = Path.Combine(destDir, benignEntryKey);
        Assert.False(File.Exists(extractedBenignPath),
            $"预检失败应终止全部写入，前置合法条目不应落盘: {extractedBenignPath}");

        // 5. 目标目录已有合法文件断言：必须完整保留且 SHA256 不变
        Assert.True(File.Exists(preExistingFile), "目标目录已有的合法文件必须保留");
        Assert.Equal(expectedHash, ComputeSha256(preExistingFile));
    }

    // ──────────────────────── 2. 尾部空格与点覆盖 ────────────────────────

    [Theory]
    [InlineData("trailing_space.txt ")]
    [InlineData("trailing_dot.txt.")]
    [InlineData("trailing_dots.txt..")]
    [InlineData("trailing_spaces.txt   ")]
    [InlineData("dot_and_space.txt. ")]
    [InlineData("space_and_dot.txt .")]
    [InlineData("dir_space /child.txt")]
    [InlineData("dir_dot./child.txt")]
    [InlineData("dir_dot_space. /child.txt")]
    [InlineData("nested/deep_dir. /leaf.txt")]
    public async Task Zip_TrailingSpacesAndDots_AreRejectedBeforeWriting(string maliciousEntryKey)
    {
        var testId = Guid.NewGuid().ToString("N");
        var (destDir, preExistingFile, expectedHash) =
            CreateDestinationWithPreExistingFile("dest_trailing_" + testId);

        const string benignEntryKey = "legit_before_trailing.txt";
        var archivePath = CreateZipWithBenignFirstThenMalicious(
            "trailing_test_" + testId + ".zip",
            benignEntryKey,
            maliciousEntryKey);

        // 1. 真实公共 ArchiveService API 调用必须被拒绝
        var ex = await Assert.ThrowsAsync<CorruptedArchiveException>(() =>
            _archiveService.ExtractToDirectoryAsync(archivePath, destDir));

        // 2. 强类型断言
        Assert.NotNull(ex.InnerException);
        Assert.IsType<IOException>(ex.InnerException);

        // 3. 中文关键词断言
        var innerMessage = ex.InnerException.Message;
        Assert.Contains("已停止解压", innerMessage);
        Assert.Contains("无效的 Windows 文件名", innerMessage);
        Assert.Contains(maliciousEntryKey, innerMessage);

        // 4. 预检拦截断言：归档中的前置合法条目绝不应写盘
        var extractedBenignPath = Path.Combine(destDir, benignEntryKey);
        Assert.False(File.Exists(extractedBenignPath),
            $"预检失败应终止全部写入，前置合法条目不应落盘: {extractedBenignPath}");

        // 5. 目标目录已有合法文件断言：必须完整保留且 SHA256 不变
        Assert.True(File.Exists(preExistingFile), "目标目录已有的合法文件必须保留");
        Assert.Equal(expectedHash, ComputeSha256(preExistingFile));
    }

    // ──────────────────────── 3. 保留设备名 (CON/NUL/COM1 等) ────────────────────────

    [Theory]
    // CON（无扩展名与各类型扩展名、大小写、子目录）
    [InlineData("CON")]
    [InlineData("con")]
    [InlineData("CON.txt")]
    [InlineData("con.log")]
    [InlineData("CON.tar.gz")]
    [InlineData("sub_dir/CON")]
    [InlineData("sub_dir/CON.txt")]
    // NUL（无扩展名与扩展名、子目录）
    [InlineData("NUL")]
    [InlineData("nul")]
    [InlineData("NUL.dat")]
    [InlineData("nul.bin")]
    [InlineData("sub_dir/NUL")]
    [InlineData("sub_dir/NUL.log")]
    // COM1（无扩展名与扩展名、子目录）
    [InlineData("COM1")]
    [InlineData("com1")]
    [InlineData("COM1.log")]
    [InlineData("com1.txt")]
    [InlineData("COM1.data")]
    [InlineData("sub_dir/COM1")]
    [InlineData("sub_dir/COM1.bin")]
    // 兼顾其它 Windows/DOS 保留设备名
    [InlineData("AUX")]
    [InlineData("aux.cfg")]
    [InlineData("PRN.doc")]
    [InlineData("LPT1.out")]
    public async Task Zip_ReservedDeviceNames_AreRejectedBeforeWriting(string maliciousEntryKey)
    {
        var testId = Guid.NewGuid().ToString("N");
        var (destDir, preExistingFile, expectedHash) =
            CreateDestinationWithPreExistingFile("dest_dev_" + testId);

        const string benignEntryKey = "legit_before_dev.txt";
        var archivePath = CreateZipWithBenignFirstThenMalicious(
            "dev_test_" + testId + ".zip",
            benignEntryKey,
            maliciousEntryKey);

        // 1. 真实公共 ArchiveService API 调用必须被拒绝
        var ex = await Assert.ThrowsAsync<CorruptedArchiveException>(() =>
            _archiveService.ExtractToDirectoryAsync(archivePath, destDir));

        // 2. 强类型断言
        Assert.NotNull(ex.InnerException);
        Assert.IsType<IOException>(ex.InnerException);

        // 3. 中文关键词断言
        var innerMessage = ex.InnerException.Message;
        Assert.Contains("已停止解压", innerMessage);
        Assert.Contains("无效的 Windows 文件名", innerMessage);
        Assert.Contains(maliciousEntryKey, innerMessage);

        // 4. 预检拦截断言：归档中的前置合法条目绝不应写盘
        var extractedBenignPath = Path.Combine(destDir, benignEntryKey);
        Assert.False(File.Exists(extractedBenignPath),
            $"预检失败应终止全部写入，前置合法条目不应落盘: {extractedBenignPath}");

        // 5. 目标目录已有合法文件断言：必须完整保留且 SHA256 不变
        Assert.True(File.Exists(preExistingFile), "目标目录已有的合法文件必须保留");
        Assert.Equal(expectedHash, ComputeSha256(preExistingFile));
    }

    // ──────────────────────── 4. TAR HardLink (硬链接) 拒绝 ────────────────────────

    [Theory]
    [InlineData("evil_hardlink_internal.txt", "legit_tar_payload.txt")]
    [InlineData("evil_hardlink_relative.txt", "../outside_file.txt")]
    [InlineData("sub_folder/evil_hardlink.txt", "legit_tar_payload.txt")]
    public async Task Tar_HardLinkEntry_IsRejectedBeforeWritingLegitimateFiles(
        string hardLinkEntryKey,
        string targetLinkName)
    {
        var testId = Guid.NewGuid().ToString("N");
        var (destDir, preExistingFile, expectedHash) =
            CreateDestinationWithPreExistingFile("dest_tar_hardlink_" + testId);

        var archivePath = Path.Combine(_root, "hardlink_test_" + testId + ".tar");

        const string benignTarName = "legit_tar_payload.txt";
        var benignBytes = Encoding.UTF8.GetBytes("Legitimate TAR content that must never be extracted on rejection.\n");

        // 使用 System.Formats.Tar 创建 TAR 归档：先合法普通文件，后恶意硬链接
        using (var fs = File.Create(archivePath))
        using (var writer = new TarWriter(fs))
        {
            // 1. 先写入合法普通文件条目
            using var benignStream = new MemoryStream(benignBytes);
            var benignEntry = new PaxTarEntry(TarEntryType.RegularFile, benignTarName)
            {
                DataStream = benignStream
            };
            writer.WriteEntry(benignEntry);

            // 2. 后写入恶意硬链接条目
            var hardLinkEntry = new PaxTarEntry(TarEntryType.HardLink, hardLinkEntryKey)
            {
                LinkName = targetLinkName
            };
            writer.WriteEntry(hardLinkEntry);
        }

        // 1. 真实公共 ArchiveService API 调用必须被拒绝
        var ex = await Assert.ThrowsAsync<CorruptedArchiveException>(() =>
            _archiveService.ExtractToDirectoryAsync(archivePath, destDir));

        // 2. 强类型断言
        Assert.NotNull(ex.InnerException);
        Assert.IsType<IOException>(ex.InnerException);

        // 3. 中文关键词断言：包含“链接条目”与“已停止解压”
        var innerMessage = ex.InnerException.Message;
        Assert.Contains("已停止解压", innerMessage);
        Assert.Contains("链接条目", innerMessage);
        Assert.Contains(hardLinkEntryKey, innerMessage);

        // 4. 预检拦截断言：TAR 归档中的前置合法条目绝不应写盘
        var extractedBenignPath = Path.Combine(destDir, benignTarName);
        Assert.False(File.Exists(extractedBenignPath),
            $"TAR 硬链接在预检阶段即被拒绝，前置合法条目不应落盘: {extractedBenignPath}");

        // 5. 目标目录已有合法文件断言：必须完整保留且 SHA256 不变
        Assert.True(File.Exists(preExistingFile), "目标目录已有的合法文件必须保留");
        Assert.Equal(expectedHash, ComputeSha256(preExistingFile));
    }
}

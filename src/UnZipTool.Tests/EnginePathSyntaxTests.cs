using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;
using UnZipTool.Core.Services;
using Xunit;

namespace UnZipTool.Tests;

/// <summary>
/// ArchivePathGuard.Validate 路径语法与安全校验回归测试套件。
/// 
/// 验证目标与安全防护规范：
/// 1. 真实反射调用 internal static ArchivePathGuard.Validate(root, entryKey, linkTarget)；
/// 2. 合法路径语法：普通中文/Unicode、嵌套路径、混合斜杠（/ 与 \）、./ 前缀、目录末尾斜杠、含省略号但非 ..；
/// 3. DOS / Win32 历史兼容语义：COM0、COM10、LPT0、LPT10 等为合法普通文件名（非保留设备名）；
/// 4. 拒绝规则：
///    - .. 任意位置（开头、中间、末尾、反斜杠形式）；
///    - 绝对路径、盘符、UNC 路径、NTFS ADS 备用数据流及设备命名空间；
///    - 保留设备名 CON, PRN, AUX, NUL, COM1..9, LPT1..9（含各类扩展名与大小写变体）；
///    - 尾部空格与尾部点；
///    - 控制字符（ASCII &lt; 32，包含 \0, \t, \r, \n 等）与 Windows 非法字符（" &lt; &gt; | * ?）；
///    - 空或纯空白文件名（null, "", "  ", "\t" 等）；
///    - 非 null linkTarget（含空字符串 ""，拦截符号链接与硬链接条目）；
///    - 同前缀相邻兄弟目录逃逸（如 ../dest_sibling/payload）；
/// 5. 动态目录突变与 Junction 防御：
///    - 在本机 NTFS TEMP 目录下动态创建目录，校验通过后突变为指向外部的 Junction；
///    - 再次校验必须拒绝并抛出包含“目录链接”的 IOException，禁止缓存物理安全属性；
/// 6. 安全清理约束：
///    - Junction 清理必须只删除链接本身（recursive: false），严禁递归删除外部目标；
///    - 外部目标哨兵文件的内容与 SHA256 哈希必须保持未被篡改；
///    - 根目录清理前严格断言路径为 TEMP 绝对子路径。
/// </summary>
public sealed class EnginePathSyntaxTests : IDisposable
{
    private static readonly MethodInfo ValidateMethod = GetValidateMethod();

    private readonly string _root;
    private readonly string _outsideDir;
    private readonly string _sentinelFile;
    private readonly string _sentinelHash;
    private readonly List<string> _createdJunctions = new();

    public EnginePathSyntaxTests()
    {
        var tempPath = Path.GetFullPath(Path.GetTempPath());
        _root = Path.Combine(tempPath, "uzt-pathsyntax-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);

        _outsideDir = Path.Combine(_root, "outside");
        Directory.CreateDirectory(_outsideDir);

        _sentinelFile = Path.Combine(_outsideDir, "sentinel.txt");
        File.WriteAllText(_sentinelFile, "OUTSIDE_SENTINEL_" + Guid.NewGuid().ToString("N"), Encoding.UTF8);
        _sentinelHash = ComputeSha256(_sentinelFile);
    }

    public void Dispose()
    {
        var fullRoot = Path.GetFullPath(_root);
        var tempPrefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())) + Path.DirectorySeparatorChar;
        if (!fullRoot.StartsWith(tempPrefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("测试根目录必须是TEMP的子目录。");
        // If unlinking fails, stop before recursive cleanup; do not hide that failure.
        for (var i = _createdJunctions.Count - 1; i >= 0; i--)
        {
            var junction = _createdJunctions[i];
            if (Path.Exists(junction))
            {
                var resolvedLink = Path.GetFullPath(junction);
                if (!resolvedLink.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                    (File.GetAttributes(resolvedLink) & FileAttributes.ReparsePoint) == 0)
                    throw new InvalidOperationException("拒绝清理非测试所有的链接或普通目录。");
                Directory.Delete(resolvedLink, recursive: false);
                Assert.Equal(_sentinelHash, ComputeSha256(_sentinelFile));
            }
        }
        if (Directory.Exists(fullRoot)) Directory.Delete(fullRoot, recursive: true);
    }

    // ────────────────────────────── 反射调用辅助 ──────────────────────────────

    private static MethodInfo GetValidateMethod()
    {
        var guardType = typeof(ArchiveService).Assembly.GetType("UnZipTool.Core.IO.ArchivePathGuard")
            ?? throw new InvalidOperationException("未找到 ArchivePathGuard 内部类型。");
        var method = guardType.GetMethod(
            "Validate",
            BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public,
            null,
            new[] { typeof(string), typeof(string), typeof(string) },
            null);
        return method ?? throw new InvalidOperationException("未找到 ArchivePathGuard.Validate(root, entryKey, linkTarget) 方法。");
    }

    private static void InvokeValidate(string root, string? entryKey, string? linkTarget = null)
    {
        try
        {
            ValidateMethod.Invoke(null, new object?[] { root, entryKey, linkTarget });
        }
        catch (TargetInvocationException tie) when (tie.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(tie.InnerException).Throw();
        }
    }

    // ────────────────────────────── 1. 合法语法路径测试 ──────────────────────────────

    [Theory]
    [InlineData("普通中文文件名.txt")]
    [InlineData("子目录/测试文档.docx")]
    [InlineData("多层/深层文件夹/日文_日本語_カタカナ.dat")]
    [InlineData("韩文_한국어_테스트/문서.pdf")]
    [InlineData("emoji_📁_🎉/файл_русский.txt")]
    [InlineData("αβγ_greek/special_üöä_umlaut.txt")]
    public void Validate_ValidChineseAndUnicodeNames_Passes(string entryKey)
    {
        InvokeValidate(_root, entryKey);
    }

    [Theory]
    [InlineData("a/b/c/file.txt")]
    [InlineData("a\\b\\c\\file.txt")]
    [InlineData("a/b\\c/d\\file.txt")]
    [InlineData("nested/sub_dir\\deep/file.bin")]
    [InlineData("folder\\nested/file.txt")]
    public void Validate_NestedAndMixedSlashes_Passes(string entryKey)
    {
        InvokeValidate(_root, entryKey);
    }

    [Theory]
    [InlineData("./file.txt")]
    [InlineData("./nested/dir/file.txt")]
    [InlineData("./nested\\mixed/file.txt")]
    [InlineData("dir/")]
    [InlineData("a/b/c/")]
    [InlineData("./dir/")]
    [InlineData("./nested\\sub/")]
    public void Validate_DotSlashPrefixAndDirectoryTrailingSlash_Passes(string entryKey)
    {
        InvokeValidate(_root, entryKey);
    }

    [Theory]
    [InlineData("doc...txt")]
    [InlineData("archive...part1.zip")]
    [InlineData("file..name.txt")]
    [InlineData("foo..bar")]
    [InlineData("文档…备份.txt")]
    [InlineData("nested/dir...test/data..file.csv")]
    public void Validate_ContainsEllipsisOrDoubleDotWithinName_Passes(string entryKey)
    {
        // 关键语义断言：
        // 1. 中间包含省略号（如 ... 或 …）或连续点（如 ..）但非作为独立路径段 ..，且不以点结尾的文件名是合法的 Windows 文件名；
        // 2. 仅当整个路径段等于 ".."（父目录遍历）或末尾为 '.' 时才应当被拦截。
        InvokeValidate(_root, entryKey);
    }

    /// <summary>
    /// 固定当前Guard的COM0/COM10/LPT0/LPT10接受行为；不据此推断所有Windows设备命名规则。
    /// </summary>
    [Theory]
    [InlineData("COM0")]
    [InlineData("COM0.txt")]
    [InlineData("COM10")]
    [InlineData("COM10.dat")]
    [InlineData("COM11.log")]
    [InlineData("LPT0")]
    [InlineData("LPT0.txt")]
    [InlineData("LPT10")]
    [InlineData("LPT10.prn")]
    [InlineData("sub/COM0/file.txt")]
    [InlineData("sub/COM10.bin")]
    [InlineData("sub/LPT0.bin")]
    [InlineData("sub/LPT10.bin")]
    public void Validate_Com0Com10Lpt0Lpt10_AreValidHistoricalSemantics_Passes(string entryKey)
    {
        InvokeValidate(_root, entryKey);
    }

    // ────────────────────────────── 2. 非法语法路径与设备名拦截 ──────────────────────────────

    [Theory]
    [InlineData("..")]
    [InlineData("../file.txt")]
    [InlineData("dir/../file.txt")]
    [InlineData("dir/subdir/..")]
    [InlineData("dir\\..\\file.txt")]
    [InlineData("./../file.txt")]
    [InlineData("a/b/../../c/file.txt")]
    [InlineData("nested/..")]
    [InlineData("../")]
    [InlineData("..\\")]
    public void Validate_ParentDirectoryTraversalAnywhere_ThrowsIOException(string entryKey)
    {
        var ex = Assert.Throws<IOException>(() => InvokeValidate(_root, entryKey));
        Assert.True(ex.Message.Contains("上级目录") || ex.Message.Contains("超出目标目录"),
            $"异常信息必须指出上级目录或超出目标目录，实际为：{ex.Message}");
    }

    [Theory]
    [InlineData("C:/file.txt")]
    [InlineData("c:\\windows\\system32\\calc.exe")]
    [InlineData("D:file.txt")]
    [InlineData("/file.txt")]
    [InlineData("\\file.txt")]
    [InlineData("\\\\server\\share\\file.txt")]
    [InlineData("//server/share/file.txt")]
    [InlineData("\\\\?\\C:\\file.txt")]
    [InlineData("\\\\.\\COM1")]
    [InlineData("CON:")]
    [InlineData("sub:dir/file.txt")]
    [InlineData("file.txt:stream")]
    [InlineData("dir/file.txt::$DATA")]
    public void Validate_RootedDriveUNCAndDevicePaths_ThrowsIOException(string entryKey)
    {
        var ex = Assert.Throws<IOException>(() => InvokeValidate(_root, entryKey));
        Assert.True(
            ex.Message.Contains("绝对路径") ||
            ex.Message.Contains("设备路径") ||
            ex.Message.Contains("无效的 Windows 文件名") ||
            ex.Message.Contains("超出目标目录"),
            $"异常信息必须指明路径违规，实际为：{ex.Message}");
    }

    [Theory]
    // CON
    [InlineData("CON")]
    [InlineData("con")]
    [InlineData("Con")]
    [InlineData("CON.txt")]
    [InlineData("con.tar.gz")]
    // PRN
    [InlineData("PRN")]
    [InlineData("prn")]
    [InlineData("PRN.dat")]
    // AUX
    [InlineData("AUX")]
    [InlineData("aux")]
    [InlineData("Aux.log")]
    // NUL
    [InlineData("NUL")]
    [InlineData("nul")]
    [InlineData("nul.bin")]
    // COM1..9
    [InlineData("COM1")]
    [InlineData("com1")]
    [InlineData("com1.txt")]
    [InlineData("COM5.log")]
    [InlineData("COM9")]
    [InlineData("com9.dat")]
    // LPT1..9
    [InlineData("LPT1")]
    [InlineData("lpt1")]
    [InlineData("lpt1.txt")]
    [InlineData("LPT4.doc")]
    [InlineData("LPT9")]
    [InlineData("lpt9.bin")]
    // 子目录中的保留设备
    [InlineData("nested/sub/CON")]
    [InlineData("nested/AUX.txt")]
    [InlineData("folder/COM2.bin")]
    [InlineData("folder/lpt3.log")]
    [InlineData("dir/con/file.txt")]
    public void Validate_ReservedDeviceNames_ThrowsIOException(string entryKey)
    {
        var ex = Assert.Throws<IOException>(() => InvokeValidate(_root, entryKey));
        Assert.Contains("无效的 Windows 文件名", ex.Message);
    }

    [Theory]
    [InlineData("file.txt ")]
    [InlineData("file.txt.")]
    [InlineData("folder /file.txt")]
    [InlineData("folder./file.txt")]
    [InlineData("a/b/c. /d.txt")]
    [InlineData("trailing_space ")]
    [InlineData("trailing_dot.")]
    [InlineData("sub/dir./")]
    [InlineData("sub/dir /")]
    [InlineData("nested/dots.../")]
    public void Validate_TrailingSpacesOrDots_ThrowsIOException(string entryKey)
    {
        var ex = Assert.Throws<IOException>(() => InvokeValidate(_root, entryKey));
        Assert.Contains("无效的 Windows 文件名", ex.Message);
    }

    [Theory]
    // Windows 非法字符: " < > | * ?
    [InlineData("file<name.txt")]
    [InlineData("file>name.txt")]
    [InlineData("file|name.txt")]
    [InlineData("file*name.txt")]
    [InlineData("file?name.txt")]
    [InlineData("file\"name.txt")]
    [InlineData("dir/file<test.txt")]
    [InlineData("nested/pipe|dir/test.txt")]
    // ASCII 控制字符 (< 32)
    [InlineData("file\0name.txt")]
    [InlineData("file\x01name.txt")]
    [InlineData("file\x08name.txt")]
    [InlineData("file\tname.txt")]
    [InlineData("file\nname.txt")]
    [InlineData("file\rname.txt")]
    [InlineData("file\x1bname.txt")]
    [InlineData("file\x1fname.txt")]
    public void Validate_ControlCharactersAndInvalidWindowsChars_ThrowsIOException(string entryKey)
    {
        var ex = Assert.Throws<IOException>(() => InvokeValidate(_root, entryKey));
        Assert.Contains("无效的 Windows 文件名", ex.Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("   ")]
    [InlineData("\t")]
    [InlineData("\r\n")]
    public void Validate_NullOrWhitespaceEntryKey_ThrowsIOException(string? entryKey)
    {
        var ex = Assert.Throws<IOException>(() => InvokeValidate(_root, entryKey));
        Assert.Contains("空文件名", ex.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("link_target")]
    [InlineData("/target/path")]
    [InlineData("../outside")]
    public void Validate_NonNullLinkTarget_ThrowsIOException(string linkTarget)
    {
        var ex = Assert.Throws<IOException>(() => InvokeValidate(_root, "valid_entry.txt", linkTarget));
        Assert.Contains("链接条目", ex.Message);
    }

    [Fact]
    public void Validate_SamePrefixSiblingDirectoryEscape_ThrowsIOException()
    {
        // 目标目录为 dest，攻击者尝试利用同名前缀的 dest_sibling 逃逸
        var baseDir = Path.Combine(_root, "prefix_boundary");
        var targetRoot = Path.Combine(baseDir, "dest");
        var siblingDir = Path.Combine(baseDir, "dest_sibling");
        Directory.CreateDirectory(targetRoot);
        Directory.CreateDirectory(siblingDir);

        var ex = Assert.Throws<IOException>(() =>
            InvokeValidate(targetRoot, "../dest_sibling/payload.txt"));

        Assert.True(
            ex.Message.Contains("上级目录") || ex.Message.Contains("超出目标目录"),
            $"同前缀兄弟目录逃逸必须被拦截，实际消息：{ex.Message}");
    }

    // ────────────────────────────── 3. 动态 Junction 突变与祖先检查安全测试 ──────────────────────────────

    [Fact]
    public void Validate_DynamicDirectorySwappedToJunction_ThrowsIOExceptionOnSecondValidation()
    {
        if (!OperatingSystem.IsWindows())
            Assert.Fail("动态 Junction 回归测试为 Windows NTFS 限定覆盖，不能跳过 Windows 安全测试。");

        var testRoot = Path.Combine(_root, "junction_escape_root");
        Directory.CreateDirectory(testRoot);

        var normalSub = Path.Combine(testRoot, "normal_sub");
        Directory.CreateDirectory(normalSub);

        const string entryKey = "normal_sub/payload.txt";

        // 1. 初始为普通物理目录，校验应当顺利通过
        InvokeValidate(testRoot, entryKey);

        // 2. 动态突变：删除空普通目录并创建指向外部目录的 Junction
        Directory.Delete(normalSub, recursive: false);
        CreateJunction(normalSub, _outsideDir);

        // 3. 再次校验必须立即拒绝，严禁缓存旧的安全属性
        var ex = Assert.Throws<IOException>(() => InvokeValidate(testRoot, entryKey));
        Assert.Contains("目录链接", ex.Message);

        // 4. 验证外部目标哨兵未受损
        Assert.Equal(_sentinelHash, ComputeSha256(_sentinelFile));
    }

    [Fact]
    public void Validate_DeepAncestorSwappedToJunction_ThrowsIOException()
    {
        if (!OperatingSystem.IsWindows())
            Assert.Fail("深层祖先 Junction 测试为 Windows NTFS 限定覆盖，不能跳过 Windows 安全测试。");

        var testRoot = Path.Combine(_root, "deep_junction_root");
        Directory.CreateDirectory(testRoot);

        var topDir = Path.Combine(testRoot, "top_link");
        CreateJunction(topDir, _outsideDir);

        // top_link 已经是 Junction，校验未落盘的多层深层子路径 top_link/sub/nested/file.txt
        const string deepKey = "top_link/sub/nested/file.txt";

        var ex = Assert.Throws<IOException>(() => InvokeValidate(testRoot, deepKey));
        Assert.Contains("目录链接", ex.Message);
        Assert.Equal(_sentinelHash, ComputeSha256(_sentinelFile));
    }

    private void CreateJunction(string linkPath, string targetPath)
    {
        if (!OperatingSystem.IsWindows())
            Assert.Fail("Junction 创建限定在 Windows NTFS 环境。");
        var ownedPrefix = Path.GetFullPath(_root) + Path.DirectorySeparatorChar;
        if (!Path.GetFullPath(linkPath).StartsWith(ownedPrefix, StringComparison.OrdinalIgnoreCase) ||
            !Path.GetFullPath(targetPath).StartsWith(ownedPrefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Junction与目标必须属于当前测试目录。");
        _createdJunctions.Add(linkPath);

        var psi = new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/c mklink /J \"{linkPath}\" \"{targetPath}\"",
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException("无法启动 cmd.exe 子进程。");

        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();

        if (!process.WaitForExit(30000))
        {
            process.Kill();
            throw new InvalidOperationException("创建 Junction 命令超时 (>30s)。");
        }

        var stdout = stdoutTask.GetAwaiter().GetResult();
        var stderr = stderrTask.GetAwaiter().GetResult();
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"创建 Junction 失败 (ExitCode={process.ExitCode}): {stderr}\n{stdout}");

        if (!Directory.Exists(linkPath))
            Assert.Fail($"cmd.exe 执行成功但 Junction 未生成: {linkPath}");

        Assert.True((File.GetAttributes(linkPath) & FileAttributes.ReparsePoint) != 0,
            "创建的目录链接必须具有 ReparsePoint 属性。");
    }

    private static string ComputeSha256(string filePath)
    {
        using var stream = File.OpenRead(filePath);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }
}

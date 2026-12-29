using System;
using System.Collections.Generic;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnZipTool.Core.Exceptions;
using UnZipTool.Core.Models;
using UnZipTool.Core.Services;
using Xunit;

namespace UnZipTool.Tests;

/// <summary>
/// FILEBOX 引擎性能优化回归测试套件。
///
/// 核心原则：
/// 1. 强一致性判据：解压验证必须比对完整相对路径集合及每个文件的 SHA256，严禁仅看文件存在或条目数量。
/// 2. 隔离性：使用专属 GUID 临时目录，Dispose 仅清理该目录，小语料文件名与内容完全确定。
/// 3. 全覆盖：覆盖 6 种主流打包格式往返、空文件、Unicode 文件名、长路径声明、ZIP 重复条目拒绝、
///    AES-256 正确/错误密码、截断与损坏包拒绝、路径遍历与符号链接拒绝、中途取消临时文件清理。
/// 4. 真实性：不伪造不存在的接口，不写永远通过的假测试。
/// </summary>
public sealed class EngineOptimizationRegressionTests : IDisposable
{
    private readonly string _root;
    private readonly ArchiveCreateService _createService = new();
    private readonly ArchiveService _archiveService = new();

    public EngineOptimizationRegressionTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "uzt-engopt-" + Guid.NewGuid().ToString("N"));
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

    private sealed class InlineProgress(Action<double> callback) : IProgress<double>
    {
        public void Report(double value) => callback(value);
    }

    // ────────────────────────────── 辅助方法 ──────────────────────────────

    /// <summary>
    /// 构建固定文件名、确定性内容的小规模测试源目录。
    /// 包含单级文件、深层子目录、纯文本和二进制伪随机数据。
    /// </summary>
    private string CreateDeterministicCorpus(string subFolder = "corpus")
    {
        var dir = Path.Combine(_root, subFolder);
        Directory.CreateDirectory(Path.Combine(dir, "sub_dir"));

        // 固定文件名 1：简单文本
        File.WriteAllText(Path.Combine(dir, "alpha.txt"), "Deterministic Content Alpha: 1234567890\n");

        // 固定文件名 2：二进制伪随机（固定种子 42）
        var binBytes = new byte[1024];
        new Random(42).NextBytes(binBytes);
        File.WriteAllBytes(Path.Combine(dir, "beta.bin"), binBytes);

        // 固定文件名 3：子目录内的文本
        File.WriteAllText(Path.Combine(dir, "sub_dir", "gamma.txt"), "Subdirectory Gamma Entry: ABCDEFGHIJKLMNOPQRSTUVWXYZ\n");

        return dir;
    }

    /// <summary>
    /// 遍历目录计算完整相对路径集合与每个文件的 SHA256 哈希值清单。
    /// 相对路径统一使用正斜杠（/），并按字典序对齐。
    /// </summary>
    private static Dictionary<string, string> ComputeManifest(string directory)
    {
        var manifest = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!Directory.Exists(directory))
        {
            return manifest;
        }

        var files = Directory.GetFiles(directory, "*", SearchOption.AllDirectories);
        foreach (var file in files)
        {
            var relativePath = Path.GetRelativePath(directory, file).Replace('\\', '/');
            using var stream = File.OpenRead(file);
            var hashBytes = SHA256.HashData(stream);
            var hashHex = Convert.ToHexString(hashBytes).ToLowerInvariant();
            manifest[relativePath] = hashHex;
        }

        return manifest;
    }

    /// <summary>
    /// 强断言：相对路径集合必须 1:1 完全对齐，且每个文件的 SHA256 必须完全一致。
    /// </summary>
    private static void AssertManifestsMatch(
        IReadOnlyDictionary<string, string> expected,
        IReadOnlyDictionary<string, string> actual)
    {
        // 1. 相对路径集合完整一致（不能多一个文件，也不能少一个文件）
        Assert.Equal(
            expected.Keys.OrderBy(k => k, StringComparer.Ordinal),
            actual.Keys.OrderBy(k => k, StringComparer.Ordinal));

        // 2. 每个文件的 SHA256 逐一强一致校验
        foreach (var (path, expectedHash) in expected)
        {
            Assert.True(actual.TryGetValue(path, out var actualHash), $"解压结果缺少文件: {path}");
            Assert.Equal(expectedHash, actualHash);
        }
    }

    // ──────────────────────── 1. 各格式往返完整性 ────────────────────────

    [Theory]
    [InlineData(ArchiveWriteFormat.Zip)]
    [InlineData(ArchiveWriteFormat.Tar)]
    [InlineData(ArchiveWriteFormat.TarGz)]
    [InlineData(ArchiveWriteFormat.TarBz2)]
    [InlineData(ArchiveWriteFormat.SevenZip)]
    public async Task Roundtrip_MultiFileFormats_PreservesFullManifestAndSha256(ArchiveWriteFormat format)
    {
        var corpus = CreateDeterministicCorpus($"corpus_{format}");
        var expected = ComputeManifest(corpus);

        var ext = ArchiveWriteFormats.Extension(format);
        var archivePath = Path.Combine(_root, $"packed_{format}{ext}");
        var extractPath = Path.Combine(_root, $"extract_{format}");

        var createResult = await _createService.CreateAsync(new ArchiveCreateOptions(
            [corpus],
            archivePath,
            Format: format,
            IncludeRootFolder: false));

        Assert.True(File.Exists(archivePath), $"{format} 未生成输出归档文件");
        Assert.Equal(expected.Count, createResult.EntryCount);
        Assert.True(createResult.ArchiveBytes > 0);

        await _archiveService.ExtractToDirectoryAsync(archivePath, extractPath);

        var actual = ComputeManifest(extractPath);
        AssertManifestsMatch(expected, actual);
    }

    [Fact]
    public async Task Roundtrip_GzSingleFile_PreservesManifestAndSha256()
    {
        var singleDir = Path.Combine(_root, "corpus_gz");
        Directory.CreateDirectory(singleDir);
        var singleFile = Path.Combine(singleDir, "deterministic_single.txt");
        File.WriteAllText(singleFile, "Single GZ deterministic payload: 9876543210\n");

        var expected = ComputeManifest(singleDir);

        var archivePath = Path.Combine(_root, "single_output.gz");
        var extractPath = Path.Combine(_root, "extract_gz");

        var createResult = await _createService.CreateAsync(new ArchiveCreateOptions(
            [singleFile],
            archivePath,
            Format: ArchiveWriteFormat.Gz));

        Assert.True(File.Exists(archivePath), "GZ 未生成输出文件");
        Assert.Equal(1, createResult.EntryCount);

        await _archiveService.ExtractToDirectoryAsync(archivePath, extractPath);

        var actual = ComputeManifest(extractPath);
        AssertManifestsMatch(expected, actual);
    }

    // ──────────────────────── 2. 空文件往返 ────────────────────────

    [Theory]
    [InlineData(ArchiveWriteFormat.Zip)]
    [InlineData(ArchiveWriteFormat.Tar)]
    [InlineData(ArchiveWriteFormat.TarGz)]
    [InlineData(ArchiveWriteFormat.TarBz2)]
    [InlineData(ArchiveWriteFormat.SevenZip)]
    public async Task Roundtrip_EmptyFiles_PreservesZeroLengthAndEmptySha256(ArchiveWriteFormat format)
    {
        var corpus = Path.Combine(_root, "corpus_empty");
        Directory.CreateDirectory(corpus);

        var emptyFile = Path.Combine(corpus, "empty.dat");
        File.WriteAllBytes(emptyFile, []);

        var normalFile = Path.Combine(corpus, "normal.txt");
        File.WriteAllText(normalFile, "Non-empty content.\n");

        var expected = ComputeManifest(corpus);
        Assert.Equal("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", expected["empty.dat"]);

        var archivePath = Path.Combine(_root, "empty_roundtrip" + ArchiveWriteFormats.Extension(format));
        var extractPath = Path.Combine(_root, "extract_empty");

        await _createService.CreateAsync(new ArchiveCreateOptions(
            [corpus],
            archivePath,
            Format: format,
            IncludeRootFolder: false));

        await _archiveService.ExtractToDirectoryAsync(archivePath, extractPath);

        var actual = ComputeManifest(extractPath);
        AssertManifestsMatch(expected, actual);
        Assert.Equal(0, new FileInfo(Path.Combine(extractPath, "empty.dat")).Length);
    }

    // ──────────────────────── 3. Unicode 文件名 ────────────────────────

    [Theory]
    [InlineData(ArchiveWriteFormat.Zip)]
    [InlineData(ArchiveWriteFormat.Tar)]
    [InlineData(ArchiveWriteFormat.TarGz)]
    [InlineData(ArchiveWriteFormat.TarBz2)]
    [InlineData(ArchiveWriteFormat.SevenZip)]
    public async Task Roundtrip_UnicodeFilenames_PreservesFullManifestAndSha256(ArchiveWriteFormat format)
    {
        var corpus = Path.Combine(_root, "corpus_unicode");
        var subDir = Path.Combine(corpus, "目录_📂_folder");
        Directory.CreateDirectory(subDir);

        File.WriteAllText(Path.Combine(corpus, "中文测试文档_🎉.txt"), "Unicode Chinese & Emoji\n");
        File.WriteAllText(Path.Combine(corpus, "αβγ_привет_日本語.dat"), "Multilingual symbols and characters\n");
        File.WriteAllText(Path.Combine(subDir, "내부_문서_space name.txt"), "Nested Korean with space\n");

        var expected = ComputeManifest(corpus);

        var archivePath = Path.Combine(_root, "unicode" + ArchiveWriteFormats.Extension(format));
        var extractPath = Path.Combine(_root, "extract_unicode");

        await _createService.CreateAsync(new ArchiveCreateOptions(
            [corpus],
            archivePath,
            Format: format,
            IncludeRootFolder: false));

        await _archiveService.ExtractToDirectoryAsync(archivePath, extractPath);

        var actual = ComputeManifest(extractPath);
        AssertManifestsMatch(expected, actual);
    }

    // ──────────────────────── 4. 超过 260 字符路径 ────────────────────────

    [Fact]
    public async Task LongPath_Exceeding260Chars_Roundtrips()
    {
        var corpus = Path.Combine(_root, "corpus_longpath");
        var segment = "sub_directory_segment_with_many_characters_0123456789";
        var nestedDir = Path.Combine(corpus, segment, segment, segment, segment);
        var longFilePath = Path.Combine(nestedDir, "very_long_named_deterministic_payload_file_0123456789.txt");
        Assert.True(longFilePath.Length > 260);
        try
        {
            Directory.CreateDirectory(nestedDir);
            File.WriteAllText(longFilePath, "Long path payload over 260 characters\n");
        }
        catch (PathTooLongException ex)
        {
            // A platform limitation is an explicit failure, never a passing assertion.
            throw new InvalidOperationException("Platform cannot create the long-path corpus; long-path coverage is unavailable, not passed.", ex);
        }
        var expected = ComputeManifest(corpus);
        var archivePath = Path.Combine(_root, "longpath.zip");
        var extractPath = Path.Combine(_root, "extract_longpath");
        await _createService.CreateAsync(new ArchiveCreateOptions([corpus], archivePath,
            Format: ArchiveWriteFormat.Zip, IncludeRootFolder: false));
        await _archiveService.ExtractToDirectoryAsync(archivePath, extractPath);
        AssertManifestsMatch(expected, ComputeManifest(extractPath));
    }
    // ──────────────────────── 5. ZIP 重复条目拒绝语义 ────────────────────────

    [Fact]
    public async Task Zip_DuplicateEntries_RejectsAmbiguityAndPreservesBothSourcePayloads()
    {
        var archivePath = Path.Combine(_root, "duplicate_entries.zip");
        const string entryName = "duplicate.txt";
        const string firstContent = "Initial first content that should be overwritten";
        const string secondContent = "Final second content that overwrites the earlier entry";

        using (var zip = ZipFile.Open(archivePath, ZipArchiveMode.Create))
        {
            using (var writer1 = new StreamWriter(zip.CreateEntry(entryName).Open()))
            {
                writer1.Write(firstContent);
            }
            using (var writer2 = new StreamWriter(zip.CreateEntry(entryName).Open()))
            {
                writer2.Write(secondContent);
            }
        }

        var extractPath = Path.Combine(_root, "extract_duplicate");
        var before = File.ReadAllBytes(archivePath);
        var conflict = await Assert.ThrowsAsync<ArchiveEntryConflictException>(() =>
            _archiveService.ExtractToDirectoryAsync(archivePath, extractPath));
        Assert.Contains("冲突", conflict.Message);
        Assert.Empty(ComputeManifest(extractPath));
        Assert.Equal(before, File.ReadAllBytes(archivePath));

        using var original = ZipFile.OpenRead(archivePath);
        Assert.Equal(2, original.Entries.Count);
        var contents = new[] { firstContent, secondContent };
        for (var i = 0; i < contents.Length; i++)
        {
            var entry = original.Entries[i];
            Assert.Equal(entryName, entry.FullName);
            using var data = entry.Open();
            Assert.Equal(SHA256.HashData(Encoding.UTF8.GetBytes(contents[i])), SHA256.HashData(data));
        }
    }

    // ──────────────────────── 6. AES-256 ZIP 密码 ────────────────────────

    [Fact]
    public async Task AesZip_CorrectPassword_RoundtripsFullManifestAndSha256()
    {
        var corpus = CreateDeterministicCorpus("corpus_aes_correct");
        var expected = ComputeManifest(corpus);

        var archivePath = Path.Combine(_root, "encrypted_aes_correct.zip");
        var extractPath = Path.Combine(_root, "extract_aes_correct");
        const string password = "Deterministic-Password-123!";

        var createResult = await _createService.CreateAsync(new ArchiveCreateOptions(
            [corpus],
            archivePath,
            Format: ArchiveWriteFormat.Zip,
            IncludeRootFolder: false,
            Password: password));

        Assert.True(File.Exists(archivePath));
        Assert.Equal(expected.Count, createResult.EntryCount);

        await _archiveService.ExtractToDirectoryAsync(archivePath, extractPath, password: password);

        var actual = ComputeManifest(extractPath);
        AssertManifestsMatch(expected, actual);
    }

    [Fact]
    public async Task AesZip_WrongOrMissingPassword_IsRejectedAndDoesNotLeakOutput()
    {
        var corpus = CreateDeterministicCorpus("corpus_aes_wrong");
        var archivePath = Path.Combine(_root, "encrypted_aes_wrong.zip");
        var extractWrongPath = Path.Combine(_root, "extract_aes_wrong");
        var extractNullPath = Path.Combine(_root, "extract_aes_null");
        const string password = "Deterministic-Password-123!";

        await _createService.CreateAsync(new ArchiveCreateOptions(
            [corpus],
            archivePath,
            Format: ArchiveWriteFormat.Zip,
            IncludeRootFolder: false,
            Password: password));

        // 1. 错误密码拒绝
        var wrongEx = await Record.ExceptionAsync(() =>
            _archiveService.ExtractToDirectoryAsync(archivePath, extractWrongPath, password: "IncorrectPassword-999!"));
        Assert.NotNull(wrongEx);
        Assert.IsAssignableFrom<ArchiveServiceException>(wrongEx);
        Assert.True(wrongEx is ArchiveEncryptedException or CorruptedArchiveException,
            $"预期为密码异常或损坏异常，实际为: {wrongEx.GetType().Name}");

        if (Directory.Exists(extractWrongPath))
        {
            var files = Directory.GetFiles(extractWrongPath, "*", SearchOption.AllDirectories);
            Assert.Empty(files);
        }

        // 2. 缺失密码（null）拒绝
        var nullEx = await Record.ExceptionAsync(() =>
            _archiveService.ExtractToDirectoryAsync(archivePath, extractNullPath, password: null));
        Assert.NotNull(nullEx);
        Assert.IsAssignableFrom<ArchiveServiceException>(nullEx);
        Assert.True(nullEx is ArchiveEncryptedException or CorruptedArchiveException,
            $"预期为密码异常或损坏异常，实际为: {nullEx.GetType().Name}");

        if (Directory.Exists(extractNullPath))
        {
            var files = Directory.GetFiles(extractNullPath, "*", SearchOption.AllDirectories);
            Assert.Empty(files);
        }
    }

    // ──────────────────────── 7. ZIP 截断与损坏 ────────────────────────

    [Fact]
    public async Task Zip_TruncatedFile_ThrowsCorruptedArchiveException()
    {
        var corpus = CreateDeterministicCorpus("corpus_trunc");
        var archivePath = Path.Combine(_root, "source_valid.zip");

        await _createService.CreateAsync(new ArchiveCreateOptions(
            [corpus],
            archivePath,
            Format: ArchiveWriteFormat.Zip,
            IncludeRootFolder: false));

        var bytes = File.ReadAllBytes(archivePath);
        var truncatedPath = Path.Combine(_root, "truncated.zip");
        // 截断至一半体积
        File.WriteAllBytes(truncatedPath, bytes[..(bytes.Length / 2)]);

        // 1. 打开归档检查报错文案与类型
        var openEx = Record.Exception(() => _archiveService.OpenArchive(truncatedPath));
        Assert.NotNull(openEx);
        Assert.IsAssignableFrom<ArchiveServiceException>(openEx);
        Assert.False(openEx is UnsupportedFormatException, "截断的 ZIP 不能误报为格式不支持");
        Assert.IsType<CorruptedArchiveException>(openEx);

        // 2. 解压路径检查报错与无残留
        var extractPath = Path.Combine(_root, "extract_truncated");
        var extractEx = await Record.ExceptionAsync(() =>
            _archiveService.ExtractToDirectoryAsync(truncatedPath, extractPath));
        Assert.NotNull(extractEx);
        Assert.IsAssignableFrom<ArchiveServiceException>(extractEx);
        Assert.False(extractEx is UnsupportedFormatException, "解压截断的 ZIP 不能误报为格式不支持");
        Assert.IsType<CorruptedArchiveException>(extractEx);
    }

    [Fact]
    public async Task Zip_CorruptedCentralDirectory_ThrowsCorruptedArchiveException()
    {
        var corpus = CreateDeterministicCorpus("corpus_bad_cd");
        var archivePath = Path.Combine(_root, "source_for_cd.zip");

        await _createService.CreateAsync(new ArchiveCreateOptions(
            [corpus],
            archivePath,
            Format: ArchiveWriteFormat.Zip,
            IncludeRootFolder: false));

        var bytes = File.ReadAllBytes(archivePath);
        var brokenPath = Path.Combine(_root, "broken_central_dir.zip");
        // 破坏末尾 22 字节（End of Central Directory 记录）
        for (var i = bytes.Length - 22; i < bytes.Length; i++)
        {
            bytes[i] = 0xFF;
        }
        File.WriteAllBytes(brokenPath, bytes);

        var openEx = Record.Exception(() => _archiveService.OpenArchive(brokenPath));
        Assert.NotNull(openEx);
        Assert.IsAssignableFrom<ArchiveServiceException>(openEx);
        Assert.False(openEx is UnsupportedFormatException, "损坏的 ZIP 不能误报为格式不支持");
        Assert.IsType<CorruptedArchiveException>(openEx);

        var extractPath = Path.Combine(_root, "extract_bad_cd");
        var extractEx = await Record.ExceptionAsync(() =>
            _archiveService.ExtractToDirectoryAsync(brokenPath, extractPath));
        Assert.NotNull(extractEx);
        Assert.IsAssignableFrom<ArchiveServiceException>(extractEx);
        Assert.False(extractEx is UnsupportedFormatException, "损坏的 ZIP 不能误报为格式不支持");
        Assert.IsType<CorruptedArchiveException>(extractEx);
    }

    // ──────────────────────── 8. 路径穿越与恶意条目拦截 ────────────────────────

    [Theory]
    [InlineData("../outside.txt")]
    [InlineData("..\\outside.txt")]
    [InlineData("nested/../../outside.txt")]
    [InlineData("nested\\..\\..\\outside.txt")]
    [InlineData("C:/outside.txt")]
    [InlineData("C:\\outside.txt")]
    [InlineData("D:outside.txt")]
    [InlineData("\\\\server\\share\\evil.txt")]
    [InlineData("//server/share/evil.txt")]
    [InlineData("/abs_unix.txt")]
    public async Task MaliciousZipEntries_AreRejectedWithoutWriting(string entryKey)
    {
        entryKey = entryKey.Replace("outside.txt", "outside-" + Path.GetFileName(_root) + ".txt").Replace("evil.txt", "evil-" + Path.GetFileName(_root) + ".txt").Replace("abs_unix.txt", "abs-" + Path.GetFileName(_root) + ".txt");
        var archivePath = Path.Combine(_root, "malicious_entry.zip");
        using (var zip = ZipFile.Open(archivePath, ZipArchiveMode.Create))
        {
            using var writer = new StreamWriter(zip.CreateEntry(entryKey).Open());
            writer.Write("attack_payload");
        }

        var destination = Path.Combine(_root, "destination_safe");
        var ex = await Assert.ThrowsAsync<CorruptedArchiveException>(() =>
            _archiveService.ExtractToDirectoryAsync(archivePath, destination));

        Assert.NotNull(ex);
        Assert.Contains("已停止解压", ex.InnerException?.Message ?? string.Empty);
        Assert.False(File.Exists(Path.Combine(_root, "outside.txt")));
        if (Directory.Exists(destination))
        {
            Assert.Empty(Directory.GetFiles(destination, "*", SearchOption.AllDirectories));
        }
    }

    [Fact]
    public async Task MaliciousTar_SymbolicLinkEntry_IsRejected()
    {
        var archivePath = Path.Combine(_root, "symlink.tar");
        using (var output = File.Create(archivePath))
        using (var writer = new TarWriter(output))
        {
            writer.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, "evil_symlink")
            {
                LinkName = "../target_outside.txt"
            });
        }

        var destination = Path.Combine(_root, "output_tar_symlink");
        await Assert.ThrowsAsync<CorruptedArchiveException>(() =>
            _archiveService.ExtractToDirectoryAsync(archivePath, destination));

        Assert.False(File.Exists(Path.Combine(_root, "target_outside.txt")));
        if (Directory.Exists(destination))
        {
            Assert.Empty(Directory.GetFiles(destination, "*", SearchOption.AllDirectories));
        }
    }

    // ──────────────────────── 9. 取消后临时文件清理 ────────────────────────

    [Fact]
    public async Task Cancellation_Compression_CleansUpTemporaryOutputFiles()
    {
        var corpus = CreateDeterministicCorpus("corpus_cancel");
        var destination = Path.Combine(_root, "cancelled_archive.zip");

        // 1. 预先取消的 Token
        using var ctsPre = new CancellationTokenSource();
        ctsPre.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            _createService.CreateAsync(new ArchiveCreateOptions(
                [corpus],
                destination,
                Format: ArchiveWriteFormat.Zip),
                cancellationToken: ctsPre.Token));

        Assert.False(File.Exists(destination), "取消后目标文件不应存在");
        Assert.False(File.Exists(destination + ".part"), "取消后临时 .part 文件不应存在");

        // 2. 进度回调中途取消
        var destProgress = Path.Combine(_root, "cancelled_progress.zip");
        using var ctsMid = new CancellationTokenSource();
        var observedCancellationPoint = false;
        var progress = new InlineProgress(value =>
        {
            if (value > 0 && value < 100) { observedCancellationPoint = true; ctsMid.Cancel(); }
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            _createService.CreateAsync(new ArchiveCreateOptions(
                [corpus],
                destProgress,
                Format: ArchiveWriteFormat.Zip),
                progress: progress,
                cancellationToken: ctsMid.Token));

        Assert.True(observedCancellationPoint, "The cancellation callback must actually run during the operation.");
        Assert.False(File.Exists(destProgress), "进度中途取消后目标文件不应存在");
        Assert.False(File.Exists(destProgress + ".part"), "进度中途取消后临时 .part 文件不应存在");
        var remainingParts = Directory.GetFiles(_root, "*.part", SearchOption.AllDirectories);
        Assert.Empty(remainingParts);
    }
}

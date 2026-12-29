using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnZipTool.App;
using Xunit;

namespace UnZipTool.Tests;

/// <summary>
/// 右键解压加密的 ZIP 只需要密码框。使用真实 ArchiveService 验证首次输入、
/// 密码错误后的重试和取消。先将合成的 AES-256 样本复制到独立临时目录，
/// 与 <see cref="EncryptedZipExtractionTests"/> 使用相同的公开测试数据。
/// </summary>
public sealed class HeadlessExtractPasswordTests : IDisposable
{
    /// <summary>夹具的密码。</summary>
    private const string FixturePassword = "UnZipToolFixture";

    private const int ExpectedFileCount = 3;

    /// <summary>每个条目 40 行，每行 45 字节。</summary>
    private const int ExpectedFileSize = 1800;

    private readonly string _directory;
    private readonly string _archivePath;

    public HeadlessExtractPasswordTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "uzt-headless-pwd-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);

        // 用夹具的副本：RunExtract 会把输出目录开在压缩包旁边，
        // 直接对仓库 / bin 里的夹具解压会污染测试输出目录，也可能和并发用例打架。
        _archivePath = Path.Combine(_directory, "encrypted-aes.zip");
        File.Copy(FixturePath, _archivePath);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_directory))
            {
                Directory.Delete(_directory, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 临时目录清理失败不影响测试结论
        }
    }

    private static string FixturePath =>
        Path.Combine(AppContext.BaseDirectory, "Fixtures", "encrypted-aes.zip");

    /// <summary>RunExtract 约定的输出目录：压缩包同目录下的「包名_解压后」。</summary>
    private string OutputDirectory => Path.Combine(_directory, "encrypted-aes_解压后");

    /// <summary>记录每次被问到时的参数，并按脚本返回密码。</summary>
    private sealed class FakePasswordProvider : IArchivePasswordProvider
    {
        private readonly Queue<string?> _answers;

        public FakePasswordProvider(params string?[] answers) => _answers = new Queue<string?>(answers);

        public List<(string Path, bool IsRetry)> Calls { get; } = [];

        public string? RequestPassword(string archivePath, bool isRetry)
        {
            Calls.Add((archivePath, isRetry));
            return _answers.Count > 0 ? _answers.Dequeue() : null;
        }
    }

    // ═════════════ 基本校验 ═════════════

    [Fact]
    public void 加密夹具存在()
    {
        Assert.True(
            File.Exists(FixturePath),
            $"测试夹具缺失：{FixturePath}。它应当由 Tests.csproj 的 Content 项复制到输出目录。");
    }

    // ═════════════ 正确密码 ═════════════

    [Fact]
    public void 首次失败后请求密码_输入正确则解出全部内容()
    {
        var provider = new FakePasswordProvider(FixturePassword);

        var code = HeadlessCommands.RunExtract(
            _archivePath, noOpen: true, quiet: false, passwordProvider: provider);

        Assert.Equal(HeadlessCommands.ExtractExitCode.Success, code);

        // 第一次尝试没有密码 → 只问一次
        var call = Assert.Single(provider.Calls);
        Assert.Equal(_archivePath, call.Path);
        Assert.False(call.IsRetry);

        AssertFixtureExtracted();
    }

    // ═════════════ 错误密码重试 ═════════════

    [Fact]
    public void 密码输错后以重试标记再问_拿到正确密码后成功()
    {
        var provider = new FakePasswordProvider("错的密码", FixturePassword);

        var code = HeadlessCommands.RunExtract(
            _archivePath, noOpen: true, quiet: false, passwordProvider: provider);

        Assert.Equal(HeadlessCommands.ExtractExitCode.Success, code);

        Assert.Equal(2, provider.Calls.Count);

        // 第一次用户根本还没输过，不能说"密码不正确"
        Assert.False(provider.Calls[0].IsRetry);

        // 输错过一次之后，这一次才是重试
        Assert.True(provider.Calls[1].IsRetry);

        AssertFixtureExtracted();
    }

    // ═════════════ 用户取消 ═════════════

    [Fact]
    public void 用户取消返回明确非零且不产出完整结果()
    {
        var provider = new FakePasswordProvider((string?)null);

        var code = HeadlessCommands.RunExtract(
            _archivePath, noOpen: true, quiet: false, passwordProvider: provider);

        Assert.Equal(HeadlessCommands.ExtractExitCode.PasswordCancelled, code);
        Assert.NotEqual(0, code);

        var call = Assert.Single(provider.Calls);
        Assert.False(call.IsRetry);

        // 不解出完整结果即可 —— 不苛求"一个临时文件都没有"：
        // 底层在解密失败时留下什么由 SharpCompress 决定，不是本功能要守的约定。
        Assert.False(IsFullyExtracted());
    }

    // ═════════════ quiet 永不询问 ═════════════

    [Fact]
    public void quiet模式即使传入密码入口也绝不调用()
    {
        // 计划任务 / 脚本路径：不能弹窗，也不能在没有交互的情况下干等
        var provider = new FakePasswordProvider(FixturePassword);

        var code = HeadlessCommands.RunExtract(
            _archivePath, noOpen: true, quiet: true, passwordProvider: provider);

        Assert.Equal(HeadlessCommands.ExtractExitCode.PasswordUnavailable, code);
        Assert.NotEqual(0, code);
        Assert.Empty(provider.Calls);
        Assert.False(IsFullyExtracted());
    }

    // ═════════════ 断言辅助 ═════════════

    private string[] ExtractedFiles() =>
        Directory.Exists(OutputDirectory)
            ? Directory.GetFiles(OutputDirectory, "*", SearchOption.AllDirectories)
            : [];

    /// <summary>三个条目是否都已按夹具内容完整解出。</summary>
    private bool IsFullyExtracted()
    {
        for (var i = 0; i < ExpectedFileCount; i++)
        {
            var path = Path.Combine(OutputDirectory, $"entry{i}.txt");

            if (!File.Exists(path) || !File.ReadAllBytes(path).SequenceEqual(BuildExpectedContent(i)))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>三个条目一个都不能少，且逐字节等于夹具内容。</summary>
    private void AssertFixtureExtracted()
    {
        var extracted = ExtractedFiles().OrderBy(static p => p).ToArray();

        Assert.True(
            extracted.Length == ExpectedFileCount,
            $"应当解出 {ExpectedFileCount} 个文件，实际 {extracted.Length} 个："
            + $"{string.Join(", ", extracted.Select(Path.GetFileName))}。");

        for (var i = 0; i < ExpectedFileCount; i++)
        {
            var path = Path.Combine(OutputDirectory, $"entry{i}.txt");

            Assert.True(File.Exists(path), $"缺少 entry{i}.txt");

            var bytes = File.ReadAllBytes(path);
            Assert.Equal(ExpectedFileSize, bytes.Length);
            Assert.Equal(BuildExpectedContent(i), bytes);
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

using UnZipTool.App;
using UnZipTool.App.ViewModels;
using UnZipTool.Core.Exceptions;
using UnZipTool.Core.Models;
using UnZipTool.Core.Services;

namespace UnZipTool.Tests;

/// <summary>
/// 加密压缩包的密码重试逻辑。
///
/// ## 为什么这段值得单独测
///
/// 底层对「密码错误」和「完全没给密码」抛的是**同一个异常**
/// （<see cref="ArchiveEncryptedException"/>），程序无法预先区分。
/// 于是流程只能是"先试 → 失败就问 → 拿到再试"，而这个循环里有三条容易写错的分支：
///
/// · 用户取消 → 必须返回 false，且不能让异常冒出去把界面变成"失败"
/// · 第一次失败 → 提示语必须说"需要密码"，不能说"密码错误"（用户根本还没输过）
/// · 第二次失败 → 这时才该说"密码不正确"
///
/// 还有一条容易忽略的：**同一个包不该问两遍**（预览、批量解压都会反复碰它）。
/// </summary>
public class ArchivePasswordTests
{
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

    /// <summary>只关心"给什么密码才放行"的假解压服务。</summary>
    private sealed class FakeArchiveService : IArchiveService
    {
        private readonly string _correctPassword;

        public FakeArchiveService(string correctPassword) => _correctPassword = correctPassword;

        /// <summary>每次调用收到的密码，用于验证是否复用了缓存。</summary>
        public List<string?> ReceivedPasswords { get; } = [];

        public bool IsSupportedFile(string filePath) => true;

        public IReadOnlyList<ArchiveEntryInfo> OpenArchive(string path, string? password = null) => [];

        public Task ExtractToDirectoryAsync(
            string archivePath, string destDir, IProgress<double>? progress = null,
            CancellationToken cancellationToken = default, string? password = null)
        {
            ReceivedPasswords.Add(password);

            return password == _correctPassword
                ? Task.CompletedTask
                : Task.FromException(new ArchiveEncryptedException(archivePath));
        }

        public Task ExtractEntryAsync(
            string archivePath, string entryKey, string destFilePath,
            CancellationToken cancellationToken = default, string? password = null)
        {
            ReceivedPasswords.Add(password);

            return password == _correctPassword
                ? Task.CompletedTask
                : Task.FromException(new ArchiveEncryptedException(archivePath));
        }

        public Task ExtractEntriesAsync(
            string archivePath, string destDir, IReadOnlyCollection<string> entryKeys,
            IProgress<double>? progress = null, CancellationToken cancellationToken = default,
            string? password = null)
        {
            ReceivedPasswords.Add(password);

            return password == _correctPassword
                ? Task.CompletedTask
                : Task.FromException(new ArchiveEncryptedException(archivePath));
        }
    }

    private const string ArchivePath = @"C:\下载\加密包.zip";

    private static (MainViewModel Vm, FakeArchiveService Service, FakePasswordProvider Provider) Build(
        string correctPassword, params string?[] answers)
    {
        var service = new FakeArchiveService(correctPassword);
        var provider = new FakePasswordProvider(answers);
        var vm = new MainViewModel(service) { PasswordProvider = provider };

        return (vm, service, provider);
    }

    // ═════════════ 正常路径 ═════════════

    [Fact]
    public async Task 未加密的包不询问密码()
    {
        var (vm, service, provider) = Build(correctPassword: null!);

        var ok = await vm.RunWithPasswordAsync(ArchivePath, p => service.ExtractToDirectoryAsync(ArchivePath, "out", null, default, p));

        Assert.True(ok);
        Assert.Empty(provider.Calls);
        Assert.Equal([null], service.ReceivedPasswords);
    }

    [Fact]
    public async Task 加密包在首次失败后询问密码并用它重试()
    {
        var (vm, service, provider) = Build("test123", "test123");

        var ok = await vm.RunWithPasswordAsync(ArchivePath, p => service.ExtractToDirectoryAsync(ArchivePath, "out", null, default, p));

        Assert.True(ok);
        Assert.Single(provider.Calls);
        // 第一次尝试是"没有密码"，第二次是用户给的那个
        Assert.Equal([null, "test123"], service.ReceivedPasswords);
    }

    // ═════════════ 提示语的关键区别 ═════════════

    [Fact]
    public async Task 第一次询问时标记为非重试()
    {
        // 用户还没输过密码，界面不能说"密码不正确"
        var (vm, service, provider) = Build("test123", "test123");

        await vm.RunWithPasswordAsync(ArchivePath, p => service.ExtractToDirectoryAsync(ArchivePath, "out", null, default, p));

        Assert.False(provider.Calls[0].IsRetry);
    }

    [Fact]
    public async Task 密码错误后再问时标记为重试()
    {
        // 这次才可以理直气壮地说"密码不正确"
        var (vm, service, provider) = Build("正确密码", "错的", "正确密码");

        var ok = await vm.RunWithPasswordAsync(ArchivePath, p => service.ExtractToDirectoryAsync(ArchivePath, "out", null, default, p));

        Assert.True(ok);
        Assert.Equal(2, provider.Calls.Count);
        Assert.False(provider.Calls[0].IsRetry);
        Assert.True(provider.Calls[1].IsRetry);
    }

    // ═════════════ 用户取消 ═════════════

    [Fact]
    public async Task 用户取消时返回false而不是抛异常()
    {
        // 取消是用户的主动选择，界面应当显示"已取消"而不是"解压失败"
        var (vm, service, provider) = Build("test123", (string?)null);

        var ok = await vm.RunWithPasswordAsync(ArchivePath, p => service.ExtractToDirectoryAsync(ArchivePath, "out", null, default, p));

        Assert.False(ok);
        Assert.Single(provider.Calls);
    }

    [Fact]
    public async Task 连续输错后取消_不抛异常()
    {
        var (vm, service, provider) = Build("正确密码", "错的1", "错的2", null);

        var ok = await vm.RunWithPasswordAsync(ArchivePath, p => service.ExtractToDirectoryAsync(ArchivePath, "out", null, default, p));

        Assert.False(ok);
        Assert.Equal(3, provider.Calls.Count);
    }

    // ═════════════ 缓存（同一包不重复问） ═════════════

    [Fact]
    public async Task 同一个包第二次操作不再询问密码()
    {
        // 用户解开加密包后往往接着双击预览包内文件 —— 每次都问一遍很烦人
        var (vm, service, provider) = Build("test123", "test123");

        await vm.RunWithPasswordAsync(ArchivePath, p => service.ExtractToDirectoryAsync(ArchivePath, "out", null, default, p));
        var second = await vm.RunWithPasswordAsync(ArchivePath, p => service.ExtractToDirectoryAsync(ArchivePath, "out", null, default, p));

        Assert.True(second);
        Assert.Single(provider.Calls);                       // 只问过一次
        Assert.Equal([null, "test123", "test123"], service.ReceivedPasswords);   // 第二次直接用缓存
    }

    [Fact]
    public async Task 不同压缩包各自询问()
    {
        var (vm, service, provider) = Build("test123", "test123", "test123");
        const string other = @"C:\下载\另一个加密包.zip";

        await vm.RunWithPasswordAsync(ArchivePath, p => service.ExtractToDirectoryAsync(ArchivePath, "o", null, default, p));
        await vm.RunWithPasswordAsync(other, p => service.ExtractToDirectoryAsync(other, "o", null, default, p));

        Assert.Equal(2, provider.Calls.Count);
        Assert.Equal(ArchivePath, provider.Calls[0].Path);
        Assert.Equal(other, provider.Calls[1].Path);
    }

    [Fact]
    public async Task 路径大小写不同视为同一个包()
    {
        // Windows 路径不区分大小写，不该因为大小写差异再问一遍
        var (vm, service, provider) = Build("test123", "test123");
        const string upper = @"C:\下载\加密包.ZIP";

        await vm.RunWithPasswordAsync(ArchivePath, p => service.ExtractToDirectoryAsync(ArchivePath, "o", null, default, p));
        await vm.RunWithPasswordAsync(upper, p => service.ExtractToDirectoryAsync(upper, "o", null, default, p));

        Assert.Single(provider.Calls);
    }

    // ═════════════ 没有提供者时的退化行为 ═════════════

    [Fact]
    public async Task 没有密码提供者时直接返回false()
    {
        // 无视图环境（单元测试、无界面模式）不该崩，按"用户没提供"处理
        var service = new FakeArchiveService("test123");
        var vm = new MainViewModel(service);   // 不设 PasswordProvider

        var ok = await vm.RunWithPasswordAsync(ArchivePath, p => service.ExtractToDirectoryAsync(ArchivePath, "o", null, default, p));

        Assert.False(ok);
    }
}

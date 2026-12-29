using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using UnZipTool.Core.Exceptions;
using UnZipTool.Core.Services;
using Xunit;

namespace UnZipTool.Tests;

/// <summary>
/// NTFS Junction 真实目录重解析点安全回归测试套件。
/// 验证目标：
/// 1. 输出目录内存在指向外部的 Junction 时，API 预检拦截并保持原子性；
/// 2. 目标根目录本身为 Junction 时，ValidateRoot 在外层抛出 IOException；
/// 3. ArchivePathGuard.Validate 内部防护在目录突变为 Junction 后实时重新校验，禁止缓存路径安全结果。
/// </summary>
public sealed class EngineJunctionRegressionTests : IDisposable
{
    private readonly string _root;
    private readonly string _outsideDir;
    private readonly string _sentinelFile;
    private readonly string _sentinelHash;
    private readonly List<string> _createdJunctions = new();
    private readonly ArchiveService _archiveService = new();

    public EngineJunctionRegressionTests()
    {
        if (!OperatingSystem.IsWindows())
            Assert.Fail("Junction 回归测试为 Windows NTFS 限定覆盖，非 Windows 环境明确失败。");

        var tempPath = Path.GetFullPath(Path.GetTempPath());
        _root = Path.Combine(tempPath, "uzt-junc-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);

        _outsideDir = Path.Combine(_root, "outside");
        Directory.CreateDirectory(_outsideDir);

        _sentinelFile = Path.Combine(_outsideDir, "sentinel.txt");
        File.WriteAllText(_sentinelFile, "OUTSIDE_GUARD_" + Guid.NewGuid().ToString("N"), Encoding.UTF8);
        _sentinelHash = ComputeSha256(_sentinelFile);
    }

    [Fact]
    public async Task Extract_WhenDestinationContainsEscapeJunction_PrecheckRejectsAndPreservesOutside()
    {
        var destDir = Path.Combine(_root, "dest_escape");
        Directory.CreateDirectory(destDir);
        var escapeJunction = Path.Combine(destDir, "escape");
        CreateJunction(escapeJunction, _outsideDir);

        const string benignKey = "benign.txt";
        var zipPath = CreateZip("escape_test.zip",
            (benignKey, "BENIGN_CONTENT"),
            ("escape/payload.txt", "MALICIOUS_PAYLOAD"));

        var ex = await Assert.ThrowsAsync<CorruptedArchiveException>(() =>
            _archiveService.ExtractToDirectoryAsync(zipPath, destDir));

        Assert.NotNull(ex.InnerException);
        var ioEx = Assert.IsType<IOException>(ex.InnerException);
        Assert.Contains("目录链接", ioEx.Message);

        Assert.False(File.Exists(Path.Combine(destDir, benignKey)), "预检失败时前置合法条目绝不应落盘。");
        Assert.False(File.Exists(Path.Combine(_outsideDir, "payload.txt")), "Payload 绝不能逃逸写入外部目录。");
        Assert.Equal(_sentinelHash, ComputeSha256(_sentinelFile));
    }

    [Fact]
    public async Task Extract_WhenDestinationRootIsJunction_ValidateRootThrowsIOExceptionDirectly()
    {
        var destRootJunction = Path.Combine(_root, "dest_root_junc");
        CreateJunction(destRootJunction, _outsideDir);

        var zipPath = CreateZip("root_junc_test.zip", ("payload.txt", "PAYLOAD"));

        var ioEx = await Assert.ThrowsAsync<IOException>(() =>
            _archiveService.ExtractToDirectoryAsync(zipPath, destRootJunction));

        Assert.Contains("目录链接", ioEx.Message);
        Assert.False(File.Exists(Path.Combine(_outsideDir, "payload.txt")));
        Assert.Equal(_sentinelHash, ComputeSha256(_sentinelFile));
    }

    /// <summary>
    /// 内部防护测试（非全流程）：验证 ArchivePathGuard.Validate 不缓存物理路径安全状态。
    /// </summary>
    [Fact]
    public void ArchivePathGuard_WhenNormalDirectoryMutatesToJunction_ThrowsIOExceptionOnSecondValidation()
    {
        var guardType = typeof(ArchiveService).Assembly.GetType("UnZipTool.Core.IO.ArchivePathGuard")
            ?? throw new InvalidOperationException("未找到 ArchivePathGuard 内部类型。");
        var validateMethod = guardType.GetMethod(
            "Validate",
            BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public,
            null,
            new[] { typeof(string), typeof(string), typeof(string) },
            null) ?? throw new InvalidOperationException("未找到 ArchivePathGuard.Validate 方法。");

        var testRoot = Path.Combine(_root, "guard_mutate_root");
        Directory.CreateDirectory(testRoot);
        var mutableDir = Path.Combine(testRoot, "mutable");
        Directory.CreateDirectory(mutableDir);

        // 1. 真实普通目录校验应通过
        validateMethod.Invoke(null, new object?[] { testRoot, "mutable/payload.txt", null });

        // 2. 仅删除空 mutable 目录并替换为指向 outside 的 Junction
        Directory.Delete(mutableDir, recursive: false);
        CreateJunction(mutableDir, _outsideDir);

        // 3. 再次校验必须抛出 IOException，证明未缓存旧安全结果
        var tie = Assert.Throws<TargetInvocationException>(() =>
            validateMethod.Invoke(null, new object?[] { testRoot, "mutable/payload.txt", null }));

        Assert.NotNull(tie.InnerException);
        var ioEx = Assert.IsType<IOException>(tie.InnerException);
        Assert.Contains("目录链接", ioEx.Message);
        Assert.Equal(_sentinelHash, ComputeSha256(_sentinelFile));
    }

    public void Dispose()
    {
        for (var i = _createdJunctions.Count - 1; i >= 0; i--)
        {
            var junction = _createdJunctions[i];
            if (Path.Exists(junction))
            {
                var resolvedLink = Path.GetFullPath(junction);
                var ownedPrefix = Path.GetFullPath(_root) + Path.DirectorySeparatorChar;
                if (!resolvedLink.StartsWith(ownedPrefix, StringComparison.OrdinalIgnoreCase) ||
                    (File.GetAttributes(resolvedLink) & FileAttributes.ReparsePoint) == 0)
                    throw new InvalidOperationException("Refusing cleanup of an unowned non-junction path.");
                // Windows PowerShell 5.1 Remove-Item prompts for a nonempty junction.
                // Nonrecursive deletion removes the verified link itself, never its target.
                Directory.Delete(resolvedLink, recursive: false);
                Assert.Equal(_sentinelHash, ComputeSha256(_sentinelFile));
            }
        }

        var fullRoot = Path.GetFullPath(_root);
        var tempPath = Path.GetFullPath(Path.GetTempPath());
        if (!fullRoot.StartsWith(tempPath, StringComparison.OrdinalIgnoreCase) || fullRoot.Length <= tempPath.Length)
            throw new InvalidOperationException($"安全校验失败：根目录 '{fullRoot}' 不在 Temp 前缀 '{tempPath}' 内。");

        if (Directory.Exists(fullRoot))
            Directory.Delete(fullRoot, recursive: true);
    }

    private void CreateJunction(string linkPath, string targetPath)
    {
        if (!OperatingSystem.IsWindows())
            Assert.Fail("Junction 回归测试为 Windows NTFS 限定覆盖，非 Windows 环境明确失败。");

        var escapedLink = linkPath.Replace("'", "''");
        var escapedTarget = targetPath.Replace("'", "''");
        RunPowerShell($"New-Item -ItemType Junction -Path '{escapedLink}' -Value '{escapedTarget}'");
        _createdJunctions.Add(linkPath);

        if (!Directory.Exists(linkPath))
            Assert.Fail($"PowerShell 执行成功但 Junction 未生成: {linkPath}");

        Assert.True((File.GetAttributes(linkPath) & FileAttributes.ReparsePoint) != 0,
            "Created directory must be a real reparse point.");
        Assert.NotNull(new DirectoryInfo(linkPath).LinkTarget);
    }

    private static void RunPowerShell(string command)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-Command");
        psi.ArgumentList.Add("$ErrorActionPreference='Stop'; " + command);

        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException("无法启动 powershell.exe 子进程。");
        var heldProcessHandle = process.Handle;

        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();

        if (!process.WaitForExit(30000))
        {
            process.Kill();
            if (!process.WaitForExit(5000))
                throw new InvalidOperationException("Timed-out owned junction helper did not exit.");
            Assert.Fail($"PowerShell 执行超时 (>30秒): {command}");
        }

        var stdout = stdoutTask.GetAwaiter().GetResult();
        var stderr = stderrTask.GetAwaiter().GetResult();
        if (process.ExitCode != 0)
            Assert.Fail($"PowerShell 执行失败 (ExitCode={process.ExitCode}): {command}\nstderr: {stderr}\nstdout: {stdout}");
    }

    private string CreateZip(string fileName, params (string key, string content)[] entries)
    {
        var path = Path.Combine(_root, fileName);
        using var fs = File.Create(path);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        foreach (var (key, content) in entries)
        {
            var entry = zip.CreateEntry(key, CompressionLevel.Optimal);
            using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
            writer.Write(content);
        }
        return path;
    }

    private static string ComputeSha256(string filePath)
    {
        using var stream = File.OpenRead(filePath);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }
}

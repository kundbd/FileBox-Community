using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnZipTool.Core.Exceptions;
using UnZipTool.Core.Services;
using Xunit;

namespace UnZipTool.Tests;

/// <summary>
/// 检查 ArchiveEntryPreflight.Validate 的批处理和错误顺序。
/// 使用反射保持该预检方法为内部 API。
///
/// 契约要点（由用例逐条固定）：
/// 1. 至多 32 条一批，只在调用线程上做入参快照；校验阶段复用既有 ArchivePathGuard.Validate
///    与 ambient ArchiveExpansionBudget.CheckDeclared，不写盘、不解码、不 Consume。
/// 2. 错误按输入索引确定性取最早；枚举在填批过程中失败时，先校验已快照的更早条目，再重抛枚举异常。
/// 3. 取消必须干净地传播原始 token；预先取消不得触发任何枚举。
/// 4. 诊断计数与 requestedDegree 无关；attribute_query 的线程 CPU 采样数不超过调用数。
/// 5. 不缓存文件系统“安全结果”，目录在两次校验之间突变为 Junction 必须被第二次校验拒绝。
/// </summary>
public sealed class EnginePreflightBatchTests : IDisposable
{
    private static readonly Assembly CoreAssembly = typeof(ArchiveService).Assembly;
    private const string PreflightTypeName = "UnZipTool.Core.IO.ArchiveEntryPreflight";
    private const string BudgetTypeName = "UnZipTool.Core.IO.ArchiveExpansionBudget";
    private const string DiagnosticsTypeName = "UnZipTool.Core.IO.ArchiveWriteDiagnostics";

    private static readonly Type[] ValidateParameterTypes =
    [
        typeof(string),
        typeof(IEnumerable<(string, string, long)>),
        typeof(CancellationToken),
        typeof(int)
    ];

    private readonly string _root;
    private readonly string _outsideDir;
    private readonly string _sentinelFile;
    private readonly string _sentinelHash;
    private readonly List<string> _createdJunctions = new();

    public EnginePreflightBatchTests()
    {
        _root = Path.Combine(Path.GetFullPath(Path.GetTempPath()), "uzt-preflight-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        _outsideDir = Path.Combine(_root, "outside");
        Directory.CreateDirectory(_outsideDir);
        _sentinelFile = Path.Combine(_outsideDir, "sentinel.txt");
        File.WriteAllText(_sentinelFile, "OUTSIDE_GUARD_" + Guid.NewGuid().ToString("N"), Encoding.UTF8);
        _sentinelHash = ComputeSha256(_sentinelFile);
    }

    // ───────────────────────────── 有效输入 / 批次边界 ─────────────────────────────

    [Fact]
    public void Validate_EmptyEntrySequence_IsValid()
    {
        InvokeValidate(_root, [], CancellationToken.None);
    }

    [Theory]
    [InlineData(32)]
    [InlineData(33)]
    [InlineData(64)]
    [InlineData(100)]
    public void Validate_BoundarySizes_WithUnicodeNestedAndZeroSizeEntries_AreValid(int count)
    {
        var entries = BuildValidEntries(count);
        InvokeValidate(_root, entries, CancellationToken.None);
    }

    // ───────────────────────── 确定性最早错误 / 请求并行度 ─────────────────────────

    [Theory]
    [InlineData(1, true)]
    [InlineData(1, false)]
    [InlineData(2, true)]
    [InlineData(2, false)]
    public void Validate_EarliestUnsafeEntryWins_ForDegreeOneAndTwo(int degree, bool maliciousFirst)
    {
        var entries = new List<(string?, string?, long)>();
        if (maliciousFirst)
        {
            entries.Add(("../first-escape.txt", null, 4L));
            AddValidRange(entries, 34);
            entries.Add(("../second-escape.txt", null, 4L));
            AddValidRange(entries, 34);
        }
        else
        {
            AddValidRange(entries, 40);
            entries.Add(("../first-escape.txt", null, 4L));
            AddValidRange(entries, 30);
            entries.Add(("../second-escape.txt", null, 4L));
            AddValidRange(entries, 30);
        }

        var ex = Assert.Throws<IOException>(() => InvokeValidate(_root, entries, CancellationToken.None, degree));

        Assert.Contains("上级目录路径", ex.Message);
        Assert.Contains("first-escape.txt", ex.Message);
        Assert.DoesNotContain("second-escape.txt", ex.Message);
    }

    // ───────────────────────────── 枚举线程 / 枚举失败 ─────────────────────────────

    [Fact]
    public void Validate_EnumeratesInputOnCallerThread()
    {
        var callerThread = Environment.CurrentManagedThreadId;
        var observedThreads = new List<int>();

        InvokeValidate(_root, TrackedEntries(100, observedThreads), CancellationToken.None);

        Assert.NotEmpty(observedThreads);
        Assert.All(observedThreads, id => Assert.Equal(callerThread, id));
    }

    [Fact]
    public void Validate_UnsafeEntryBeforeEnumerationFailure_ReportsUnsafeEntry()
    {
        var entries = new ScriptedEntries(
            [("nested/a.txt", null, 1L), ("nested/b.txt", null, 1L), ("../inside-escape.txt", null, 1L)],
            new InvalidOperationException("enumeration-boom"));

        var ex = Assert.Throws<IOException>(() => InvokeValidate(_root, entries, CancellationToken.None));

        Assert.Contains("inside-escape.txt", ex.Message);
    }

    [Fact]
    public void Validate_EnumerationFailureWithoutUnsafeSnapshot_PreservesOriginalError()
    {
        var boom = new InvalidOperationException("enumeration-boom-preserved");
        var entries = new ScriptedEntries([("nested/a.txt", null, 1L), ("nested/b.txt", null, 1L)], boom);

        var ex = Assert.Throws<InvalidOperationException>(() => InvokeValidate(_root, entries, CancellationToken.None));

        Assert.Same(boom, ex);
    }

    // ───────────────────────────────── 取消 ─────────────────────────────────

    [Fact]
    public void Validate_PreCancelledToken_DoesNotEnumerateInput()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var observedThreads = new List<int>();

        var ex = Assert.Throws<OperationCanceledException>(() =>
            InvokeValidate(_root, TrackedEntries(50, observedThreads), cts.Token));

        Assert.Empty(observedThreads);
        Assert.Equal(cts.Token, ex.CancellationToken);
    }

    [Fact]
    public void Validate_CancellationDuringEnumeration_SurfacesOriginalToken()
    {
        using var cts = new CancellationTokenSource();
        var entries = CancelDuringEnumeration(100, 40, cts);

        var ex = Assert.Throws<OperationCanceledException>(() =>
            InvokeValidate(_root, entries, cts.Token));

        Assert.Equal(cts.Token, ex.CancellationToken);
    }

    // ───────────────────────────── 链接 / 预算 / 无副作用 ─────────────────────────────

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void Validate_NonNullLinkTarget_IsRejected(int degree)
    {
        var entries = new (string?, string?, long)[]
        {
            ("nested/safe.txt", null, 1L),
            ("nested/link", "../../outside-sentinel.txt", 0L)
        };

        var ex = Assert.Throws<IOException>(() => InvokeValidate(_root, entries, CancellationToken.None, degree));

        Assert.Contains("链接条目", ex.Message);
        Assert.Contains("nested/link", ex.Message);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void Validate_AmbientDeclaredSizeBomb_IsRejected(int degree)
    {
        using var budget = new BudgetScope(compressedBytes: 1_000L, maximumBytes: 1_000L, maximumRatio: 10L);
        // Exercise actual full parallel batches, rather than the small-batch serial fallback.
        var entries = Enumerable.Range(0, 64)
            .Select(i => ((string?)$"safe-{i}.bin", (string?)null, 32L)).ToArray();
        entries[40] = ("bomb.bin", null, 5_000_000L);

        var ex = Assert.Throws<IOException>(() => InvokeValidate(_root, entries, CancellationToken.None, degree));

        Assert.Contains("上限", ex.Message);
    }

    [Fact]
    public void Validate_DoesNotCreateFilesOrConsumeBudget()
    {
        var isolatedRoot = Path.Combine(_root, "no_write_root");
        Directory.CreateDirectory(isolatedRoot);
        using var budget = new BudgetScope(compressedBytes: 1_000L, maximumBytes: 1_000_000L, maximumRatio: 100L);

        InvokeValidate(isolatedRoot,
            new (string?, string?, long)[] { ("nested/a.bin", null, 32L), ("nested/b.bin", null, 0L) },
            CancellationToken.None);

        Assert.Empty(Directory.GetFiles(isolatedRoot, "*", SearchOption.AllDirectories));
        Assert.Empty(Directory.GetDirectories(isolatedRoot, "*", SearchOption.AllDirectories));
        Assert.Equal(0L, budget.WrittenBytes);
    }

    // ───────────────────────────── 诊断计数与并行度无关 ─────────────────────────────

    [Fact]
    public void Validate_DiagnosticsCounts_AreIdenticalForDegreeOneAndTwo()
    {
        var entries = BuildValidEntries(100);

        var degreeOne = CaptureStageMetrics(() => InvokeValidate(_root, entries, CancellationToken.None, 1));
        var degreeTwo = CaptureStageMetrics(() => InvokeValidate(_root, entries, CancellationToken.None, 2));

        foreach (var stage in new[] { "path_validation", "ancestor_walk", "attribute_query" })
        {
            Assert.True(degreeOne.ContainsKey(stage), "快照缺少阶段：" + stage);
            Assert.True(degreeTwo.ContainsKey(stage), "快照缺少阶段：" + stage);
            Assert.Equal(degreeOne[stage].Calls, degreeTwo[stage].Calls);
        }

        Assert.Equal(100L, degreeOne["path_validation"].Calls);
        Assert.Equal(100L, degreeTwo["path_validation"].Calls);

        // 线程 CPU 采样只是元数据，必须被调用次数封顶。
        Assert.All(degreeOne.Values, metric => Assert.InRange(metric.ThreadCpuCalls, 0L, metric.Calls));
        Assert.All(degreeTwo.Values, metric => Assert.InRange(metric.ThreadCpuCalls, 0L, metric.Calls));

        // attribute_query 是唯一请求线程 CPU 的阶段：每次调用要么采到样本，要么标记不可用。
        Assert.Equal(
            degreeOne["attribute_query"].Calls,
            degreeOne["attribute_query"].ThreadCpuCalls + degreeOne["attribute_query"].ThreadCpuUnavailableCalls);
        Assert.Equal(
            degreeTwo["attribute_query"].Calls,
            degreeTwo["attribute_query"].ThreadCpuCalls + degreeTwo["attribute_query"].ThreadCpuUnavailableCalls);
    }

    // ───────────────────────── 不缓存文件系统安全结果 ─────────────────────────

    [Fact]
    public void Validate_AfterDirectoryBecomesJunction_FailsInsteadOfReusingCachedSafeResult()
    {
        if (!OperatingSystem.IsWindows())
            Assert.Fail("Junction 回归为 Windows NTFS 限定覆盖。");

        var testRoot = Path.Combine(_root, "guard_mutate_root");
        Directory.CreateDirectory(testRoot);
        var mutableDir = Path.Combine(testRoot, "mutable");
        Directory.CreateDirectory(mutableDir);

        var probe = new (string?, string?, long)[] { ("mutable/payload.txt", null, 1L) };

        // 1. 真实普通目录校验通过。
        InvokeValidate(testRoot, probe, CancellationToken.None);

        // 2. 仅删除空目录并替换为指向 outside 的 Junction。
        Directory.Delete(mutableDir, recursive: false);
        CreateJunction(mutableDir, _outsideDir);

        // 3. 第二次校验必须实时重新查询，不能复用上一次的安全结果。
        var ex = Assert.Throws<IOException>(() => InvokeValidate(testRoot, probe, CancellationToken.None));

        Assert.Contains("目录链接", ex.Message);
        Assert.Equal(_sentinelHash, ComputeSha256(_sentinelFile));
    }

    // ───────────────────────────── 集成：真实解压入口 ─────────────────────────────

    /// <summary>
    /// 实际公共入口是 <c>ArchiveService.ExtractToDirectoryAsync(string, string, IProgress&lt;double&gt;?, CancellationToken, string?)</c>
    /// （源码核对：src/UnZipTool.Core/Services/ArchiveService.cs）。断言 128 个正常条目 + 末尾逃逸条目
    /// 在写出任何文件之前被整包预检拒绝。
    /// </summary>
    [Fact]
    public async Task ExtractToDirectory_128NormalEntriesPlusTrailingEscape_RejectsBeforeWritingAnyFile()
    {
        var dest = Path.Combine(_root, "int_escape_dest");
        Directory.CreateDirectory(dest);

        var entries = new List<(string Key, byte[] Content)>();
        for (var i = 0; i < 128; i++)
            entries.Add(($"nested/dir{i % 8}/file{i:D3}.txt", Encoding.UTF8.GetBytes("payload-" + i)));
        entries.Add(("../escape.txt", Encoding.UTF8.GetBytes("malicious")));
        var archive = CreateZip("int_escape.zip", entries);

        var error = await Assert.ThrowsAsync<CorruptedArchiveException>(() =>
            new ArchiveService().ExtractToDirectoryAsync(archive, dest));

        Assert.NotNull(error.InnerException);
        var ioError = Assert.IsType<IOException>(error.InnerException);
        Assert.Contains("上级目录路径", ioError.Message);
        Assert.Contains("escape.txt", ioError.Message);
        Assert.Empty(Directory.GetFiles(dest, "*", SearchOption.AllDirectories));
    }

    /// <summary>
    /// 同包重名必须整包拒绝。给同名条目消歧后仍需允许覆盖磁盘上的原文件，
    /// 并逐项复核同一组 128 份内容，包括非 ASCII 名和零字节文件。
    /// </summary>
    [Fact]
    public async Task ExtractToDirectory_DuplicatesRejectedBeforeWrite_UniqueEntriesStillReplaceExistingFiles()
    {
        var dest = Path.Combine(_root, "int_normal_dest");
        var duplicateDir = Path.Combine(dest, "café");
        Directory.CreateDirectory(duplicateDir);
        File.WriteAllText(Path.Combine(duplicateDir, "同名.txt"), "STALE-PRE-EXISTING", Encoding.UTF8);

        var entries = new List<(string Key, byte[] Content)>();
        for (var i = 0; i < 124; i++)
            entries.Add(($"nested/dir{i % 8}/file{i:D3}.bin", DeterministicBytes(i, 64)));
        entries.Add(("中文目录/数据-测试.bin", DeterministicBytes(500, 48)));
        entries.Add(("中文目录/空-文件.txt", Array.Empty<byte>()));
        entries.Add(("café/同名.txt", Encoding.UTF8.GetBytes("FIRST-DUPLICATE")));
        entries.Add(("café/同名.txt", Encoding.UTF8.GetBytes("SECOND-DUPLICATE")));
        Assert.Equal(128, entries.Count);
        var archive = CreateZip("int_normal.zip", entries);
        var original = ComputeSha256(archive);
        var engine = new ArchiveService();
        var conflict = await Assert.ThrowsAsync<ArchiveEntryConflictException>(() => engine.ExtractToDirectoryAsync(archive, dest));
        Assert.Contains("冲突", conflict.Message);
        Assert.Equal(original, ComputeSha256(archive));
        Assert.Equal("STALE-PRE-EXISTING", File.ReadAllText(Path.Combine(duplicateDir, "同名.txt")));
        Assert.Single(Directory.GetFiles(dest, "*", SearchOption.AllDirectories));

        entries[^2] = ("café/第一份.txt", entries[^2].Content);
        var resolved = CreateZip("resolved.zip", entries);
        await engine.ExtractToDirectoryAsync(resolved, dest);
        Assert.Equal(128, Directory.GetFiles(dest, "*", SearchOption.AllDirectories).Length);
        Assert.Equal("FIRST-DUPLICATE", File.ReadAllText(Path.Combine(duplicateDir, "第一份.txt")));

        for (var i = 0; i < 124; i++)
        {
            var path = Path.Combine(dest, "nested", "dir" + (i % 8), $"file{i:D3}.bin");
            Assert.True(File.Exists(path), "缺少条目：" + path);
            Assert.Equal(ComputeBytesSha256(DeterministicBytes(i, 64)), ComputeSha256(path));
        }

        Assert.Equal(ComputeBytesSha256(DeterministicBytes(500, 48)),
            ComputeSha256(Path.Combine(dest, "中文目录", "数据-测试.bin")));
        Assert.Empty(File.ReadAllBytes(Path.Combine(dest, "中文目录", "空-文件.txt")));
        Assert.Equal("SECOND-DUPLICATE", File.ReadAllText(Path.Combine(dest, "café", "同名.txt"), Encoding.UTF8));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(100)]
    public void DegreePolicy_CapsExplicitRequestsAndKeepsOneCoreFree(int requested)
    {
        var select = CoreAssembly.GetType(PreflightTypeName)!.GetMethod("SelectDegree", BindingFlags.Static | BindingFlags.NonPublic)!;
        var degree = (int)select.Invoke(null, [_root, requested])!;
        var cap = OperatingSystem.IsWindows() ? Math.Max(1, Math.Min(2, Environment.ProcessorCount - 1)) : 1;
        Assert.Equal(Math.Clamp(requested, 1, cap), degree);
    }

    [Fact]
    public void DegreePolicy_AutoParallelOnlyOnVerifiedNtfsVolume()
    {
        var select = CoreAssembly.GetType(PreflightTypeName)!.GetMethod("SelectDegree", BindingFlags.Static | BindingFlags.NonPublic)!;
        var volume = Path.GetPathRoot(_root)!;
        var expected = OperatingSystem.IsWindows() && new DriveInfo(volume).DriveFormat.Equals("NTFS", StringComparison.OrdinalIgnoreCase)
            ? Math.Max(1, Math.Min(2, Environment.ProcessorCount - 1)) : 1;
        Assert.Equal(expected, (int)select.Invoke(null, [_root, 0])!);
        // The repository volume may be exFAT; ensure auto never enables parallel validation there.
        var repositoryVolume = Path.GetPathRoot(typeof(ArchiveService).Assembly.Location)!;
        if (!new DriveInfo(repositoryVolume).DriveFormat.Equals("NTFS", StringComparison.OrdinalIgnoreCase))
            Assert.Equal(1, (int)select.Invoke(null, [repositoryVolume, 0])!);
    }

    // ───────────────────────────── 反射调用脚手架 ─────────────────────────────

    private static MethodInfo ResolveValidate()
    {
        var preflightType = CoreAssembly.GetType(PreflightTypeName, throwOnError: false)
            ?? throw new InvalidOperationException(
                "找不到批量安全预检类型 " + PreflightTypeName);

        return preflightType.GetMethod(
                   "Validate",
                   BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic,
                   binder: null,
                   types: ValidateParameterTypes,
                   modifiers: null)
               ?? throw new InvalidOperationException(
                   "未找到 " + PreflightTypeName +
                   ".Validate(string, IEnumerable<(string?,string?,long)>, CancellationToken, int)。");
    }

    private static void InvokeValidate(
        string root,
        IEnumerable<(string? Key, string? LinkTarget, long Size)> entries,
        CancellationToken token,
        int requestedDegree = 2)
    {
        try
        {
            ResolveValidate().Invoke(null, [root, entries, token, requestedDegree]);
        }
        catch (TargetInvocationException tie) when (tie.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(tie.InnerException).Throw();
        }
    }

    private static Dictionary<string, StageMetric> CaptureStageMetrics(Action action)
    {
        var diagnosticsType = CoreAssembly.GetType(DiagnosticsTypeName, throwOnError: true)!;
        var beginCapture = diagnosticsType.GetMethod(
            "BeginCapture", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("未找到 ArchiveWriteDiagnostics.BeginCapture。");
        var metrics = new Dictionary<string, StageMetric>(StringComparer.Ordinal);

        using (var capture = (IDisposable)beginCapture.Invoke(null, null)!)
        {
            action();
            var snapshot = capture.GetType()
                .GetMethod("Snapshot", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
                .Invoke(capture, null)!;
            var stages = (IEnumerable)snapshot.GetType().GetProperty("stages")!.GetValue(snapshot)!;

            foreach (var stage in stages)
            {
                var stageType = stage!.GetType();
                metrics[(string)stageType.GetProperty("stage")!.GetValue(stage)!] = new StageMetric(
                    (long)stageType.GetProperty("calls")!.GetValue(stage)!,
                    (long)stageType.GetProperty("thread_cpu_calls")!.GetValue(stage)!,
                    (long)stageType.GetProperty("thread_cpu_unavailable_calls")!.GetValue(stage)!);
            }
        }

        return metrics;
    }

    // ───────────────────────────── 测试数据构造 ─────────────────────────────

    private static (string?, string?, long)[] BuildValidEntries(int count)
    {
        var entries = new (string?, string?, long)[count];
        for (var i = 0; i < count; i++)
        {
            entries[i] = (i % 4) switch
            {
                0 => ($"nested/dir{i % 7}/file{i:D3}.txt", null, (long)i),
                1 => ($"中文目录/子目录{i % 5}/文件-{i:D3}.txt", null, 0L),
                2 => ($"deep/a/b/c/d{i % 3}/leaf-{i:D3}.bin", null, 1024L + i),
                _ => ($"café/naïve-{i:D3}.txt", null, 0L)
            };
        }

        return entries;
    }

    private static void AddValidRange(List<(string?, string?, long)> entries, int count)
    {
        for (var i = 0; i < count; i++)
            entries.Add(($"nested/dir{i % 6}/valid-{entries.Count:D4}.txt", null, (long)i));
    }

    private static IEnumerable<(string? Key, string? LinkTarget, long Size)> TrackedEntries(
        int count, List<int> observedThreads)
    {
        for (var i = 0; i < count; i++)
        {
            observedThreads.Add(Environment.CurrentManagedThreadId);
            yield return ($"nested/dir{i % 5}/file{i:D3}.txt", null, (long)i);
        }
    }

    private static IEnumerable<(string? Key, string? LinkTarget, long Size)> CancelDuringEnumeration(
        int count, int cancelAfter, CancellationTokenSource cts)
    {
        for (var i = 0; i < count; i++)
        {
            if (i == cancelAfter) cts.Cancel();
            yield return ($"nested/dir{i % 5}/file{i:D3}.txt", null, (long)i);
        }
    }

    private static byte[] DeterministicBytes(int seed, int length)
    {
        var bytes = new byte[length];
        for (var i = 0; i < length; i++)
            bytes[i] = (byte)((seed * 31 + i * 17) & 0xFF);
        return bytes;
    }

    private string CreateZip(string fileName, IEnumerable<(string Key, byte[] Content)> entries)
    {
        var path = Path.Combine(_root, fileName);
        using var stream = File.Create(path);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
        foreach (var (key, content) in entries)
        {
            var entry = zip.CreateEntry(key, CompressionLevel.Optimal);
            using var target = entry.Open();
            target.Write(content, 0, content.Length);
        }

        return path;
    }

    // ───────────────────────────── Junction 夹具（沿用现有回归用例写法） ─────────────────────────────

    private void CreateJunction(string linkPath, string targetPath)
    {
        if (!OperatingSystem.IsWindows())
            Assert.Fail("Junction 回归为 Windows NTFS 限定覆盖。");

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
        var psi = new System.Diagnostics.ProcessStartInfo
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

        using var process = System.Diagnostics.Process.Start(psi)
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

    // ───────────────────────────── 清理 ─────────────────────────────

    public void Dispose()
    {
        for (var i = _createdJunctions.Count - 1; i >= 0; i--)
        {
            var junction = _createdJunctions[i];
            if (!Path.Exists(junction)) continue;

            var resolvedLink = Path.GetFullPath(junction);
            var ownedPrefix = Path.GetFullPath(_root) + Path.DirectorySeparatorChar;
            if (!resolvedLink.StartsWith(ownedPrefix, StringComparison.OrdinalIgnoreCase) ||
                (File.GetAttributes(resolvedLink) & FileAttributes.ReparsePoint) == 0)
                throw new InvalidOperationException("Refusing cleanup of an unowned non-junction path.");

            // 非递归删除只移除链接本身，绝不进入其目标。
            Directory.Delete(resolvedLink, recursive: false);
            Assert.Equal(_sentinelHash, ComputeSha256(_sentinelFile));
        }

        var fullRoot = Path.GetFullPath(_root);
        var tempPrefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())) + Path.DirectorySeparatorChar;
        if (!fullRoot.StartsWith(tempPrefix, StringComparison.OrdinalIgnoreCase) || fullRoot.Length <= tempPrefix.Length)
            throw new InvalidOperationException($"安全校验失败：根目录 '{fullRoot}' 不在 Temp 前缀 '{tempPrefix}' 内。");

        if (Directory.Exists(fullRoot))
            Directory.Delete(fullRoot, recursive: true);
    }

    private static string ComputeSha256(string filePath)
    {
        using var stream = File.OpenRead(filePath);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    private static string ComputeBytesSha256(byte[] data)
        => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    // ───────────────────────────── 反射辅助类型 ─────────────────────────────

    private sealed record StageMetric(long Calls, long ThreadCpuCalls, long ThreadCpuUnavailableCalls);

    private sealed class ScriptedEntries(
        IReadOnlyList<(string? Key, string? LinkTarget, long Size)> prefix,
        Exception boom) : IEnumerable<(string? Key, string? LinkTarget, long Size)>
    {
        public IEnumerator<(string? Key, string? LinkTarget, long Size)> GetEnumerator()
        {
            foreach (var item in prefix) yield return item;
            throw boom;
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>临时把 ambient ArchiveExpansionBudget 换成受限实例，用于验证 CheckDeclared 无法被绕过。</summary>
    private sealed class BudgetScope : IDisposable
    {
        private readonly object _ambient;
        private readonly object? _previous;
        private readonly object _budget;

        public BudgetScope(long compressedBytes, long maximumBytes, long maximumRatio)
        {
            var budgetType = CoreAssembly.GetType(BudgetTypeName, throwOnError: true)!;
            _budget = Activator.CreateInstance(
                budgetType,
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                binder: null,
                args: [compressedBytes, maximumBytes, maximumRatio],
                culture: null)!;
            var ambientField = budgetType.GetField(
                "Ambient", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("未找到 ArchiveExpansionBudget.Ambient。");
            _ambient = ambientField.GetValue(null)!;
            _previous = AmbientValue();
            SetAmbient(_budget);
        }

        public long WrittenBytes
        {
            get
            {
                var writtenField = _budget.GetType().GetField("_written", BindingFlags.Instance | BindingFlags.NonPublic)
                    ?? throw new InvalidOperationException("未找到 ArchiveExpansionBudget._written。");
                return (long)writtenField.GetValue(_budget)!;
            }
        }

        public void Dispose() => SetAmbient(_previous);

        private object? AmbientValue() => _ambient.GetType()
            .GetProperty("Value", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
            .GetValue(_ambient);

        private void SetAmbient(object? value) => _ambient.GetType()
            .GetProperty("Value", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
            .SetValue(_ambient, value);
    }
}

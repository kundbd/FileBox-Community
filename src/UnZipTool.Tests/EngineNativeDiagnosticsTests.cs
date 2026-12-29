using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using ICSharpCode.SharpZipLib.Checksum;
using UnZipTool.Core.Services;
using Xunit;

namespace UnZipTool.Tests;

/// <summary>
/// UnZipTool.Core.IO 内部原生诊断细分契约测试（基于反射调用真实 WriteStream / Validate）。
/// 契约覆盖：
/// 1. ArchiveWriteDiagnostics.BeginCapture 参数不变（无参）；
/// 2. 无 active capture 时 Current 默认为 null，短文件直接写出 SHA-256 完全一致；
/// 3. Snapshot.stages 保留旧 14 项，追加 ancestor_walk、attribute_query、attribute_fallback（共 17 项）；
/// 4. stages 中每项包含 thread_kernel_milliseconds、thread_user_milliseconds（无采样时为 null）、thread_cpu_calls、thread_cpu_unavailable_calls；
/// 5. Windows 平台下真实短文件写出 ancestor_walk 与 attribute_query calls > 0；
/// 6. attribute_query 与 output_close 记录 thread_cpu_calls == calls 且非负 CPU 采样；
/// 7. attribute_fallback 正常情况下调用次数为 0；
/// 8. Snapshot 序列化结果绝不包含文件路径、文件内容或密码等敏感数据；
/// 9. 真实损坏 CRC 异常写出时，已有目标文件保持不变、临时 pending 目录完全清理、Current 恢复。
/// </summary>
public sealed class EngineNativeDiagnosticsTests : IDisposable
{
    private static readonly Assembly CoreAssembly = typeof(ArchiveService).Assembly;

    private static readonly Type DiagnosticsType =
        CoreAssembly.GetType("UnZipTool.Core.IO.ArchiveWriteDiagnostics")
        ?? throw new InvalidOperationException("未找到 ArchiveWriteDiagnostics 内部类型。");

    private static readonly Type WriterType =
        CoreAssembly.GetType("UnZipTool.Core.IO.ArchiveEntryWriter")
        ?? throw new InvalidOperationException("未找到 ArchiveEntryWriter 内部类型。");

    private static readonly Type PathGuardType =
        CoreAssembly.GetType("UnZipTool.Core.IO.ArchivePathGuard")
        ?? throw new InvalidOperationException("未找到 ArchivePathGuard 内部类型。");

    private static readonly string[] ExpectedAllStages =
    [
        "path_validation",
        "directory_create",
        "input_open",
        "file_create",
        "read_decode",
        "check_content",
        "write_buffer",
        "progress_callback",
        "decoder_close",
        "flush_buffer",
        "metadata",
        "output_close",
        "publish",
        "cleanup",
        "ancestor_walk",
        "attribute_query",
        "attribute_fallback"
    ];

    private readonly string _root = Path.Combine(Path.GetTempPath(), "filebox-nativediag-" + Guid.NewGuid().ToString("N"));

    public EngineNativeDiagnosticsTests() => Directory.CreateDirectory(_root);

    [Fact]
    public void Current_Default_IsNull_And_WriteStreamWithoutCaptureProducesConsistentSha()
    {
        Assert.Null(GetCurrentCapture());

        var payload = CreateDeterministicPayload(2048, seed: 1337);
        var expectedSha = ComputeBytesSha256(payload);
        var expectedCrc = ComputeCrc32(payload);
        var modified = new DateTime(2025, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        var target = Path.Combine(_root, "uncaptured_real_file.bin");

        InvokeWriteStream(
            openInput: () => new MemoryStream(payload),
            destination: target,
            token: CancellationToken.None,
            expectedSize: payload.Length,
            modifiedTime: modified,
            expectedCrc: expectedCrc);

        Assert.True(File.Exists(target), "未开启捕获时写出目标文件必须存在。");
        Assert.Equal(expectedSha, ComputeSha256(target));
        Assert.Equal(payload, File.ReadAllBytes(target));
        Assert.Null(GetCurrentCapture());
    }

    [Fact]
    public void BeginCapture_HasParameterlessSignature_And_ReturnsDisposableCapture()
    {
        var beginMethod = DiagnosticsType.GetMethod(
            "BeginCapture",
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic,
            Type.EmptyTypes);

        Assert.NotNull(beginMethod);
        Assert.Empty(beginMethod.GetParameters());

        using var capture = BeginCapture();
        Assert.NotNull(capture);
        Assert.Same(capture, GetCurrentCapture());
    }

    [Fact]
    public void WriteStream_RealShortFile_CapturesNativeStagesAndThreadCpuMetrics()
    {
        var payload = CreateDeterministicPayload(1024, seed: 888);
        var expectedSha = ComputeBytesSha256(payload);
        var expectedCrc = ComputeCrc32(payload);
        var modified = new DateTime(2024, 11, 20, 8, 30, 0, DateTimeKind.Utc);
        var target = Path.Combine(_root, "valid_native_short.bin");

        object snapshot;
        using (var capture = BeginCapture())
        {
            InvokeWriteStream(
                openInput: () => new MemoryStream(payload),
                destination: target,
                token: CancellationToken.None,
                expectedSize: payload.Length,
                modifiedTime: modified,
                expectedCrc: expectedCrc);

            snapshot = GetSnapshot(capture);
        }

        Assert.True(File.Exists(target), "目标文件必须成功写出。");
        Assert.Equal(expectedSha, ComputeSha256(target));
        Assert.Equal(payload, File.ReadAllBytes(target));
        Assert.InRange(Math.Abs((File.GetLastWriteTimeUtc(target) - modified.ToUniversalTime()).TotalSeconds), 0, 2);

        var stages = ParseStagesFromSnapshot(snapshot, out _);
        Assert.Equal(ExpectedAllStages.Length, stages.Count);
        Assert.Equal(ExpectedAllStages, stages.Select(s => s.Stage).ToArray());

        var stageMap = stages.ToDictionary(s => s.Stage, s => s);

        // 基础非负校验
        foreach (var metric in stages)
        {
            Assert.True(metric.Calls >= 0, $"阶段 {metric.Stage} calls 必须非负。");
            Assert.True(metric.Milliseconds >= 0, $"阶段 {metric.Stage} milliseconds 必须非负。");
            Assert.True(metric.ThreadCpuCalls >= 0, $"阶段 {metric.Stage} thread_cpu_calls 必须非负。");
            Assert.True(metric.ThreadCpuUnavailableCalls >= 0, $"阶段 {metric.Stage} thread_cpu_unavailable_calls 必须非负。");

            if (metric.ThreadKernelMilliseconds.HasValue)
                Assert.True(metric.ThreadKernelMilliseconds.Value >= 0, $"阶段 {metric.Stage} thread_kernel_milliseconds 必须非负。");
            if (metric.ThreadUserMilliseconds.HasValue)
                Assert.True(metric.ThreadUserMilliseconds.Value >= 0, $"阶段 {metric.Stage} thread_user_milliseconds 必须非负。");
        }

        // 核心写出阶段必须被调用
        Assert.True(stageMap["path_validation"].Calls > 0);
        Assert.True(stageMap["file_create"].Calls > 0);
        Assert.True(stageMap["read_decode"].Calls > 0);
        Assert.True(stageMap["write_buffer"].Calls > 0);
        Assert.True(stageMap["output_close"].Calls > 0);
        Assert.True(stageMap["publish"].Calls > 0);

        if (OperatingSystem.IsWindows())
        {
            Assert.True(stageMap["ancestor_walk"].Calls > 0, "Windows 上 ancestor_walk 调用次数必须大于 0。");
            Assert.True(stageMap["attribute_query"].Calls > 0, "Windows 上 attribute_query 调用次数必须大于 0。");
            Assert.Equal(0, stageMap["attribute_fallback"].Calls);

            var attrQuery = stageMap["attribute_query"];
            Assert.Equal(attrQuery.Calls, attrQuery.ThreadCpuCalls);
            Assert.NotNull(attrQuery.ThreadKernelMilliseconds);
            Assert.True(attrQuery.ThreadKernelMilliseconds.Value >= 0, "attribute_query thread_kernel_milliseconds 必须非负。");
            Assert.NotNull(attrQuery.ThreadUserMilliseconds);
            Assert.True(attrQuery.ThreadUserMilliseconds.Value >= 0, "attribute_query thread_user_milliseconds 必须非负。");

            var outputClose = stageMap["output_close"];
            Assert.Equal(outputClose.Calls, outputClose.ThreadCpuCalls);
            Assert.NotNull(outputClose.ThreadKernelMilliseconds);
            Assert.True(outputClose.ThreadKernelMilliseconds.Value >= 0, "output_close thread_kernel_milliseconds 必须非负。");
            Assert.NotNull(outputClose.ThreadUserMilliseconds);
            Assert.True(outputClose.ThreadUserMilliseconds.Value >= 0, "output_close thread_user_milliseconds 必须非负。");
        }
    }

    [Fact]
    public void Validate_DirectCall_UnderCapture_RecordsAncestorWalkAndAttributeQuery()
    {
        var subDir = Path.Combine(_root, "sub_guard", "leaf");
        Directory.CreateDirectory(subDir);
        var entryKey = "sub_guard/leaf/item.txt";

        object snapshot;
        using (var capture = BeginCapture())
        {
            InvokeValidate(_root, entryKey, null);
            snapshot = GetSnapshot(capture);
        }

        var stages = ParseStagesFromSnapshot(snapshot, out _);
        var stageMap = stages.ToDictionary(s => s.Stage, s => s);

        Assert.True(stageMap.ContainsKey("path_validation"));
        Assert.True(stageMap["path_validation"].Calls > 0);

        if (OperatingSystem.IsWindows())
        {
            Assert.True(stageMap.ContainsKey("ancestor_walk"));
            Assert.True(stageMap["ancestor_walk"].Calls > 0, "Windows 上 Validate 应记录 ancestor_walk 调用。");

            Assert.True(stageMap.ContainsKey("attribute_query"));
            Assert.True(stageMap["attribute_query"].Calls > 0, "Windows 上 Validate 应记录 attribute_query 调用。");

            Assert.True(stageMap.ContainsKey("attribute_fallback"));
            Assert.Equal(0, stageMap["attribute_fallback"].Calls);

            var attrQuery = stageMap["attribute_query"];
            Assert.Equal(attrQuery.Calls, attrQuery.ThreadCpuCalls);
            Assert.NotNull(attrQuery.ThreadKernelMilliseconds);
            Assert.True(attrQuery.ThreadKernelMilliseconds.Value >= 0, "attribute_query thread_kernel_milliseconds 必须非负。");
            Assert.NotNull(attrQuery.ThreadUserMilliseconds);
            Assert.True(attrQuery.ThreadUserMilliseconds.Value >= 0, "attribute_query thread_user_milliseconds 必须非负。");
        }
    }

    [Fact]
    public void Snapshot_ContainsNoFilePathsContentOrPasswords_AndValidatesNativeMetricSchema()
    {
        var sensitiveSubdir = Path.Combine(_root, "ClassifiedSecretDir_NativeDiag");
        Directory.CreateDirectory(sensitiveSubdir);
        var sensitiveFileName = "TopSecretNativeVault.key";
        var target = Path.Combine(sensitiveSubdir, sensitiveFileName);

        const string secretPasswordText = "SuperConfidential_NativePassword_998877!";
        var payload = System.Text.Encoding.UTF8.GetBytes($"PRIVATE_HEADER:{secretPasswordText}:PRIVATE_FOOTER");

        object snapshot;
        using (var capture = BeginCapture())
        {
            InvokeWriteStream(
                openInput: () => new MemoryStream(payload),
                destination: target,
                expectedSize: payload.Length);

            snapshot = GetSnapshot(capture);
        }

        var stages = ParseStagesFromSnapshot(snapshot, out var rawJson);

        Assert.DoesNotContain("ClassifiedSecretDir_NativeDiag", rawJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("TopSecretNativeVault", rawJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(secretPasswordText, rawJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("SuperConfidential", rawJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("PRIVATE_HEADER", rawJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(_root, rawJson, StringComparison.OrdinalIgnoreCase);

        Assert.NotEmpty(stages);
        using var doc = JsonDocument.Parse(rawJson);
        var root = doc.RootElement;
        Assert.True(root.TryGetProperty("stages", out var stagesProp));
        Assert.Equal(JsonValueKind.Array, stagesProp.ValueKind);

        foreach (var item in stagesProp.EnumerateArray())
        {
            Assert.True(item.TryGetProperty("stage", out var s) && s.ValueKind == JsonValueKind.String);
            Assert.True(item.TryGetProperty("calls", out var c) && c.ValueKind == JsonValueKind.Number);
            Assert.True(item.TryGetProperty("milliseconds", out var m) && m.ValueKind == JsonValueKind.Number);
            Assert.True(item.TryGetProperty("thread_cpu_calls", out var tcc) && tcc.ValueKind == JsonValueKind.Number);
            Assert.True(item.TryGetProperty("thread_cpu_unavailable_calls", out var tcu) && tcu.ValueKind == JsonValueKind.Number);
            Assert.True(item.TryGetProperty("thread_kernel_milliseconds", out var tkm) && tkm.ValueKind is JsonValueKind.Number or JsonValueKind.Null);
            Assert.True(item.TryGetProperty("thread_user_milliseconds", out var tum) && tum.ValueKind is JsonValueKind.Number or JsonValueKind.Null);

            Assert.False(item.TryGetProperty("path", out _));
            Assert.False(item.TryGetProperty("destination", out _));
            Assert.False(item.TryGetProperty("content", out _));
            Assert.False(item.TryGetProperty("password", out _));
            Assert.False(item.TryGetProperty("key", out _));
        }
    }

    [Fact]
    public void WriteStream_WhenCrcMismatch_PreservesExistingTargetCleansPendingAndRestoresDiagnostics()
    {
        var target = Path.Combine(_root, "corrupted_crc_preserve.bin");
        var originalBytes = new byte[] { 11, 22, 33, 44, 55, 66 };
        var originalSha = ComputeBytesSha256(originalBytes);
        var originalTime = new DateTime(2023, 7, 7, 10, 0, 0, DateTimeKind.Utc);
        File.WriteAllBytes(target, originalBytes);
        File.SetLastWriteTimeUtc(target, originalTime);

        object snapshot;
        using (var capture = BeginCapture())
        {
            Assert.NotNull(GetCurrentCapture());

            var corruptedPayload = new byte[] { 99, 88, 77, 66 };
            const uint wrongCrc = 0xCAFEBABE;

            var ex = Assert.Throws<IOException>(() =>
            {
                InvokeWriteStream(
                    openInput: () => new MemoryStream(corruptedPayload),
                    destination: target,
                    expectedSize: corruptedPayload.Length,
                    expectedCrc: wrongCrc);
            });
            Assert.Contains("校验失败", ex.Message);

            // 验证已有目标未受破坏
            Assert.True(File.Exists(target), "已有目标文件必须保持存在。");
            Assert.Equal(originalBytes, File.ReadAllBytes(target));
            Assert.Equal(originalSha, ComputeSha256(target));
            Assert.InRange(Math.Abs((File.GetLastWriteTimeUtc(target) - originalTime).TotalSeconds), 0, 2);

            // 验证临时 pending 文件已完全清理
            Assert.Empty(Directory.GetFiles(_root, ".filebox-pending-*", SearchOption.AllDirectories));

            snapshot = GetSnapshot(capture);
        }

        var stages = ParseStagesFromSnapshot(snapshot, out _).ToDictionary(s => s.Stage, s => s);
        Assert.True(stages.ContainsKey("publish"));
        Assert.Equal(0, stages["publish"].Calls);

        Assert.Null(GetCurrentCapture());
    }

    #region Reflection & Helper Methods

    private sealed record NativeStageMetric(
        string Stage,
        long Calls,
        double Milliseconds,
        double? ThreadKernelMilliseconds,
        double? ThreadUserMilliseconds,
        long ThreadCpuCalls,
        long ThreadCpuUnavailableCalls);

    private static IDisposable BeginCapture()
    {
        var method = DiagnosticsType.GetMethod(
            "BeginCapture",
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic,
            Type.EmptyTypes)
            ?? throw new InvalidOperationException("未找到无参 ArchiveWriteDiagnostics.BeginCapture 方法。");

        return (IDisposable)method.Invoke(null, null)!;
    }

    private static object? GetCurrentCapture()
    {
        var prop = DiagnosticsType.GetProperty(
            "Current",
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("未找到 ArchiveWriteDiagnostics.Current 属性。");

        return prop.GetValue(null);
    }

    private static object GetSnapshot(object capture)
    {
        var method = capture.GetType().GetMethod(
            "Snapshot",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            Type.EmptyTypes)
            ?? throw new InvalidOperationException("未找到 Capture.Snapshot 方法。");

        return method.Invoke(capture, null)!;
    }

    private static List<NativeStageMetric> ParseStagesFromSnapshot(object snapshot, out string rawJson)
    {
        rawJson = JsonSerializer.Serialize(snapshot);
        using var doc = JsonDocument.Parse(rawJson);
        var root = doc.RootElement;

        Assert.True(root.TryGetProperty("stages", out var stagesElement), "Snapshot JSON 必须包含 stages 属性。");
        Assert.Equal(JsonValueKind.Array, stagesElement.ValueKind);

        var list = new List<NativeStageMetric>();
        foreach (var element in stagesElement.EnumerateArray())
        {
            var stage = element.GetProperty("stage").GetString()!;
            var calls = element.GetProperty("calls").GetInt64();
            var ms = element.GetProperty("milliseconds").GetDouble();

            Assert.True(element.TryGetProperty("thread_kernel_milliseconds", out var kmProp),
                $"阶段 '{stage}' 必须包含 'thread_kernel_milliseconds' 属性。");
            Assert.True(kmProp.ValueKind is JsonValueKind.Number or JsonValueKind.Null,
                $"阶段 '{stage}' 的 'thread_kernel_milliseconds' 必须为数值或 null。");
            double? kernelMs = kmProp.ValueKind == JsonValueKind.Number ? kmProp.GetDouble() : null;

            Assert.True(element.TryGetProperty("thread_user_milliseconds", out var umProp),
                $"阶段 '{stage}' 必须包含 'thread_user_milliseconds' 属性。");
            Assert.True(umProp.ValueKind is JsonValueKind.Number or JsonValueKind.Null,
                $"阶段 '{stage}' 的 'thread_user_milliseconds' 必须为数值或 null。");
            double? userMs = umProp.ValueKind == JsonValueKind.Number ? umProp.GetDouble() : null;

            Assert.True(element.TryGetProperty("thread_cpu_calls", out var cpuCallsProp),
                $"阶段 '{stage}' 必须包含 'thread_cpu_calls' 属性。");
            Assert.Equal(JsonValueKind.Number, cpuCallsProp.ValueKind);
            var cpuCalls = cpuCallsProp.GetInt64();

            Assert.True(element.TryGetProperty("thread_cpu_unavailable_calls", out var unavailCallsProp),
                $"阶段 '{stage}' 必须包含 'thread_cpu_unavailable_calls' 属性。");
            Assert.Equal(JsonValueKind.Number, unavailCallsProp.ValueKind);
            var unavailCalls = unavailCallsProp.GetInt64();

            list.Add(new NativeStageMetric(stage, calls, ms, kernelMs, userMs, cpuCalls, unavailCalls));
        }
        return list;
    }

    private static void InvokeWriteStream(
        Func<Stream> openInput,
        string destination,
        CancellationToken token = default,
        long expectedSize = -1,
        DateTime? modifiedTime = null,
        uint? expectedCrc = null,
        Action<long>? bytesCopied = null)
    {
        var method = WriterType.GetMethod(
            "WriteStream",
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic,
            null,
            new[]
            {
                typeof(Func<Stream>),
                typeof(string),
                typeof(CancellationToken),
                typeof(long),
                typeof(DateTime?),
                typeof(uint?),
                typeof(Action<long>)
            },
            null) ?? throw new InvalidOperationException("未找到 ArchiveEntryWriter.WriteStream 方法。");

        try
        {
            method.Invoke(null, new object?[]
            {
                openInput,
                destination,
                token,
                expectedSize,
                modifiedTime,
                expectedCrc,
                bytesCopied
            });
        }
        catch (TargetInvocationException tie) when (tie.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(tie.InnerException).Throw();
        }
    }

    private static void InvokeValidate(string root, string? entryKey, string? linkTarget)
    {
        var method = PathGuardType.GetMethod(
            "Validate",
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic,
            null,
            new[] { typeof(string), typeof(string), typeof(string) },
            null) ?? throw new InvalidOperationException("未找到 ArchivePathGuard.Validate 方法。");

        try
        {
            method.Invoke(null, new object?[] { root, entryKey, linkTarget });
        }
        catch (TargetInvocationException tie) when (tie.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(tie.InnerException).Throw();
        }
    }

    private static byte[] CreateDeterministicPayload(int size, int seed)
    {
        if (size == 0) return [];
        var bytes = new byte[size];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }

    private static uint ComputeCrc32(byte[] data)
    {
        var crc = new Crc32();
        if (data.Length > 0)
            crc.Update(new ArraySegment<byte>(data));
        return unchecked((uint)crc.Value);
    }

    private static string ComputeBytesSha256(byte[] data)
        => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    private static string ComputeSha256(string filePath)
    {
        using var stream = File.OpenRead(filePath);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    public void Dispose()
    {
        var fullRoot = Path.GetFullPath(_root);
        var tempPrefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())) + Path.DirectorySeparatorChar;
        if (!fullRoot.StartsWith(tempPrefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("临时路径非法。");
        if (Directory.Exists(fullRoot))
            Directory.Delete(fullRoot, recursive: true);
    }

    #endregion
}

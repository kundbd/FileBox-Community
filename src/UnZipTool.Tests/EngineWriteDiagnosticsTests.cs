using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpZipLib.Checksum;
using UnZipTool.Core.Services;
using Xunit;

namespace UnZipTool.Tests;

/// <summary>
/// UnZipTool.Core.IO.ArchiveWriteDiagnostics 与 ArchiveEntryWriter.WriteStream 真实反射测试。
/// 覆盖：
/// 1. 默认 Current 为 null；
/// 2. 捕获真实短文件写出 SHA/CRC/时间戳不变及非负计时，包含 path_validation/file_create/read_decode/write_buffer/flush_buffer/metadata/output_close/publish 等阶段；
/// 3. 并发两个 Task 捕获隔离；
/// 4. 嵌套 BeginCapture 释放恢复外层；
/// 5. 取消 / 错误 CRC 捕获后旧文件不变、pending 清理、Current 恢复；
/// 6. Snapshot 无文件路径、内容或密码，JSON 契约格式正确。
/// </summary>
public sealed class EngineWriteDiagnosticsTests : IDisposable
{
    private static readonly Assembly CoreAssembly = typeof(ArchiveService).Assembly;

    private static readonly Type DiagnosticsType =
        CoreAssembly.GetType("UnZipTool.Core.IO.ArchiveWriteDiagnostics")
        ?? throw new InvalidOperationException("未找到 ArchiveWriteDiagnostics 内部类型。");

    private static readonly Type WriterType =
        CoreAssembly.GetType("UnZipTool.Core.IO.ArchiveEntryWriter")
        ?? throw new InvalidOperationException("未找到 ArchiveEntryWriter 内部类型。");

    private readonly string _root = Path.Combine(Path.GetTempPath(), "filebox-writediag-" + Guid.NewGuid().ToString("N"));

    public EngineWriteDiagnosticsTests() => Directory.CreateDirectory(_root);

    [Fact]
    public void Current_Default_IsNull()
    {
        Assert.Null(GetCurrentCapture());
    }

    [Fact]
    public void WriteStream_RealShortFile_CapturesRequiredStagesShaCrcTimestampAndNonNegativeTimings()
    {
        var payload = CreateDeterministicPayload(1024, seed: 42);
        var expectedSha = ComputeBytesSha256(payload);
        var expectedCrc = ComputeCrc32(payload);
        var modified = new DateTime(2024, 8, 15, 10, 20, 30, DateTimeKind.Utc);
        var target = Path.Combine(_root, "valid_short_file.bin");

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

        // 验证文件产物完整性与元数据
        Assert.True(File.Exists(target), "目标文件必须成功写出。");
        Assert.Equal(expectedSha, ComputeSha256(target));
        Assert.Equal(payload, File.ReadAllBytes(target));
        Assert.InRange(Math.Abs((File.GetLastWriteTimeUtc(target) - modified.ToUniversalTime()).TotalSeconds), 0, 2);

        // 验证快照结构与阶段
        var stages = ParseStagesFromSnapshot(snapshot, out _);

        // 所有阶段计时均非负、调用次数非负
        Assert.All(stages, s =>
        {
            Assert.True(s.Calls >= 0, $"阶段 {s.Stage} 调用次数必须非负。");
            Assert.True(s.Milliseconds >= 0, $"阶段 {s.Stage} 耗时毫秒数必须非负。");
        });

        // 验证必须包含的阶段且有实际调用
        string[] requiredStages =
        [
            "path_validation",
            "file_create",
            "read_decode",
            "write_buffer",
            "flush_buffer",
            "metadata",
            "output_close",
            "publish"
        ];

        var stageMap = stages.ToDictionary(s => s.Stage, s => s);
        foreach (var req in requiredStages)
        {
            Assert.True(stageMap.ContainsKey(req), $"Snapshot 中必须包含阶段 '{req}'。");
            Assert.True(stageMap[req].Calls > 0, $"阶段 '{req}' 必须至少被记录一次调用。");
        }
    }

    [Fact]
    public async Task Capture_ConcurrentTasks_AreIsolated()
    {
        Assert.Null(GetCurrentCapture());

        var readySignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var task1 = Task.Run(async () =>
        {
            using var cap1 = BeginCapture();
            var current1 = GetCurrentCapture();
            Assert.Same(cap1, current1);

            // 等待同步以确保两个任务并发执行
            await readySignal.Task.WaitAsync(TimeSpan.FromSeconds(10));

            var target1 = Path.Combine(_root, "task1.bin");
            var payload1 = CreateDeterministicPayload(256, seed: 101);
            InvokeWriteStream(
                openInput: () => new MemoryStream(payload1),
                destination: target1,
                expectedSize: payload1.Length);

            var snap1 = GetSnapshot(cap1);
            return (cap1, snap1);
        });

        var task2 = Task.Run(() =>
        {
            using var cap2 = BeginCapture();
            var current2 = GetCurrentCapture();
            Assert.Same(cap2, current2);

            readySignal.TrySetResult();

            var target2 = Path.Combine(_root, "task2.bin");
            var payload2 = CreateDeterministicPayload(512, seed: 202);
            InvokeWriteStream(
                openInput: () => new MemoryStream(payload2),
                destination: target2,
                expectedSize: payload2.Length);

            var snap2 = GetSnapshot(cap2);
            return (cap2, snap2);
        });

        var (res1, res2) = (await task1, await task2);

        // 验证两个任务的捕获实例相互独立
        Assert.NotSame(res1.cap1, res2.cap2);

        var stages1 = ParseStagesFromSnapshot(res1.snap1, out _).ToDictionary(s => s.Stage, s => s);
        var stages2 = ParseStagesFromSnapshot(res2.snap2, out _).ToDictionary(s => s.Stage, s => s);

        // 每个任务各自独立只发布了 1 个文件，而非相互累加
        Assert.Equal(1, stages1["publish"].Calls);
        Assert.Equal(1, stages2["publish"].Calls);

        // 外部环境不受影响
        Assert.Null(GetCurrentCapture());
    }

    [Fact]
    public void BeginCapture_NestedScopes_RestoreOuterCaptureOnDispose()
    {
        Assert.Null(GetCurrentCapture());

        using (var outer = BeginCapture())
        {
            var currentOuter = GetCurrentCapture();
            Assert.Same(outer, currentOuter);

            using (var inner = BeginCapture())
            {
                var currentInner = GetCurrentCapture();
                Assert.Same(inner, currentInner);
                Assert.NotSame(outer, inner);
            }

            // 内部释放后恢复外层
            Assert.Same(outer, GetCurrentCapture());
        }

        // 外层释放后恢复为空
        Assert.Null(GetCurrentCapture());
    }

    [Fact]
    public void WriteStream_WhenCancelled_PreservesExistingTargetCleansPendingAndRestoresCurrent()
    {
        var target = Path.Combine(_root, "cancel_preserve.bin");
        var originalBytes = new byte[] { 10, 20, 30, 40, 50 };
        var originalSha = ComputeBytesSha256(originalBytes);
        var originalTime = new DateTime(2023, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        File.WriteAllBytes(target, originalBytes);
        File.SetLastWriteTimeUtc(target, originalTime);

        using (var capture = BeginCapture())
        {
            Assert.NotNull(GetCurrentCapture());

            using var cts = new CancellationTokenSource();
            cts.Cancel();

            var newPayload = new byte[] { 99, 98, 97 };
            Assert.Throws<OperationCanceledException>(() =>
            {
                InvokeWriteStream(
                    openInput: () => new MemoryStream(newPayload),
                    destination: target,
                    token: cts.Token,
                    expectedSize: newPayload.Length);
            });

            // 验证原文件未受破坏
            Assert.True(File.Exists(target), "已有目标文件必须保持存在。");
            Assert.Equal(originalBytes, File.ReadAllBytes(target));
            Assert.Equal(originalSha, ComputeSha256(target));
            Assert.InRange(Math.Abs((File.GetLastWriteTimeUtc(target) - originalTime).TotalSeconds), 0, 2);

            // 验证无 pending 临时残留
            Assert.Empty(Directory.GetFiles(_root, ".filebox-pending-*", SearchOption.AllDirectories));

            // Capture 在当前 scope 依然有效
            Assert.NotNull(GetCurrentCapture());
        }

        // Capture 退出后恢复为空
        Assert.Null(GetCurrentCapture());
    }

    [Fact]
    public void WriteStream_WhenCrcMismatch_PreservesExistingTargetCleansPendingAndRestoresCurrent()
    {
        var target = Path.Combine(_root, "crc_fail_preserve.bin");
        var originalBytes = new byte[] { 1, 2, 3, 4, 5, 6 };
        var originalSha = ComputeBytesSha256(originalBytes);
        var originalTime = new DateTime(2023, 5, 5, 12, 0, 0, DateTimeKind.Utc);
        File.WriteAllBytes(target, originalBytes);
        File.SetLastWriteTimeUtc(target, originalTime);

        object snapshot;
        using (var capture = BeginCapture())
        {
            Assert.NotNull(GetCurrentCapture());

            var payload = new byte[] { 7, 8, 9, 10 };
            const uint mismatchedCrc = 0xDEADBEEF;

            var ex = Assert.Throws<IOException>(() =>
            {
                InvokeWriteStream(
                    openInput: () => new MemoryStream(payload),
                    destination: target,
                    expectedSize: payload.Length,
                    expectedCrc: mismatchedCrc);
            });
            Assert.Contains("校验失败", ex.Message);

            // 验证原文件未受破坏
            Assert.True(File.Exists(target), "已有目标文件必须保持存在。");
            Assert.Equal(originalBytes, File.ReadAllBytes(target));
            Assert.Equal(originalSha, ComputeSha256(target));
            Assert.InRange(Math.Abs((File.GetLastWriteTimeUtc(target) - originalTime).TotalSeconds), 0, 2);

            // 验证无 pending 临时残留
            Assert.Empty(Directory.GetFiles(_root, ".filebox-pending-*", SearchOption.AllDirectories));

            snapshot = GetSnapshot(capture);
        }

        // 验证失败场景下未调用 publish 阶段
        var stages = ParseStagesFromSnapshot(snapshot, out _).ToDictionary(s => s.Stage, s => s);
        Assert.True(stages.ContainsKey("publish"));
        Assert.Equal(0, stages["publish"].Calls);

        // Capture 退出后恢复为空
        Assert.Null(GetCurrentCapture());
    }

    [Fact]
    public void Snapshot_ContainsNoFilePathsContentOrPasswords()
    {
        var sensitiveSubdir = Path.Combine(_root, "ClassifiedTopSecretDir_XYZ");
        Directory.CreateDirectory(sensitiveSubdir);
        var sensitiveFileName = "Vault_Access_Token_File.bin";
        var target = Path.Combine(sensitiveSubdir, sensitiveFileName);

        const string secretPasswordText = "SuperSecret_P@ssw0rd!_12345678";
        var payload = System.Text.Encoding.UTF8.GetBytes($"CONTENT_HEADER:{secretPasswordText}:CONTENT_FOOTER");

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

        // 确保 JSON 不包含任何敏感词汇、文件名、目录名或密码内容
        Assert.DoesNotContain("ClassifiedTopSecretDir_XYZ", rawJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Vault_Access_Token_File", rawJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(secretPasswordText, rawJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("SuperSecret", rawJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("P@ssw0rd!", rawJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("CONTENT_HEADER", rawJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(_root, rawJson, StringComparison.OrdinalIgnoreCase);

        // 确保结构符合契约且 stages 数组非空
        Assert.NotEmpty(stages);
        using var doc = JsonDocument.Parse(rawJson);
        var root = doc.RootElement;
        Assert.True(root.TryGetProperty("stages", out var stagesProp));
        Assert.Equal(JsonValueKind.Array, stagesProp.ValueKind);

        foreach (var item in stagesProp.EnumerateArray())
        {
            Assert.True(item.TryGetProperty("stage", out var stageElem) && stageElem.ValueKind == JsonValueKind.String);
            Assert.True(item.TryGetProperty("calls", out var callsElem) && callsElem.ValueKind == JsonValueKind.Number);
            Assert.True(item.TryGetProperty("milliseconds", out var msElem) && msElem.ValueKind == JsonValueKind.Number);

            // 不应有文件、路径或输入相关属性
            Assert.False(item.TryGetProperty("path", out _));
            Assert.False(item.TryGetProperty("destination", out _));
            Assert.False(item.TryGetProperty("content", out _));
            Assert.False(item.TryGetProperty("password", out _));
        }
    }

    #region Reflection & Helper Methods

    private sealed record StageMetric(string Stage, long Calls, double Milliseconds);

    private static IDisposable BeginCapture()
    {
        var method = DiagnosticsType.GetMethod(
            "BeginCapture",
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("未找到 ArchiveWriteDiagnostics.BeginCapture 方法。");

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
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("未找到 Capture.Snapshot 方法。");

        return method.Invoke(capture, null)!;
    }

    private static List<StageMetric> ParseStagesFromSnapshot(object snapshot, out string rawJson)
    {
        rawJson = JsonSerializer.Serialize(snapshot);
        using var doc = JsonDocument.Parse(rawJson);
        var root = doc.RootElement;

        Assert.True(root.TryGetProperty("stages", out var stagesElement), "Snapshot JSON 必须包含 stages 属性。");
        Assert.Equal(JsonValueKind.Array, stagesElement.ValueKind);

        var list = new List<StageMetric>();
        foreach (var element in stagesElement.EnumerateArray())
        {
            var stage = element.GetProperty("stage").GetString()!;
            var calls = element.GetProperty("calls").GetInt64();
            var ms = element.GetProperty("milliseconds").GetDouble();
            list.Add(new StageMetric(stage, calls, ms));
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
        if (!fullRoot.StartsWith(tempPrefix, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("临时路径非法。");
        if (Directory.Exists(fullRoot)) Directory.Delete(fullRoot, recursive: true);
    }

    #endregion
}

using System.Reflection;
using System.Text.Json;
using UnZipTool.Core.Services;
using Xunit;

namespace UnZipTool.Tests;

public sealed class EngineNativeThreadDiagnosticsTests
{
    private static readonly Type Diagnostics = typeof(ArchiveService).Assembly.GetType("UnZipTool.Core.IO.ArchiveWriteDiagnostics")!;
    private static IDisposable Begin() => (IDisposable)Diagnostics.GetMethod("BeginCapture")!.Invoke(null, null)!;
    private static JsonDocument Snapshot(IDisposable capture) =>
        JsonDocument.Parse(JsonSerializer.Serialize(capture.GetType().GetMethod("Snapshot")!.Invoke(capture, null)));
    private static IDisposable Measure(IDisposable capture, string stage)
    {
        var stageType = Diagnostics.GetNestedType("Stage", BindingFlags.NonPublic)!;
        return (IDisposable)capture.GetType().GetMethod("Measure", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(capture, new[] { Enum.Parse(stageType, stage) })!;
    }

    [Fact]
    public void EmptyCapture_KeepsOldStagesAndDoesNotInventCpuSamples()
    {
        using var capture = Begin();
        using var json = Snapshot(capture);
        var stages = json.RootElement.GetProperty("stages").EnumerateArray().ToDictionary(item => item.GetProperty("stage").GetString()!);
        Assert.Equal(17, stages.Count);
        foreach (var oldStage in new[] { "path_validation", "directory_create", "input_open", "file_create",
            "read_decode", "check_content", "write_buffer", "progress_callback", "decoder_close", "flush_buffer",
            "metadata", "output_close", "publish", "cleanup" }) Assert.True(stages.ContainsKey(oldStage));
        foreach (var row in stages.Values)
        {
            Assert.Equal(0, row.GetProperty("thread_cpu_calls").GetInt64());
            Assert.Equal(0, row.GetProperty("thread_cpu_unavailable_calls").GetInt64());
            Assert.Equal(JsonValueKind.Null, row.GetProperty("thread_kernel_milliseconds").ValueKind);
            Assert.Equal(JsonValueKind.Null, row.GetProperty("thread_user_milliseconds").ValueKind);
        }
    }

    [Fact]
    public void NonCpuStage_DoesNotQueryThreadCpu()
    {
        using var capture = Begin();
        using (Measure(capture, "Metadata")) { }
        using var json = Snapshot(capture);
        var row = json.RootElement.GetProperty("stages").EnumerateArray().Single(item => item.GetProperty("stage").GetString() == "metadata");
        Assert.Equal(1, row.GetProperty("calls").GetInt64());
        Assert.Equal(0, row.GetProperty("thread_cpu_calls").GetInt64());
        Assert.Equal(0, row.GetProperty("thread_cpu_unavailable_calls").GetInt64());
    }

    [Fact]
    public void MissingAncestor_KeepsOriginalNativeErrorBeforeCpuAccounting()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var capture = Begin();
        var guard = typeof(ArchiveService).Assembly.GetType("UnZipTool.Core.IO.ArchivePathGuard")!;
        var missing = Path.Combine(Path.GetTempPath(), "FILEBOX-missing-native-" + Guid.NewGuid().ToString("N"), "child");
        guard.GetMethod("ValidateRoot")!.Invoke(null, new object[] { missing });
        using var json = Snapshot(capture);
        var rows = json.RootElement.GetProperty("stages").EnumerateArray().ToDictionary(item=>item.GetProperty("stage").GetString()!);
        Assert.True(rows["attribute_query"].GetProperty("calls").GetInt64() > 0);
        Assert.Equal(0, rows["attribute_fallback"].GetProperty("calls").GetInt64());
        Assert.False(Directory.Exists(missing));
    }
    [Fact]
    public void CrossThreadMeasurement_IsUnavailableInsteadOfSubtractingDifferentThreads()
    {
        using var capture = Begin();
        var measurement = Measure(capture, "OutputClose");
        Exception? failure = null;
        var thread = new Thread(() => { try { measurement.Dispose(); } catch (Exception ex) { failure = ex; } });
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(5)));
        Assert.Null(failure);
        using var json = Snapshot(capture);
        var row = json.RootElement.GetProperty("stages").EnumerateArray().Single(item => item.GetProperty("stage").GetString() == "output_close");
        Assert.Equal(1, row.GetProperty("calls").GetInt64());
        Assert.Equal(0, row.GetProperty("thread_cpu_calls").GetInt64());
        Assert.Equal(1, row.GetProperty("thread_cpu_unavailable_calls").GetInt64());
        Assert.Equal(JsonValueKind.Null, row.GetProperty("thread_kernel_milliseconds").ValueKind);
    }
}
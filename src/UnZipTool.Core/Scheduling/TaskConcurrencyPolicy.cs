namespace UnZipTool.Core.Scheduling;

/// <summary>
/// 多任务调度并发策略。
/// 规则：
/// 默认并发 = min(2, max(1, CPU核数 - 1))
/// 允许设置范围 = 1 .. min(4, max(1, CPU核数 - 1))
/// </summary>
public static class TaskConcurrencyPolicy
{
    public static int SystemCpuCount => Environment.ProcessorCount;

    public static int ComputeDefaultConcurrency(int cpuCount)
    {
        var effective = Math.Max(1, cpuCount - 1);
        return Math.Min(2, effective);
    }

    public static int ComputeMaxConcurrency(int cpuCount)
    {
        var effective = Math.Max(1, cpuCount - 1);
        return Math.Min(4, effective);
    }

    public static int ComputeMinConcurrency() => 1;

    public static int DefaultConcurrency => ComputeDefaultConcurrency(SystemCpuCount);

    public static int MinConcurrency => ComputeMinConcurrency();

    public static int MaxConcurrency => ComputeMaxConcurrency(SystemCpuCount);

    public static int Clamp(int requested, int? cpuCount = null)
    {
        var cpu = cpuCount ?? SystemCpuCount;
        var min = ComputeMinConcurrency();
        var max = ComputeMaxConcurrency(cpu);
        return Math.Clamp(requested, min, max);
    }
}

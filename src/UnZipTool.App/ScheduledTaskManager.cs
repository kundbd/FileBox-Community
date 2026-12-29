using System.Diagnostics;
using System.IO;
using System.Text;
using System.Xml.Linq;

namespace UnZipTool.App;

/// <summary>自动任务的运行频率。</summary>
internal enum AutoExtractSchedule
{
    /// <summary>每小时一次。</summary>
    Hourly,

    /// <summary>每 6 小时一次。</summary>
    EverySixHours,

    /// <summary>每天一次。</summary>
    Daily,

    /// <summary>每次登录后一次。</summary>
    AtLogon,
}

/// <summary>仅管理同一可执行文件注册的单一智能解压动作。</summary>
internal static class ScheduledTaskManager
{
    public const string TaskName = "FileBox.Community.AutoExtract";
    public const string RunSwitch = "--auto-extract";

    internal enum Registration { Missing, Enabled, Disabled, Foreign, Unknown }
    internal readonly record struct Status(Registration State,
        (AutoExtractSchedule Schedule, int Hour)? Schedule = null, string? Error = null);
    internal readonly record struct Result(int ExitCode, string Output, string Error = "")
    {
        public string Detail => !string.IsNullOrWhiteSpace(Error) ? Error.Trim()
            : !string.IsNullOrWhiteSpace(Output) ? Output.Trim() : $"退出码 {ExitCode}";
    }

    internal delegate Result Command(IReadOnlyList<string> arguments);

    // The console utility and Win32Exception may use different display
    // languages. Match the complete diagnostic, not an arbitrary suffix.
    private static bool IsMissingMessage(string detail)
    {
        var text = detail.Trim();
        var native = new System.ComponentModel.Win32Exception(2).Message.Trim();
        if (text.Equals(native, StringComparison.OrdinalIgnoreCase)) return true;
        var separator = text.IndexOfAny([':', '：']);
        if (separator >= 0)
        {
            var label = text[..separator].Trim();
            if (!label.Equals("ERROR", StringComparison.OrdinalIgnoreCase) && label is not ("错误" or "錯誤"))
                return false;
            text = text[(separator + 1)..].Trim();
        }
        return text.Equals(native, StringComparison.OrdinalIgnoreCase)
            || text.Equals("The system cannot find the file specified.", StringComparison.OrdinalIgnoreCase)
            || text is "系统找不到指定的文件。" or "系統找不到指定的檔案。";
    }

    // The task name alone is insufficient for either /Delete or /Create /F.
    internal static Status Query(string? executable, Command? run = null)
    {
        if (string.IsNullOrWhiteSpace(executable) || !Path.IsPathFullyQualified(executable))
            return new(Registration.Unknown, Error: "无法确定当前程序路径。");
        var result = (run ?? RunSchtasks)(["/Query", "/TN", TaskName, "/XML"]);
        if (result.ExitCode != 0)
        {
            // schtasks frequently returns 1 both for missing tasks and for access
            // errors. Only a definite file-not-found result counts as absent.
            if (result.ExitCode == unchecked((int)0x80070002) ||
                (result.ExitCode is 1 or 2 && IsMissingMessage(result.Detail) &&
                    (string.IsNullOrWhiteSpace(result.Output) || IsMissingMessage(result.Output))))
                return new(Registration.Missing);
            return new(Registration.Unknown, Error: "查询计划任务失败。" + result.Detail);
        }

        try
        {
            var root = ReadTask(result.Output);
            var ns = root.Name.Namespace;
            var groups = root.Elements(ns + "Actions").ToList();
            if (groups.Count != 1) return new(Registration.Unknown, Error: "无法识别计划任务的操作。");
            var actions = groups[0].Elements().ToList();
            if (actions.Count != 1 || actions[0].Name != ns + "Exec") return ForeignTask();
            var action = actions[0];
            var paths = action.Elements(ns + "Command").ToList();
            var arguments = action.Elements(ns + "Arguments").ToList();
            if (paths.Count != 1 || arguments.Count != 1 || paths[0].HasElements || arguments[0].HasElements ||
                !string.Equals(arguments[0].Value.Trim(), RunSwitch, StringComparison.Ordinal))
                return ForeignTask();

            var path = paths[0].Value.Trim();
            if (path.Length >= 2 && path[0] == '"' && path[^1] == '"') path = path[1..^1];
            if (path.Contains('"') || path.Contains('%') || !Path.IsPathFullyQualified(path)
                || !string.Equals(Path.GetFullPath(path), Path.GetFullPath(executable), StringComparison.OrdinalIgnoreCase))
                return ForeignTask();

            var enabled = root.Element(ns + "Settings")?.Element(ns + "Enabled")?.Value;
            var state = enabled is "false" or "0" ? Registration.Disabled : Registration.Enabled;
            return new(state, ParseSchedule(root));
        }
        catch (Exception ex) when (ex is System.Xml.XmlException or InvalidDataException or ArgumentException or IOException or NotSupportedException)
        {
            return new(Registration.Unknown, Error: "无法核实计划任务。" + ex.Message);
        }

        static Status ForeignTask() => new(Registration.Foreign, Error: "同名计划任务属于其他程序或使用了不同操作，已保留。");
    }

    private static XElement ReadTask(string xml)
    {
        using var text = new StringReader(xml);
        using var reader = System.Xml.XmlReader.Create(text, new System.Xml.XmlReaderSettings
        {
            DtdProcessing = System.Xml.DtdProcessing.Prohibit, XmlResolver = null,
            MaxCharactersInDocument = 1_048_576
        });
        var root = XDocument.Load(reader).Root;
        if (root?.Name.LocalName != "Task") throw new InvalidDataException("任务定义无效。");
        return root;
    }

    internal static (AutoExtractSchedule Schedule, int Hour)? ParseSchedule(string xml)
    {
        try { return ParseSchedule(ReadTask(xml)); }
        catch (Exception ex) when (ex is System.Xml.XmlException or InvalidDataException) { return null; }
    }

    private static (AutoExtractSchedule Schedule, int Hour)? ParseSchedule(XElement root)
    {
        var triggers = root.Element(root.Name.Namespace + "Triggers");
        if (triggers is null) return null;
        var enabled = triggers.Elements().Where(t =>
            !t.Elements().Any(e => e.Name.LocalName == "Enabled" && e.Value is "false" or "0")).ToList();
        if (enabled.Count != 1) return null;
        var trigger = enabled[0];
        if (trigger.Name.LocalName == "LogonTrigger") return (AutoExtractSchedule.AtLogon, 12);
        var interval = trigger.Descendants().FirstOrDefault(e => e.Name.LocalName == "Interval")?.Value;
        if (interval == "PT1H") return (AutoExtractSchedule.Hourly, 12);
        if (interval == "PT6H") return (AutoExtractSchedule.EverySixHours, 12);
        if (interval is not null) return null;
        if (trigger.Descendants().Any(e => e.Name.LocalName == "DaysInterval" && e.Value == "1"))
        {
            var boundary = trigger.Elements().FirstOrDefault(e => e.Name.LocalName == "StartBoundary")?.Value;
            if (DateTime.TryParse(boundary, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var time)) return (AutoExtractSchedule.Daily, time.Hour);
        }
        return null;
    }

    public static string? Register(string? exePath, AutoExtractSchedule schedule, int hour = 12, Command? run = null)
    {
        var status = Query(exePath, run);
        if (status.Error is not null) return status.Error;
        if (exePath!.Contains('%') || exePath.Contains('"'))
            return "程序路径包含计划任务无法安全处理的字符。";
        var command = $"\"{Path.GetFullPath(exePath)}\" {RunSwitch}";
        var args = new List<string> { "/Create", "/TN", TaskName, "/TR", command };
        // Without /F a task concurrently registered by another installation is not overwritten.
        if (status.State is Registration.Enabled or Registration.Disabled) args.Add("/F");

        switch (schedule)
        {
            case AutoExtractSchedule.Hourly:
                args.AddRange(["/SC", "HOURLY", "/MO", "1"]);
                break;

            case AutoExtractSchedule.EverySixHours:
                args.AddRange(["/SC", "HOURLY", "/MO", "6"]);
                break;

            case AutoExtractSchedule.Daily:
                args.AddRange(["/SC", "DAILY", "/ST", $"{Math.Clamp(hour, 0, 23):D2}:00"]);
                break;

            case AutoExtractSchedule.AtLogon:
                args.AddRange(["/SC", "ONLOGON"]);
                break;

            default:
                return "未知的运行频率。";
        }

        var result = (run ?? RunSchtasks)(args);

        if (result.ExitCode != 0) return "注册计划任务失败。" + result.Detail;
        return null;
    }

    public static string? UnregisterForExecutable(string? executable) =>
        UnregisterForExecutable(executable, RunSchtasks);

    internal static string? UnregisterForExecutable(string? executable, Command run, bool reportForeign = false)
    {
        var status = Query(executable, run);
        if (status.State == Registration.Missing || status.State == Registration.Foreign && !reportForeign) return null;
        if (status.State is not (Registration.Enabled or Registration.Disabled)) return status.Error;
        var result = run(["/Delete", "/TN", TaskName, "/F"]);
        return result.ExitCode == 0 ? null : "删除计划任务失败。" + result.Detail;
    }

    public static string? Unregister() =>
        UnregisterForExecutable(Environment.ProcessPath, RunSchtasks, reportForeign: true);

    /// <summary>频率的中文说明。</summary>
    public static string DescribeSchedule(AutoExtractSchedule schedule, int hour = 12) => schedule switch
    {
        AutoExtractSchedule.Hourly => "每小时",
        AutoExtractSchedule.EverySixHours => "每 6 小时",
        AutoExtractSchedule.Daily => $"每天 {Math.Clamp(hour, 0, 23):D2}:00",
        AutoExtractSchedule.AtLogon => "每次登录后",
        _ => "未知",
    };

    /// <summary>读取计划任务的"下次运行时间"，用于界面展示；读不到返回 null。</summary>
    public static string? TryGetNextRunTime()
    {
        var result = RunSchtasks(["/Query", "/TN", TaskName, "/FO", "LIST"]);
        return result.ExitCode == 0 ? ParseNextRunTime(result.Output) : null;
    }

    internal static string? ParseNextRunTime(string output)
    {
        foreach (var line in output.Split('\n'))
        {
            var separator = line.IndexOfAny([':', '：']);
            if (separator < 0) continue;
            var label = line[..separator].Trim();
            if (!label.Equals("Next Run Time", StringComparison.OrdinalIgnoreCase)
                && label is not ("下次运行时间" or "下次執行時間")) continue;
            var value = line[(separator + 1)..].Trim();
            return value is "" or "N/A" or "不适用" or "不適用" ? null : value;
        }
        return null;
    }

    // ───────────────────────── 私有实现 ─────────────────────────

    private static Result RunSchtasks(IReadOnlyList<string> arguments) =>
        RunSchtasksAsync(arguments).GetAwaiter().GetResult();

    private static async Task<Result> RunSchtasksAsync(IReadOnlyList<string> arguments)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var startInfo = new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "schtasks.exe"),
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = ConsoleEncoding,
            StandardErrorEncoding = ConsoleEncoding,
        };
        foreach (var argument in arguments) startInfo.ArgumentList.Add(argument);

        try
        {
            using var process = Process.Start(startInfo);
            if (process is null) return new(-1, "", "无法启动 schtasks.exe。");
            process.StandardInput.Close();
            return await ReadResultAsync(process.StandardOutput, process.StandardError,
                process.WaitForExitAsync(timeout.Token), () => process.ExitCode,
                () => { if (!process.HasExited) process.Kill(); }, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return new(-1, "", ex.Message);
        }
    }

    internal static async Task<Result> ReadResultAsync(TextReader stdout, TextReader stderr,
        Task exited, Func<int> exitCode, Action terminate, CancellationToken timeout)
    {
        var output = stdout.ReadToEndAsync(timeout);
        var error = stderr.ReadToEndAsync(timeout);
        try
        {
            await Task.WhenAll(exited, output, error).WaitAsync(timeout).ConfigureAwait(false);
            return new(exitCode(), await output.ConfigureAwait(false), await error.ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            try { terminate(); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                return new(-1, "", "查询或更新计划任务超时，无法确认进程状态。" + ex.Message);
            }
            return new(-1, "", "查询或更新计划任务超时，请刷新状态后再试。");
        }
    }

    private static Encoding ConsoleEncoding { get; } = ResolveConsoleEncoding();

    private static Encoding ResolveConsoleEncoding()
    {
        try
        {
            // 需要先注册代码页提供程序才能拿到 936 这类传统编码
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(GetOemCodePage());
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            return Encoding.UTF8;
        }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern uint GetOEMCP();

    private static int GetOemCodePage()
    {
        try
        {
            return (int)GetOEMCP();
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException)
        {
            return 936;
        }
    }
}

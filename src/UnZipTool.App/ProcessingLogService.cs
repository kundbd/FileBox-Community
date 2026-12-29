using System.Globalization;
using System.Text;
using UnZipTool.App.ViewModels;

namespace UnZipTool.App;

/// <summary>Advanced reports use existing task facts, not passwords, options or guessed diagnostics.</summary>
internal static class ProcessingLogService
{

    internal static string Summary(IEnumerable<ProcessingRecord> records)
    {
        var rows = records.ToArray();
        var elapsed = rows.Sum(r => Duration(r) ?? 0);
        return $"高级日志 · 共 {rows.Length} 项 · 成功 {rows.Count(r => r.State == ProcessingState.Success)} · "
            + $"失败 {rows.Count(r => r.State == ProcessingState.Failed)} · 跳过 {rows.Count(r => r.State == ProcessingState.Skipped)} · "
            + $"取消 {rows.Count(r => r.State == ProcessingState.Cancelled)} · 已结束记录累计时长 {elapsed:0.###} 秒（含等待，可重叠）。";
    }

    internal static string Details(ProcessingRecord record)
        => $"操作：{record.OperationText}\n来源：{record.Source}\n结果：{record.Destination}\n状态：{record.StateText}\n"
            + $"创建时间：{record.CreatedAt:yyyy-MM-dd HH:mm:ss}\n结束时间：{(record.FinishedAt is { } end ? end.ToString("yyyy-MM-dd HH:mm:ss") : "尚未结束")}\n"
            + $"记录时长（含等待）：{(Duration(record) is { } duration ? duration.ToString("0.###", CultureInfo.CurrentCulture) + " 秒" : "尚未结束")}\n详情：{record.Detail}";

    private static double? Duration(ProcessingRecord record)
        => record.FinishedAt is { } end ? Math.Max(0, (end - record.CreatedAt).TotalSeconds) : null;

    internal static string BuildCsv(IEnumerable<ProcessingRecord> records)
    {
        var output = new StringBuilder("操作,名称,来源,结果位置,状态,创建时间,结束时间,记录时长秒（含等待）,详情\r\n");
        foreach (var row in records)
        {
            var cells = new[] { row.OperationText, row.Name, row.Source, row.Destination, row.StateText,
                row.CreatedAt.ToString("O"), row.FinishedAt?.ToString("O") ?? string.Empty,
                Duration(row)?.ToString("0.###", CultureInfo.InvariantCulture) ?? string.Empty, row.Detail };
            output.AppendJoin(',', cells.Select(CsvCell)).Append("\r\n");
        }
        return output.ToString();
    }

    // Protect spreadsheet users from formulas in archive-controlled names or exception text.
    private static string CsvCell(string value)
    {
        var start = value.AsSpan().TrimStart();
        if (!start.IsEmpty && (start[0] is '=' or '+' or '-' or '@' || value[0] is '\t' or '\r' or '\n'))
            value = "'" + value;
        return "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }
}

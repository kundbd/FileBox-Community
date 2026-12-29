using UnZipTool.App;
using UnZipTool.App.ViewModels;

namespace UnZipTool.Tests;

public class ProcessingLogServiceTests
{
    [Theory]
    [InlineData("归档.zip")]
    [InlineData("local.zip")]
    [InlineData("book.tar.gz")]
    [InlineData("纸张 & 文件.7z")]
    public void ExportIncludesFullFailureDetails(string name)
    {
        var row = new ProcessingRecord(ProcessingOperation.Extract,name,"output") { State=ProcessingState.Failed, Detail="CRC 校验失败。" };
        var csv = ProcessingLogService.BuildCsv([row]);
        Assert.Contains("CRC 校验失败。", csv);
        Assert.Contains(name, csv);
        Assert.Equal("CRC 校验失败。", row.Detail);
    }

    [Theory]
    [InlineData("=HYPERLINK(\"test\")")]
    [InlineData(" +1+1")]
    [InlineData("@SUM(1,1)")]
    [InlineData("\t=1+1")]
    public void ArchiveNamesCannotBecomeSpreadsheetFormulas(string name)
    {
        var row=new ProcessingRecord(ProcessingOperation.Compress,"input","output",name);
        var csv = ProcessingLogService.BuildCsv([row]);
        Assert.Contains("\"'"+name.Replace("\"","\"\""),csv);
    }

    [Fact] public void ReportsUseRealTimesAndQuoteMultilineErrors()
    {
        var row=new ProcessingRecord(ProcessingOperation.Extract,"中文.zip","目录"){State=ProcessingState.Failed,Detail="第一行,原因\n第二行\"详情\""};
        row.FinishedAt=row.CreatedAt.AddSeconds(2.5);
        var csv = ProcessingLogService.BuildCsv([row]);
        Assert.Contains("\"2.5\"",csv);
        Assert.Contains("\"第一行,原因\n第二行\"\"详情\"\"\"",csv);
        Assert.Contains("含等待",ProcessingLogService.Details(row));
        Assert.Contains("失败 1",ProcessingLogService.Summary([row]));
    }
    [Fact] public void RunningRecordsDoNotInventCompletionTimes()
    {
        var row=new ProcessingRecord(ProcessingOperation.Extract,"test.zip","out"){State=ProcessingState.Running};
        Assert.Contains("尚未结束",ProcessingLogService.Details(row));
    }

    [Fact] public void ExportNeverSerializesInternalTaskOptions()
    {
        var row=new ProcessingRecord(ProcessingOperation.Compress,"input","output"){Tag=new {Password="secret-only-in-memory"}};
        var csv = ProcessingLogService.BuildCsv([row]);
        Assert.DoesNotContain("secret-only-in-memory",csv);
    }
    [Fact] public void EmptyExportHasOnlyOneHeader()
        => Assert.Single(ProcessingLogService.BuildCsv([]).Split("\r\n", StringSplitOptions.RemoveEmptyEntries));
}

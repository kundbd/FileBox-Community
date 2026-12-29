using UnZipTool.App;
using static UnZipTool.App.ScheduledTaskManager;

namespace UnZipTool.Tests;

public sealed class ScheduledTaskLanguageTests
{
    private static readonly string Executable = Path.Combine(Path.GetTempPath(), "FileBox.exe");

    [Theory]
    [InlineData(1, "ERROR: The system cannot find the file specified.\r\n")]
    [InlineData(1, "错误: 系统找不到指定的文件。")]
    [InlineData(1, "錯誤：系統找不到指定的檔案。")]
    [InlineData(2, "ERROR: 系統找不到指定的檔案。")]
    [InlineData(1, "错误： The system cannot find the file specified.")]
    [InlineData(2, "系统找不到指定的文件。")]
    public void MissingTaskDoesNotDependOnTheProcessLanguage(int exitCode, string message)
    {
        Result Missing(IReadOnlyList<string> args)
        {
            Assert.Equal(["/Query", "/TN", TaskName, "/XML"], args);
            return new(exitCode, "", message);
        }
        Assert.Equal(Registration.Missing, Query(Executable, Missing).State);
        Assert.Equal(Registration.Missing, Query(Executable, _ => new(exitCode, message)).State);
        Assert.Null(UnregisterForExecutable(Executable, Missing));
    }

    [Theory]
    [InlineData(1, "ERROR: Access is denied.")]
    [InlineData(1, "错误: 拒绝访问。")]
    [InlineData(1, "錯誤：拒絕存取。")]
    [InlineData(5, "ERROR: The system cannot find the file specified.")]
    [InlineData(1, "Access denied: The system cannot find the file specified.")]
    [InlineData(1, "ERROR: Access is denied.\r\nERROR: The system cannot find the file specified.")]
    [InlineData(1, "ERROR: The system cannot find the file specified. Another error.")]
    [InlineData(1, "ERROR: The system cannot find the path specified.")]
    public void AmbiguousErrorsNeverAuthorizeAChange(int exitCode, string message)
    {
        Result Unknown(IReadOnlyList<string> args)
        {
            Assert.Equal("/Query", args[0]);
            return new(exitCode, "", message);
        }
        Assert.Equal(Registration.Unknown, Query(Executable, Unknown).State);
        Assert.NotNull(Register(Executable, AutoExtractSchedule.Daily, run: Unknown));
        Assert.NotNull(UnregisterForExecutable(Executable, Unknown));
    }

    [Theory]
    [InlineData("Next Run Time:     07:35:00", "07:35:00")]
    [InlineData("下次运行时间: 07:35", "07:35")]
    [InlineData("  下次執行時間： 07:35", "07:35")]
    [InlineData("Last Run Time: 07:35", null)]
    [InlineData("下次執行時間: 不適用", null)]
    [InlineData("Next Run Time: N/A", null)]
    public void NextRunUsesOnlyTheRecognizedLocalLabel(string line, string? expected)
    {
        Assert.Equal(expected, ParseNextRunTime("TaskName: sample\r\n" + line + "\r\nStatus: Ready"));
    }

    [Fact]
    public void ConflictingOutputAndErrorStreamsLeaveStatusUnknown()
    {
        Assert.Equal(Registration.Unknown, Query(Executable, _ =>
            new(1, "Access denied.", "ERROR: The system cannot find the file specified.")).State);
    }
}

using System.ComponentModel;
using System.Xml.Linq;
using UnZipTool.App;
using static UnZipTool.App.ScheduledTaskManager;

namespace UnZipTool.Tests;

/// <summary>All operations use a synthetic result provider. Never invoke the Windows task service.</summary>
public sealed class ScheduledTaskSafetyTests
{
    private static readonly string Executable = Path.Combine(Path.GetTempPath(), "测试程序 & 1", "FileBox.exe");

    private static string Definition(string path, string arguments = RunSwitch, bool disabled = false, bool multiple = false)
    {
        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        var action = new XElement(ns + "Exec",
            new XElement(ns + "Command", path), new XElement(ns + "Arguments", arguments));
        return new XElement(ns + "Task",
            new XElement(ns + "Triggers", new XElement(ns + "LogonTrigger")),
            new XElement(ns + "Settings", new XElement(ns + "Enabled", !disabled)),
            new XElement(ns + "Actions", action, multiple ? action : null)).ToString();
    }

    [Fact]
    public void OnlyExplicitlyMissingTasksAreTreatedAsAbsent()
    {
        Result Missing(IReadOnlyList<string> args)
        {
            Assert.Equal(["/Query", "/TN", TaskName, "/XML"], args);
            return new(1, "", "ERROR: " + new Win32Exception(2).Message);
        }
        Assert.Equal(Registration.Missing, Query(Executable, Missing).State);
        Assert.Null(UnregisterForExecutable(Executable, Missing));
        Assert.Equal(Registration.Unknown, Query(Executable, _ => new(1, "", "Access denied")).State);
        Assert.Equal(Registration.Unknown, Query(Executable, _ => new(2, "", "unknown error")).State);
    }

    [Theory]
    [InlineData(1, "access denied")]
    [InlineData(-1, "timeout")]
    [InlineData(0, "broken xml")]
    [InlineData(0, "<Task/>")]
    [InlineData(0, "<!DOCTYPE Task [<!ENTITY x 'a'>]><Task/>")]
    public void QueryFailureDoesNotDeleteReplaceOrDisplayAsDisabled(int code, string response)
    {
        Result Run(IReadOnlyList<string> args)
        {
            Assert.Equal("/Query", args[0]);
            return new(code, response);
        }
        var status = Query(Executable, Run);
        Assert.Equal(Registration.Unknown, status.State);
        Assert.Null(AutoExtractView.DescribeStatus(status, configured: true, null).Checked);
        Assert.NotNull(UnregisterForExecutable(Executable, Run));
        Assert.NotNull(Register(Executable, AutoExtractSchedule.Daily, run: Run));
    }

    [Fact]
    public void InvalidExecutableNeverAuthorizesAnyCommand()
    {
        foreach (var path in new string?[] { null, "", "FileBox.exe" })
            Assert.NotNull(UnregisterForExecutable(path, _ => throw new InvalidOperationException("unexpected query")));
    }

    [Fact]
    public void SameNameIsInsufficientToReplaceOrRemoveAnotherAction()
    {
        foreach (var xml in new[]
        {
            Definition(Executable + ".other"), Definition(Executable, "--different"),
            Definition(Executable, RunSwitch + " extra"), Definition("FileBox.exe"),
            Definition(Executable, multiple: true), Definition(Executable, "")
        })
        {
            Result Run(IReadOnlyList<string> args)
            {
                Assert.Equal("/Query", args[0]);
                return new(0, xml);
            }
            Assert.Equal(Registration.Foreign, Query(Executable, Run).State);
            Assert.Null(UnregisterForExecutable(Executable, Run));
            Assert.NotNull(UnregisterForExecutable(Executable, Run, reportForeign: true));
            Assert.NotNull(Register(Executable, AutoExtractSchedule.AtLogon, run: Run));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExactActionCanBeRemovedAndADeletionErrorRestoresRealStatus(bool disabled)
    {
        int deletes = 0;
        Result Run(IReadOnlyList<string> args)
        {
            if (args[0] == "/Query") return new(0, Definition("\"" + Executable.ToUpperInvariant() + "\"", disabled: disabled));
            Assert.Equal(["/Delete", "/TN", TaskName, "/F"], args);
            return ++deletes == 1 ? new(1, "", "denied") : new(0, "");
        }
        Assert.Contains("denied", UnregisterForExecutable(Executable, Run));
        var status = Query(Executable, Run);
        Assert.Equal(disabled ? Registration.Disabled : Registration.Enabled, status.State);
        Assert.Equal(!disabled, AutoExtractView.DescribeStatus(status, true, null).Checked);
        Assert.Equal(AutoExtractSchedule.AtLogon, status.Schedule?.Schedule);
        Assert.Null(UnregisterForExecutable(Executable, Run));
        Assert.Equal(2, deletes);
    }

    [Fact]
    public void FirstRegistrationCannotForceReplaceAnInterveningTask()
    {
        int creates = 0;
        Result Run(IReadOnlyList<string> args)
        {
            if (args[0] == "/Query") return new(unchecked((int)0x80070002), "");
            Assert.Equal("/Create", args[0]);
            Assert.DoesNotContain("/F", args);
            Assert.Contains($"\"{Executable}\" {RunSwitch}", args);
            Assert.Contains("19:00", args);
            creates++;
            return new(0, "");
        }
        Assert.Null(Register(Executable, AutoExtractSchedule.Daily, 19, Run));
        Assert.Equal(1, creates);
    }

    private sealed class PendingReader : TextReader
    {
        public TaskCompletionSource<string> Value { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Started { get; private set; }
        public override Task<string> ReadToEndAsync(CancellationToken cancellationToken)
        {
            Started = true;
            return Value.Task;
        }
    }

    [Fact]
    public async Task BothPipesStartDrainingBeforeTheProcessExits()
    {
        var stdout = new PendingReader();
        var stderr = new PendingReader();
        var exit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var read = ReadResultAsync(stdout, stderr, exit.Task, () => 7, () => throw new InvalidOperationException(), default);
        Assert.True(stdout.Started);
        Assert.True(stderr.Started);
        stderr.Value.SetResult("warning");
        stdout.Value.SetResult("output");
        Assert.False(read.IsCompleted);
        exit.SetResult();
        Assert.Equal(new Result(7, "output", "warning"), await read.WaitAsync(TimeSpan.FromSeconds(3)));
    }

    [Fact]
    public async Task TimeoutIncludesHungOutputReadersEvenAfterProcessExit()
    {
        using var cancel = new CancellationTokenSource();
        var stdout = new PendingReader();
        int terminations = 0;
        var read = ReadResultAsync(stdout, new StringReader(""), Task.CompletedTask,
            () => throw new InvalidOperationException(), () => terminations++, cancel.Token);
        cancel.Cancel();
        var result = await read.WaitAsync(TimeSpan.FromSeconds(3));
        stdout.Value.SetResult("");
        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("超时", result.Error);
        Assert.Equal(1, terminations);
    }
}

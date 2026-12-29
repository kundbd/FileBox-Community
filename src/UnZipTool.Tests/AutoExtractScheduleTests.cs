using UnZipTool.App;

namespace UnZipTool.Tests;

public class AutoExtractScheduleTests
{
    [Theory]
    [InlineData("PT1H", 0)]
    [InlineData("PT6H", 1)]
    public void ReadsActualRepetitionInsteadOfDefaultingToHourly(string interval, int expected)
    {
        var xml = $"<Task xmlns='http://schemas.microsoft.com/windows/2004/02/mit/task'><Triggers><CalendarTrigger><ScheduleByDay><DaysInterval>1</DaysInterval></ScheduleByDay><Repetition><Interval>{interval}</Interval></Repetition></CalendarTrigger></Triggers></Task>";
        Assert.Equal((AutoExtractSchedule)expected, ScheduledTaskManager.ParseSchedule(xml)?.Schedule);
    }

    [Fact]
    public void KeepsExistingDailyHour()
    {
        var xml = "<Task><Triggers><CalendarTrigger><StartBoundary>2026-10-09T18:00:00</StartBoundary><ScheduleByDay><DaysInterval>1</DaysInterval></ScheduleByDay></CalendarTrigger></Triggers></Task>";
        var schedule = ScheduledTaskManager.ParseSchedule(xml);
        Assert.Equal(AutoExtractSchedule.Daily, schedule?.Schedule);
        Assert.Equal(18, schedule?.Hour);
    }

    [Fact]
    public void RecognizesLogonTrigger()
        => Assert.Equal(AutoExtractSchedule.AtLogon,
            ScheduledTaskManager.ParseSchedule("<Task><Triggers><LogonTrigger/></Triggers></Task>")?.Schedule);

    [Theory]
    [InlineData("broken xml")]
    [InlineData("<Task/>")]
    [InlineData("<Task><Triggers><CalendarTrigger><Repetition><Interval>PT3H</Interval></Repetition></CalendarTrigger></Triggers></Task>")]
    [InlineData("<Task><Triggers><LogonTrigger><Enabled>false</Enabled></LogonTrigger></Triggers></Task>")]
    public void UnknownOrDisabledSchedulesAreNotMisrepresented(string xml)
        => Assert.Null(ScheduledTaskManager.ParseSchedule(xml));
}

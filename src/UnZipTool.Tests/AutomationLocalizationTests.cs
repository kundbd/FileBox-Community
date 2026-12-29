using System.Diagnostics;
using System.IO.Compression;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using UnZipTool.App;
using UnZipTool.Core.Automation;
using UnZipTool.Core.Scheduling;
using UnZipTool.Core.Services;
using Localization = UnZipTool.App.Localization;

namespace UnZipTool.Tests;

[Collection("WPF window")]
public sealed class AutomationLocalizationTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("FileBox-AutomationUi-").FullName;
    private readonly string? _oldAuto = AutoExtractStore.DataDirectoryOverride;
    private readonly string? _oldWorkflow = WorkflowStore.DataDirectoryOverride;
    private readonly AutoExtractOptions _auto;
    private readonly WorkflowOptions _workflow;
    private readonly string _archive;

    public AutomationLocalizationTests()
    {
        AutoExtractStore.DataDirectoryOverride = WorkflowStore.DataDirectoryOverride = Path.Combine(_root, "settings");
        var input = Directory.CreateDirectory(Path.Combine(_root, "input")).FullName;
        _archive = Path.Combine(input, "sample.zip");
        using (var zip = ZipFile.Open(_archive, ZipArchiveMode.Create))
        using (var writer = new StreamWriter(zip.CreateEntry("sample.txt").Open()))
            writer.Write("sample");
        _auto = new(input, Path.Combine(_root, "auto"), SettleSeconds: 0);
        _workflow = new()
        {
            SourceDirectory = input,
            OutputDirectory = Path.Combine(_root, "workflow"),
            MaxRetries = 5,
            SettleSeconds = 17,
            TargetImageFormat = "tiff",
        };
        AutoExtractStore.SaveOptions(_auto);
        WorkflowStore.SaveOptions(_workflow);
    }

    public void Dispose()
    {
        AutoExtractStore.DataDirectoryOverride = _oldAuto;
        WorkflowStore.DataDirectoryOverride = _oldWorkflow;
        Directory.Delete(_root, recursive: true);
    }

    private static readonly AppLanguage[] Languages =
        [AppLanguage.ChineseSimplified, AppLanguage.ChineseTraditional, AppLanguage.English];

    private static void OnUi(Action<Window> check)
    {
        WpfTestApplication.Invoke(() =>
        {
            var app = Application.Current!;
            var original = Localization.Preference;
            if (app.Resources.MergedDictionaries.Count == 0)
            {
                app.Resources.MergedDictionaries.Add(new ModernWpf.ThemeResources());
                app.Resources.MergedDictionaries.Add(new ModernWpf.Controls.XamlControlsResources());
                UnZipTool.App.App.EnsureDesignResources(app);
            }
            Localization.Apply(AppLanguage.ChineseSimplified);
            var window = new Window
            {
                Width = 960, Height = 730, ShowInTaskbar = false,
                ShowActivated = false, Opacity = 0, Left = -10000, Top = -10000,
            };
            try
            {
                window.Show();
                check(window);
            }
            finally
            {
                window.Close();
                Pump();
                Localization.Apply(original);
            }
        });
    }

    private static void Pump() =>
        Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);

    private static void WaitUntil(Func<bool> ready)
    {
        var timer = Stopwatch.StartNew();
        while (!ready())
        {
            if (timer.Elapsed > TimeSpan.FromSeconds(20)) throw new TimeoutException("Automation UI did not settle.");
            Pump();
        }
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) yield return match;
            foreach (var item in Descendants<T>(child)) yield return item;
        }
    }

    private static void CheckLayout(Window window, UserControl view, AppLanguage language, double width)
    {
        window.Width = width;
        Pump();
        window.UpdateLayout();
        var labels = Descendants<TextBlock>(view).Where(label => label.IsVisible)
            .Select(label => label.Text).Where(text => !string.IsNullOrWhiteSpace(text)).ToArray();
        Assert.Contains(Localization.Get(view switch
        {
            WorkflowView => "自动化工作流",
            TaskSchedulerView => "任务调度",
            _ => "智能解压",
        }), labels);
        if (language == AppLanguage.English)
        {
            foreach (var label in labels.Where(text => !Path.IsPathFullyQualified(text)))
                Assert.DoesNotMatch(@"[\u4e00-\u9fff]", label);
        }

        var buttons = Descendants<Button>(view).Where(button => button.IsVisible && button.Content is string or TextBlock).ToList();
        Assert.True(buttons.Count >= 4);
        foreach (var button in buttons)
        {
            var text = button.Content is TextBlock label ? label.Text : button.Content as string;
            Assert.False(string.IsNullOrWhiteSpace(text));
            var position = button.TranslatePoint(new Point(), view);
            Assert.True(position.X >= -1 && position.X + button.ActualWidth <= view.ActualWidth + 1,
                $"{language} {width} '{text}' extends outside {view.GetType().Name}.");
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SwitchingLanguagesKeepsTheSelectedScheduleAndNeverWritesAWindowsTask(bool inline)
    {
        var queries = 0;
        var changes = 0;
        var configBefore = File.ReadAllBytes(AutoExtractStore.ConfigPath);
        OnUi(window =>
        {
            var view = new AutoExtractView(inline, change =>
            {
                // Never execute a supplied callback. This test must be fully local.
                if (change is not null) Interlocked.Increment(ref changes);
                Interlocked.Increment(ref queries);
                return (new(ScheduledTaskManager.Registration.Enabled, (AutoExtractSchedule.Daily, 7)), null, "07:00");
            });
            window.Content = view;
            Pump();
            var frequency = Descendants<ComboBox>(view).Single();
            WaitUntil(() => frequency.IsEnabled && frequency.SelectedIndex == 2);
            foreach (var language in Languages)
            {
                Localization.Apply(language);
                foreach (var width in new[] { 960d, 540d, 390d }) CheckLayout(window, view, language, width);
                Assert.Equal(4, frequency.Items.Count);
                Assert.Equal(2, frequency.SelectedIndex);
                Assert.Equal(language == AppLanguage.English ? "Daily at 07:00" : "每天 07:00", frequency.SelectedItem);
                Assert.True(Descendants<CheckBox>(view).Single().IsChecked);
                Assert.Contains(Descendants<TextBlock>(view), label => label.Text.Contains("07:00") && label.Text.Length > 15);
                Assert.Contains(language switch
                {
                    AppLanguage.ChineseSimplified => "每小时",
                    AppLanguage.ChineseTraditional => "每小時",
                    _ => "Hourly",
                }, frequency.Items.Cast<string>());
                Assert.Equal(_auto.SourceDirectory, Descendants<TextBox>(view).Single(box => box.Name == "AutoExtractSourceBox").Text);
            }
        });
        Assert.Equal(1, queries);
        Assert.Equal(0, changes);
        Assert.Equal(configBefore, File.ReadAllBytes(AutoExtractStore.ConfigPath));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RealWorkflowRowsAndSelectedDetailsFollowLanguageWithoutChangingTheRun(bool inline)
    {
        OnUi(window =>
        {
            using var coordinator = new AutomationCoordinator(new ArchiveService());
            var workflow = new WorkflowView(coordinator, inline);
            var run = coordinator.EnqueueManualWorkflowRun(_archive, workflow.BuildOptions());
            WaitUntil(() => run.FinishedAt.HasValue && !coordinator.HasActiveWork);
            Assert.Equal(ScheduledTaskState.Succeeded, run.OverallState);
            Assert.Equal("sample", File.ReadAllText(Path.Combine(run.TaskSubdirectory, "sample.txt")));
            var task = Assert.Single(coordinator.ScheduledTasks);
            var originalName = task.Name;
            var originalState = run.OverallStateText;
            foreach (var page in new UserControl[] { workflow, new TaskSchedulerView(coordinator, inline) })
            {
                window.Content = page;
                Pump();
                var grid = Descendants<DataGrid>(page).Single();
                grid.SelectedIndex = 0;
                foreach (var language in Languages)
                {
                    Localization.Apply(language);
                    foreach (var width in new[] { 960d, 540d, 390d }) CheckLayout(window, page, language, width);
                    Assert.Equal(0, grid.SelectedIndex);
                    var details = Descendants<TextBox>(page).Single(box => box.IsReadOnly && box.Height == 92);
                    Assert.Contains(Localization.Get("已完成"), details.Text);
                    if (language == AppLanguage.English) Assert.Contains("Completed", details.Text);
                    Assert.Equal(_workflow, workflow.BuildOptions());
                    Assert.False(coordinator.FolderMonitor.IsStarted);
                }
            }
            Assert.Equal(originalState, run.OverallStateText);
            Assert.Equal(originalName, task.Name);
            window.Content = null;
            Pump();
        });
        Assert.Equal(_workflow, WorkflowStore.LoadOptions());
        Assert.True(File.Exists(_archive));
    }

    [Fact]
    public async Task SummaryAndUnknownScheduleRetainCountsAndDiagnosticsInEachLanguage()
    {
        var result = await AutoExtractRunner.RunAsync(_auto, CancellationToken.None);
        Assert.Equal(1, result.Succeeded);
        var blocked = Path.Combine(_auto.OutputDirectory, "blocked");
        Directory.CreateDirectory(blocked);
        File.Copy(_archive, Path.Combine(_auto.SourceDirectory, "blocked.zip"));
        var conflict = await AutoExtractRunner.RunAsync(_auto, CancellationToken.None);
        Assert.Equal(1, conflict.ArchiveFailures);
        Assert.Equal("sample", File.ReadAllText(Path.Combine(_auto.OutputDirectory, "sample", "sample.txt")));
        OnUi(_ =>
        {
            foreach (var language in Languages)
            {
                Localization.Apply(language);
                var message = AutoExtractView.DescribeRun(result);
                var conflictMessage = AutoExtractView.DescribeRun(conflict);
                Assert.Contains("blocked.zip", conflictMessage);
                Assert.Contains(blocked, conflictMessage);
                Assert.Contains("文件名{0}.zip", AutomationText.Detail("解压 文件名{0}.zip 失败。"));
                Assert.Contains("1", message);
                var status = AutoExtractView.DescribeStatus(new(ScheduledTaskManager.Registration.Unknown,
                    Error: "查询计划任务失败。Access denied"), true, null);
                Assert.Null(status.Checked);
                Assert.Contains("Access denied", status.Message);
                var errors = AutoExtractView.DescribeRun(new(33, 30, 9, 17, 4, 2, 3, 5, "scan failed"));
                foreach (var value in new[] { "33", "30", "9", "7", "4", "2", "3", "5", "scan failed" })
                    Assert.Contains(value, errors);
                if (language == AppLanguage.English)
                {
                    Assert.DoesNotMatch(@"[\u4e00-\u9fff]", status.Message + message + errors);
                    Assert.DoesNotMatch(@"[\u4e00-\u9fff]", conflictMessage.Replace(blocked, "<folder>"));
                    Assert.Equal("Could not extract 文件名{0}.zip.", AutomationText.Detail("解压 文件名{0}.zip 失败。"));
                }
            }
        });
    }
}

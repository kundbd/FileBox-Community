using UnZipTool.App;
using UnZipTool.App.Services;

namespace UnZipTool.Tests;

public class GuiInstanceTests
{
    [Fact]
    public void Windows打开方式的单路径被识别为载入压缩包()
    {
        var request = HeadlessCommands.Parse([@"C:\邮件附件\测试 资料.zip"]);
        Assert.Equal(CommandAction.OpenWithGui, request.Action);
        Assert.Equal(@"C:\邮件附件\测试 资料.zip", request.Path);
    }

    [Fact]
    public async Task 第二个实例转交文件而且不取得窗口所有权()
    {
        // Both mutex acquisition/disposal stay on this test's thread.
        var scope = "test-" + Guid.NewGuid();
        var request = new CommandRequest(CommandAction.OpenWithGui, @"C:\测试 空格.zip");
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var done = new ManualResetEventSlim();
        var host = Task.Factory.StartNew(() =>
        {
            // A named mutex must be released by the thread that acquired it.
            using var primary = new GuiInstanceCoordinator(scope);
            Assert.True(primary.IsOwner);
            ready.SetResult();
            Assert.True(done.Wait(TimeSpan.FromSeconds(15)));
            Assert.True(primary.TryTake(out var received));
            Assert.Equal(request, received);
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        try
        {
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(10));
            using var secondary = new GuiInstanceCoordinator(scope);
            Assert.False(secondary.IsOwner);
            Assert.True(await secondary.ForwardAsync(request));
        }
        finally { done.Set(); await host; done.Dispose(); }
    }
}

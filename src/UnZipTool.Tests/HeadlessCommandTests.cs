using UnZipTool.App;

namespace UnZipTool.Tests;

/// <summary>
/// 命令行解析测试。
///
/// 这组解析服务于**文件资源管理器右键菜单** —— 那里写的命令是
/// <c>"...\UnZipTool.exe" --extract "%1"</c>，一旦解析出错，
/// 用户右键点一下就会弹出主窗口或什么都不做，而且报错信息也无从看到
/// （无界面进程）。所以边界情况值得单独覆盖。
/// </summary>
public class HeadlessCommandTests
{
    [Theory]
    [InlineData("--extract", "a.zip", "--open", "b.zip")]
    [InlineData("--compress", "a.txt", "--register-shell", "--quiet")]
    [InlineData("--extract", "--quiet", "--no-open", "")]
    [InlineData("--auto-extract", "--extract", "a.zip", "--quiet")]
    public void ConflictingCommandsCannotWriteFiles(string first, string second, string third, string fourth)
    {
        var request = HeadlessCommands.Parse([first, second, third, fourth]);
        Assert.Equal(CommandAction.LaunchGui, request.Action);
        Assert.Null(request.Path);
    }

    [Theory]
    [InlineData("--unexpected")]
    [InlineData("another.zip")]
    [InlineData("--quiet")]
    [InlineData("--register-shell")]
    public void TrailingUnknownOrDuplicateArgumentsCannotStartExtraction(string extra)
    {
        var result = HeadlessCommands.Parse(["--extract", "a.zip", "--quiet", extra]);
        Assert.NotEqual(CommandAction.Extract, result.Action);
    }

    [Theory]
    [InlineData("--quiet")]
    [InlineData("--QUIET")]
    public void QuietCanAppearBeforeOrAfterExtract(string option)
    {
        Assert.True(HeadlessCommands.Parse([option, "--extract", "a.zip"]).Quiet);
        Assert.True(HeadlessCommands.Parse(["--extract", "a.zip", option]).Quiet);
        Assert.False(HeadlessCommands.Parse(["--extract", "a.zip"]).Quiet);
    }

    [Fact]
    public void NoOpenIsIndependentOfQuiet()
    {
        var request = HeadlessCommands.Parse(["--extract", "a.zip", "--NO-OPEN"]);
        Assert.True(request.NoOpen);
        Assert.False(request.Quiet);
        Assert.Equal("a.zip", request.Path);
    }

    [Fact]
    public void PathIsNotInterpretedAsAnOutputOption()
    {
        Assert.False(HeadlessCommands.Parse(["--extract", "--quiet"]).Quiet);
        Assert.False(HeadlessCommands.Parse(["--extract", "--no-open"]).NoOpen);
    }

    // ═════════════ 正常路径 ═════════════

    [Fact]
    public void 没有参数时启动界面()
    {
        var request = HeadlessCommands.Parse([]);

        Assert.Equal(CommandAction.LaunchGui, request.Action);
        Assert.Null(request.Path);
    }

    [Fact]
    public void extract开关解析为无界面解压()
    {
        var request = HeadlessCommands.Parse(["--extract", @"C:\下载\资料.zip"]);

        Assert.Equal(CommandAction.Extract, request.Action);
        Assert.Equal(@"C:\下载\资料.zip", request.Path);
    }

    [Fact]
    public void open开关解析为带界面打开()
    {
        var request = HeadlessCommands.Parse(["--open", @"C:\下载\资料.zip"]);

        Assert.Equal(CommandAction.OpenWithGui, request.Action);
        Assert.Equal(@"C:\下载\资料.zip", request.Path);
    }

    [Fact]
    public void compress开关解析为带界面预填压缩来源()
    {
        // 注册表里写的是 --compress "%1"，路径可能同时含空格和中文
        var request = HeadlessCommands.Parse(["--compress", @"C:\我的 文档\项目 资料"]);

        Assert.Equal(CommandAction.CompressWithGui, request.Action);
        Assert.Equal(@"C:\我的 文档\项目 资料", request.Path);

        // 只预填、只传一个来源：绝不能退化成无界面解压（那会直接开压，格式位置都没选）
        Assert.NotEqual(CommandAction.Extract, request.Action);
    }

    [Fact]
    public void compress开关不区分大小写()
    {
        Assert.Equal(CommandAction.CompressWithGui, HeadlessCommands.Parse(["--COMPRESS", "a.zip"]).Action);
        Assert.Equal(CommandAction.CompressWithGui, HeadlessCommands.Parse(["--Compress", @"C:\资料"]).Action);
    }

    [Fact]
    public void compress后面没有路径时退化为启动界面()
    {
        Assert.Equal(CommandAction.LaunchGui, HeadlessCommands.Parse(["--compress"]).Action);
        Assert.Equal(CommandAction.LaunchGui, HeadlessCommands.Parse(["--compress", "   "]).Action);
    }

    [Fact]
    public void 注册右键菜单开关解析为注册动作()
    {
        var request = HeadlessCommands.Parse(["--register-shell"]);

        Assert.Equal(CommandAction.RegisterShell, request.Action);
        Assert.Null(request.Path);
    }

    [Fact]
    public void 注销右键菜单开关解析为注销动作()
    {
        var request = HeadlessCommands.Parse(["--unregister-shell"]);

        Assert.Equal(CommandAction.UnregisterShell, request.Action);
        Assert.Null(request.Path);
    }

    [Fact]
    public void 安装包开关不区分大小写()
    {
        // 命令写在 MSI 的 CustomAction 里，是手写的字符串。
        // 大小写写错会导致安装"成功"但右键菜单没注册 —— 静默失效最难查。
        Assert.Equal(CommandAction.RegisterShell, HeadlessCommands.Parse(["--REGISTER-SHELL"]).Action);
        Assert.Equal(CommandAction.UnregisterShell, HeadlessCommands.Parse(["--Unregister-Shell"]).Action);
    }

    [Fact]
    public void 路径含空格时完整保留()
    {
        // 注册表里写的是 --extract "%1"，带引号；WPF 已按引号切分好参数，
        // 所以这里拿到的是含空格的完整路径
        var request = HeadlessCommands.Parse(["--extract", @"C:\我的 文档\项目 资料.zip"]);

        Assert.Equal(@"C:\我的 文档\项目 资料.zip", request.Path);
    }

    [Fact]
    public void 开关大小写不敏感()
    {
        Assert.Equal(CommandAction.Extract, HeadlessCommands.Parse(["--EXTRACT", "a.zip"]).Action);
        Assert.Equal(CommandAction.OpenWithGui, HeadlessCommands.Parse(["--Open", "a.zip"]).Action);
    }

    [Fact]
    public void 开关不在第一个位置也能识别()
    {
        // Windows 有时会先传一些自己的参数
        var request = HeadlessCommands.Parse(["--some-other-flag", "--extract", "a.zip"]);

        Assert.Equal(CommandAction.Extract, request.Action);
        Assert.Equal("a.zip", request.Path);
    }

    // ═════════════ 异常输入：一律退化成"正常开界面" ═════════════

    [Fact]
    public void extract后面没有路径时退化为启动界面()
    {
        // 宁可开界面让用户自己选文件，也不要静默什么都不做 ——
        // 无界面进程没有窗口，静默失败用户只会以为软件坏了
        var request = HeadlessCommands.Parse(["--extract"]);

        Assert.Equal(CommandAction.LaunchGui, request.Action);
        Assert.Null(request.Path);
    }

    [Fact]
    public void extract后面是空字符串时退化为启动界面()
    {
        var request = HeadlessCommands.Parse(["--extract", "   "]);

        Assert.Equal(CommandAction.LaunchGui, request.Action);
    }

    [Fact]
    public void 无法识别的参数退化为启动界面()
    {
        var request = HeadlessCommands.Parse(["--whatever", "value"]);

        Assert.Equal(CommandAction.LaunchGui, request.Action);
    }

    [Fact]
    public void 打开方式传入一个绝对路径时载入该文件()
    {
        // Windows 打开方式不一定传 --open，也可能只有一个带引号的绝对路径。
        var request = HeadlessCommands.Parse([@"C:\资料.zip"]);

        Assert.Equal(CommandAction.OpenWithGui, request.Action);
        Assert.Equal(@"C:\资料.zip", request.Path);
    }

    [Fact]
    public void 空数组与null都不抛异常()
    {
        Assert.Equal(CommandAction.LaunchGui, HeadlessCommands.Parse([]).Action);
        Assert.Equal(CommandAction.LaunchGui, HeadlessCommands.Parse(null!).Action);
    }

    // ═════════════ 与注册表里实际写入的命令保持一致 ═════════════

    [Fact]
    public void 开关常量与注册表命令一致()
    {
        // ShellIntegration 用这两个常量拼注册表命令。
        // 如果常量改了而这里没测，右键菜单会传一个解析不了的参数 ——
        // 表现出来是"点了没反应"，很难排查。
        Assert.Equal("--extract", HeadlessCommands.ExtractSwitch);
        Assert.Equal("--open", HeadlessCommands.OpenSwitch);
        Assert.Equal("--compress", HeadlessCommands.CompressSwitch);

        // 端到端确认：用常量拼出来的参数能被自己解析
        var extract = HeadlessCommands.Parse([HeadlessCommands.ExtractSwitch, "a.zip"]);
        Assert.Equal(CommandAction.Extract, extract.Action);

        var open = HeadlessCommands.Parse([HeadlessCommands.OpenSwitch, "a.zip"]);
        Assert.Equal(CommandAction.OpenWithGui, open.Action);

        var compress = HeadlessCommands.Parse([HeadlessCommands.CompressSwitch, "a.zip"]);
        Assert.Equal(CommandAction.CompressWithGui, compress.Action);
    }
}

using System.ComponentModel;
using System.IO;
using System.Windows;
using UnZipTool.App.ViewModels;

namespace UnZipTool.Tests;

/// <summary>
/// 四个工作模式互斥的回归测试。
///
/// 这组用例针对一个**真实修过的 bug**：解压模式原本没有自己的标志位，
/// 而是用"其他三个都是 false"推导（<c>IsExtractMode => !Create && !Convert && !Image</c>）。
/// 于是点回解压时处理器只能设 <c>IsCreateMode = false</c>，
/// 而那个值本就已经是 false —— **赋值不引起变化，MVVM 工具包不触发通知**，
/// 界面就卡在原来那个模式上。
///
/// 症状很有迷惑性：点「压缩 / 文档转换 / 图片转换」都正常，**只有点回「解压」不管用**。
///
/// 所以这里重点测两件事：
///   ① 四个模式互斥（任意切换后只有一个为真）
///   ② **每次切换都真的发出通知**（上面的 bug 就是"没发通知"）
/// </summary>
public class WorkModeTests
{
    private const string Extract = "解压";
    private const string Create = "压缩";
    private const string Convert = "文档转换";
    private const string Image = "图片转换";

    private static readonly string[] AllModes = [Extract, Create, Convert, Image];

    /// <summary>模拟各标签的 Checked 处理器。四个模式现在写法完全对称（都设 true）。</summary>
    private static void Click(MainViewModel vm, string mode)
    {
        switch (mode)
        {
            case Extract: vm.IsExtractMode = true; break;
            case Create: vm.IsCreateMode = true; break;
            case Convert: vm.IsConvertMode = true; break;
            case Image: vm.IsImageMode = true; break;
            default: throw new ArgumentOutOfRangeException(nameof(mode));
        }
    }

    private static bool IsActive(MainViewModel vm, string mode) => mode switch
    {
        Extract => vm.IsExtractMode,
        Create => vm.IsCreateMode,
        Convert => vm.IsConvertMode,
        Image => vm.IsImageMode,
        _ => false,
    };

    /// <summary>当前激活的模式数量。</summary>
    private static int ActiveCount(MainViewModel vm)
        => new[] { vm.IsExtractMode, vm.IsCreateMode, vm.IsConvertMode, vm.IsImageMode }
            .Count(on => on);

    /// <summary>构造 ViewModel。WPF 的 ObservableCollection 需要一个 Application 实例。</summary>
    private static MainViewModel NewViewModel()
    {
        WpfTestApplication.Ensure();
        return new MainViewModel();
    }

    // ─────────────────── 基本互斥 ───────────────────

    [Fact]
    public void 初始为解压模式()
    {
        var vm = NewViewModel();

        Assert.True(vm.IsExtractMode);
        Assert.False(vm.IsCreateMode);
        Assert.False(vm.IsConvertMode);
        Assert.False(vm.IsImageMode);
        Assert.Equal(1, ActiveCount(vm));
    }

    [Theory]
    [InlineData(Extract)]
    [InlineData(Create)]
    [InlineData(Convert)]
    [InlineData(Image)]
    public void 切换后只有一个模式激活(string mode)
    {
        var vm = NewViewModel();

        Click(vm, mode);

        Assert.True(IsActive(vm, mode));
        Assert.Equal(1, ActiveCount(vm));
    }

    [Fact]
    public void 所有有序组合都正确()
    {
        // 遍历 4×4（含自己到自己）。这正是修 bug 时跑过的验证方式
        var vm = NewViewModel();

        foreach (var a in AllModes)
        {
            foreach (var b in AllModes)
            {
                // 先回到解压再切到 a，保证每个组合独立
                vm.IsExtractMode = true;
                Click(vm, a);
                Click(vm, b);

                Assert.True(IsActive(vm, b), $"{a} → {b} 后 {b} 未激活");
                Assert.Equal(1, ActiveCount(vm));
            }
        }
    }

    [Fact]
    public void 长时间来回切换不错乱()
    {
        var vm = NewViewModel();

        // 用户报告的场景：顺序点一圈，再点回解压
        foreach (var mode in new[] { Create, Convert, Image, Extract, Extract, Create, Extract, Image, Extract })
        {
            Click(vm, mode);
            Assert.True(IsActive(vm, mode), $"切到 {mode} 后状态不对");
            Assert.Equal(1, ActiveCount(vm));
        }
    }

    // ─────────────────── 通知（这个 bug 的核心） ───────────────────

    [Fact]
    public void 从其他模式切回解压会发出通知()
    {
        // 这就是原 bug 的精确场景：
        // 原来解压没有字段，处理器设 IsCreateMode=false（值没变）→ 不发通知 → 界面不刷新
        var vm = NewViewModel();

        Click(vm, Create);
        Assert.False(vm.IsExtractMode);

        var changed = new List<string>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName ?? string.Empty);

        Click(vm, Extract);

        Assert.True(vm.IsExtractMode);
        Assert.Contains(nameof(MainViewModel.IsExtractMode), changed);
    }

    [Theory]
    [InlineData(Extract)]
    [InlineData(Create)]
    [InlineData(Convert)]
    [InlineData(Image)]
    public void 切换时目标模式的可见性属性一定发通知(string mode)
    {
        // 界面靠这个通知切换表单。漏发就会"点了没反应"。
        //
        // 注意两点：
        //   · 只断言"目标模式"发通知，不断言全部四个 ——
        //     ClearOtherModes 只对**真正变化**的属性发通知，那才是对的行为
        //     （全量发通知会让 WPF 做无谓的重绘）；
        //   · 测试前必须先切到**另一个**模式，否则目标已经是当前模式，
        //     赋值不引起变化，自然没有通知 —— 那是正常行为，不是 bug。
        var vm = NewViewModel();

        var other = mode == Extract ? Create : Extract;
        Click(vm, other);

        var changed = new List<string>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName ?? string.Empty);

        Click(vm, mode);

        var expected = mode switch
        {
            Extract => nameof(MainViewModel.IsExtractMode),
            Create => nameof(MainViewModel.IsCreateMode),
            Convert => nameof(MainViewModel.IsConvertMode),
            Image => nameof(MainViewModel.IsImageMode),
            _ => throw new ArgumentOutOfRangeException(nameof(mode)),
        };

        Assert.Contains(expected, changed);
    }

    [Fact]
    public void 重复点击当前模式不产生多余通知()
    {
        // 这条是上面那个测试的反面：已经是当前模式时再点，值没变，
        // 不该发通知。这是正确行为（避免 WPF 无谓重绘），不是 bug
        var vm = NewViewModel();
        Click(vm, Create);

        var changed = new List<string>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName ?? string.Empty);

        Click(vm, Create);

        Assert.DoesNotContain(nameof(MainViewModel.IsCreateMode), changed);
        Assert.Equal(1, ActiveCount(vm));
    }

    [Fact]
    public void 从压缩切回解压两个属性都发通知()
    {
        // 从压缩切到解压会同时改变两个属性：
        // 解压由 false→true，压缩由 true→false。
        // 原 bug 就是前者没发通知（因为它当时根本不是字段）
        var vm = NewViewModel();
        Click(vm, Create);

        var changed = new List<string>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName ?? string.Empty);

        Click(vm, Extract);

        Assert.Contains(nameof(MainViewModel.IsExtractMode), changed);
        Assert.Contains(nameof(MainViewModel.IsCreateMode), changed);
    }

    [Fact]
    public void 切换会同步更新状态栏提示()
    {
        var vm = NewViewModel();

        string Body() => vm.StatusText.Split('\u3000')[0];

        var extractHint = Body();

        Click(vm, Create);
        var createHint = Body();
        Assert.NotEqual(extractHint, createHint);

        Click(vm, Image);
        var imageHint = Body();
        Assert.NotEqual(createHint, imageHint);

        // 关键：切回解压时状态栏要跟着回来（原来这里不刷新）
        Click(vm, Extract);
        Assert.Equal(extractHint, Body());
    }

    [Fact]
    public void 初始状态栏是简洁的就绪提示且解压模式正确()
    {
        var vm = NewViewModel();

        string Body() => vm.StatusText.Split('\u3000')[0];

        Assert.Equal("就绪", Body());
        Assert.DoesNotContain("拖拽压缩包到虚线区域", vm.StatusText);

        Assert.True(vm.IsExtractMode);
        Assert.Equal(Body(), vm.StatusText);
    }

    [Fact]
    public void 文档与解压模式只显示操作提示()
    {
        // 文档转换的上限只有 30，如果提示里不写，用户完全无法预知
        var vm = NewViewModel();

        Click(vm, Convert);
        Assert.DoesNotContain('\u3000', vm.StatusText);

        Click(vm, Extract);
        Assert.DoesNotContain('\u3000', vm.StatusText);
    }

    [Fact]
    public void 图片转换模式只显示操作提示()
    {
        var vm = NewViewModel();

        Click(vm, Image);

        Assert.DoesNotContain('\u3000', vm.StatusText);
    }

    [Fact]
    public void 进度动词随模式变化()
    {
        var vm = NewViewModel();
        Assert.Equal("解压", vm.ProgressVerb);

        Click(vm, Create);
        Assert.Equal("压缩", vm.ProgressVerb);

        Click(vm, Convert);
        Assert.Equal("转换", vm.ProgressVerb);

        Click(vm, Image);
        Assert.Equal("转换", vm.ProgressVerb);

        Click(vm, Extract);
        Assert.Equal("解压", vm.ProgressVerb);
    }

    [Fact]
    public void 忙时不覆盖状态栏提示()
    {
        // 转换进行中切模式不该把进度提示冲掉
        var vm = NewViewModel();
        Click(vm, Create);

        // 通过反射把 IsBusy 设为 true，模拟进行中
        var busyField = typeof(MainViewModel).GetField("_isBusy",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        busyField.SetValue(vm, true);

        var before = vm.StatusText;
        Click(vm, Image);

        Assert.Equal(before, vm.StatusText);
    }

    [Fact]
    public void 解压模式也有自己的字段而不是推导()
    {
        // 钉住设计决策：IsExtractMode 必须是可设的字段。
        // 如果哪天有人改回 "=> !Create && !Convert && !Image" 的推导式，这条会失败
        var property = typeof(MainViewModel).GetProperty(nameof(MainViewModel.IsExtractMode))!;

        Assert.True(property.CanWrite, "IsExtractMode 必须是可写属性（推导式会导致点回解压时不发通知）");
        Assert.NotNull(property.SetMethod);
    }
}

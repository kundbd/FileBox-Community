namespace UnZipTool.Core.Models;

/// <summary>
/// 下拉框选项：把枚举包一层，让界面能绑到**真实属性**。
///
/// 这层包装不是多余的，而是被两个实测坑逼出来的：
///
///  ① **WPF 绑定不认扩展方法**。反射找不到 <c>DisplayName</c> 这个扩展方法，
///     绑定会静默失败、显示空白（不报错），排查起来很费劲。
///  ② **<c>{StaticResource}</c> 转换器在 ComboBox 的"选中项呈现框"里解析不到资源**，
///     同样导致下拉框显示空白。最小复现验证过：ItemTemplate + 转换器的写法空白，
///     而直接绑数据对象的属性正常。
///
/// 包一层带真实属性的对象同时避开这两个问题，且不需要在 XAML 里引转换器。
/// </summary>
/// <typeparam name="T">枚举类型。</typeparam>
/// <param name="Value">枚举值。</param>
/// <param name="DisplayName">显示名（ComboBox 通过 DisplayMemberPath 绑定它）。</param>
/// <param name="Hint">可选说明。</param>
public sealed record EnumOption<T>(T Value, string DisplayName, string Hint = "")
    where T : struct, Enum
{
    /// <summary>ToString 也返回显示名，便于日志与调试。</summary>
    public override string ToString() => DisplayName;
}

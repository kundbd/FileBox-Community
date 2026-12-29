namespace UnZipTool.App.Background;

/// <summary>
/// 界面偏好的读写入口。
///
/// ## 为什么要抽这一层
///
/// 后台组件（关闭行为、通知开关）要在**自检**和单元测试里跑，而自检有一条硬约束：
/// **绝不能写用户的真实偏好**（<c>%LOCALAPPDATA%\UnZipTool\settings.json</c>）。
/// 把读写抽成接口后，生产装配用文件实现，自检注入内存实现，
/// 测试与自检都不碰磁盘，也不会因为跑一次自检就把用户的关闭行为改掉。
/// </summary>
internal interface IAppSettingsStore
{
    /// <summary>读取当前设置（读不到时返回默认值）。</summary>
    AppSettings Load();

    /// <summary>写入设置（失败不抛给调用方）。</summary>
    void Save(AppSettings settings);
}

/// <summary>生产实现：<c>%LOCALAPPDATA%\UnZipTool\settings.json</c>。</summary>
internal sealed class FileAppSettingsStore : IAppSettingsStore
{
    /// <inheritdoc />
    public AppSettings Load() => AppSettings.Load();

    /// <inheritdoc />
    public void Save(AppSettings settings) => settings?.Save();
}

/// <summary>
/// 自检 / 单元测试用：只存在内存里，**一个字节都不落盘**。
/// <see cref="SaveCount"/> 用来在自检里断言"确实只保存过该保存的次数"。
/// </summary>
internal sealed class InMemoryAppSettingsStore : IAppSettingsStore
{
    private AppSettings _settings;

    /// <summary>用一份初始设置创建（默认全默认值）。</summary>
    public InMemoryAppSettingsStore(AppSettings? settings = null)
        => _settings = settings ?? new AppSettings();

    /// <summary>被保存过几次（自检断言用）。</summary>
    public int SaveCount { get; private set; }

    /// <inheritdoc />
    public AppSettings Load() => _settings;

    /// <inheritdoc />
    public void Save(AppSettings settings)
    {
        if (settings is null)
        {
            return;
        }

        _settings = settings;
        SaveCount++;
    }
}
# 从一次解压看项目结构

代码保留了早期的 `UnZipTool` 命名空间。桌面可执行文件名为 `FileBox.exe`。解决方案的四个项目都在 [src](../src) 下，运行时不需要项目作者的服务器。

| 项目 | 负责什么 | 起点 |
| --- | --- | --- |
| UnZipTool.App | WPF 界面、命令行、Windows 集成、语言与主题 | [Program.cs](../src/UnZipTool.App/Program.cs)、[MainViewModel](../src/UnZipTool.App/ViewModels/MainViewModel.cs) |
| UnZipTool.Core | 归档、文件安全、分类规则、转换、工作流与调度 | [ArchiveService](../src/UnZipTool.Core/Services/ArchiveService.cs)、[ArchiveCreateService](../src/UnZipTool.Core/Services/ArchiveCreateService.cs) |
| UnZipTool.Sfx | 从源码编译的自解压程序，作为资源嵌入 App | [工程文件](../src/UnZipTool.Sfx/UnZipTool.Sfx.csproj) |
| UnZipTool.Tests | xUnit 回归、真实文件往返和 WPF 行为验证 | [测试目录](../src/UnZipTool.Tests) |

## 从入口到落盘

1. **选择入口。** `Program` 优先分派 [批处理命令](../src/UnZipTool.App/ArchiveCommands.cs)。普通窗口通过当前用户、当前 Windows 会话的互斥量和本机命名管道转交打开请求。命令行处理无需创建主窗口。
2. **识别与读取。** 内置 Stable 引擎使用 SharpCompress、SharpZipLib 及项目内的归档代码。文件头、扩展名和分卷类型共同决定读取路径。字节分卷串成逻辑流，原生 RAR 分卷单独传给解码器。固实归档按顺序读取。
3. **列出与选择。** 预览读取条目元数据，选择性解压带上明确的条目名。路径检查拒绝越界、目录链接和名称冲突。展开大小和压缩比检查同时覆盖声明大小和实际读取。流式格式可能需要重新打开文件进行第二遍读取。
4. **核对输出。** [OutputApproval](../src/UnZipTool.Core/IO/OutputApproval.cs) 记录用户确认时的同名目标。写入同目录临时文件，经大小、适用的 CRC 或加密认证及关闭检查后，核对目标版本再发布。特定文件系统无法提供稳定文件编号时，部分路径会比对内容或要求另存。
5. **处理失败。** 单文件提交与整批提交有区别。交互式解压中已成功发布的文件可能保留。命令行 `extract` 要求使用新目录。多卷没有跨文件的原子替换，提交失败时按身份回滚，冲突的旧卷保留为备份。不要删除正在使用的临时文件。

相关实现集中在 [IO](../src/UnZipTool.Core/IO)。扩展写入路径时，特别检查输入、目标和暂存目录是否互相包含，是否会跟随链接，以及取消后能否分辨自己的文件和其他程序刚写入的同名文件。

## 本地功能与依赖

- [Organizing](../src/UnZipTool.Core/Organizing) 和文件助手根据条目与分类规则提出建议。预览不移动文件。确认后才执行，并在本次会话保留可撤销记录。
- [Automation](../src/UnZipTool.Core/Automation) 定义工作流、文件夹监控和无人值守解压。[Scheduling](../src/UnZipTool.Core/Scheduling) 负责进程内并发与输出锁。按时启动使用可选的 Windows 计划任务。两者的生命周期不同。
- 图片处理使用 Windows 桌面图像编解码器。文档转换适配本机 Office 和 LibreOffice，支持范围由 [DocumentTargets](../src/UnZipTool.Core/Models/DocumentTargets.cs) 决定。
- 语言资源在 [Localization](../src/UnZipTool.App/Localization)，外观在 [Themes](../src/UnZipTool.App/Themes)。设置按用户独立保存。右键命令只管理当前用户下属于本程序的注册项。
- 软件没有更新轮询和统计服务。主动点击仓库、反馈和版本入口会调用系统浏览器。外部转换器、关联程序和网络共享按它们自己的配置运行。

## 改动建议

新增格式时，同时核对识别器、预览、创建、解压、校验、批处理、命令行和帮助说明。加入合成样本与另一种实现的回读验证。增加依赖时，检查普通应用与嵌入的自解压程序两份分发边界。

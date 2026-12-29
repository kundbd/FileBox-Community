# 常见问题与故障处理

遇到无法启动、解压报错或格式转换失败时，先保留原文件和分卷，再按下面常见情况排查。

## 无法启动或提示缺少运行时

FileBox Community Edition 的安装包、便携包和生成的自解压 EXE 都采用框架依赖方式分发，需要 **Windows 10/11 x64** 与微软的 **[.NET 10 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/10.0)**。

- 请确认安装的是 **.NET Desktop Runtime**（不是单纯的 .NET Runtime 或 ASP.NET Core Runtime）。
- 在终端运行 `dotnet --list-runtimes`，结果应同时包含 `Microsoft.NETCore.App 10.0.x` 和 `Microsoft.WindowsDesktop.App 10.0.x`。
- 如果目标电脑不能联网，可在联网电脑提前下载官方离线安装包，或按[构建与离线使用](BUILD.md#运行发行包)中的步骤将运行时放入便携目录的 `runtime/` 子目录。

## Windows Defender / SmartScreen 提示未知发布者

当前社区预览版未做商业代码签名，Windows SmartScreen 可能会给出安全提示。运行前请务必从官方 [GitHub Releases](https://github.com/kundbd/FileBox-Community/releases) 下载，并核对同页提供的 `SHA256SUMS.txt`：

```powershell
Get-FileHash .\FileBox-Community-1.0.0-preview.1-win-x64-portable.zip -Algorithm SHA256
```

如哈希不一致或文件来源不明，请不要运行。

## 解压被拒绝或中途停止

社区版取消了全部商业容量和次数限制，但文件安全与防覆盖检查默认保持开启：

- **提示路径越界、目录链接或重复路径**：压缩包内可能包含指向目标目录之外的路径、符号链接/目录联接或冲突条目，程序已主动阻止。请改用全新空目录，并确认压缩包来源可信。
- **提示展开体积或压缩比超过安全边界**：压缩包可能为异常高压缩比文件（压缩炸弹防护，默认边界 1 TiB 与 10,000 倍压缩比）。确认文件合法后可在受控环境中评估处理。
- **提示目标文件已变化或被占用**：在确认覆盖或提交结果期间，其他程序修改或锁定了同名文件。FileBox 会保留外来文件和旧备份，不会静默覆盖。请先关闭占用程序、核对目录内容后再重试。
- **分卷无法打开**：连续字节分卷（`.001`、`.002`…）需全部放在同一目录并打开 `.001`；原生 RAR 分卷（`.part01.rar` 等）请确保分卷齐全。PKZIP 的 `.z01` 与旧式 RAR `.r00` 不能按连续字节流直接拼接。
- **7z 创建提示超限**：当前非固实 7z 写入器单次最多支持 10,000 个条目及 8 MiB 文件名表，超出时请改用 ZIP 或 TAR。

## 中文文件名乱码或加密包打不开

- **旧 ZIP 文件名乱码**：FileBox 写入 ZIP 时会设置 UTF-8 标志；读取旧 ZIP 时优先按 UTF-8 解析，失败后尝试 GBK。缺少编码标记且由其他地区编码生成的归档仍可能出现歧义。
- **加密压缩包**：输入错误密码可重新输入；忘记密码无法恢复。个别 RAR5 压缩或加密变体受限于底层解码库支持范围。
- **压缩包损坏**：ZIP 可尝试界面上的「尝试恢复 ZIP…」或命令行 `--archive recover` 将仍可读的条目提取到新目录。

## 文档转换不可用或格式缺失

- 文档转换（Word / Excel / PowerPoint / ODF）需要本机已安装对应版本的 **Microsoft Office** 或 **LibreOffice**。FileBox 不内置 Office 套件，也不把文件上传到云端转换。
- 界面会根据当前源文件类型与本机检测到的转换引擎动态展示可用目标格式；具体支持矩阵见[功能、格式与边界](FEATURES.md#图片文档与-pdf)。
- 使用 Microsoft Office 转换时，若当前有正在编辑的文档，请先保存，避免外部 COM 交互干扰。
- 图片转换支持本地离线运行（基于 Windows 图像组件），动图 GIF 和多页 TIFF 仅支持另存首帧，不允许原地覆盖为单帧以保护原始多帧内容。

## 右键菜单未显示或卸载后仍有残留

- 安装版默认**不勾选**右键菜单，也不会修改双击压缩包的默认打开程序。可在软件「设置」页面随时勾选或取消。
- 在 Windows 11 中，传统右键菜单项位于右键菜单底部的「显示更多选项」中；也可在「打开方式」中看到 FileBox。
- 移动便携版目录之前，请先在设置中取消勾选右键菜单，并停用或移除已配置的 Windows 计划任务。
- 卸载或取消勾选时，FileBox 只会清理指向当前可执行文件路径的菜单项，不会误删另一份便携版或安装版注册的菜单。

## 配置、日志与反馈问题

- 用户偏好设置、操作记录与崩溃日志保存在 `%LOCALAPPDATA%\FileBox.Community`。卸载程序不会删除你的设置、日志或处理过的文件。
- 提交 [GitHub Issue](https://github.com/kundbd/FileBox-Community/issues) 时，请附上软件版本、Windows 版本、复现步骤与最小合成示例。**分享日志前，请务必删除个人文件路径、用户名和密码等隐私信息。**

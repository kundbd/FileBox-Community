<p align="center">
  <img src="docs/images/filebox.svg" alt="FileBox Logo" width="84" height="84" />
</p>

<h1 align="center">文件盒子 FileBox Community Edition</h1>

<p align="center">
  <strong>「解压一个文件，何必注册一个账号？」</strong>
</p>

<p align="center">
  <a href="README_EN.md">English</a> ·
  <a href="https://github.com/kundbd/FileBox-Community/releases">下载发行包</a> ·
  <a href="docs/FEATURES.md">功能与格式边界</a> ·
  <a href="docs/BUILD.md">构建与离线使用</a> ·
  <a href="docs/CLI.md">命令行用法</a> ·
  <a href="docs/TROUBLESHOOTING.md">故障处理</a>
</p>

---

**FileBox Community Edition（文件盒子社区版）** 是一款免费、开源、完全在本地运行的 Windows 桌面文件处理工具，集成了压缩解压、文档与图片格式转换、本地文件助手、多主题工作台和可选资源管理器右键菜单。

- **永久免费，完全开源**：无广告、无会员、无付费墙、无商业额度或使用次数限制。
- **零账号，零联网处理**：无需注册、登录或绑定设备；全部本地功能断网可用，不收集遥测数据，不上传用户文件。
- **尊重你的电脑与文件**：不强制接管默认文件关联；右键菜单默认关闭、按需启用且可干净卸载；不自动后台联网检查更新（仅在点击仓库/发布页时打开浏览器）。
- **可独立编译与长期维护**：零私有依赖、零授权服务器，任何开发者都能从公开源码与 NuGet.org 独立还原、构建、测试和继续维护。

## 真实界面

### 清简模式（浅色 / 中文）与深色模式（English）

<p align="center">
  <img src="docs/images/minimal-light.png" alt="文件盒子社区版 - 清简浅色界面" width="49%" />
  <img src="docs/images/minimal-dark-en.png" alt="FileBox Community Edition - Minimal Dark English UI" width="49%" />
</p>

### 空间工作台与刊物主题（内置 12 套原生 WPF 主题）

<p align="center">
  <img src="docs/images/space-workbench.png" alt="文件盒子社区版 - 空间工作台主题" width="49%" />
  <img src="docs/images/editorial-workbench.png" alt="文件盒子社区版 - 刊物主题" width="49%" />
</p>

## 下载与运行

前往 [GitHub Releases](https://github.com/kundbd/FileBox-Community/releases) 下载最新 Windows x64 发行包：

- **便携版（Portable ZIP）**：解压整个 `FileBox` 文件夹后直接运行 `FileBox.exe`。
- **安装版（Setup EXE）**：仅为当前 Windows 用户安装，无需管理员权限，右键菜单默认不勾选。
- **校验文件（`SHA256SUMS.txt`）**：当前社区预览版未签名，运行前建议先校验 SHA-256。

> **运行环境要求**：Windows 10 / 11 x64，以及微软官方的 **[.NET 10 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/10.0)**（主程序与生成的自解压 EXE 均需要）。离线电脑可提前下载官方离线运行时安装程序，或按[离线使用指南](docs/BUILD.md#运行发行包)将其放入便携目录的 `runtime/` 文件夹。

## 核心功能

| 类别 | 能力说明 |
| --- | --- |
| **压缩与解压** | 解压 ZIP、RAR/RAR5、7z、TAR、TAR.GZ、TAR.BZ2、TAR.XZ、GZ、BZ2、XZ；创建 ZIP（支持 AES-256 加密、文件名保护、分卷与自解压 EXE）、非固实 7z、TAR、TAR.GZ、TAR.BZ2、GZ；支持内容预览、搜索、选择性解压、ZIP 注释保留、损坏 ZIP 恢复与中文编码兼容。 |
| **图片与文档转换** | 本地离线图片互转（PNG / JPEG / BMP / GIF / TIFF，多帧动图仅另存首帧）与多图合成 PDF；调用本机已安装的 **Microsoft Office** 或 **LibreOffice** 完成常见文档、表格与演示文稿的离线转换。 |
| **文件助手与自动化** | 基于本地规则的分类整理建议（先预览、后确认、支持会话内撤销）；支持本地自动化工作流、任务队列调度、文件夹监控，以及基于 Windows 任务计划程序的可选智能解压。 |
| **桌面体验** | 12 套原生 WPF 主题、浅色/深色模式、简体中文 / 繁體中文 / English 实时切换、高 DPI 适配、拖放操作、系统托盘、桌面悬浮窗与离线帮助中心。 |
| **命令行接口** | 提供 `--archive create / check / extract / recover` 与 `--json` 结构化输出，方便脚本批量处理，详见 [CLI 文档](docs/CLI.md)。 |

> 完整格式支持范围、外部软件依赖条件与安全防护边界请参阅 [功能、格式与边界](docs/FEATURES.md)。

## 从源码构建

需要 Windows x64、Git 与 [.NET SDK 10.0.405 x64](https://dotnet.microsoft.com/download/dotnet/10.0)（由 [global.json](global.json) 锁定版本）：

```powershell
git clone https://github.com/kundbd/FileBox-Community.git
Set-Location FileBox-Community
dotnet restore FileBox.sln --locked-mode --configfile NuGet.Config
dotnet build FileBox.sln -c Debug --no-restore
dotnet test src/UnZipTool.Tests -c Debug --no-build --no-restore
dotnet run --project src/UnZipTool.App -c Debug --no-build
```

打包 Release 便携版与安装版（需 PowerShell 7.2+；生成安装程序另需 Inno Setup 6）：

```powershell
./scripts/Build-Release.ps1 -PortableOnly
# 或同时构建便携版与安装版：
./scripts/Build-Release.ps1
```

详细构建、离线运行时配置与打包步骤请阅读 [构建与离线使用](docs/BUILD.md)。

## 文档导航

- [功能、格式与边界](docs/FEATURES.md) — 归档、文档/图片转换、文件助手与安全检查边界
- [项目架构说明](docs/ARCHITECTURE.md) — 四个工程模块划分与从入口到落盘的安全设计
- [构建与离线使用](docs/BUILD.md) — 环境搭建、离线运行时部署与发行包构建
- [命令行用法](docs/CLI.md) — 批处理参数、JSON 输出与退出码说明
- [常见问题与故障处理](docs/TROUBLESHOOTING.md) — 运行时、编码、右键菜单与转换排查
- [更新日志](CHANGELOG.md) · [参与贡献](CONTRIBUTING.md) · [安全策略](SECURITY.md)

## 开源许可与第三方声明

- 本项目有权许可的原创代码基于 **[MIT License](LICENSE)** 开源。
- 第三方依赖（SharpCompress、SharpZipLib、CommunityToolkit.Mvvm、ModernWpfUI、.NET apphost、Inno Setup 等）均保留其各自原始版权与许可条款，完整清单与正文见 [THIRD_PARTY_NOTICES](THIRD_PARTY_NOTICES) 和 [licenses/](licenses/)。
- 特别说明：RAR 解压依托 SharpCompress 中的 UnRAR 解码部分，遵循其原有只读解码限制，本项目不提供 RAR 压缩编码器，亦未将第三方受限代码重新许可为无条件 MIT。

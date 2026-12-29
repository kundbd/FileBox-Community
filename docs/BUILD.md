# 构建与离线使用

只想用软件？请先读[运行发行包](#运行发行包)。从源码构建不需要开发者账号、私有包源、商业 SDK、7-Zip 或 Office。

## 运行发行包

当前目标为 Windows 10/11 x64。安装包和便携包都依赖微软的 [.NET 10 桌面运行时 x64](https://dotnet.microsoft.com/download/dotnet/10.0)。请选 **.NET Desktop Runtime**。单装 ASP.NET Core 或普通 .NET Runtime 不能运行 WPF 界面。

可在联网电脑提前下载 Windows x64 桌面运行时的离线安装程序，再将它与 FileBox 一起复制到目标电脑。安装器不会自动下载依赖。用以下命令检查系统安装的运行时，结果应包含 `Microsoft.WindowsDesktop.App 10.0.x` 和 `Microsoft.NETCore.App 10.0.x`。

```powershell
dotnet --list-runtimes
```

**便携目录的另一种用法**适合不想全局安装运行时的用户。自行从[微软版本清单](https://builds.dotnet.microsoft.com/dotnet/release-metadata/10.0/releases.json)选择同一补丁版本、`win-x64` 的 `runtime.files` 和 `windowsdesktop.files` 两个 ZIP。核对各自 `hash` 字段中的 SHA-512，再将两个包解压到同一个空的 `FileBox\runtime` 目录。不要把运行时放进代码仓库。

```text
FileBox/
  FileBox.exe
  FileBox.dll
  ...其余发行文件
  runtime/
    dotnet.exe
    host/fxr/10.0.x/
    shared/Microsoft.NETCore.App/10.0.x/
    shared/Microsoft.WindowsDesktop.App/10.0.x/
```

应用会优先查找同目录下的 `runtime`。只使用自己核验过的运行时，并自行更新它。生成的自解压 EXE 不含运行时，发给其他人时请说明收件人也需要 .NET 10 桌面运行时 x64。

“便携”表示不需要 FileBox 安装程序。偏好设置和使用记录仍写在当前用户的 `%LOCALAPPDATA%\FileBox.Community`。移动程序前，请在设置里取消右键菜单和已配置的 Windows 计划任务。

## 开发环境

- Windows x64，Git，[.NET SDK 10.0.405 x64](https://dotnet.microsoft.com/download/dotnet/10.0)。仓库用 [global.json](../global.json) 固定 SDK。Windows SDK 版 .NET 自带开发所需的桌面框架。
- [PowerShell 7.2 或更高版本](https://learn.microsoft.com/powershell/scripting/install/installing-powershell-on-windows)用于发行脚本。只在构建安装器时需要 [Inno Setup 6](https://jrsoftware.org/isdl.php)，此版本使用 6.7.3。
- 建议用本地 NTFS 卷。测试会在临时目录生成文件、目录联接和软件渲染的 WPF 控件。请给临时目录留出空间，勿指定真实工作资料作为测试目录。

```powershell
git clone https://github.com/kundbd/FileBox-Community.git
Set-Location FileBox-Community
dotnet --version
dotnet restore FileBox.sln --locked-mode --configfile NuGet.Config
dotnet build FileBox.sln -c Debug --no-restore
dotnet test src/UnZipTool.Tests -c Debug --no-build --no-restore
dotnet run --project src/UnZipTool.App -c Debug --no-build
```

首轮还原从 NuGet.org 获取公开依赖。离线工作前先成功还原同一版本的 SDK、锁文件和目标平台，再使用 `--no-restore`。程序日常处理文件不需要 NuGet。测试与构建时可设置 `$env:FILEBOX_SOFTWARE_RENDERING = '1'` 使用 WPF 软件渲染。

## 构建发行包

```powershell
# 在仓库根目录，用 PowerShell 7 执行其中一条
./scripts/Build-Release.ps1 -PortableOnly
./scripts/Build-Release.ps1
```

脚本依次还原锁定依赖、编译、执行 Release 测试并发布 Windows x64 桌面程序。测试非零退出、没有用例、存在未通过项或目录中出现未列入清单的运行库时停止。自解压模板由项目从源码生成，测试输出在 `artifacts/<版本与时间>/work`。可分发文件位于同级 `release`。

非默认安装路径可以传 `-InnoCompiler 'C:\Tools\Inno Setup 6\ISCC.exe'`。可用 `-OutputDirectory` 指定一个不存在的输出目录。脚本不会覆盖上一份包，也不会安装、签名或上传。

```powershell
dotnet list FileBox.sln package --vulnerable --include-transitive --no-restore
```

依赖审计需要联网和可用的公告源。先检查警告与退出码，再判断扫描是否完成。升级 SDK 时请一并核对自动带入的 ILLink 与 apphost 版本，在分支上运行 `dotnet restore FileBox.sln --force-evaluate --configfile NuGet.Config`，审查锁文件、上游许可、打包清单及构建结果。不要手工填写包哈希。

## 发布前手动检查

1. 在干净目录按锁文件还原，分别运行 Debug 与 Release 测试。记录失败和未测项目。
2. 检查便携包能在只有桌面运行时的 Windows 上离线启动。用中文、多级目录、空文件、密码和损坏样本测试检查、取消和解压，另用独立工具回读。
3. 在隔离的 Windows 测试账号中验证默认安装、可选右键、修复和卸载，确认已有默认程序和其他副本的菜单不受影响。
4. 核对归档和安装后的文件，复查第三方许可、嵌入资源、真实截图、路径和 SHA-256。只发布审核过的源代码和资产。

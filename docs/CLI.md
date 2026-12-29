# 在命令行中使用 FileBox

以下示例在 PowerShell 7 中执行。`FileBox.exe` 是窗口程序。通过管道等待命令完成，判断 `$LASTEXITCODE`，不要只看有没有打印消息。示例在临时目录创建独立数据，不需要其他工具。

```powershell
$exe = (Resolve-Path .\FileBox.exe).Path
$demo = Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $demo
$text = Join-Path $demo '你好.txt'
$zip = Join-Path $demo '示例.zip'
$out = Join-Path $demo '展开'
Set-Content -LiteralPath $text -Value 'FileBox local test' -Encoding utf8

& $exe --archive create $zip $text --json | Out-Host
if ($LASTEXITCODE -ne 0) { throw '创建失败' }
& $exe --archive check $zip --json | Out-Host
if ($LASTEXITCODE -ne 0) { throw '检查失败' }
& $exe --archive extract $zip $out --json | Out-Host
if ($LASTEXITCODE -ne 0) { throw '解压失败' }
if ((Get-FileHash $text).Hash -ne (Get-FileHash (Join-Path $out '你好.txt')).Hash) {
    throw '文件内容不一致'
}
```

| 命令 | 参数与行为 |
| --- | --- |
| `--archive help` | 显示语法 |
| `--archive create 输出包 来源…` | 包含一个或多个来源。输出必须是新文件。按文件后缀推断格式，或指定 `--format zip\|7z\|tar\|targz\|tarbz2\|gz` |
| `--archive check 压缩包` | 读取并检查，实际验证范围随格式不同 |
| `--archive extract 压缩包 新目录` | 先在暂存区验证，成功后发布到新目录 |
| `--archive recover ZIP 新目录` | 尝试取回可读内容，检查返回值和未恢复的条目 |

`--json` 返回 `ok`、`message` 和 `data`。不同操作的 `data` 结构不同，诊断文字可能是中文。退出码 `0` 成功，`2` 参数错误，`3` 处理失败，`5` 部分恢复，`130` 取消。启动异常也可能返回 `1`。对其他非零状态也应按错误处理。

需要密码时用 `--password-env 变量名`，只传入临时环境变量名。勿把密码写在命令行、脚本、日志或 Issue 中。环境变量可能被同一用户的其他程序读取或由子进程继承，完成后立即清除。交互操作优先使用窗口密码框。创建加密 ZIP 时可额外使用 `--protect-names`。

## 每个文件夹打成一个独立 ZIP

将以下示例中的 `.\inbox` 换成自己的来源目录。输出目录与来源分开。已有同名包会触发错误，不会静默覆盖。

```powershell
$exe = (Resolve-Path .\FileBox.exe).Path
$inbox = (Resolve-Path .\inbox).Path
$dest = (New-Item -ItemType Directory -Path '.\archives' -ErrorAction Stop).FullName
foreach ($folder in Get-ChildItem -LiteralPath $inbox -Directory) {
    $zip = Join-Path $dest ($folder.Name + '.zip')
    & $exe --archive create $zip $folder.FullName --json | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "未完成 $($folder.Name)" }
}
```

要打开图形界面，可用 `--open 压缩包` 或 `--compress 来源路径`。这些入口用于交互，脚本批处理请使用 `--archive`。

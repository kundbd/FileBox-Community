#requires -Version 7.2
[CmdletBinding()]
param(
    [string] $OutputDirectory,
    [string] $InnoCompiler,
    [switch] $PortableOnly
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (-not $IsWindows) { throw 'Build the WPF desktop release on Windows x64.' }
$root = Split-Path -Parent $PSScriptRoot
$version = ([xml](Get-Content -Raw -LiteralPath (Join-Path $root 'Directory.Build.props'))).Project.PropertyGroup.Version
if ($version -notmatch '^\d+\.\d+\.\d+(-[a-zA-Z0-9.-]+)?$') { throw "Invalid release version $version" }

function Invoke-FileBoxBuildStep {
    param([string] $Command, [string[]] $Arguments)
    & $Command @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Command exited with code $LASTEXITCODE." }
}

if (-not $OutputDirectory) {
    $stamp = [DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss')
    $OutputDirectory = Join-Path $root "artifacts/$version-$stamp"
}
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $OutputDirectory) { throw 'Use a new output directory. Previous packages are never overwritten.' }
if (-not $PortableOnly) {
    if (-not $InnoCompiler) {
        $onPath = Get-Command 'ISCC.exe' -CommandType Application -ErrorAction SilentlyContinue
        if ($onPath) { $InnoCompiler = $onPath.Source }
        else {
            foreach ($base in @("$env:LOCALAPPDATA\Programs", [Environment]::GetFolderPath('ProgramFilesX86'))) {
                $candidate = Join-Path $base 'Inno Setup 6/ISCC.exe'
                if (Test-Path -LiteralPath $candidate -PathType Leaf) { $InnoCompiler = $candidate; break }
            }
        }
    }
    if (-not $InnoCompiler -or -not (Test-Path -LiteralPath $InnoCompiler -PathType Leaf)) {
        throw 'Install Inno Setup 6 or pass -InnoCompiler. For the ZIP alone use -PortableOnly.'
    }
    $InnoCompiler = (Resolve-Path -LiteralPath $InnoCompiler).Path
}

$work = Join-Path $OutputDirectory 'work'
$app = Join-Path $work 'FileBox'
$releases = Join-Path $OutputDirectory 'release'
$null = New-Item -ItemType Directory -Path $app, $releases
$prefix = "FileBox-Community-$version-win-x64"
$oldRenderMode = $env:FILEBOX_SOFTWARE_RENDERING
$env:FILEBOX_SOFTWARE_RENDERING = '1'
Push-Location $root
try {
    Invoke-FileBoxBuildStep dotnet @('restore', 'FileBox.sln', '--locked-mode', '--configfile', 'NuGet.Config')
    Invoke-FileBoxBuildStep dotnet @('build', 'FileBox.sln', '-c', 'Release', '--no-restore', '-m:2', '-p:UseSharedCompilation=false')
    Invoke-FileBoxBuildStep dotnet @('test', 'src/UnZipTool.Tests', '-c', 'Release', '--no-build', '--no-restore',
        '--logger', 'trx;LogFileName=release.trx', '--results-directory', $work, '--blame-hang-timeout', '180s',
        '--blame-hang-dump-type', 'none')
    $counters = ([xml](Get-Content -Raw -LiteralPath (Join-Path $work 'release.trx'))).TestRun.ResultSummary.Counters
    if ([int]$counters.total -eq 0 -or [int]$counters.passed -ne [int]$counters.total) {
        throw 'Some tests did not pass. See work/release.trx.'
    }

    Invoke-FileBoxBuildStep dotnet @('publish', 'src/UnZipTool.App/UnZipTool.App.csproj',
        '-c', 'Release', '-r', 'win-x64', '--self-contained', 'false', '--no-restore',
        '-p:UseSharedCompilation=false', '-p:DebugType=None', '-m:2', '-o', $app)
    # This allowlist must be reviewed whenever a runtime dependency changes.
    $expected = @(
        'CommunityToolkit.Mvvm.dll', 'FileBox.deps.json', 'FileBox.dll', 'FileBox.exe',
        'FileBox.runtimeconfig.json', 'ICSharpCode.SharpZipLib.dll', 'ModernWpf.Controls.dll',
        'ModernWpf.dll', 'SharpCompress.dll', 'UnZipTool.Core.dll'
    )
    $diff = Compare-Object -ReferenceObject $expected -DifferenceObject (Get-ChildItem -LiteralPath $app -Force).Name
    if ($diff) { throw "Unexpected publish contents. Review before packaging. $($diff.InputObject -join ', ')" }
    foreach ($file in @('LICENSE', 'THIRD_PARTY_NOTICES', 'packaging/START-HERE.txt')) {
        Copy-Item -LiteralPath (Join-Path $root $file) -Destination $app
    }
    $null = New-Item -ItemType Directory -Path (Join-Path $app 'licenses')
    Get-ChildItem -LiteralPath (Join-Path $root 'licenses') -File -Filter '*.txt' |
        Copy-Item -Destination (Join-Path $app 'licenses')

    $archive = Join-Path $releases "$prefix-portable.zip"
    [IO.Compression.ZipFile]::CreateFromDirectory($app, $archive, [IO.Compression.CompressionLevel]::Optimal, $true)
    $assets = @($archive)
    if (-not $PortableOnly) {
        $installer = Join-Path $releases "$prefix-setup.exe"
        Invoke-FileBoxBuildStep $InnoCompiler @('/Qp', "/DSourcePath=$app", "/DProductVersion=$version",
            "/O$releases", "/F$prefix-setup", (Join-Path $root 'packaging/FileBox.iss'))
        $assets += $installer
    }
    $lines = foreach ($asset in $assets) {
        $hash = (Get-FileHash -LiteralPath $asset -Algorithm SHA256).Hash.ToLowerInvariant()
        "$hash  $([IO.Path]::GetFileName($asset))"
    }
    [IO.File]::WriteAllText((Join-Path $releases 'SHA256SUMS.txt'), ($lines -join [char]10) + [char]10, [Text.UTF8Encoding]::new($false))
    Write-Host "Packages in $releases"
    $lines
}
finally {
    Pop-Location
    $env:FILEBOX_SOFTWARE_RENDERING = $oldRenderMode
}

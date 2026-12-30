# 灵动岛 构建脚本（pwsh 7）
#   .\build.ps1          编译 exe 到 D:\Apps\灵动岛
#   .\build.ps1 -Icon    顺便重新生成图标
param(
    [switch]$Icon
)
$ErrorActionPreference = 'Stop'
$src = $PSScriptRoot
$appDir = 'D:\Apps\灵动岛'
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$iconPath = Join-Path $src 'desktop\icon.ico'
$manifestPath = Join-Path $src 'desktop\app.manifest'
$codePath = Join-Path $src 'src\Island.cs'
$glassPath = Join-Path $src 'src\Glass.cs'
$settingsPath = Join-Path $src 'src\SettingsForm.cs'
$pickerPath = Join-Path $src 'src\SelfColorPickerForm.cs'
$pubPath = Join-Path $src 'src\PublishLink.cs'
$pollPath = Join-Path $src 'src\media-poll.ps1'
$ctlPath = Join-Path $src 'src\media-ctl.ps1'

if ($Icon -or -not (Test-Path $iconPath)) {
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $src 'tools\MakeIcon.ps1')
}

New-Item -ItemType Directory -Force -Path $appDir | Out-Null
$buildDir = Join-Path $env:TEMP 'DynamicIsland-build'
New-Item -ItemType Directory -Force -Path $buildDir | Out-Null

# 结束正在运行的实例，避免覆盖 exe 失败
Get-Process -Name DynamicIsland -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 300

$exePath = Join-Path $appDir 'DynamicIsland.exe'
$buildExePath = Join-Path $buildDir 'DynamicIsland.exe'
$compilerArgs = @(
    '/nologo',
    '/target:winexe',
    '/platform:x64',
    '/optimize+',
    '/codepage:65001',
    ('/out:' + $buildExePath),
    ('/win32icon:' + $iconPath),
    ('/win32manifest:' + $manifestPath),
    ('/resource:' + $pollPath + ',MediaPoll.ps1'),
    ('/resource:' + $ctlPath + ',MediaCtl.ps1'),
    '/r:System.dll',
    '/r:System.Core.dll',
    '/r:System.Drawing.dll',
    '/r:System.Windows.Forms.dll',
    '/r:System.Net.Http.dll',
    $codePath,
    $pubPath,
    $glassPath,
    $settingsPath,
    $pickerPath
)

& $csc @compilerArgs
if ($LASTEXITCODE -ne 0) { throw "编译失败，退出码 $LASTEXITCODE" }

# 安装目录可能禁止 csc 创建 Win32 资源临时文件，但允许覆盖已有 exe。
Copy-Item -LiteralPath $buildExePath -Destination $exePath -Force
Copy-Item $iconPath (Join-Path $appDir 'app.ico') -Force
Get-ChildItem $appDir -File | Select-Object Name, Length | Format-Table -AutoSize
Write-Host "构建完成: $exePath"


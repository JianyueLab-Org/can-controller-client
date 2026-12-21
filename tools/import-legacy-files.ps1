# 把已安装 vatSys 的数据复制到本程序目录（程序只读自己目录，不再读 vatSys 的目录）。
#   文档\vatSys Files\Profiles、NavData       -> <程序目录>\Files\Profiles、NavData
#   ProgramData\Sawbe.com\vatSys\Default*.xml -> <程序目录>\Files\
#   <vatSys 安装目录>\bin\Plugins             -> <程序目录>\Plugins
# 只复制、不删除；目标里已有的同名文件会被较新的来源覆盖（robocopy 默认行为）。
# 用法：powershell -ExecutionPolicy Bypass -File tools\import-legacy-files.ps1 -Target publish\win-x64 [-VatsysInstall G:\vatSys\vatSys]
param(
    [Parameter(Mandatory = $true)][string]$Target,
    [string]$VatsysInstall = ""
)
$ErrorActionPreference = "Stop"
$Target = (Resolve-Path $Target).Path
$files = Join-Path $Target "Files"
New-Item -ItemType Directory -Force $files | Out-Null

function Copy-Tree($from, $to) {
    if (-not (Test-Path $from)) { Write-Host "跳过（不存在）：$from"; return }
    Write-Host "复制 $from -> $to"
    robocopy $from $to /E /NFL /NDL /NJH /NJS /NP | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "robocopy 失败（$LASTEXITCODE）：$from" }
}

$docs = Join-Path ([Environment]::GetFolderPath("MyDocuments")) "vatSys Files"
Copy-Tree (Join-Path $docs "Profiles") (Join-Path $files "Profiles")
Copy-Tree (Join-Path $docs "NavData") (Join-Path $files "NavData")

$common = Join-Path $env:ProgramData "Sawbe.com\vatSys"
foreach ($name in "DefaultColours.xml", "DefaultStrips.xml", "DefaultTracks.xml") {
    $src = Join-Path $common $name
    if (Test-Path $src) { Copy-Item $src $files -Force; Write-Host "复制 $src" } else { Write-Host "跳过（不存在）：$src" }
}

if (-not $VatsysInstall) {
    $keys = "HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*",
            "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*",
            "HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*"
    $app = Get-ItemProperty $keys -ErrorAction SilentlyContinue | Where-Object { $_.DisplayName -eq "vatSys" } | Select-Object -First 1
    if ($app) { $VatsysInstall = $app.InstallLocation }
}
if ($VatsysInstall) { Copy-Tree (Join-Path $VatsysInstall "bin\Plugins") (Join-Path $Target "Plugins") }
else { Write-Host "未找到 vatSys 安装目录，全局插件未复制（可用 -VatsysInstall 指定）。" }
Write-Host "完成：$Target"

# 把本机 CRC 的提示音复制到程序的 wav 目录（CAN 雷达客户端用 CRC 的文件名播放）。
# 用法：powershell -File tools/import-crc-sounds.ps1 [-Target <程序目录或源码 src/RadarClient>] [-Source <CRC Sounds 目录>]
# 这些音频属于 CRC，没有放进仓库；在要用的电脑上从已安装的 CRC 复制一次即可。
param(
    [string]$Target = (Join-Path $PSScriptRoot '..\src\RadarClient'),
    [string]$Source = (Join-Path $env:LOCALAPPDATA 'CRC\Sounds')
)
$names = 'RadioMessage', 'AtcChat', 'PrivateMessage', 'Broadcast', 'HandoffRequest', 'HandoffAccepted', 'Error', 'SpecialCode', 'Failure'
if (-not (Test-Path $Source)) { Write-Error "找不到 CRC 提示音目录：$Source"; exit 1 }
$dest = Join-Path $Target 'wav'
New-Item -ItemType Directory -Force $dest | Out-Null
foreach ($n in $names) {
    $file = Join-Path $Source "$n.wav"
    if (Test-Path $file) { Copy-Item $file $dest -Force; Write-Host "已复制 $n.wav" }
    else { Write-Warning "CRC 里没有 $n.wav" }
}

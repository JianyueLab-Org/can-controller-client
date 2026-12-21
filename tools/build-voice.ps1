# 把语音引擎（can-audio 的 controller/bridge.py）打包成单文件 can-voice(.exe)，放到 src/RadarClient/VoiceEngine/，
# 客户端编译 / 发布时复制到程序目录的 Voice/。命令照 can-audio 的 controller/README.md“环境与打包”。
# CI 发布前运行；本机想用打包好的引擎测试时也可以运行（否则从源码运行会直接用 can-audio/controller/bridge.py）。
#
# 用法：pwsh tools/build-voice.ps1 [-Ref main] [-Python <python.exe>]
#   不给 -Python 时先用 sync-voice.ps1 -Venv 建好 can-audio/.venv 再用它。
param(
    [string]$Ref = 'main',
    [string]$Python = ''
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$audio = Join-Path $root 'can-audio'
if ($Python) { & (Join-Path $PSScriptRoot 'sync-voice.ps1') -Ref $Ref -Path $audio }
else {
    & (Join-Path $PSScriptRoot 'sync-voice.ps1') -Ref $Ref -Path $audio -Venv
    $windows = $IsWindows -or $env:OS -eq 'Windows_NT'
    $Python = Join-Path $audio $(if ($windows) { '.venv/Scripts/python.exe' } else { '.venv/bin/python' })
}
if (-not $Python) { throw '没有 Python' }
if ($Python -and (Test-Path -LiteralPath $Python)) { $Python = (Resolve-Path -LiteralPath $Python).Path }

$out = Join-Path $root 'src/RadarClient/VoiceEngine'
$work = Join-Path $audio 'build-voice'
$arguments = @('-m', 'PyInstaller', '--noconfirm', '--clean', '--onefile', '--name', 'can-voice',
    '--distpath', $out, '--workpath', $work, '--specpath', $work,
    '--paths', 'controller', '--collect-all', 'pymumble_py3')
$sep = if ($IsWindows -or $env:OS -eq 'Windows_NT') { ';' } else { ':' }
foreach ($native in 'opus.dll', 'rnnoise.dll', 'librnnoise.dylib', 'librnnoise.so') {
    $file = Join-Path $audio "controller/$native"
    if (Test-Path -LiteralPath $file) { $arguments += @('--add-binary', "$file$sep.") }
}
$arguments += 'controller/bridge.py'
Push-Location $audio
try {
    $env:PYTHONUTF8 = '1'
    & $Python @arguments
    if ($LASTEXITCODE) { throw 'PyInstaller 打包语音引擎失败' }
} finally { Pop-Location }
$engine = Get-ChildItem $out -Filter 'can-voice*' | Select-Object -First 1
if (-not $engine) { throw "没有生成 can-voice：$out" }
"语音引擎：$($engine.FullName)（$([math]::Round($engine.Length / 1MB, 1)) MB）"

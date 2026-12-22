# 拉取 / 更新语音引擎：JianyueLab-Org/can-audio 的 main 分支，放在本仓库的 can-audio/ 下（已 gitignore）。
# 语音引擎只在 can-audio 维护（controller/bridge.py，协议见那边的 controller/README.md），本仓库不放任何 Python 代码；
# 从源码运行时客户端会找到这个目录（也可以用 CAN_AUDIO_DIR 指到别的检出）。同 can-audio-client 的 sync-voice.ps1。
# 加 -Venv 时顺便在 can-audio/.venv 建 Python 环境并装依赖（Windows 要 Python 3.12，PyAudio 只有到 3.12 的 wheel）。
#
# 用法：pwsh tools/sync-voice.ps1 [-Ref main] [-Venv]
param(
    [string]$Ref = 'main',
    [string]$Path = (Join-Path (Split-Path $PSScriptRoot -Parent) 'can-audio'),
    [switch]$Venv
)
$ErrorActionPreference = 'Stop'
$url = 'https://github.com/JianyueLab-Org/can-audio.git'
if (Test-Path -LiteralPath (Join-Path $Path '.git')) {
    git -C $Path fetch --quiet origin $Ref
    if ($LASTEXITCODE) { throw '拉取 can-audio 失败' }
    git -C $Path checkout --quiet --detach FETCH_HEAD
} else {
    git clone --quiet --branch $Ref $url $Path
}
if ($LASTEXITCODE) { throw '检出 can-audio 失败' }
"语音引擎：can-audio $Ref @ $(git -C $Path rev-parse --short HEAD)"

if ($Venv) {
    $windows = $IsWindows -or $env:OS -eq 'Windows_NT'
    $python = Join-Path $Path $(if ($windows) { '.venv/Scripts/python.exe' } else { '.venv/bin/python' })
    if (-not (Test-Path -LiteralPath $python)) {
        if ($windows) { py -3.12 -m venv (Join-Path $Path '.venv') }
        else {
            $base = @('python3.12', 'python3') | Where-Object { Get-Command $_ -ErrorAction SilentlyContinue } | Select-Object -First 1
            if (-not $base) { throw '找不到 python3' }
            & $base -m venv (Join-Path $Path '.venv')
        }
        if ($LASTEXITCODE) { throw '创建 Python 虚拟环境失败' }
    }
    $env:PYTHONUTF8 = '1'   # requirements 里有中文注释，pip 默认按 GBK 读会失败
    & $python -m pip install --quiet -r (Join-Path $Path 'requirements-build.txt')
    if ($LASTEXITCODE) { throw '安装语音引擎依赖失败' }
}

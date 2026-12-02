param([Parameter(Mandatory)][string]$ServerSource)
$ErrorActionPreference = "Stop"
$project = Join-Path $PSScriptRoot 'FsdCheck.csproj'
dotnet build $project -c Release -v quiet
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
$env:CAN_FSD_TEST_DLL = Join-Path $PSScriptRoot 'bin/Release/net10.0/FsdCheck.dll'
$server = (Resolve-Path -LiteralPath $ServerSource).Path
$virtual = Join-Path $server 'internal/fsd/can_radar_client_overlay_test.go'
if (Test-Path -LiteralPath $virtual) { throw '参考仓库已存在同名测试。' }
$map = @{}
$map[$virtual] = Join-Path $PSScriptRoot 'can_server_test.go'
$overlay = New-TemporaryFile
try {
    [IO.File]::WriteAllText($overlay.FullName, (@{Replace=$map} | ConvertTo-Json))
    Push-Location -LiteralPath $server
    try {
        go test "-overlay=$($overlay.FullName)" -mod=readonly ./internal/fsd -run '^TestCanRadarClientTransfer$' -count=1
        $result = $LASTEXITCODE
    } finally { Pop-Location }
} finally { Remove-Item -LiteralPath $overlay.FullName }
exit $result

param(
    [string]$ConfigPath = ".\ops-control.json"
)
$ErrorActionPreference = 'Stop'
$exe = Join-Path $PSScriptRoot "OpsControlCenter.exe"
if (-not (Test-Path $exe)) {
    $repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
    $exe = Join-Path $repoRoot "Tools\OpsControlCenter\bin\Release\net10.0\OpsControlCenter.exe"
}
if (-not (Test-Path $exe)) {
    throw "未找到 OpsControlCenter.exe，请先运行 Tools\Deploy\build-release.ps1 编译。"
}
if (-not (Test-Path $ConfigPath)) {
    throw "未找到配置文件 $ConfigPath，请先复制 ops-control.example.json 并按实际路径修改。"
}
Write-Host "正在启动 95融合服 服务端控制中心与 GM 后台..."
& $exe --config ([IO.Path]::GetFullPath($ConfigPath))

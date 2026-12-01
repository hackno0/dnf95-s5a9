param(
    [string]$OutDir = ".\dist\release"
)
$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$outFull = [IO.Path]::GetFullPath((Join-Path $repoRoot $OutDir))
New-Item -ItemType Directory -Force -Path $outFull | Out-Null

Write-Host "[1/4] Publishing DfoServer..."
dotnet publish "$repoRoot\Server\DfoServer\DfoServer.csproj" -c Release -o (Join-Path $outFull "DfoServer") --nologo
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host "[2/4] Publishing Pvf90Fusion..."
dotnet publish "$repoRoot\Tools\Pvf90Fusion\Pvf90Fusion.csproj" -c Release -o (Join-Path $outFull "Pvf90Fusion") --nologo
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host "[3/4] Publishing OpsControlCenter..."
dotnet publish "$repoRoot\Tools\OpsControlCenter\OpsControlCenter.csproj" -c Release -o (Join-Path $outFull "OpsControlCenter") --nologo
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Copy-Item "$repoRoot\Tools\OpsControlCenter\ops-control.example.json" (Join-Path $outFull "OpsControlCenter\ops-control.example.json") -Force

Write-Host "[4/4] Publishing DNF95Launcher (Windows x64)..."
dotnet publish "$repoRoot\Tools\PlayerLauncher\PlayerLauncher.csproj" -c Release -r win-x64 --self-contained false -o (Join-Path $outFull "PlayerLauncher") --nologo
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host "All components published to: $outFull"

# Builds LeonidaNet_Addon.dll (cdylib) and syncs it into publish\ and LeonidaNet_Admin\.
# Usage: powershell -ExecutionPolicy Bypass -File addon\build.ps1
$ErrorActionPreference = 'Stop'

$addonDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$repoRoot = Split-Path -Parent $addonDir

Push-Location $addonDir
try {
    Write-Host '==> cargo build --release (leonidanet-addon)'
    cargo build --release
    if ($LASTEXITCODE -ne 0) { throw "cargo build failed with exit code $LASTEXITCODE" }

    $dll = Join-Path $addonDir 'target\release\LeonidaNet_Addon.dll'
    if (-not (Test-Path $dll)) { throw "Build artifact missing: $dll" }

    foreach ($dest in @((Join-Path $repoRoot 'publish'), (Join-Path $repoRoot 'LeonidaNet_Admin'))) {
        if (-not (Test-Path $dest)) { New-Item -ItemType Directory -Path $dest | Out-Null }
        Copy-Item $dll $dest -Force
        Write-Host "==> copied LeonidaNet_Addon.dll -> $dest"
    }

    $size = (Get-Item $dll).Length
    Write-Host ("==> OK: LeonidaNet_Addon.dll ({0:N0} bytes)" -f $size)
} finally {
    Pop-Location
}
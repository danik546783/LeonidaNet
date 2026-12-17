# Собирает ПУБЛИЧНУЮ сборку лаунчера (без админ-кода: DefineConstants=ADMIN_BUILD НЕ задан).
# Usage: powershell -ExecutionPolicy Bypass -File tools\build_public.ps1
# Результат: publish\ (в .gitignore) — exe + dll + assets + manifest.json + LeonidaNet_Addon.dll.
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$proj = Join-Path $repoRoot 'src\LeonidaNet.Launcher\LeonidaNet.Launcher.csproj'
$out = Join-Path $repoRoot 'publish'

Write-Host '==> dotnet publish (Release · net8.0-windows · без ADMIN_BUILD)'
dotnet publish $proj -c Release -o $out
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }

# Аддон: свежий cargo-артефакт (addon\build.ps1) кладём рядом с лаунчером.
$addon = Join-Path $repoRoot 'addon\target\release\LeonidaNet_Addon.dll'
if (Test-Path $addon) {
    Copy-Item $addon $out -Force
    Write-Host "==> copied LeonidaNet_Addon.dll -> $out"
} else {
    Write-Warning 'LeonidaNet_Addon.dll не найден — сначала запусти addon\build.ps1'
}

# Единый реестр ссылок рядом с exe (лаунчер читает его из AppContext.BaseDirectory).
$manifest = Join-Path $repoRoot 'manifest.json'
if (Test-Path $manifest) {
    Copy-Item $manifest $out -Force
    Write-Host "==> copied manifest.json -> $out"
}

Write-Host "==> OK: публичная сборка готова в $out"

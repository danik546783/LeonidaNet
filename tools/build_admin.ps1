# Собирает ПРИВАТНУЮ ADMIN_BUILD-сборку лаунчера (админ-панель + HWID: 00000000).
# Usage: powershell -ExecutionPolicy Bypass -File tools\build_admin.ps1
# Результат: LeonidaNet_Admin\ (в .gitignore). Публичный publish\ этим скриптом НЕ трогается.
#
# Конфигурация AdminBuild (а не Release): admin-код живёт в отдельных
# obj\AdminBuild\ и bin\AdminBuild\, поэтому инкрементальная сборка публичного
# Release никогда не подхватит уже скомпилированный ADMIN_BUILD-код.
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$proj = Join-Path $repoRoot 'src\LeonidaNet.Launcher\LeonidaNet.Launcher.csproj'
$out = Join-Path $repoRoot 'LeonidaNet_Admin'

Write-Host '==> dotnet publish (AdminBuild · net8.0-windows · DefineConstants=ADMIN_BUILD)'
dotnet publish $proj -c AdminBuild -p:DefineConstants=ADMIN_BUILD -o $out
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }

# Аддон и манифест рядом с админ-exe (addon/build.ps1 кладёт DLL в publish\ и LeonidaNet_Admin\).
$addon = Join-Path $repoRoot 'publish\LeonidaNet_Addon.dll'
if (Test-Path $addon) {
    Copy-Item $addon $out -Force
    Write-Host "==> copied LeonidaNet_Addon.dll -> $out"
} else {
    Write-Warning "LeonidaNet_Addon.dll не найден в publish\ — сначала запусти addon\build.ps1"
}
$manifest = Join-Path $repoRoot 'manifest.json'
if (Test-Path $manifest) {
    Copy-Item $manifest $out -Force
    Write-Host "==> copied manifest.json -> $out"
}

# creator.key (Bearer-токен Admin API 27026) — из %LOCALAPPDATA%\LeonidaNet\, если есть.
$creatorKey = Join-Path $env:LOCALAPPDATA 'LeonidaNet\creator.key'
if (Test-Path $creatorKey) {
    Copy-Item $creatorKey $out -Force
    Write-Host "==> copied creator.key -> $out"
} else {
    Write-Warning "creator.key отсутствует (%LOCALAPPDATA%\LeonidaNet\creator.key) — админ-панель останется скрытой"
}

Write-Host "==> OK: ADMIN_BUILD готов в $out"

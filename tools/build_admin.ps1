# Собирает ПРИВАТНУЮ ADMIN_BUILD-сборку лаунчера: автономный (self-contained) ОДИН exe на
# win-x64 (админ-панель + HWID: 00000000), ~155 МБ — запуск на чистой Windows 10/11 без .NET 8.
# Usage: powershell -ExecutionPolicy Bypass -File tools\build_admin.ps1
# Результат: LeonidaNet_Admin\ (в .gitignore) — exe + creator.key + Spawn_VPS_Bots.bat +
# assets\ + addon + manifest.json. Без .pdb. Публичный publish\ этим скриптом НЕ трогается.
#
# Конфигурация AdminBuild (а не Release): admin-код живёт в отдельных
# obj\AdminBuild\ и bin\AdminBuild\, поэтому инкрементальная сборка публичного
# Release никогда не подхватит уже скомпилированный ADMIN_BUILD-код.
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$proj = Join-Path $repoRoot 'src\LeonidaNet.Launcher\LeonidaNet.Launcher.csproj'
$out = Join-Path $repoRoot 'LeonidaNet_Admin'

Write-Host '==> dotnet clean (AdminBuild · сбрасываем закешированные EmbeddedResource, вкл. портреты)'
dotnet clean $proj -c AdminBuild -r win-x64 | Out-Null

Write-Host '==> dotnet publish (AdminBuild · win-x64 · self-contained · single-file · ADMIN_BUILD)'
dotnet publish $proj -c AdminBuild -r win-x64 --self-contained true `
    -p:DefineConstants=ADMIN_BUILD `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:DebugType=None -p:DebugSymbols=false -o $out
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }

$exe = Join-Path $out 'LeonidaNet.Launcher.exe'
if (-not (Test-Path $exe)) { throw "Build artifact missing: $exe" }

# manifest.json, assets\skins.json и LeonidaNet_Addon.dll уже зашиты в exe (EmbeddedResource):
# в LeonidaNet_Admin\ остаются только exe, creator.key и Spawn_VPS_Bots.bat.
$addonSrc = Join-Path $repoRoot 'addon\target\release\LeonidaNet_Addon.dll'
if (-not (Test-Path $addonSrc)) {
    Write-Warning "addon\target\release\LeonidaNet_Addon.dll отсутствует — аддон НЕ зашит в exe (сначала addon\build.ps1)"
}

# creator.key (Bearer-токен Admin API 27026) — из %LOCALAPPDATA%\LeonidaNet\, если есть.
$creatorKey = Join-Path $env:LOCALAPPDATA 'LeonidaNet\creator.key'
if (Test-Path $creatorKey) {
    Copy-Item $creatorKey $out -Force
    Write-Host "==> copied creator.key -> $out"
} else {
    Write-Warning "creator.key отсутствует (%LOCALAPPDATA%\LeonidaNet\creator.key) — админ-панель останется скрытой"
}

$keep = @('LeonidaNet.Launcher.exe', 'creator.key', 'Spawn_VPS_Bots.bat')
Get-ChildItem $out -Force | Where-Object { $keep -notcontains $_.Name } | Remove-Item -Recurse -Force

$sizeMb = [math]::Round((Get-Item $exe).Length / 1MB, 1)
Write-Host "==> OK: ADMIN_BUILD готов в $out (self-contained exe, $sizeMb МБ)"

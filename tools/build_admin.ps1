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

Write-Host '==> dotnet publish (AdminBuild · win-x64 · self-contained · single-file · ADMIN_BUILD)'
dotnet publish $proj -c AdminBuild -r win-x64 --self-contained true `
    -p:DefineConstants=ADMIN_BUILD `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:DebugType=None -p:DebugSymbols=false -o $out
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }

$exe = Join-Path $out 'LeonidaNet.Launcher.exe'
if (-not (Test-Path $exe)) { throw "Build artifact missing: $exe" }

# Никаких .pdb и «россыпи» dll из прошлых framework-dependent сборок (всё внутри exe).
Get-ChildItem $out -Filter '*.pdb' -File -ErrorAction SilentlyContinue | Remove-Item -Force
foreach ($stale in @('LeonidaNet.Core.dll', 'LeonidaNet.Launcher.dll',
                     'LeonidaNet.Launcher.deps.json', 'LeonidaNet.Launcher.runtimeconfig.json')) {
    $path = Join-Path $out $stale
    if (Test-Path $path) { Remove-Item $path -Force }
}

# Аддон (его грузит игра, а не бандл лаунчера) + единый реестр ссылок.
$addon = Join-Path $repoRoot 'addon\target\release\LeonidaNet_Addon.dll'
if (Test-Path $addon) {
    Copy-Item $addon $out -Force
    Write-Host "==> copied LeonidaNet_Addon.dll -> $out"
} else {
    Write-Warning "LeonidaNet_Addon.dll не найден — сначала запусти addon\build.ps1"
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

$sizeMb = [math]::Round((Get-Item $exe).Length / 1MB, 1)
Write-Host "==> OK: ADMIN_BUILD готов в $out (self-contained exe, $sizeMb МБ)"

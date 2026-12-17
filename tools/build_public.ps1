# Собирает ПУБЛИЧНУЮ сборку лаунчера: автономный (self-contained) ОДИН exe на win-x64 —
# игрок скачивает LeonidaNet.Launcher.exe (~155 МБ) и запускает одним кликом на чистой
# Windows 10/11 БЕЗ установленного .NET 8.
# Usage: powershell -ExecutionPolicy Bypass -File tools\build_public.ps1
# Результат: publish\ (в .gitignore) — exe + SHA256SUMS.txt + assets\ + addon + manifest.json.
# Без ADMIN_BUILD, без creator.key, без .pdb.
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$proj = Join-Path $repoRoot 'src\LeonidaNet.Launcher\LeonidaNet.Launcher.csproj'
$out = Join-Path $repoRoot 'publish'

Write-Host '==> dotnet publish (Release · win-x64 · self-contained · single-file)'
dotnet publish $proj -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:DebugType=None -p:DebugSymbols=false -o $out
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }

# Чистота публичной сборки: никаких .pdb, никакого creator.key и «россыпи» dll из
# прошлых framework-dependent сборок (всё уже внутри single-file exe).
Get-ChildItem $out -Filter '*.pdb' -File -ErrorAction SilentlyContinue | Remove-Item -Force
foreach ($stale in @('creator.key', 'LeonidaNet.Core.dll', 'LeonidaNet.Launcher.dll',
                     'LeonidaNet.Launcher.deps.json', 'LeonidaNet.Launcher.runtimeconfig.json')) {
    $path = Join-Path $out $stale
    if (Test-Path $path) { Remove-Item $path -Force }
}

$exe = Join-Path $out 'LeonidaNet.Launcher.exe'
if (-not (Test-Path $exe)) { throw "Build artifact missing: $exe" }

# Аддон: свежий cargo-артефакт (addon\build.ps1) кладём рядом с exe (его грузит игра, не бандл).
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

# Контрольные суммы для раздачи: SHA256SUMS.txt в формате «<hash>  <file>».
$sums = Join-Path $out 'SHA256SUMS.txt'
if (Test-Path $sums) { Remove-Item $sums -Force }
$lines = foreach ($file in (Get-ChildItem $out -File -Recurse | Where-Object { $_.Name -ne 'SHA256SUMS.txt' } | Sort-Object FullName)) {
    $hash = (Get-FileHash $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    $rel = $file.FullName.Substring($out.Length + 1).Replace('\', '/')
    "$hash  $rel"
}
$lines | Set-Content -Path $sums -Encoding ascii
Write-Host '==> wrote SHA256SUMS.txt'

$sizeMb = [math]::Round((Get-Item $exe).Length / 1MB, 1)
Write-Host "==> OK: публичная сборка готова в $out (self-contained exe, $sizeMb МБ)"

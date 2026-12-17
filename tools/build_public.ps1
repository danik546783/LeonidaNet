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

Write-Host '==> dotnet clean (Release · сбрасываем закешированные EmbeddedResource, вкл. портреты)'
dotnet clean $proj -c Release -r win-x64 | Out-Null

Write-Host '==> dotnet publish (Release · win-x64 · self-contained · single-file)'
dotnet publish $proj -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:DebugType=None -p:DebugSymbols=false -o $out
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }

# manifest.json, assets\skins.json и LeonidaNet_Addon.dll уже зашиты в exe (EmbeddedResource):
# в publish\ остаётся РОВНО один автономный exe + SHA256SUMS.txt, без соседних папок и файлов.
$addonSrc = Join-Path $repoRoot 'addon\target\release\LeonidaNet_Addon.dll'
if (-not (Test-Path $addonSrc)) {
    Write-Warning 'addon\target\release\LeonidaNet_Addon.dll отсутствует — аддон НЕ зашит в exe (сначала addon\build.ps1)'
}

$exe = Join-Path $out 'LeonidaNet.Launcher.exe'
if (-not (Test-Path $exe)) { throw "Build artifact missing: $exe" }

$keep = @('LeonidaNet.Launcher.exe', 'SHA256SUMS.txt')
Get-ChildItem $out -Force | Where-Object { $keep -notcontains $_.Name } | Remove-Item -Recurse -Force

# Контрольная сумма единственного файла раздачи.
$sums = Join-Path $out 'SHA256SUMS.txt'
if (Test-Path $sums) { Remove-Item $sums -Force }
$hash = (Get-FileHash $exe -Algorithm SHA256).Hash.ToLowerInvariant()
"$hash  LeonidaNet.Launcher.exe" | Set-Content -Path $sums -Encoding ascii
Write-Host '==> wrote SHA256SUMS.txt (один exe)'

$sizeMb = [math]::Round((Get-Item $exe).Length / 1MB, 1)
Write-Host "==> OK: публичная сборка готова в $out (self-contained exe, $sizeMb МБ)"

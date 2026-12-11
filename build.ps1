param([string]$Python = "python", [string]$ControlDir)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$scratch = Join-Path ([IO.Path]::GetTempPath()) ("LeonidaNet-build-" + [guid]::NewGuid())
New-Item -ItemType Directory -Path $scratch | Out-Null
# PyInstaller writes progress to stderr; keep PowerShell from treating it as a terminating error.
$ErrorActionPreference = 'Continue'
& $Python -m PyInstaller --clean --noconfirm --distpath $root --workpath $scratch (Join-Path $root 'LeonidaNet.spec')
$pyinstallerExit = $LASTEXITCODE
$ErrorActionPreference = 'Stop'
if ($pyinstallerExit -ne 0) { throw "PyInstaller failed ($pyinstallerExit). Build files: $scratch" }
$check = Start-Process -FilePath (Join-Path $root 'LeonidaNet.exe') -ArgumentList '--self-test' -WorkingDirectory $scratch -WindowStyle Hidden -PassThru -Wait
if ($check.ExitCode -ne 0) { throw "Packaged launcher self-test failed ($($check.ExitCode))." }
Write-Host "Packaged launcher self-test passed."
if ($ControlDir) {
    $control = [IO.Directory]::CreateDirectory($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($ControlDir))
    $target = Join-Path $control.FullName 'LeonidaNet.exe'
    $staged = Join-Path $control.FullName ("LeonidaNet-" + [guid]::NewGuid() + ".tmp")
    Copy-Item -LiteralPath (Join-Path $root 'LeonidaNet.exe') -Destination $staged
    try {
        if ([IO.File]::Exists($target)) {
            # Windows permits renaming a mapped executable. The open launcher can finish normally.
            $previous = Join-Path $control.FullName ("LeonidaNet-" + [guid]::NewGuid() + ".bak")
            [IO.File]::Move($target, $previous)
            try { [IO.File]::Move($staged, $target) }
            catch { [IO.File]::Move($previous, $target); throw }
            try { [IO.File]::Delete($previous) }
            catch [IO.IOException], [UnauthorizedAccessException] { Write-Output "Previous executable retained at $previous." }
        } else {
            [IO.File]::Move($staged, $target)
        }
    } finally {
        if ([IO.File]::Exists($staged)) { [IO.File]::Delete($staged) }
    }
    foreach ($file in 'menyoo-relay.exe','start_servers.bat','start_servers.ps1','host_metrics.py','relay_monitor.py','manifest.json','status.json') {
        Copy-Item -LiteralPath (Join-Path $root $file) -Destination $control.FullName -Force
    }
    Copy-Item -LiteralPath (Join-Path $root 'HOST_GUIDE.md') -Destination (Join-Path $control.FullName 'SERVER_COMMANDS.txt') -Force
    $socialDir = Join-Path $control.FullName 'deploy_vps'
    [IO.Directory]::CreateDirectory($socialDir) | Out-Null
    foreach ($file in 'deploy-social.ps1','setup.sh','social_server.py','leonidanet-social.service') {
        Copy-Item -LiteralPath (Join-Path (Join-Path $root 'deploy_vps') $file) -Destination $socialDir -Force
    }
}
$hash = Get-FileHash -Algorithm SHA256 -LiteralPath (Join-Path $root "LeonidaNet.exe")
Write-Host "LeonidaNet.exe SHA-256: $($hash.Hash.ToLowerInvariant())"

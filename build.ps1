param([string]$Python = "python")
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$scratch = Join-Path ([IO.Path]::GetTempPath()) ("LeonidaNet-build-" + [guid]::NewGuid())
New-Item -ItemType Directory -Path $scratch | Out-Null
& $Python -m PyInstaller --clean --noconfirm --distpath $root --workpath $scratch (Join-Path $root 'LeonidaNet.spec')
if ($LASTEXITCODE -ne 0) { throw "PyInstaller failed ($LASTEXITCODE). Build files: $scratch" }
$check = Start-Process -FilePath (Join-Path $root 'LeonidaNet.exe') -ArgumentList '--self-test' -WorkingDirectory $scratch -WindowStyle Hidden -PassThru -Wait
if ($check.ExitCode -ne 0) { throw "Packaged launcher self-test failed ($($check.ExitCode))." }
Write-Host "Packaged launcher self-test passed."
$hash = Get-FileHash -Algorithm SHA256 -LiteralPath (Join-Path $root "LeonidaNet.exe")
Write-Host "LeonidaNet.exe SHA-256: $($hash.Hash.ToLowerInvariant())"

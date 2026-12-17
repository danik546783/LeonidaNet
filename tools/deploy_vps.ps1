# tools/deploy_vps.ps1 — деплой бандла deploy_vps/ на VPS LeonidaNet.
#
# Использование (из корня репозитория):
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\deploy_vps.ps1
#   powershell ... -File tools\deploy_vps.ps1 -Update
#   powershell ... -File tools\deploy_vps.ps1 -Remote "ss -lunp"
#
# Параметры подключения (по умолчанию VPS из AGENTS.md):
#   -VpsHost <ip>  -User <login>  -Key <path to ssh key>
param(
    [switch]$Update,
    [string]$Remote,
    [string]$VpsHost = "82.24.145.109",
    [string]$User = "root",
    [string]$Key = (Join-Path $PSScriptRoot "vps_key")
)

$ErrorActionPreference = "Stop"
$Root = Split-Path $PSScriptRoot -Parent
$Bundle = Join-Path $Root "deploy_vps"

if (-not (Test-Path $Key)) { throw "SSH key not found: $Key" }
if (-not (Test-Path $Bundle)) { throw "Bundle not found: $Bundle" }

$Target = "$User@$VpsHost"
$RemoteDir = "/opt/leonidanet-src"
$SshOpts = @("-i", $Key, "-o", "StrictHostKeyChecking=accept-new",
             "-o", "ConnectTimeout=15", "-o", "BatchMode=yes")

Write-Host "[deploy] host=$Target bundle=$Bundle update=$Update"

# ЕДИНОЕ соединение на чанк: бандл упаковывается в tar.gz, base64 режется на чанки
# по ~3.5K символов и догружается в /tmp серией коротких ssh-команд с паузами,
# затем одна финальная команда собирает tar и запускает setup.sh.
# Почему так (проверено эмпирически на пути к VPS):
#   * stdin-потоки > ~2 КБ рвутся RST (middlebox/DPI);
#   * аргументы команд > ~7K символов зависают; 6K проходят;
#   * частые новые соединения без пауз ловят бан (fail2ban/anti-DDoS хостера).
# Бандл deploy_vps/ + tools/donate_webhook.py (устанавливается в
# /opt/leonidanet/donate_webhook.py секцией 3c setup.sh).
$Tmp = Join-Path $env:TEMP "ln_bundle.tar.gz"
if (Test-Path $Tmp) { Remove-Item $Tmp -Force }
tar -czf $Tmp --exclude=__pycache__ -C $Bundle . -C $Root "tools/donate_webhook.py"
if ($LASTEXITCODE -ne 0) { throw "tar failed (rc=$LASTEXITCODE)" }
$GzBytes = [System.IO.File]::ReadAllBytes($Tmp)
Remove-Item $Tmp -Force
$B64 = [Convert]::ToBase64String($GzBytes)
Write-Host "[deploy] bundle tar.gz=$($GzBytes.Length) bytes, base64=$($B64.Length) chars"
if ($B64.Length -gt 100000) { throw "bundle too large (b64=$($B64.Length))" }

# 1. Загрузка base64 чанками (каждый чанк — отдельная короткая команда, с паузами)
$ChunkSize = 3500
$RemoteB64 = "/tmp/ln_bundle.b64"
$ChunkCount = [Math]::Ceiling($B64.Length / [double]$ChunkSize)
for ($i = 0; $i -lt $ChunkCount; $i++) {
    $Len = [Math]::Min($ChunkSize, $B64.Length - $i * $ChunkSize)
    $Chunk = $B64.Substring($i * $ChunkSize, $Len)
    $Redirect = if ($i -eq 0) { '>' } else { '>>' }
    $ChunkCmd = "printf '%s' '$Chunk' $Redirect $RemoteB64"
    & ssh @SshOpts $Target $ChunkCmd
    if ($LASTEXITCODE -ne 0) { throw "chunk upload failed ($i+1/$ChunkCount, rc=$LASTEXITCODE)" }
    Write-Host "[deploy] chunk $($i + 1)/$ChunkCount uploaded"
    if ($i -lt $ChunkCount - 1) { Start-Sleep -Seconds 20 }
}

# 2. Финальная команда: сборка tar.gz, нормализация CRLF, запуск setup.sh
$Pre = "mkdir -p $RemoteDir; base64 -d $RemoteB64 | tar xz -C $RemoteDir; rm -f $RemoteB64; cd $RemoteDir"
if ($Remote) {
    Write-Host "[deploy] remote: $Remote"
    $Cmd = $Pre + '; ' + $Remote
} else {
    $ArgFlag = if ($Update) { ' --update' } else { '' }
    Write-Host "[deploy] running setup.sh$ArgFlag"
    # Нормализация CRLF перед запуском (tr -d '\015' не зависит от экранирования).
    $Cmd = $Pre +
           '; for f in setup.sh relay_monitor.py "leonidanet-relay@.service" leonida-relay-monitor.service "leonidanet-donate.service"' +
           '; do tr -d ''\015'' < "$f" > "$f.lf" && mv "$f.lf" "$f"; done' +
           '; bash setup.sh' + $ArgFlag
}
& ssh @SshOpts $Target $Cmd
# Повтор при бане частых соединений (fail2ban/anti-DDoS): до 5 попыток с паузой 45 с.
$Attempt = 0
while ($LASTEXITCODE -ne 0 -and $Attempt -lt 5) {
    $Attempt++
    Write-Host "[deploy] finalize failed (rc=$LASTEXITCODE), retry $Attempt/5 in 45s..."
    Start-Sleep -Seconds 45
    & ssh @SshOpts $Target $Cmd
}
if ($LASTEXITCODE -ne 0) { throw "remote command failed (rc=$LASTEXITCODE)" }
Write-Host "[deploy] done ($ChunkCount chunks + finalize)"
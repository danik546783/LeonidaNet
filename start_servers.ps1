$ErrorActionPreference = 'Stop'
$relayExe = Join-Path $PSScriptRoot 'menyoo-relay.exe'
if (-not (Test-Path -LiteralPath $relayExe -PathType Leaf)) {
    $relayExe = Join-Path $PSScriptRoot '..\relay\menyoo-relay.exe'
}
$relayExe = (Get-Item -LiteralPath $relayExe).FullName
$ports = 27019..27021

function Get-RelayBindings {
    $lines = netstat.exe -ano -p UDP
    if ($LASTEXITCODE -ne 0) { throw 'Could not list local UDP ports.' }
    foreach ($line in $lines) {
        if ($line -match '^\s*UDP\s+(\S+):(27019|27020|27021)\s+\S+\s+(\d+)\s*$') {
            [pscustomobject]@{ Address = $Matches[1]; Port = [int]$Matches[2]; Owner = [int]$Matches[3] }
        }
    }
}

$bindings = Get-RelayBindings
foreach ($binding in $bindings) {
    $owner = Get-Process -Id $binding.Owner
    if ($owner.Path -ne $relayExe -or $binding.Address -ne '0.0.0.0') {
        throw "UDP $($binding.Port) is already bound by PID $($owner.Id) ($($owner.ProcessName))."
    }
}
foreach ($port in $ports) {
    $existing = @($bindings | Where-Object Port -eq $port)
    if ($existing.Count -gt 1) { throw "Multiple listeners on UDP $port." }
    if ($existing.Count -eq 1) {
        Write-Output "UDP $port already running (PID $($existing[0].Owner))."
        continue
    }
    $relay = Start-Process -FilePath $relayExe -ArgumentList '--bind', "0.0.0.0:$port" -WorkingDirectory (Split-Path $relayExe) -WindowStyle Hidden -PassThru
    $deadline = [datetime]::UtcNow.AddSeconds(5)
    do {
        if ($relay.HasExited) { throw "Relay exited while binding UDP $port (exit $($relay.ExitCode))." }
        $listeners = @(Get-RelayBindings | Where-Object Port -eq $port)
        if ($listeners.Count -eq 1 -and $listeners[0].Owner -eq $relay.Id -and $listeners[0].Address -eq '0.0.0.0') { break }
        if ([datetime]::UtcNow -ge $deadline) { throw "Could not verify listener PID $($relay.Id) on UDP $port." }
        Start-Sleep -Milliseconds 100
    } while ($true)
    Write-Output "UDP $port listening (PID $($relay.Id))."
}

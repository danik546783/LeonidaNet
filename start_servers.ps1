param(
    [ValidateSet(27019,27020,27021)][int]$Port,
    [switch]$Stop,
    [ValidateSet(27019,27020,27021)][int]$RoomPort,
    [ValidatePattern('^([a-zA-Z0-9]{3}-?[a-zA-Z0-9]{3}|-|clear|auto)$')][string]$RoomCode
)
$ErrorActionPreference = 'Stop'
# In the Control distribution alongside a checkout, operate the same live feed.
$checkout = Join-Path $PSScriptRoot '..\..\LeonidaNet'
if ((Split-Path $PSScriptRoot -Leaf) -eq 'LeonidaNet-Control' -and
    (Test-Path -LiteralPath (Join-Path $checkout '.git'))) {
    & (Join-Path $checkout 'start_servers.ps1') @PSBoundParameters
    return
}
$ports = if ($Port) { @($Port) } else { 27019..27021 }

function Get-RelayBindings {
    $lines = netstat.exe -ano -p UDP
    if ($LASTEXITCODE -ne 0) { throw 'Could not list local UDP ports.' }
    foreach ($line in $lines) {
        if ($line -match '^\s*UDP\s+(\S+):([23]7019|[23]7020|[23]7021)\s+\S+\s+(\d+)\s*$') {
            [pscustomobject]@{ Address = $Matches[1]; Port = [int]$Matches[2]; Owner = [int]$Matches[3] }
        }
    }
}

function Find-WorkingPython {
    $paths = @(
        $env:LEONIDA_PYTHON
        (Get-ChildItem "$env:LOCALAPPDATA\LeonidaNet\Python*\python.exe",
            "$env:LOCALAPPDATA\Programs\Python\Python*\python.exe",
            "$env:LOCALAPPDATA\Python\*\python.exe",
            "$env:ProgramFiles\Python*\python.exe" -ErrorAction SilentlyContinue).FullName
        (Get-Command python.exe,python3.exe -CommandType Application -All -ErrorAction SilentlyContinue).Source
    )
    $launcher = Get-Command py.exe -ErrorAction SilentlyContinue
    if ($launcher) {
        $paths += foreach ($line in (& $launcher -0p 2>$null)) {
            if ($line -match '([A-Za-z]:\\.*\.exe)\s*$') { $Matches[1] }
        }
    }
    $fallback = $null
    foreach ($path in ($paths | Select-Object -Unique)) {
        if (!$path -or $path -match '\\Microsoft\\WindowsApps\\python3?\.exe$') { continue }
        try {
            $version = & $path -c 'import encodings, sys; print(sys.version_info.minor); sys.exit(sys.version_info.major != 3 or sys.version_info.minor < 8)' 2>$null
            if ($LASTEXITCODE -ne 0) { continue }
            if ($path -eq $env:LEONIDA_PYTHON -or $version -in '13','12') { return $path }
            if (!$fallback) { $fallback = $path }
        } catch { continue }
    }
    if ($fallback) { return $fallback }
    throw 'Set LEONIDA_PYTHON to a working Python 3.8+ executable.'
}


$python = Find-WorkingPython
$helper = Join-Path $PSScriptRoot 'host_metrics.py'
if ($RoomPort -or $RoomCode) {
    if (!$RoomPort -or !$RoomCode -or $Stop -or $Port) { throw 'Supply only -RoomPort and -RoomCode.' }
    if ($RoomCode -eq 'clear') { $RoomCode = '-' }
    & $python $helper --room $RoomPort $RoomCode
    exit $LASTEXITCODE
}
$relayExe = @('menyoo-relay.exe','..\relay\menyoo-relay.exe','..\dist\LeonidaNet-Control\menyoo-relay.exe') |
    ForEach-Object { Get-Item -LiteralPath (Join-Path $PSScriptRoot $_) -ErrorAction SilentlyContinue } |
    Select-Object -First 1 -ExpandProperty FullName
if (!$relayExe) { throw 'Place menyoo-relay.exe beside start_servers.ps1.' }

function Get-BoundProcess($number) {
    $bindings = @(Get-RelayBindings | Where-Object Port -eq $number)
    if ($bindings.Count -gt 1) { throw "Multiple listeners on UDP $number." }
    if ($bindings.Count) {
        Get-CimInstance Win32_Process -Filter "ProcessId=$($bindings[0].Owner)"
    }
}

foreach ($number in $ports) {
    $backend = $number + 10000
    $front = Get-BoundProcess $number
    if ($front) {
        $legacy = $front.ExecutablePath -eq $relayExe
        $expected = '"' + $helper + '" --serve ' + $number + ' --relay-exe '
        $managed = $front.Name -eq 'python.exe' -and $front.CommandLine -and $front.CommandLine.Contains($expected)
        if (!$legacy -and !$managed) { throw "UDP $number is occupied by $($front.Name) PID $($front.ProcessId)." }
        if ($Stop) {
            if ($managed) {
                $child = Get-BoundProcess $backend
                if (!$child -or $child.ParentProcessId -ne $front.ProcessId -or $child.ExecutablePath -ne $relayExe) {
                    throw "Cannot verify relay child on UDP $backend."
                }
                Stop-Process -Id $child.ProcessId
            } else {
                Stop-Process -Id $front.ProcessId
            }
            Wait-Process -Id $front.ProcessId -Timeout 8 -ErrorAction SilentlyContinue
            if (Get-BoundProcess $number) { throw "UDP $number is still in use." }
            Write-Output "Stopped UDP $number."
        } elseif ($legacy) {
            Write-Output "UDP $number uses the legacy relay. Stop and start this port to enable room monitoring."
        } else {
            Write-Output "UDP $number already running (monitor PID $($front.ProcessId))."
        }
        continue
    }
    if ($Stop) { continue }
    if (Get-BoundProcess $backend) { throw "Internal UDP port $backend is busy." }
    $arguments = '"' + $helper + '" --serve ' + $number + ' --relay-exe "' + $relayExe + '"'
    $monitor = Start-Process $python -ArgumentList $arguments -WindowStyle Hidden -PassThru
    $deadline = [datetime]::UtcNow.AddSeconds(12)
    do {
        if ($monitor.HasExited) { throw "Relay startup failed. See relay-$number.log." }
        $child = Get-BoundProcess $backend
        if ($child -and $child.ParentProcessId -eq $monitor.Id -and $child.ExecutablePath -eq $relayExe) { break }
        if ([datetime]::UtcNow -ge $deadline) { throw "Could not verify relay listener on UDP $backend." }
        Start-Sleep -Milliseconds 150
    } while ($true)
    Write-Output "UDP $number listening (monitor PID $($monitor.Id), relay PID $($child.ProcessId))."
}
if (!$Stop) {
    Start-Process $python -ArgumentList ('"' + $helper + '"') -WindowStyle Hidden
}

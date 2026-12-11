# Run from any directory. Requires OpenSSH access to root@169.40.37.158.
$ErrorActionPreference = 'Stop'
$keyDir = Join-Path $env:LOCALAPPDATA 'LeonidaNet'
[IO.Directory]::CreateDirectory($keyDir) | Out-Null
$keyPath = Join-Path $keyDir 'creator.key'
$key = if (Test-Path -LiteralPath $keyPath) { [IO.File]::ReadAllText($keyPath).Trim() }
if (!$key) {
    $random = [byte[]]::new(32)
    $rng = [Security.Cryptography.RandomNumberGenerator]::Create()
    try { $rng.GetBytes($random) } finally { $rng.Dispose() }
    $key = [BitConverter]::ToString($random).Replace('-','').ToLowerInvariant()
    [IO.File]::WriteAllText($keyPath, $key, [Text.Encoding]::ASCII)
}
if ($key -cnotmatch '^[A-Za-z0-9_-]{32,128}$') { throw 'Existing creator.key has an unsupported format.' }
$sha = [Security.Cryptography.SHA256]::Create()
try { $digest = [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::ASCII.GetBytes($key))).Replace('-','').ToLowerInvariant() }
finally { $sha.Dispose() }
$target = 'root@169.40.37.158'
ssh $target 'install -d -m 755 /opt/leonidanet'
if ($LASTEXITCODE) { throw 'Could not prepare destination.' }
$bundle = 'social_server.py', 'tg_notify.py', 'backup_social.py', 'setup.sh',
          'leonidanet-social.service', 'leonidanet-notify.service', 'leonidanet-notify.timer',
          'leonidanet-backup.service', 'leonidanet-backup.timer', 'relay_monitor.py',
          'leonidanet-relay@.service'
$files = $bundle | ForEach-Object { Join-Path $PSScriptRoot $_ }
$portal = (Get-Item $PSScriptRoot).Parent.FullName
$portalFiles = (Join-Path $portal 'index.html'), (Join-Path $portal 'admin.html')
scp @portalFiles "${target}:/opt/leonidanet/"
if ($LASTEXITCODE) { throw 'Portal upload failed.' }
scp @files "${target}:/opt/leonidanet/"
if ($LASTEXITCODE) { throw 'Social bundle upload failed.' }
ssh $target "cd /opt/leonidanet && sed -i 's/\r$//' setup.sh leonidanet-social.service leonidanet-relay@.service && bash setup.sh --social-only $digest"
if ($LASTEXITCODE) { throw 'Social service setup failed.' }

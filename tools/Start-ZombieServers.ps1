#requires -Version 7.0
[CmdletBinding()]
param([switch]$PrepareOnly, [switch]$SkipBuild, [switch]$Stop)

$ErrorActionPreference = 'Stop'
$serverRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$runtimeRoot = Join-Path $serverRoot 'GameServer/bin/ZombieLocal'
$buildRoot = Join-Path $runtimeRoot 'Build'
$roles = @('ServerZone', 'Login', 'Game')
$dotnetProcesses = @(Get-CimInstance Win32_Process -Filter "name = 'dotnet.exe'")

# Each process reads its own configuration. Never reuse another project's deployment.
foreach ($role in $roles) {
    $roleDirectory = Join-Path $runtimeRoot $role
    $running = $dotnetProcesses | Where-Object {
        $_.CommandLine -and $_.CommandLine.Contains((Join-Path $roleDirectory 'GameServer.dll'))
    }
    if ($Stop) {
        $running | ForEach-Object { Stop-Process -Id $_.ProcessId -ErrorAction SilentlyContinue }
        continue
    }
    if ($running) { throw "Zombie $role is already running. Stop that process before preparing its files." }
}
if ($Stop) { Write-Output 'Stopped only the local zombie server roles.'; return }
if (!$SkipBuild) {
    & dotnet build (Join-Path $serverRoot 'GameServer/GameServer.csproj') --no-restore --verbosity quiet -o $buildRoot
    if ($LASTEXITCODE -ne 0) { throw 'Zombie server build failed.' }
}
if (!(Test-Path -LiteralPath (Join-Path $buildRoot 'GameServer.dll'))) { throw 'Build the zombie server first.' }

[xml]$sourceConfig = Get-Content -LiteralPath (Join-Path $serverRoot 'GameServer/App.config') -Raw
# Generate the two role files together. Local development reuses the local MySQL
# credentials, but the ServerZone process only gets the global connection.
$globalEntry = $sourceConfig.configuration.connectionStrings.add | Where-Object name -eq 'connGlobalDataStr'
if (!$globalEntry.connectionString) {
    $localDb = ($sourceConfig.configuration.connectionStrings.add | Where-Object name -eq 'connGameDataStr').connectionString
    $globalEntry.SetAttribute('connectionString', ($localDb -replace 'Database=zombie_game;', 'Database=zombie_global;' -replace 'Charset=utf8;', 'Charset=utf8mb4;'))
}
$syncKey = $sourceConfig.configuration.appSettings.add | Where-Object key -eq 'NoticeSyncSecret'
if (!$syncKey.value) {
    $bytes = [byte[]]::new(32)
    [System.Security.Cryptography.RandomNumberGenerator]::Fill($bytes)
    $syncKey.SetAttribute('value', [Convert]::ToBase64String($bytes))
}
foreach ($expected in @{ connAuthUserStr = 'zombie_auth'; connGameDataStr = 'zombie_game'; connGlobalDataStr = 'zombie_global' }.GetEnumerator()) {
    $entry = $sourceConfig.configuration.connectionStrings.add | Where-Object { $_.GetAttribute('name') -eq $expected.Key }
    if ($null -eq $entry -or $entry.GetAttribute('connectionString') -notmatch "(?i)(^|;)Database=$($expected.Value)(;|$)") {
        throw "Expected isolated database $($expected.Value) in App.config."
    }
}
foreach ($role in $roles) {
    $roleDirectory = Join-Path $runtimeRoot $role
    New-Item -ItemType Directory -Path $roleDirectory -Force | Out-Null
    Get-ChildItem -LiteralPath $buildRoot | Copy-Item -Destination $roleDirectory -Recurse -Force
    $roleConfig = $sourceConfig.Clone()
    ($roleConfig.configuration.appSettings.add | Where-Object { $_.GetAttribute('key') -eq 'ServerRole' }).SetAttribute('value', $role)
    # Keep database credentials out of roles which do not use them.
    foreach ($entry in @($roleConfig.configuration.connectionStrings.add)) {
        $name = $entry.GetAttribute('name')
        if (($name -eq 'connAuthUserStr' -and $role -ne 'Login') -or
            ($name -eq 'connGlobalDataStr' -and $role -ne 'ServerZone') -or
            ($name -eq 'connGameDataStr' -and $role -ne 'Game')) {
            [void]$entry.ParentNode.RemoveChild($entry)
        }
    }
    if ($role -eq 'Login') {
        $unused = $roleConfig.configuration.appSettings.add | Where-Object key -eq 'NoticeSyncSecret'
        [void]$unused.ParentNode.RemoveChild($unused)
    }
    $roleConfig.Save((Join-Path $roleDirectory 'GameServer.dll.config'))
    # The shared build includes the Game role's GC settings.
    if ($role -ne 'Game') {
        $runtimePath = Join-Path $roleDirectory 'GameServer.runtimeconfig.json'
        $runtime = Get-Content -LiteralPath $runtimePath -Raw | ConvertFrom-Json -AsHashtable
        $properties = $runtime.runtimeOptions.configProperties
        $properties.Remove('System.GC.HeapCount')
        $properties.Remove('System.GC.NoAffinitize')
        $runtime | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath $runtimePath -Encoding utf8NoBOM
    }
}
if ($PrepareOnly) { Write-Output "Zombie role configurations prepared: $runtimeRoot"; return }

foreach ($portName in @('HttpServerZonePort', 'LoginHttpPort', 'port', 'wsPort', 'httpPort')) {
    $port = [int]($sourceConfig.configuration.appSettings.add | Where-Object key -eq $portName).value
    $listener = Get-NetTCPConnection -State Listen -LocalPort $port -ErrorAction SilentlyContinue
    if ($listener) { throw "Port $port is occupied (PID $($listener.OwningProcess -join ',')). No existing process was stopped." }
}
$processes = @()
try {
    foreach ($role in $roles) {
        $roleDirectory = Join-Path $runtimeRoot $role
        $start = [Diagnostics.ProcessStartInfo]::new((Get-Command dotnet).Source)
        $start.ArgumentList.Add((Join-Path $roleDirectory 'GameServer.dll'))
        $start.WorkingDirectory = $roleDirectory
        $start.UseShellExecute = $false
        $start.CreateNoWindow = $true
        # ServerStartup waits on Console.ReadLine; keep stdin open for the server lifetime.
        $start.RedirectStandardInput = $true
        if ($role -ne 'ServerZone') { [void]$start.Environment.Remove('ZOMBIE_GLOBAL_CONNECTION') }
        if ($role -eq 'Login') { [void]$start.Environment.Remove('ZOMBIE_NOTICE_SYNC_SECRET') }
        # Use this deployment's signing key even if the launching shell has an older override.
        $start.Environment.Remove('GAME_TICKET_HMAC_SECRET') | Out-Null
        $process = [Diagnostics.Process]::Start($start)
        $processes += $process
        Write-Output "Zombie $role started (PID $($process.Id))."
    }
    $processes | ForEach-Object { [pscustomobject]@{ Id = $_.Id; Executable = $_.StartInfo.FileName; Assembly = $_.StartInfo.ArgumentList[0] } } |
        ConvertTo-Json | Set-Content -LiteralPath (Join-Path $runtimeRoot 'processes.json')
    while ($true) {
        foreach ($process in $processes) {
            if ($process.WaitForExit(300)) { throw "Zombie server PID $($process.Id) exited with code $($process.ExitCode). Check its Logs directory." }
        }
    }
}
finally {
    foreach ($process in $processes) {
        if (!$process.HasExited) {
            $process.StandardInput.WriteLine()
            $process.StandardInput.Close()
            if (!$process.WaitForExit(10000)) { $process.Kill() }
        }
        $process.Dispose()
    }
}

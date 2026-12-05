[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$HostGame,
    [Parameter(Mandatory)][string]$GuestGame,
    [Parameter(Mandatory)][string]$Payload,
    [Parameter(Mandatory)][string]$Probe,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [ValidateSet('ordinary','boss','boss-reentry')][string]$Mode = 'ordinary',
    [ValidateRange(5,13)][int]$WindowSeconds = 10,
    [ValidateRange(0,1000)][double]$DelayMs = 40,
    [ValidateRange(0,1000)][double]$JitterMs = 10,
    [ValidateRange(0,0.99)][double]$Loss = 0.01,
    [int]$Seed = 410581
)
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'UdpBudgetHelpers.ps1')
if ($JitterMs -gt $DelayMs) { throw 'Jitter cannot exceed delay' }
$root=(New-Item -ItemType Directory -Path $OutputDirectory).FullName
$roles=@('host','guest')
$payload=(Resolve-Path -LiteralPath $Payload).Path
$probe=(Resolve-Path -LiteralPath $Probe).Path
$games=@{host=(Resolve-Path -LiteralPath $HostGame).Path;guest=(Resolve-Path -LiteralPath $GuestGame).Path}
if ($games.host -eq $games.guest) { throw 'Supply two distinct disposable HC game copies' }
$processes=@{}
$install=@{}
$cleanup=[Collections.Generic.List[object]]::new()
$relay=$null
$childVariables='SteamAppId','SteamGameId','HC_WIRE_FRONT','HC_WIRE_TARGET','HC_WIRE_DIRECTORY','HC_WIRE_ROLE','HC_WIRE_WINDOW_SECONDS','HOLLOWCONNECT_SMOKE_ROLE','HOLLOWCONNECT_SMOKE_ROOT',
    'HOLLOWCONNECT_SMOKE_MODE','HOLLOWCONNECT_SMOKE_BOSS_LATE','HOLLOWCONNECT_MAWLEK_AUTHORITY'
$previousEnvironment=@{}
foreach ($name in $childVariables) { $previousEnvironment[$name]=[Environment]::GetEnvironmentVariable($name) }
$timing=[ordered]@{}
function Set-Marker([string]$name) { [IO.File]::WriteAllText((Join-Path $root $name),[DateTime]::UtcNow.ToString('O')) }
function Wait-Marker([string]$name,[int]$seconds=45) {
    $deadline=[DateTime]::UtcNow.AddSeconds($seconds)
    do {
        foreach($role in $processes.Keys) {
            if($processes[$role].HasExited -or (Test-Path -LiteralPath (Join-Path $root "$role.failed"))) { throw "HC $role failed. Logs at $root" }
        }
        if ($relay -and $relay.HasExited) { throw "UDP relay exited. Logs at $root" }
        if (Test-Path -LiteralPath (Join-Path $root $name)) { return }
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Timed out on $name. Logs at $root"
}
function Sample([string]$name) {
    $before=[DateTime]::UtcNow.ToString('O')
    if($name -eq 'shared-idle') { Set-Marker 'shared.go' }
    if($name -eq 'shared-move') { Set-Marker 'move.go' }
    Start-Sleep -Seconds $WindowSeconds
    $timing[$name] = @($before, [DateTime]::UtcNow.ToString('O'))
    $timing | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $root 'windows.json') -Encoding UTF8
    Write-Host "HC sample $name completed"
}
function Read-PhaseMarker([string]$role, [string]$label) {
    $log = Join-Path $root "$role.log"
    $suffix = " UDP WINDOW $label"
    $marks = @(Get-Content -LiteralPath $log | Where-Object { $_.EndsWith($suffix, [StringComparison]::Ordinal) })
    if ($marks.Count -ne 1) { throw "Expected one phase mark $label in $log" }
    [DateTimeOffset]::Parse($marks[0].Substring(0, $marks[0].Length - $suffix.Length),
        [Globalization.CultureInfo]::InvariantCulture).UtcDateTime.ToString('O')
}
$steamApp='367520'
foreach ($r in $roles) {
    $copy=$games[$r]
    $exe=(Resolve-Path -LiteralPath (Join-Path $copy 'hollow_knight.exe')).Path
    if (Get-Process -Name hollow_knight -ErrorAction SilentlyContinue | Where-Object {$_.Path -eq $exe}) { throw "Isolated HC $r already running" }
    $managed=Join-Path $copy 'hollow_knight_Data/Managed'
    $mod=Join-Path $managed 'Mods/HKMP'
    foreach ($path in @($copy,(Split-Path -Parent $managed),$managed,(Split-Path -Parent $mod),$mod)) {
        if ((Get-Item -LiteralPath $path -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "Linked test game directory $path"
        }
    }
    $install[$r]=@{path=$copy;exe=$exe;managed=$managed;mod=$mod}
}
$gameDeps=foreach ($r in $roles) { foreach ($f in 'UnityPlayer.dll','hollow_knight_Data/Managed/Assembly-CSharp.dll') { $path=Join-Path $install[$r].path $f; [pscustomobject]@{role=$r;file=$f;sha256=(Get-FileHash -LiteralPath $path).Hash; productVersion=[Diagnostics.FileVersionInfo]::GetVersionInfo($path).ProductVersion} }}
$gameDeps | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $root 'game-dependencies.json')
$dlls=@('HKMP.dll','HollowConnect.dll','HollowConnect.Core.dll','BouncyCastle.Cryptography.dll','HollowConnect.Smoke.dll')
if ($Mode -ne 'ordinary') { $dlls += 'HollowConnect.Steam.dll' }
$ids=foreach($name in $dlls) { $src=if($name -eq 'HollowConnect.Smoke.dll'){$probe}else{Join-Path $payload $name}; [pscustomobject]@{name=$name;sha256=(Get-FileHash -LiteralPath $src).Hash} }
$ids | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $root 'binaries.json')
$socket=[Net.Sockets.UdpClient]::new([Net.IPEndPoint]::new([Net.IPAddress]::Loopback,0))
$target=$socket.Client.LocalEndPoint.Port
$socket.Dispose()
try {
    if ($Mode -ne 'ordinary') {
        $env:HOLLOWCONNECT_SMOKE_ROOT=$root
        $env:HOLLOWCONNECT_SMOKE_MODE=$Mode
        [Environment]::SetEnvironmentVariable('HOLLOWCONNECT_SMOKE_BOSS_LATE', $null)
        $env:HOLLOWCONNECT_MAWLEK_AUTHORITY='host'
    }
    foreach($r in $roles) {
        $copy=$install[$r]
        foreach($name in $dlls + 'HollowConnect.Steam.dll') {
            $dest=Join-Path $copy.mod $name
            $source=if($name -eq 'HollowConnect.Smoke.dll'){$probe}elseif($name -ne 'HollowConnect.Steam.dll'){Join-Path $payload $name}else{$null}
            if ($source -and (Test-Path -LiteralPath $dest) -and (Get-FileHash -LiteralPath $source).Hash -eq (Get-FileHash -LiteralPath $dest).Hash) { continue }
            $backup=Join-Path $root "original-$r-$name"
            if(Test-Path -LiteralPath $dest) { Move-Item -LiteralPath $dest -Destination $backup }
            $cleanup.Add(@{destination=$dest;backup=$backup})
            if($source) { Copy-Item -LiteralPath $source -Destination $dest }
        }
        if ($Mode -ne 'ordinary') {
            # The Smoke assembly references the optional module. Resolve it without loading its mod.
            $source=Join-Path $payload 'HollowConnect.Steam.dll'
            $dest=Join-Path $copy.managed 'HollowConnect.Steam.dll'
            $backup=Join-Path $root "original-$r-managed-Steam.dll"
            if (Test-Path -LiteralPath $dest) { Move-Item -LiteralPath $dest -Destination $backup }
            $cleanup.Add(@{destination=$dest;backup=$backup})
            Copy-Item -LiteralPath $source -Destination $dest
        }
        $config=Join-Path $copy.path 'hollow_knight_Data/Config.ini'
        $backup=Join-Path $root "original-$r-Config.ini"
        Move-Item -LiteralPath $config -Destination $backup
        $cleanup.Add(@{destination=$config;backup=$backup})
        Copy-Item -LiteralPath $backup -Destination $config
    }
    $relay = Start-UdpBudgetRelay $PSScriptRoot $target $root $DelayMs $JitterMs $Loss $Seed $true
    $relayPorts = Join-Path $root 'relay-ports.json'
    $deadline = [DateTime]::UtcNow.AddSeconds(6)
    while (!(Test-Path -LiteralPath $relayPorts)) {
        if ($relay.HasExited -or [DateTime]::UtcNow -gt $deadline) { throw "UDP relay failed to start. See $root" }
        Start-Sleep -Milliseconds 100
    }
    $fronts = Get-Content -LiteralPath $relayPorts -Raw | ConvertFrom-Json
    $env:SteamAppId=$steamApp; $env:SteamGameId=$steamApp
    $env:HC_WIRE_TARGET="$target"; $env:HC_WIRE_DIRECTORY=$root
    $env:HC_WIRE_WINDOW_SECONDS="$WindowSeconds"
    foreach($r in $roles) {
        $env:HC_WIRE_ROLE=$r
        if ($Mode -ne 'ordinary') { $env:HOLLOWCONNECT_SMOKE_ROLE=$r }
        $env:HC_WIRE_FRONT=[string]$fronts.$r
        $copy=$install[$r]
        $unity=Join-Path $root "$r-unity.log"
        $processes[$r]=Start-Process -FilePath $copy.exe -ArgumentList @('-batchmode','-screen-fullscreen','0','-screen-width','800','-screen-height','600','-logFile',('"'+$unity+'"')) -WorkingDirectory $copy.path -WindowStyle Hidden -PassThru
        Wait-Marker "$r.log" 45
    }
    if ($Mode -ne 'ordinary') {
        Wait-Marker 'host.done' 180
        Wait-Marker 'guest.done' 30
        if ($Mode -eq 'boss') {
            $timing['native-entry']=@((Read-PhaseMarker host 'arena-entry'), (Read-PhaseMarker host 'first-hit'))
            $timing['native-first-hit']=@((Read-PhaseMarker host 'first-hit'), (Read-PhaseMarker host 'first-hit-verified'))
            $timing['native-handoff']=@((Read-PhaseMarker host 'handoff'), (Read-PhaseMarker guest 'handoff-verified'))
            $timing['native-return']=@((Read-PhaseMarker guest 'handoff-verified'), (Read-PhaseMarker host 'return-verified'))
        } else {
            $timing['native-completion-and-exit']=@((Read-PhaseMarker host 'completion'), (Read-PhaseMarker host 'exit-verified'))
            $timing['native-completed-reentry']=@((Read-PhaseMarker host 'exit-verified'), (Read-PhaseMarker host 'completed-reentry-verified'))
        }
        $timing | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $root 'windows.json') -Encoding UTF8
        Write-Host "HC $Mode passed. Evidence at $root"
        return
    }
    Wait-Marker 'host.ready'
    Start-Sleep -Milliseconds 1000
    Sample 'host-idle'
    $joinAt=[DateTime]::UtcNow.ToString('O')
    Set-Marker 'guest.release'
    Wait-Marker 'guest.ready'
    Start-Sleep -Milliseconds 1500
    $timing['guest-entry']=@($joinAt,[DateTime]::UtcNow.ToString('O'))
    Sample 'shared-idle'
    Sample 'shared-move'
    Set-Marker 'run.finish'
    Wait-Marker 'host.done' 7
    Wait-Marker 'guest.done' 7
    if ((Get-Content -LiteralPath (Join-Path $root 'host.log') -Raw) -notmatch 'movement range=([0-9]+)') {
        throw 'HC movement evidence is missing'
    }
    if ([int]$Matches[1] -lt 2) { throw 'HC route did not move' }
} finally {
    foreach ($name in $childVariables) { [Environment]::SetEnvironmentVariable($name,$previousEnvironment[$name]) }
    $relayFailed = $false
    if ($relay) {
        if (!$relay.HasExited) {
            Set-Marker 'relay.stop'
            if (!$relay.WaitForExit(4000)) { Stop-Process -InputObject $relay; $relayFailed = $true }
        }
        if ($relay.ExitCode -ne 0) { $relayFailed = $true }
    }
    foreach($r in $processes.Keys) {
        $process=$processes[$r]
        if (!$process.HasExited -and $process.Path -eq $install[$r].exe) { Stop-Process -InputObject $process; $null=$process.WaitForExit(7000) }
    }
    foreach($item in $cleanup) {
        if(Test-Path -LiteralPath $item.destination){Remove-Item -LiteralPath $item.destination}
        if(Test-Path -LiteralPath $item.backup){Move-Item -LiteralPath $item.backup -Destination $item.destination}
    }
    if ($relayFailed) { throw "UDP relay failed. See $root" }
}

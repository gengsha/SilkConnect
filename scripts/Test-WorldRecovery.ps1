[CmdletBinding()]
param([string]$HostProfile = 'cadence-world-a', [string]$GuestProfile = 'cadence-world-b', [switch]$ReadyTimeout, [switch]$MissingCheckpoint)
$ErrorActionPreference = 'Stop'
if ($ReadyTimeout -and $MissingCheckpoint) { throw 'Select only one recovery fault.' }
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
$debug = Join-Path $PSScriptRoot 'Invoke-DebugWarp.ps1'
$repo = Split-Path -Parent $PSScriptRoot
$fixtures = @('host-default.dat', 'guest-default.dat' | ForEach-Object { Join-Path $repo "artifacts/fixtures/$_" })
$profiles = @($HostProfile, $GuestProfile)
$started = [Collections.Generic.List[string]]::new()
$case = $null
$evidence = [ordered]@{}
function Legacy([int]$Side, [string]$Target, [hashtable]$Additional = @{}) {
    Invoke-RoomRpc $case.Runs[$Side].Data 'legacy' (@{ target = $Target; slot = $Side + 1 } + $Additional)
}
function World([int]$Side) { (Legacy $Side '@combat').data }
function Enter-Scene([int]$Side, [string]$Scene) {
    & $debug -Profile $profiles[$Side] -Slot ($Side + 1) -Scene $Scene -Gate right1 -NoArchive | Out-Host
}
function Await([string]$Label, [scriptblock]$Probe, [int]$Seconds = 15) {
    $until = [DateTime]::UtcNow.AddSeconds($Seconds)
    do {
        $seen = & $Probe
        if ($seen) { $evidence[$Label] = $seen; Write-Host "Passed $Label"; return $seen }
        Start-Sleep -Milliseconds 180
    } while ([DateTime]::UtcNow -lt $until)
    throw "Timed out: $Label"
}
function Enemy($World, [string]$Entity) { $World.worldObjects | Where-Object entity -CEQ $Entity }
function Hud([int]$Side) { & $debug -Profile $profiles[$Side] -RoomAction Hud -NoArchive | ConvertFrom-Json }
function Chat([int]$Side, [string]$Text) { $null = Legacy $Side '@room-chat' @{ argument = $Text } }
function VisitReady([int]$Side, [string]$Scene) {
    $r = Invoke-RoomRpc $case.Runs[$Side].Data 'wait.until' @{ timeoutMs = 18000; scene = $Scene; ready = $true; heroCanInput = $true }
    if ($r.status -ne 'waitMatched') { throw "Side $Side not playable in $Scene" }
}
try {
    $case = Initialize-RoomTestCase $profiles $fixtures (Get-FreeUdpPort) 'world-recovery' `
        @{ playerFlags = @{ bindCutscenePlayed = $true } } $false $started
    $evidence.manifests = @($case.Runs.File)
    $scene = 'Bone_03'
    if ($ReadyTimeout) {
        $worldReadyRule = @{
            target = 'network'; mode = 'drop'; channel = 'send:Combat'; kind = 'WorldReady'
        }
        $oldOwner = $case.Runs[1].Data
        $fault = Invoke-RoomRpc $oldOwner 'fault.inject' $worldReadyRule
        if ($fault.status -ne 'faultStatus') { throw 'Unable to suppress the initial authority acknowledgement.' }
        Enter-Scene 1 $scene
        $initial = Await 'first visitor stays unready after its acknowledgement is dropped' {
            (World 1).worldObjects | Where-Object { $_.prefab -ceq 'Bone Goomba Large' -and $_.authority -and !$_.ready -and $_.frozen }
        }
        $fault = Invoke-RoomRpc $oldOwner 'fault.status'
        if ($fault.data.network.intercepted -lt 1) { throw 'No world acknowledgement was intercepted.' }
        $evidence.intercepted = $fault.data.network.intercepted
        # Leave both players connected and in the scene across the production timeout.
        Enter-Scene 0 $scene
        VisitReady 0 $scene
        $null = Await 'room rotates unready authority without a disconnect' {
            $log = $case.Runs[0].Data.liveBepInExLog
            Select-String -LiteralPath $log -Pattern "\[world-combat\] authority timed out scene=Bone_03 epoch=$($initial.epoch)$" |
                Select-Object -Last 1 -ExpandProperty Line
        } 28
        $promoted = Await 'second visitor becomes ready in a new world epoch' {
            $actor = Enemy (World 0) $initial.entity
            if ($actor.authority -and $actor.ready -and !$actor.frozen -and $actor.active -and $actor.hp -eq 30 -and
                $actor.epoch -gt $initial.epoch) { $actor }
        }
        $null = Await 'first visitor remains connected and receives the promoted world state' {
            $snapshot = World 1
            $actor = Enemy $snapshot $initial.entity
            if ($snapshot.scene -eq $scene -and $actor.epoch -eq $promoted.epoch -and
                !$actor.authority -and $actor.ready -and $actor.frozen -and $actor.hp -eq 30) { $actor }
        }
        $null = Invoke-RoomRpc $oldOwner 'fault.clear' @{ target = 'network' }
        $evidence.status = 'passed'
        Write-Host "World authority timeout passed. Evidence $($case.CaseDirs[0])"
        return
    }
    if ($MissingCheckpoint) {
        # Suppress the publisher's ordinary checkpoints before the second player joins.
        # Match both the collection and chunk send paths while retaining WorldPublish and WorldReady.
        $ownerRun = $case.Runs[1].Data
        $null = Invoke-RoomRpc $ownerRun 'fault.inject' @{
            target = 'network'; mode = 'drop'; channel = '*'; kind = 'WorldCheckpoint'
        }
        Enter-Scene 1 $scene
        $initial = Await 'solo visitor confirms a live actor' {
            $actor = (World 1).worldObjects | Where-Object prefab -CEQ 'Bone Goomba Large'
            if ($actor.authority -and $actor.ready -and $actor.active -and $actor.hp -eq 30) { $actor }
        }
        Enter-Scene 0 $scene
        $null = Await 'late join has frozen live HP without a checkpoint' {
            $actor = Enemy (World 0) $initial.entity
            if ($actor.ready -and !$actor.authority -and $actor.frozen -and $actor.epoch -eq $initial.epoch -and
                $actor.hp -eq $initial.hp -and !$actor.nativeCheckpoint) { $actor }
        }
        $null = Await 'publisher attempted to send a checkpoint' {
            $count = (Invoke-RoomRpc $ownerRun 'fault.status' @{}).data.network.intercepted
            if ($count -gt 0) { $count }
        }
        Enter-Scene 1 'Tut_02'
        $blocked = Await 'promoted visitor remains frozen and unready without native state' {
            $actor = Enemy (World 0) $initial.entity
            if ($actor.authority -and $actor.epoch -gt $initial.epoch -and !$actor.ready -and $actor.frozen -and
                $actor.life -eq 'Alive' -and $actor.hp -eq $initial.hp -and !$actor.nativeCheckpoint -and
                !$actor.nativeRestored -and $actor.restoreError -eq 'Missing world native checkpoint.') { $actor }
        }
        # Observe the new epoch again after it has had multiple chances to acknowledge readiness.
        Start-Sleep -Milliseconds 1000
        $actor = Enemy (World 0) $initial.entity
        if ($actor.epoch -ne $blocked.epoch -or !$actor.authority -or $actor.ready -or !$actor.frozen -or
            $actor.hp -ne $blocked.hp -or $actor.restoreError -ne $blocked.restoreError) {
            throw 'The successor did not stay gated in the epoch missing its native checkpoint.'
        }
        $evidence.blockedAfterOneSecond = $actor
        $evidence.status = 'passed'
        Write-Host "World authority missing checkpoint passed. Evidence $($case.CaseDirs[0])"
        return
    }
    # Guest is the scene authority. The dedicated room process stays up in the host client during the forced exit.
    Enter-Scene 1 $scene
    $paths = @('Bone Goomba Large[0]', 'Black Thread States Thread Only Variant[0]/Normal World[0]/Bone Goomba Large (1)[0]')
    $ids = @(foreach ($name in @('Bone Goomba Large', 'Bone Goomba Large (1)')) {
        (Await "native actor $name" { (World 1).worldObjects | Where-Object { $_.prefab -ceq $name -and $_.authority -and $_.ready -and $_.active -and $_.hp -eq 30 } }).entity
    })
    $null = Legacy 1 '@combat-attack' @{ argument = $paths[0] }
    Start-Sleep -Milliseconds 650
    $hurt = Await 'authority hit applied before late join' { $target = Enemy (World 1) $ids[0]; if ($target.hp -lt 30 -and $target.hp -gt 0) { $target } }
    for ($i = 0; $i -lt 15; $i++) {
        if ((Enemy (World 1) $ids[1]).life -ne 'Alive') { break }
        try { $null = Legacy 1 '@combat-attack' @{ argument = $paths[1] } }
        catch { if ($_.Exception.Message -notmatch 'The hero cannot attack yet') { throw } }
        Start-Sleep -Milliseconds 650
    }
    $null = Await 'authority kill settled before late join' { $target = Enemy (World 1) $ids[1]; if ($target.life -eq 'Dead' -and $target.hp -eq 0) { $target } }
    Enter-Scene 0 $scene
    $null = Await 'late join retains damaged HP and terminal entity' {
        $w = World 0; $live = Enemy $w $ids[0]; $dead = Enemy $w $ids[1]
        if ($live -and $dead -and $live.hp -eq $hurt.hp -and $live.frozen -and $live.nativeCheckpoint -gt 0 -and
            !$live.nativeRestored -and $dead.life -eq 'Dead' -and $dead.hp -eq 0 -and !$dead.active -and !$dead.nativeCheckpoint) { @($live, $dead) }
    }
    $leaving = Start-ThreadJob -ArgumentList $debug, $GuestProfile -ScriptBlock {
        param($WarpScript, $Profile)
        & $WarpScript -Profile $Profile -Slot 2 -FromScene Bone_03 -Scene Tut_02 -Gate right1 -NoArchive
    }
    try {
        $promoted = Await 'scene departure promotes replica with cached checkpoint' {
            $w = World 0; $live = Enemy $w $ids[0]; $dead = Enemy $w $ids[1]
            if ($live.authority -and $live.ready -and !$live.frozen -and $live.nativeRestored -and !$live.restoreError -and
                $live.hp -eq $hurt.hp -and $dead.life -eq 'Dead' -and !$dead.active) { @($live, $dead) }
        }
        $leaving | Receive-Job -Wait -ErrorAction Stop | Out-Host
    } finally { $leaving | Remove-Job -Force }
    Enter-Scene 0 'Tut_02'
    VisitReady 0 'Tut_02'
    VisitReady 1 'Tut_02'
    Start-Sleep -Milliseconds 2100
    Chat 1 '/screscue probe damage 10 1'
    $null = Await 'rescue down relayed to teammate' { (Hud 0).teammates | Where-Object { $_.name -eq 'SilkGuest' -and $_.state -eq 'Down' } }
    $log = $case.Runs[0].Data.liveBepInExLog
    $lines = @(Get-Content -LiteralPath $log).Count
    Chat 0 '/tp SilkGuest'
    $null = Await 'teleport rejects downed target' { Select-String -LiteralPath $log '\[tp\] server .*result=TargetBusy' | Where-Object LineNumber -GT $lines | Select-Object -Last 1 -ExpandProperty Line }
    Chat 0 '/screscue probe slash'
    Start-Sleep -Milliseconds 650
    Chat 0 '/screscue probe slash'
    $null = Await 'rescue revives peer and restores HUD' { (Hud 0).teammates | Where-Object { $_.name -eq 'SilkGuest' -and $_.state -eq '' -and $_.health -eq 1 -and $null -ne $_.rttMs } }
    VisitReady 1 'Tut_02'
    Enter-Scene 1 $scene
    $fresh = Await 'new scene instance starts with full HP and a new epoch' {
        # Check the server instance with the survivor. The local save/runtime can
        # remember the native kill independently after both peers leave the room scene.
        $live = Enemy (World 1) $ids[0]
        if ($live.authority -and $live.ready -and $live.life -eq 'Alive' -and $live.hp -eq 30 -and
            $live.epoch -gt $promoted[0].epoch) { $live }
    }
    Enter-Scene 0 $scene
    $null = Await 'host has joined new instance as replica' {
        $live = Enemy (World 0) $ids[0]; if ($live.ready -and !$live.authority -and $live.epoch -eq $fresh.epoch -and $live.nativeCheckpoint -gt 0) { $live }
    }
    $run = $case.Runs[1].Data
    $process = Get-Process -Id $run.pid
    $profileExe = (Get-Item -LiteralPath (Join-Path $repo "artifacts/profiles/$GuestProfile/game/Hollow Knight Silksong.exe")).FullName
    if (-not $run.roomTest -or $process.Path -ne $profileExe -or $process.Id -eq $case.Runs[0].Data.pid) {
        throw 'Forced exit must target the verified isolated guest process.'
    }
    Stop-Process -InputObject $process -Force
    [void]$started.Remove($GuestProfile)
    $null = Await 'ungraceful disconnect promotes host on surviving server' {
        $live = Enemy (World 0) $ids[0]
        if ($live.authority -and $live.ready -and !$live.frozen -and $live.nativeRestored -and !$live.restoreError -and
            $live.epoch -gt $fresh.epoch -and $live.hp -eq 30) { $live }
    } 45
    $evidence.status = 'passed'
} catch {
    $evidence.status = 'failed'
    $evidence.error = $_.Exception.Message
    throw
} finally {
    if ($case) { $evidence | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath (Join-Path $case.CaseDirs[0] 'world-recovery.json') -Encoding utf8 }
    Stop-RoomTestClients $started
}

[CmdletBinding()]
param(
    [string]$HostProfile = 'lace-current-a', [string]$GuestProfile = 'lace-current-b',
    [int]$Port = 28372, [switch]$SkipBuild,
    [ValidateSet('RightLedge','StunHandoff')][string]$Scenario = 'RightLedge'
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
$started = [Collections.Generic.List[string]]::new()
$scene = 'Song_Tower_01'
$actor = 'Boss Scene[0]/Lace Boss2 New[0]'
$fixture = Get-Content -LiteralPath (Join-Path $PSScriptRoot '../examples/debug-room-state.json') -Raw | ConvertFrom-Json
$fixture.crest = [pscustomobject]@{id='Hunter'}
$fixture.cheats.invincible = $true
# Open the traversal gate from Tube_Hub, not the encounter or its battle gates.
$fixture | Add-Member NoteProperty playerFlags @{ laceTowerDoorOpened=$true; encounteredLaceTower=$true; defeatedLaceTower=$false }
function Call-Side([int]$side, [string]$method, [hashtable]$paramsMap, [int]$timeout = 15) {
    (Invoke-RoomRpc $roomCase.Runs[$side].Data $method $paramsMap $timeout).data
}
function Record([int]$side, [string]$label, $data) {
    $data | ConvertTo-Json -Depth 24 | Set-Content -LiteralPath (Join-Path $roomCase.CaseDirs[$side] "$label.json")
}
function Chat([int]$side, [string]$message) {
    $null = Call-Side $side 'legacy' @{target='@room-chat';argument="/screscue $message"}
}
function Observe([int]$side, [string]$label) {
    $q = Call-Side $side 'scene.query' @{nameRegex='^(Lace Boss2 New|Dazed Effect.*|SilkConnectRescueCocoon_.*)$'; includeInactive=$true; includePersistent=$true;limit=20}
    $inventory = Call-Side $side 'legacy' @{target='@combat';slot=$side+1}
    $boss = @($inventory.worldObjects | Where-Object prefab -ceq 'Lace Boss2 New')[0]
    $state = @($q.objects | Where-Object name -ceq 'Lace Boss2 New' | ForEach-Object fsms | Where-Object name -ceq 'Control')[0].state
    $sample = @{query=$q;boss=$boss;state=$state}
    Record $side $label $sample
    Write-Host "$side $label scene=$($q.scene) x=$($q.hero.x) y=$($q.hero.y) state=$state authority=$($boss.authority) hp=$($boss.hp) native=$($boss.nativeCheckpoint) restored=$($boss.nativeRestored)"
    return $sample
}
function Wait-Line([int]$side, [string]$pattern) {
    $deadline = [DateTime]::UtcNow.AddSeconds(12)
    do {
        $line = Select-RoomTestLog $roomCase.Runs[$side].Data.liveBepInExLog $pattern | Select-Object -Last 1
        if ($line) { Write-Host $line.Line; return $line.Line }
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Side $side missing $pattern"
}
function Ready([int]$side,[string]$map) {
    $r = Call-Side $side 'wait.until' @{scene=$map;connected=$true;roomReady=$true;heroCanInput=$true;timeoutMs=15000} 20
    Record $side "ready-$map" $r
    if (!$r.matched) { throw "Side $side not ready in $map" }
}
function Down([int]$serial) {
    Chat 1 'probe damage 20 1'
    $line = Wait-Line 1 "client\.down serial=$serial scene=$scene "
    $null = Wait-Line 0 "server\.down .*serial=$serial scene=$scene life=Down"
    if ($line -notmatch 'pos=\([\d.]+,([\d.]+)\).*landing=True.*inBoss=True' -or [double]$Matches[1] -lt 98) { throw "Invalid arena placement: $line" }
}
try {
    $fixtures = @('host-default.dat','guest-default.dat') | ForEach-Object { Join-Path $PSScriptRoot "../artifacts/fixtures/$_" }
    $roomCase = Initialize-RoomTestCase @($HostProfile,$GuestProfile) $fixtures $Port "tower-$Scenario" $fixture $false $started -SkipBuild $SkipBuild.IsPresent -SequentialJoin $true
    Write-Host ($roomCase.CaseDirs -join ', ')
    Chat 0 'probe config enabled=1 limit=0 spectate=0 entry=0'
    foreach ($side in 1,0) {
        $null = Call-Side $side 'legacy' @{target='Tube_Hub';argument='left1';slot=$side+1} 40
        Ready $side 'Tube_Hub'
        $route = Call-Side $side 'input.route' @{scene='Tube_Hub';steps=@(@{ms=2500;keys=@('Left');stopWhen=@{sceneChanged=$true}})}
        Record $side 'native-entry' $route
        if ($route.scene -cne $scene -or $route.gate -cne 'right1') { throw "Side $side failed native entry" }
        Ready $side $scene
    }
    foreach ($side in 0,1) {
        $stop = if ($side -eq 0) { 74 } else { 72.35 }
        $route = Call-Side $side 'input.route' @{scene=$scene;steps=@(@{ms=2800;keys=@('Left');stopWhen=@{xLte=$stop}},@{ms=120;keys=@()})}
        Record $side 'approach' $route
        $entry = Observe $side 'entry'
        if (!$entry.query.hero.onGround -or !$entry.query.hero.canInput -or $entry.query.hero.controlRelinquished) {
            throw "Side $side lost control on approach"
        }
    }
    $initial = Observe 1 'original'
    $remote = Observe 0 'replica'
    if (!$initial.boss.authority -or !$initial.boss.ready -or $remote.boss.authority -or !$remote.boss.frozen -or $initial.boss.entity -ne $remote.boss.entity) { throw 'No shared guest-owned Lace actor' }
    if ([Math]::Abs($initial.query.hero.x - 72.35) -gt 1.5) { throw 'Guest did not reach the right ledge' }
    $payload = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes('{"cheats":{"invincible":false}}'))
    $null = Call-Side 1 'legacy' @{target='@state';slot=2;payload=$payload} 30
    Down 1
    if ($Scenario -eq 'RightLedge') {
        # server.down precedes delivery to the host client. Wait for the client
        # object, not the server log, before measuring the strike position.
        $deadline = [DateTime]::UtcNow.AddSeconds(5)
        do {
            $q = Call-Side 0 'scene.query' @{nameRegex='^SilkConnectRescueCocoon_';includePersistent=$true;includeInactive=$false;limit=2}
            if (@($q.objects).Count) { break }
            Start-Sleep -Milliseconds 100
        } while ([DateTime]::UtcNow -lt $deadline)
        $cocoon = Observe 0 'cocoon'
        $markers = @($cocoon.query.objects | Where-Object { $_.name -like 'SilkConnectRescueCocoon_*' -and $_.active })
        if (!$cocoon.query.hero.canInput -or !$cocoon.query.hero.onGround -or $markers.Count -ne 1) {
            throw 'No controllable rescuer and single visible cocoon'
        }
        $marker = $markers[0]
        if (!$cocoon.query.hero.canAttack -or $cocoon.query.hero.facingRight -or
            [Math]::Abs($marker.y - $cocoon.query.hero.y) -gt .5 -or [Math]::Abs($marker.x - $initial.query.hero.x) -gt .5) {
            throw 'Not in striking range on the original platform'
        }
        # No assisted slash: do not move the hero into range, use normal player inputs.
        foreach ($hit in 1,2) {
            $strike = Call-Side 0 'input.route' @{scene=$scene;steps=@(@{ms=160;keys=@('Attack')},@{ms=350;keys=@()})}
            Record 0 "needle-$hit" $strike
            if ($hit -eq 1) { $null = Wait-Line 0 'server\.cocoonStruck .*serial=1' }
        }
        $null = Wait-Line 0 'server\.revived .*serial=1 '
        $null = Wait-Line 1 'client\.revived kind=needle serial=1 '
        Ready 1 $scene
        $revived = Observe 1 'revived'
        if ($revived.query.hero.dead -or $revived.query.hero.y -lt 98) { throw 'Revived below the arena' }
        Write-Host 'Right ledge rescue passed'
        return
    }
    # Isolated dependency regression, not proof of a full fight. The right entrance
    # bypasses the lift intro; use the native stun emitter regardless of intro state.
    # Exercise a native stun while down; never assign a state or fake a checkpoint.
    $event = Call-Side 1 'fsm.act' @{path=$actor;fsmName='Stun Control';action='sendEvent';event='STUN CONTROL FORCE STUN'}
    Record 1 'stun-event' $event
    $null = Wait-Line 1 "checkpoint-optional entity=$($initial.boss.entity) .*effect=Dazed Effect.*fsm=Appear"
    $stun = Observe 1 'dazed'
    if (!@($stun.query.objects | Where-Object { $_.name -like 'Dazed Effect*' -and $_.active }).Count) { throw 'No active native daze effect' }
    $prior = Observe 0 'before-promotion'
    if (!$prior.boss.nativeCheckpoint) { throw 'No native checkpoint on successor' }
    Chat 1 'giveup'
    $null = Wait-Line 1 "personal-death-isolated entity=$($initial.boss.entity) .*fsm=Control"
    $null = Wait-Line 0 "checkpoint-restored entity=$($initial.boss.entity) epoch="
    $states = @()
    for ($i=0;$i -lt 12;$i++) {
        $after = Observe 0 "promoted-$i"
        if ($after.state -eq 'Death Pose' -or $after.boss.hp -ne $initial.boss.hp) { throw 'Personal defeat contaminated shared boss state' }
        if ($after.boss.ready -and $after.boss.authority -and $after.boss.nativeRestored -and $after.boss.epoch -gt $initial.boss.epoch -and $after.state) { $states += $after.state }
        if (@($states | Select-Object -Unique).Count -ge 3 -and @($states | Where-Object { $_ -notmatch 'Stun|Daze|Idle' }).Count) { break }
        Start-Sleep -Milliseconds 350
    }
    if (@($states | Select-Object -Unique).Count -lt 3 -or !@($states | Where-Object { $_ -notmatch 'Stun|Daze|Idle' }).Count -or
        (Select-RoomTestLog $roomCase.Runs[0].Data.liveBepInExLog "checkpoint-fallback .*entity=$($initial.boss.entity) ")) { throw 'No verified native progression after handoff' }
    Write-Host "Native stun checkpoint promotion passed: $states"
} finally {
    Stop-RoomTestClients $started
}

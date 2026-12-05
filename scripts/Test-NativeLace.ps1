[CmdletBinding()]
param(
    [string]$HostProfile = 'lace-p58-host',
    [string]$GuestProfile = 'lace-p58-guest',
    [Parameter(Mandatory)][string]$HostFixture,
    [Parameter(Mandatory)][string]$GuestFixture,
    [ValidateRange(1024, 65535)][int]$Port = 28371,
    [switch]$KeepClients
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
$profiles = @($HostProfile, $GuestProfile)
$started = [Collections.Generic.List[string]]::new()
$started.AddRange([string[]]$profiles)
$fixture = Get-Content -LiteralPath (Join-Path $PSScriptRoot '../examples/debug-room-state.json') -Raw | ConvertFrom-Json
$fixture.cheats.invincible = $true
$fixture.crest = [pscustomobject]@{id='Hunter'}
$actor = 'Boss Scene[0]/Lace Boss1[0]'
$roomCase = $null
function Call-Side([int]$side, [string]$method, [hashtable]$argsMap, [int]$timeout = 15) {
    (Invoke-RoomRpc $roomCase.Runs[$side].Data $method $argsMap $timeout).data
}
function Write-Evidence([int]$side, [string]$label, $data) {
    $data | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath (Join-Path $roomCase.CaseDirs[$side] "$label.json")
}
function Inventory([int]$side) {
    Call-Side $side 'legacy' @{target='@combat';slot=$side+1}
}
function Wait-Lace([int]$side, [string]$label, [scriptblock]$test) {
    $deadline = [DateTime]::UtcNow.AddSeconds(20)
    do {
        $data = Inventory $side
        if (& $test $data) { Write-Evidence $side $label $data; return $data }
        Start-Sleep -Milliseconds 150
    } while ([DateTime]::UtcNow -lt $deadline)
    Write-Evidence $side "failed-$label" $data
    throw "Lace check '$label' failed. Evidence: $($roomCase.CaseDirs[$side])"
}
function In-Scene([int]$side, [string]$scene) {
    $status = Call-Side $side 'wait.until' @{scene=$scene;ready=$true;timeoutMs=12000} 16
    if (!$status.matched) { throw "Client $side did not reach $scene." }
}
function Enter-From-Docks([int]$side) {
    $null = Call-Side $side 'legacy' @{target='Bone_East_01';argument='right3';slot=$side+1} 40
    $route = Call-Side $side 'input.route' @{scene='Bone_East_01';steps=@(
        @{ms=2500;keys=@('Right');stopWhen=@{sceneChanged=$true}}
    )}
    Write-Evidence $side 'native-entry-from-docks' $route
    if ($route.scene -cne 'Bone_East_12' -or $route.gate -cne 'left1') { throw 'The native Docks gate did not deliver left1.' }
    In-Scene $side 'Bone_East_12'
}
function Enter-Arena([int]$side) {
    # This independent traversal gate is a disposable fixture. Combat gates and entry stay native.
    $null = Call-Side $side 'fsm.act' @{path='Demo States[0]/Regular[0]/Song_Gate_small[0]';action='setActive';active=$false}
    $walk = Call-Side $side 'input.route' @{scene='Bone_East_12';steps=@(
        @{ms=5000;keys=@('Right');stopWhen=@{xGte=75.6}},@{ms=5000;keys=@('Right');stopWhen=@{xGte=75.6}},
        @{ms=3500;keys=@('Right');stopWhen=@{xGte=75.6}},@{ms=140;keys=@()}
    )} 18
    Write-Evidence $side 'native-arena-walk' $walk
    if ($walk.x -lt 74 -or $walk.x -gt 77.5) { throw "Unexpected traversal launch point x=$($walk.x)." }
    $steps = @(@{ms=90;keys=@('Right')},@{ms=590;keys=@('Right','Jump')},@{ms=250;keys=@('Right','Dash')},
        @{ms=1500;keys=@('Right');stopWhen=@{xGte=93}},@{ms=180;keys=@()})
    $route = Call-Side $side 'input.route' @{scene='Bone_East_12';steps=$steps} 25
    Write-Evidence $side 'native-arena-approach' $route
    $steps = @(for ($pulse=0;$pulse -lt 10;$pulse++) { @{ms=190;keys=@('QuickCast')}; @{ms=180;keys=@()} })
    for ($cycle=0;$cycle -lt 3;$cycle++) {
        $q = Call-Side $side 'scene.query' @{nameRegex='^Lace Boss1$';components=@('PlayMakerFSM','HealthManager');limit=2}
        if ($q.hero.canInput -and ($q.hero.x -gt 88) -and !$q.objects[0].health.invincible) { return }
        $response = Call-Side $side 'input.route' @{scene='Bone_East_12';steps=$steps} 10
        Write-Evidence $side "native-dialogue-$cycle" $response
    }
}
function Query-Aftermath([int]$side, [string]$label) {
    $q = Call-Side $side 'scene.query' @{
        nameRegex='^Battle Gate|^Lace Boss1$|^Corpse Lace1';limit=20;includeInactive=$true;
        components=@('PlayMakerFSM','Collider2D','HealthManager');playerDataFields=@('defeatedLace1')
    }
    Write-Evidence $side $label $q
    return $q
}
function Read-Ranking([int]$side, [string]$label) {
    $hud = Call-Side $side 'legacy' @{target='@room-hud';slot=$side+1}
    Write-Evidence $side $label $hud
    return $hud
}
try {
    $roomCase = Initialize-RoomTestCase $profiles @($HostFixture,$GuestFixture) $Port 'native-lace' $fixture $true $started
    $roomCase | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $roomCase.CaseDirs[0] 'case.json')
    Enter-From-Docks 0
    Enter-From-Docks 1
    Enter-Arena 0
    $initial = Wait-Lace 0 'original-authority' {param($d) $d.nativeBosses[0].authority -and $d.nativeBosses[0].phase -eq 'Fighting' -and @($d.worldObjects | Where-Object prefab -ceq 'Lace Boss1')[0].hp -gt 0}
    $outside = Inventory 1
    Write-Evidence 1 'outside' $outside
    if ($outside.nativeBosses[0].entered -or @($outside.worldObjects | Where-Object {$_.prefab -ceq 'Lace Boss1' -and $_.samples -gt 0}).Count) { throw 'Outside client applied the battle baseline before native entry.' }
    Enter-Arena 1
    $baseline = Wait-Lace 1 'guest-late-entrant' {param($d) $d.nativeBosses[0].entered -and !$d.nativeBosses[0].authority -and @($d.worldObjects | Where-Object {$_.prefab -ceq 'Lace Boss1' -and $_.samples -gt 0}).Count}
    $priorHp = @($baseline.worldObjects | Where-Object prefab -ceq 'Lace Boss1')[0].hp
    $debug = Join-Path $PSScriptRoot 'Invoke-DebugWarp.ps1'
    $file = & $debug -Profile $GuestProfile -Slot 2 -EncounterStrike $actor -AttackCount 8 -Label 'native-guest-needle' -ArchiveDir $roomCase.CaseDirs[1]
    Write-Host "Guest native attack evidence $file"
    $null = Wait-Lace 0 'authority-debited-guest-hit' {param($d) @($d.worldObjects | Where-Object prefab -ceq 'Lace Boss1')[0].hp -lt $priorHp}
    $null = Wait-Lace 1 'guest-observed-own-hit' {param($d) @($d.worldObjects | Where-Object prefab -ceq 'Lace Boss1')[0].hp -lt $priorHp}
    $rank = Read-Ranking 1 'guest-hit-ranking'
    [UInt64]$guestConnection = 0
    $hostLog = $roomCase.Runs[0].Data.liveBepInExLog
    $member = Select-String -LiteralPath $hostLog -Pattern '\[room\] member localConnection=\d+ player=\d+ generation=(?<connection>\d+) rev=\d+ visit=\d+ slot=2 scene=Bone_East_12 present=True$' | Select-Object -Last 1
    if ($member) { $guestConnection = [UInt64]$member.Matches[0].Groups['connection'].Value }
    if (!$guestConnection -or @($rank.rankingRows | Where-Object {$_.connection -eq $guestConnection -and $_.damage -gt 0}).Count -ne 1) { throw 'The server did not credit the guest connection.' }
    # Move the original authority outside this scene with the room host still running.
    $null = Call-Side 0 'legacy' @{target='Tut_01';argument='left1';slot=1} 40
    $null = Wait-Lace 1 'guest-promoted' {param($d) $d.nativeBosses[0].authority -and $d.nativeBosses[0].phase -eq 'Fighting' -and @($d.worldObjects | Where-Object {$_.prefab -ceq 'Lace Boss1' -and $_.authority -and !$_.frozen}).Count -eq 1}
    for ($hit=0;$hit -lt 65;$hit++) {
        $d = Inventory 1
        if ($d.nativeBosses[0].phase -eq 'Completed') { break }
        $native = Query-Aftermath 1 "native-fight-$hit"
        if ($native.hero.canAttack -and @($native.objects | Where-Object {$_.path -ceq $actor -and $_.active -and !$_.health.dead}).Count) {
            $null = Call-Side 1 'legacy' @{target='@combat-attack';argument=$actor;slot=2}
        }
        Start-Sleep -Milliseconds 400
    }
    $null = Wait-Lace 1 'authority-native-completion' {param($d) $d.nativeBosses[0].phase -eq 'Completed' -and $d.nativeBosses[0].barriersReleased}
    $rank = Read-Ranking 1 'finished-ranking'
    if (!$rank.rankingFinished -or !$rank.rankingCompleted -or @($rank.rankingRows | Where-Object {$_.connection -eq $guestConnection -and $_.damage -eq 250}).Count -ne 1) { throw 'Final ranking did not settle the guest damage once.' }
    $null = Call-Side 0 'legacy' @{target='@room-leave'}
    $null = Call-Side 0 'legacy' @{target='@room-join';argument=[string]$Port}
    Enter-From-Docks 0
    $null = Wait-Lace 0 'completed-outside-after-rejoin' {param($d) $d.nativeBosses[0].phase -eq 'Completed' -and !$d.nativeBosses[0].entered}
    Enter-Arena 0
    $null = Wait-Lace 0 'late-native-death-and-release' {param($d) $d.nativeBosses[0].phase -eq 'Completed' -and $d.nativeBosses[0].continued -and $d.nativeBosses[0].barriersReleased}
    for ($side=0;$side -lt 2;$side++) {
        $end = Query-Aftermath $side 'defeated-with-gates-open'
        if (!$end.playerData.defeatedLace1 -or @($end.objects | Where-Object {$_.name -match '^Battle Gate' -and $_.active -and @($_.colliders | Where-Object {$_.active -and !$_.trigger}).Count}).Count) { throw "Lace flag or gate state is wrong on side $side." }
    }
    for ($side=0;$side -lt 2;$side++) {
        $steps = @(@{ms=1600;keys=@('Right');stopWhen=@{xGte=108}},@{ms=80;keys=@()},
            @{ms=620;keys=@('Right','Jump')},@{ms=250;keys=@('Right','Dash')},
            @{ms=5000;keys=@('Right');stopWhen=@{sceneChanged=$true}},
            @{ms=4700;keys=@('Right');stopWhen=@{sceneChanged=$true}})
        $route = Call-Side $side 'input.route' @{scene='Bone_East_12';steps=$steps} 17
        Write-Evidence $side 'native-east-exit' $route
        if ($route.scene -cne 'Bellshrine_05' -or $route.gate -cne 'left1') { throw "Side $side failed to take the native east exit." }
        In-Scene $side 'Bellshrine_05'
    }
    Write-Host "Native Lace admission, guest attribution, handoff, late continuation, and both native exits passed. $($roomCase.CaseDirs -join ', ')"
} finally {
    if (!$KeepClients) { Stop-RoomTestClients $started }
}

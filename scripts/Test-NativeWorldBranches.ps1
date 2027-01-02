[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('Greymoor_04','Ant_04_mid')][string]$Scene,
    [string]$HostProfile = 'cadence-t0-a',
    [string]$GuestProfile = 'cadence-t0-b',
    [switch]$UsePrebuilt,
    [switch]$ThreadFirst,
    [switch]$CheckShakra
)
if ($CheckShakra -and $Scene -ne 'Ant_04_mid') { throw '-CheckShakra requires Ant_04_mid.' }
# Keep chapters and room roles fixed. Only the second entrant attacks.
$leader = [int]$ThreadFirst.IsPresent
$attacker = 1 - $leader
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
$fixtures = @('host', 'guest' | ForEach-Object { Join-Path $PSScriptRoot "../artifacts/fixtures/$_-default.dat" })
$started = [Collections.Generic.List[string]]::new()
if ($Scene -eq 'Greymoor_04') {
    $source = 'Greymoor_05'; $exitGate = 'right1'; $entryGate = 'left3'
    $forward = 'Right'; $back = 'Left'; $stop = @{xGte=20}
    $normalFlag = 'greymoor_04_battleCompleted'; $threadFlag = 'Black Thread Battle Scene'
    $first = 'Farmer Catcher (1)'; $floor = 10; $expectedId = 127; $waveSizes = @(2,1)
} else {
    $source = 'Ant_04'; $exitGate = 'left1'; $entryGate = 'right1'
    $forward = 'Left'; $back = 'Right'; $stop = @{xLte=195}
    $normalFlag = 'ant04_battleCompleted'; $threadFlag = 'Battle Scene Black Thread'
    $first = 'Bone Hunter'; $floor = 11; $expectedId = 102; $waveSizes = @(1,2,2,2,2)
}
if ($ThreadFirst) {
    $waveSizes = @(2,2,2)
    $expectedId = if ($Scene -eq 'Greymoor_04') { 126 } else { 101 }
}
$fixture = @{
    playerFlags = @{ blackThreadWorld = $false; $normalFlag = $false }
    sceneBools = @{ $Scene = @{ $threadFlag = $false; 'Battle Scene' = $false } }
    stats = @{ needleUpgrades = 4 }; cheats = @{ invincible = $true }
}
function Rpc([int]$side, [string]$method, [hashtable]$params, [int]$timeout = 15) {
    (Invoke-RoomRpc $roomCase.Runs[$side].Data $method $params $timeout).data
}
function Save-Evidence([int]$side, [string]$name, $value) {
    [IO.File]::WriteAllText((Join-Path $roomCase.CaseDirs[$side] "$name.json"), (ConvertTo-Json -InputObject $value -Depth 24))
}
function Read-Arena([int]$side) {
    Rpc $side 'scene.query' @{
        nameRegex = '^(Battle Scene( Black Thread)?|Black Thread Battle Scene|Farmer (Catcher|Centipede).*|Roachfeeder Short|Bone Hunter.*|Wall Collider|terrain collider.*|Black Thread Battle Gate.*|Battle Gate Ant.*|grey_lever_gate.*|Shakra Fighter|Mapper NPC|Call Ally)$'
        playerDataFields = @('blackThreadWorld',$normalFlag,'mapperMetInAnt04','SeenMapperHuntersNest'); includeInactive = $true
        sceneBools = @(@{scene=$Scene;id=$threadFlag}); limit = 150
    }
}
function Arena($view) { $view.objects | Where-Object { $_.active -and $_.battleScene } }
function Alive($view) {
    $view.objects | Where-Object { $_.active -and $_.health -and !$_.health.dead -and $_.health.hp -gt 0 -and $_.path.Contains('/Wave ') }
}
function Walls($view) {
    @($view.objects | Where-Object { $_.active -and $_.path.Contains('/Gates[0]/') } | ForEach-Object {
        $_.colliders | Where-Object { $_.active -and !$_.trigger -and ($_.center[1] - $_.size[1]/2) -lt ($floor+1.5) -and ($_.center[1] + $_.size[1]/2) -gt ($floor+0.5) }
    }).Count
}
function Snapshot([string]$name) {
    foreach ($side in 0,1) {
        $v = Read-Arena $side
        Save-Evidence $side $name $v
        $b = (Arena $v).battleScene
        $enemies = @((Alive $v) | ForEach-Object { "$($_.name):$($_.health.hp)" })
        Write-Host "$name side=$side x=$($v.hero.x) y=$($v.hero.y) started=$($b.started) wave=$($b.currentWave) enemies=$($enemies -join ',') walls=$(Walls $v) cleared=$($b.completed) normal=$($v.playerData.$normalFlag) thread=$($v.sceneBools[0].value) input=$($v.hero.canInput)"
        $v
    }
}
function Enter-Arena([int]$side) {
    $null = Rpc $side 'legacy' @{target=$source;argument=$exitGate;slot=$side+1} 40
    Walk-In $side 'entry'
}
function Walk-In([int]$side, [string]$label) {
    $entry = Rpc $side 'input.route' @{scene=$source;steps=@(@{keys=@($back);ms=260},@{keys=@($forward);ms=2200})}
    Save-Evidence $side $label $entry
    if ($entry.phase -ne 'entered' -or $entry.scene -cne $Scene -or $entry.gate -cne $entryGate) { throw "Side $side missed $Scene/$entryGate." }
    $ready = Rpc $side 'wait.until' @{scene=$Scene;connected=$true;roomReady=$true;heroCanInput=$true;timeoutMs=10000}
    if (!$ready.matched) { throw "Side $side not ready." }
}
function Walk-Out([int]$side) {
    $exit = Rpc $side 'input.route' @{scene=$Scene;steps=@(@{keys=@($back);ms=4900},@{keys=@($back);ms=4000})} 20
    Save-Evidence $side 'exit' $exit
    if ($exit.phase -ne 'entered' -or $exit.scene -cne $source -or $exit.gate -cne $exitGate) { throw "Side $side did not walk back through the open gate." }
    $ready = Rpc $side 'wait.until' @{scene=$source;connected=$true;roomReady=$true;heroCanInput=$true;timeoutMs=10000}
    if (!$ready.matched) { throw "Side $side not ready after exit." }
}
function Read-Shakra {
    Rpc 0 'scene.query' @{
        nameRegex='^(Mapper NPC|Shakra Fighter|Victory NPC|.*Shop.*|Item List.*)$'
        includeDialogue=$true; includePersistent=$true; includeAdditive=$true
        playerDataFields=@($normalFlag,'mapperMetInAnt04','SeenMapperHuntersNest','metMapper','blackThreadWorld')
    }
}
function Mapper($view) { $view.objects | Where-Object { $_.active -and $_.name -ceq 'Mapper NPC' } }
function Dialogue-State($view) { ((Mapper $view).fsms | Where-Object name -CEQ 'Dialogue').state }
function Test-Shakra([string]$label) {
    $deadline = [DateTime]::UtcNow.AddSeconds(15)
    do {
        $v = Read-Shakra
        $npc = Mapper $v
        if ($v.playerData.mapperMetInAnt04 -and $v.playerData.SeenMapperHuntersNest -and $npc.y -gt $floor -and $npc.y -lt ($floor+5)) { break }
        Start-Sleep -Milliseconds 180
    } while ([DateTime]::UtcNow -lt $deadline)
    Save-Evidence 0 "$label-placement" $v
    if (!$v.playerData.mapperMetInAnt04 -or !$v.playerData.SeenMapperHuntersNest -or $npc.y -le $floor -or $npc.y -ge ($floor+5) -or !$v.playerData.$normalFlag -or $v.playerData.blackThreadWorld) { throw "Missing native Shakra placement: $label." }
    $steps = @()
    if ($v.hero.x -gt $npc.x+1) { $steps += @{keys=@('Left');ms=4900;stopWhen=@{xLte=$npc.x+1}} }
    if ($v.hero.x -lt $npc.x-1) { $steps += @{keys=@('Right');ms=4900;stopWhen=@{xGte=$npc.x-1}} }
    $steps += @{keys=@();ms=500}
    $null = Rpc 0 'input.route' @{scene=$Scene;steps=$steps}
    $v = Read-Shakra
    Save-Evidence 0 "$label-prompt" $v
    if (!(Mapper $v).interaction.showing -or (Dialogue-State $v) -cne 'Idle') { throw "No interaction prompt at $($v.hero.x) near $($npc.x): $(Dialogue-State $v)." }
    $null = Rpc 0 'input.route' @{scene=$Scene;steps=@(@{keys=@('Up');ms=160},@{keys=@();ms=450})}
    $spoke = $false; $shop = $false
    $deadline = [DateTime]::UtcNow.AddSeconds(28)
    do {
        $v = Read-Shakra
        $state = Dialogue-State $v
        if ($state -ceq 'Shop Up') {
            if (!$shop) {
                $menu = Rpc 0 'legacy' @{target='@progress-maps';slot=1}
                if ($menu.shopOpenGuard) {
                    Save-Evidence 0 "$label-shop" $v
                    Save-Evidence 0 "$label-menu" $menu
                    $null = Rpc 0 'input.route' @{scene=$Scene;uiRoute=$true;steps=@(@{keys=@();ms=550},@{keys=@('MenuCancel');ms=150},@{keys=@();ms=400})}
                    $shop = $true
                }
            }
        } elseif ($v.dialogue.running) {
            if (!$spoke -and !$shop -and $v.hero.controlRelinquished) {
                Save-Evidence 0 "$label-dialogue" $v
                $spoke = $true
            }
            $null = Rpc 0 'input.route' @{scene=$Scene;uiRoute=$true;steps=@(@{keys=@('QuickCast');ms=130},@{keys=@();ms=220})}
        } elseif ($shop -and $state -ceq 'Idle' -and !$v.dialogue.open -and $v.hero.canInput -and !$v.hero.controlRelinquished) { break }
        Start-Sleep -Milliseconds 120
    } while ([DateTime]::UtcNow -lt $deadline)
    Save-Evidence 0 "$label-closed" $v
    $menu = Rpc 0 'legacy' @{target='@progress-maps';slot=1}
    if (!$spoke -or !$shop -or $menu.shopOpenGuard -or $state -cne 'Idle' -or $v.dialogue.open -or $v.dialogue.running -or !$v.hero.canInput -or $v.hero.controlRelinquished) { throw "$label dialogue=$spoke shop=$shop open=$($menu.shopOpenGuard) state=$state input=$($v.hero.canInput)" }
    Write-Host "$label Shakra: prompt, dialogue, shop, cancel and control restored."
}
function Strike([int]$side,$actor,[string]$label) {
    $hit = Rpc $side 'legacy' @{target='@encounter-strike';slot=$side+1;argument=$actor.path;fromScene='0'} 52
    Save-Evidence $side $label $hit
    if (!$hit.defeated) { throw "Could not defeat $($actor.path): $($hit.error)" }
}
function Current-Wave($view, [int]$index) {
    $wave = $index + 1
    if ($Scene -eq 'Ant_04_mid' -and $wave -ge 4) { $wave++ }
    Alive $view | Where-Object { $_.path -match "/Wave $wave( - Call Ally)?\[0\]/" }
}
function Matched-Wave($views, [int]$index) {
    $expected = $waveSizes[$index]
    $groups = @()
    foreach ($v in $views) {
        $b = (Arena $v).battleScene
        $actors = @(Current-Wave $v $index)
        if (!$b.started -or $b.currentWave -ne $index -or $b.currentEnemies -ne $expected -or $actors.Count -ne $expected -or !(Walls $v)) { return $false }
        $groups += ($actors | ForEach-Object { "$($_.name):$($_.health.hp)" } | Sort-Object) -join ','
    }
    return $groups.Count -eq 2 -and $groups[0] -ceq $groups[1]
}
try {
    $roomCase = Initialize-RoomTestCase @($HostProfile,$GuestProfile) $fixtures 28369 "branch-$Scene" $fixture $false $started -SequentialJoin $true -SkipBuild $UsePrebuilt.IsPresent
    $payload = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes('{"playerFlags":{"blackThreadWorld":true}}'))
    $null = Rpc 1 'legacy' @{target='@state';slot=2;payload=$payload}
    Enter-Arena 0
    Enter-Arena 1
    # Authority and server logs are distinct when the guest starts the fight.
    $null = Rpc $leader 'legacy' @{target='@combat';slot=$leader+1}
    $before = @(Snapshot 'before')
    foreach ($side in $leader,$attacker) {
        $v = $before[$side]; $root = @(Arena $v)
        $expected = if ($side) { $threadFlag } else { 'Battle Scene' }
        if ($root.Count -ne 1 -or $root[0].name -cne $expected -or $root[0].battleScene.started -or $v.playerData.blackThreadWorld -ne [bool]$side -or $v.playerData.$normalFlag -or $v.sceneBools[0].value) { throw "Wrong branch on side $side." }
        $route = Rpc $side 'input.route' @{scene=$Scene;steps=@(@{keys=@($forward);ms=4900;stopWhen=$stop})}
        Save-Evidence $side 'approach' $route
        if ($side -eq $leader) {
            $authority = Wait-RoomEncounterAuthority $roomCase.Runs[0].Data.liveBepInExLog 1
            if ($authority.Player -ne $leader -or $authority.Encounter -ne $expectedId) { throw "Wrong leader: $($authority.Line)" }
            $waiting = Read-Arena $attacker
            Save-Evidence $attacker 'waiting' $waiting
            if ((Arena $waiting).battleScene.started -or (Walls $waiting)) { throw 'Visitor was pulled into combat at the entrance.' }
        }
    }
    for ($index = 0; $index -lt $waveSizes.Count; $index++) {
        $deadline = [DateTime]::UtcNow.AddSeconds(15)
        do {
            $views = @(Read-Arena 0; Read-Arena 1)
            if (Matched-Wave $views $index) { break }
            Start-Sleep -Milliseconds 180
        } while ([DateTime]::UtcNow -lt $deadline)
        $pair = @(Snapshot "wave-$($index+1)")
        if (!(Matched-Wave $pair $index)) { throw "Different wave, HP or gates at index $index." }
        foreach ($side in 0,1) {
            if ((Arena $pair[$side]).path -cne (Arena $before[$side]).path) { throw 'Local battle controller changed.' }
            if ($Scene -eq 'Ant_04_mid' -and $side -and @($pair[$side].objects | Where-Object { $_.active -and $_.name -in 'Mapper NPC','Shakra Fighter' }).Count) { throw 'Guest imported a normal-world NPC.' }
        }
        if ($ThreadFirst) {
            foreach ($target in (Current-Wave $pair[$leader] $index)) {
                $original = Alive $before[$leader] | Where-Object path -CEQ $target.path
                if (!$original -or $original.health.hp -ne $target.health.hp) { throw "Lost Black Thread HP on $($target.path)." }
            }
        }
        foreach ($target in (Current-Wave $pair[$attacker] $index)) {
            Strike $attacker $target "hit-$index-$($target.name)"
            if (!$index -and $target.name -ceq $first) {
                $label = if ($ThreadFirst) { 'host-hit' } else { 'guest-hit' }
                $hit = @(Snapshot $label)
                if (@(Current-Wave $hit[$leader] 0 | Where-Object name -CEQ $first).Count) { throw 'Remote kill missing on authority.' }
            }
        }
    }
    $deadline = [DateTime]::UtcNow.AddSeconds(15)
    do {
        $views = @(Read-Arena 0; Read-Arena 1)
        if (!@($views | Where-Object { !(Arena $_).battleScene.completed -or (Walls $_) -or !$_.hero.canInput }).Count -and $views[0].playerData.$normalFlag) { break }
        Start-Sleep -Milliseconds 180
    } while ([DateTime]::UtcNow -lt $deadline)
    $end = @(Snapshot 'end')
    foreach ($side in 0,1) {
        $v = $end[$side]
        if ((!$side -and !$v.playerData.$normalFlag) -or !(Arena $v).battleScene.completed -or (Alive $v) -or (Walls $v) -or !$v.hero.canInput -or $v.playerData.blackThreadWorld -ne [bool]$side) { throw "Invalid local clear on side $side." }
    }
    # BattleScene supplies completed to OnGetSaveState; SceneData may lag until scene exit.
    if ($CheckShakra) {
        Test-Shakra 'postfight'
        $guest = Read-Arena 1
        Save-Evidence 1 'postfight' $guest
        if (!$guest.hero.canInput -or $guest.playerData.mapperMetInAnt04 -ne $before[1].playerData.mapperMetInAnt04 -or
            $guest.playerData.SeenMapperHuntersNest -ne $before[1].playerData.SeenMapperHuntersNest -or
            @($guest.objects | Where-Object { $_.active -and $_.name -in 'Mapper NPC','Shakra Fighter','Call Ally' }).Count) { throw 'Host interaction affected guest.' }
    }
    Walk-Out 1
    $after = Read-Arena 1
    Save-Evidence 1 'after-exit' $after
    Write-Host "Guest exit scene=$($after.scene) threadClear=$($after.sceneBools[0].value) normalClear=$($after.playerData.$normalFlag)"
    if (!$after.sceneBools[0].value -or !$after.playerData.blackThreadWorld) { throw 'Black thread clear missing after exit.' }
    if ($CheckShakra) {
        Walk-Out 0
        Walk-In 0 'reentry'
        Test-Shakra 'revisit'
        $again = Read-Arena 0
        Save-Evidence 0 'revisited' $again
        if (!$again.playerData.$normalFlag -or (Walls $again) -or (Arena $again).battleScene.started -or !$again.hero.canInput) { throw 'Battle restarted or blocked input on revisit.' }
    }
    $log = $roomCase.Runs[0].Data.liveBepInExLog
    $authority = Wait-RoomEncounterAuthority $log 1
    $log = $roomCase.Runs[$leader].Data.liveBepInExLog
    $kills = @(Select-RoomTestLog $log "event=combat\.damage .*scene=`"$Scene`" .*owner=remote:$attacker attack=Nail .*dead=True")
    # Shakra participates natively on the normal Ant branch. Count only her named
    # damage sources in addition to the remote needle, never arbitrary local kills.
    $allyKills = @()
    if (!$ThreadFirst -and $Scene -eq 'Ant_04_mid') {
        $allyKills = @(Select-RoomTestLog $log 'event=combat\.damage .*scene="Ant_04_mid" .*source="[^"]*Shakra (Fighter|Ring Friendly)[^"]*" owner=unknown attack=Generic .*dead=True')
    }
    $paths = @(($kills + $allyKills) | ForEach-Object { if ($_.Line -match 'enemy="([^"]+/Wave [^"]+)"') { $Matches[1] } } | Sort-Object -Unique)
    if ($authority.Player -ne $leader -or $authority.Encounter -ne $expectedId -or $paths.Count -ne ($waveSizes | Measure-Object -Sum).Sum -or
        !($kills.Line -match '/Wave 1\[0\]/') -or $kills.Count + $allyKills.Count -ne $paths.Count) {
        throw "Unexpected authority or kills: $($authority.Line), remote=$($kills.Count), Shakra=$($allyKills.Count)."
    }
    Write-Host "PASS: one authority (side $leader), $($kills.Count) remote and $($allyKills.Count) Shakra kills, both local gates and clears."
} finally {
    try {
        if ($roomCase) {
            foreach ($side in 0,1) {
                $log = $roomCase.Runs[$side].Data.liveBepInExLog
                $events = @(Select-RoomTestLog $log "\[encounter\] authority player=|event=combat\.damage .*scene=`"$Scene`"" | ForEach-Object Line)
                Save-Evidence $side 'combat-events' $events
                $events | Where-Object { $_ -match 'authority player=' } | ForEach-Object { Write-Host $_ }
            }
            if (!$end) { $null = Snapshot 'incomplete' }
        }
    } finally { Stop-RoomTestClients $started }
}

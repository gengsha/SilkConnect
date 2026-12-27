# Dot-sourced by Test-NativeCoralTower.ps1. The caller owns the visible clients.
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
$arena = 'Memory_Coral_Tower'
$returnScene = 'Coral_Tower_01'
$fixtures = @((Join-Path $PSScriptRoot '../artifacts/fixtures/host-default.dat'),
              (Join-Path $PSScriptRoot '../artifacts/fixtures/guest-default.dat'))
$fixture = @{
    abilities = @{Needolin=$true; 'Elegy of the Deep'=$true; 'Silk Soar'=$true; 'Faydown Cloak'=$true; 'Cling Grip'=$true}
    cheats = @{invincible=$true}
    stats = @{needleUpgrades=4;silk=9}
    playerFlags = @{blackThreadWorld=$true}
}
function Save-Tower([int]$side, $name, $value) {
    $value | ConvertTo-Json -Depth 16 | Set-Content -LiteralPath (Join-Path $roomCase.CaseDirs[$side] "$name.json") -Encoding UTF8
}
function Invoke-TowerPair($method, [hashtable]$options, $seconds=12) {
    (Invoke-RoomRpcParallel @(foreach ($side in 0,1) {
        $p = $options.Clone()
        if ($method -eq 'legacy') { $p.slot = $side+1 }
        @{ RunData=$roomCase.Runs[$side].Data;Method=$method;Params=$p;TimeoutSeconds=$seconds }
    })).data
}
function Read-Tower($section, $action='read') {
    Invoke-TowerPair 'legacy' @{target='@coral-tower';argument="$action-$section"}
}
function Enter-Tower {
    foreach ($side in 0,1) {
        $entry = Invoke-RoomRpc $roomCase.Runs[$side].Data 'legacy' @{target=$arena; argument='door_wakeInMemory';slot=$side+1} 40
        Save-Tower $side entry $entry
    }
    $awake = @(Invoke-TowerPair 'wait.until' @{
        scene=$arena; ready=$true; connected=$true; roomReady=$true; heroCanInput=$true; timeoutMs=15000
        fsm=@{name='door_wakeInMemory';fsmName='Wake Up';state='End';includeInactive=$true}
    } 20)
    foreach ($side in 0,1) {
        Save-Tower $side awake $awake[$side]
        if (!$awake[$side].matched) { throw "Client $side failed memory entrance" }
        $lines = @(Select-RoomTestLog $roomCase.Runs[$side].Data.liveBepInExLog "\[encounter\] bound scene=$arena " | ForEach-Object Line)
        Save-Tower $side bindings $lines
        foreach ($id in 132..135) { if (!($lines -match " id=$id$")) { throw "Missing binding $id on client $side" } }
    }
}
function Start-TowerSection([int]$section) {
    $stage = @(Read-Tower $section stage)
    $x = $stage[0].landing.x
    $y = $stage[0].landing.y
    $goal = $stage[0].goal
    foreach ($side in 0,1) {
        Save-Tower $side "stage-$section" $stage[$side]
        if ($stage[$side].started -or $stage[$side].completed -or $stage[$side].defeated -or $stage[$side].heart) { throw "Unexpected initial state $section / $side" }
    }
    $ready = @(Invoke-TowerPair 'wait.until' @{
        scene=$arena;ready=$true;heroCanInput=$true;heroOnGround=$true;roomReady=$true;connected=$true;timeoutMs=5000
        heroXMin=$x-0.5;heroXMax=$x+0.5;heroYMin=$y-0.45;heroYMax=$y+0.45
    })
    if (!$ready[0].matched -or !$ready[1].matched) { throw "Failed to land in section $section" }
    $step = if ($section -eq 5) { @{ms=1800;keys=@('Left');stopWhen=@{xLte=60}} }
        elseif ($section -in 2,3) { @{ms=2200;keys=@('Left');stopWhen=@{xLte=$goal}} }
        else { @{ms=2200;keys=@('Right');stopWhen=@{xGte=$goal}} }
    $steps = @()
    if ($section -eq 4 -and $x -lt 39) { $steps += @{ms=300;keys=@('Right','Jump')} }
    $steps += $step
    $steps += @{ms=180;keys=@()}
    foreach ($side in 0,1) {
        $route = (Invoke-RoomRpc $roomCase.Runs[$side].Data 'input.route' @{scene=$arena;steps=$steps} 15).data
        Save-Tower $side "route-$section" $route
        Write-Host "Client $side section $section : ($x,$y) -> ($($route.x),$($route.y))"
        if ($route.phase -ne 'finished') { throw "Entry interrupted, client $side section $section" }
    }
}
function Invoke-TowerStrike($side, $path, $count) {
    (Invoke-RoomRpc $roomCase.Runs[$side].Data 'legacy' @{
        target='@encounter-strike'; argument=$path; fromScene=[string]$count; slot=$side+1
    } 50).data
}
function Test-TowerChamber([int]$section) {
    $total = @(0,8,14,23,11)[$section]
    $pair = @()
    $fought = @{}
    $gateSeen = @($false,$false)
    $guestHit = $false
    $lastWave = 0
    $last = ''
    $deadline = [DateTime]::UtcNow.AddSeconds(35)
    $stop = [DateTime]::UtcNow.AddMinutes(6)
    $trace = [Collections.Generic.List[object]]::new()
    try {
        do {
            $pair = @(Read-Tower $section)
            foreach ($side in 0,1) {
                $view = $pair[$side]
                if ($view.started -and $view.gates -eq $(if ($section -eq 4) { 2 } else { 4 })) { $gateSeen[$side]=$true }
                if ($view.sequence.Count -gt $total) { throw "Duplicate native waves on client $side" }
            }
            $a=$pair[0]; $b=$pair[1]
            $wave=$a.sequence.Count
            $key="$wave/$($b.sequence.Count) $($a.completed)/$($b.completed) $($a.actors.hp -join ',')/$($b.actors.hp -join ',')"
            if ($key -ne $last) {
                if ($wave -gt $lastWave) { Write-Host "Chamber $section wave $wave/$total, guest=$($b.sequence.Count)"; $lastWave=$wave }
                $trace.Add(@{at=[DateTime]::UtcNow;host=$a;guest=$b})
                $last=$key
                $deadline=[DateTime]::UtcNow.AddSeconds(35)
            }
            if ($a.completed -and $b.completed -and $a.gates -eq 2 -and $b.gates -eq 2 -and $a.input -and $b.input) { break }
            if ($a.started -and $b.started -and $wave -eq $b.sequence.Count) {
                $target=$null
                foreach ($enemy in $a.actors) {
                    if ($enemy.wave -gt $wave -or $enemy.x -lt 37 -or $enemy.x -gt 72 -or
                        [Math]::Abs($enemy.y - @(0,257,283,334,360)[$section]) -gt 16) { continue }
                    $other=$b.actors | Where-Object path -CEQ $enemy.path | Select-Object -First 1
                    if (!$other -or $other.hp -ne $enemy.hp) { continue }
                    if (!$fought.ContainsKey($enemy.path)) {
                        $fought[$enemy.path]=$enemy.wave
                        $trace.Add(@{matched=$enemy.path;wave=$enemy.wave;hp=$enemy.hp;host=$enemy;guest=$other})
                    }
                    if (!$target -and $enemy.hurt -and $other.hurt -and [Math]::Abs($enemy.x - $other.x) -lt 4 -and
                        [Math]::Abs($enemy.y - $other.y) -lt 4 -and [Math]::Abs($enemy.z) -lt 2) { $target=$enemy }
                }
                $attacker = if (!$guestHit) { 1 } else { 0 }
                if ($target -and $pair[$attacker].attack) {
                    $count = if (!$guestHit) { 1 } else { [Math]::Min(5,[Math]::Ceiling($target.hp/21.0)) }
                    $hit=Invoke-TowerStrike $attacker $target.path $count
                    $trace.Add(@{side=$attacker;path=$target.path;hit=$hit})
                    if (!$guestHit -and $hit.sent -gt 0 -and $hit.hp -lt $hit.initialHp) {
                        $guestHit=$true
                        Write-Host "Chamber $section guest needle $($hit.initialHp) -> $($hit.hp)"
                    }
                    continue
                }
            }
            Start-Sleep -Milliseconds 100
        } while ([DateTime]::UtcNow -lt $deadline -and [DateTime]::UtcNow -lt $stop)
        foreach ($side in 0,1) {
            $view=$pair[$side]
            Save-Tower $side "end-$section" $view
            if (!$gateSeen[$side] -or !$view.completed -or $view.gates -ne 2 -or !$view.input -or $view.actors.Count -ne 0 -or
                ($view.sequence -join ',') -ne ((1..$total) -join ',')) { throw "Chamber $section client $side did not clear: $($view | ConvertTo-Json -Depth 6 -Compress)" }
        }
        $expected = @(0,17,21,33,18)[$section]
        if ($fought.Count -ne $expected) { throw "Only $($fought.Count)/$expected enemies matched in chamber $section" }
        if (!$guestHit) { throw "No forwarded guest hit in chamber $section" }
        Assert-TowerSettlement $section
        Write-Host "Chamber $section cleared on both sides: $total waves, $($fought.Count) matched enemies, entry sealed."
    } finally {
        Save-Tower 0 "chamber-$section" $trace
        foreach ($side in 0,1) { if ($pair.Count -gt $side) { Save-Tower $side "last-$section" $pair[$side] } }
    }
}
function Assert-TowerDamage([string]$enemy) {
    $pattern = 'event=combat.damage .*enemy="' + [regex]::Escape($enemy) + '.*(?:owner=remote:1|source="SilkConnect forwarded native hit\[0\]" owner=unknown) attack=Nail hpBefore=(\d+) hpAfter=(-?\d+)'
    $hits = @(Select-RoomTestLog $roomCase.Runs[0].Data.liveBepInExLog $pattern | Where-Object {
        [int]$_.Matches[0].Groups[1].Value -gt [int]$_.Matches[0].Groups[2].Value
    })
    if (!$hits.Count) { throw "No host-confirmed guest nail damage against $enemy" }
}
function Assert-TowerSettlement([int]$section) {
    $total = @(0,8,14,23,11)[$section]
    $id = 131+$section
    $deadline = [DateTime]::UtcNow.AddSeconds(12)
    do {
        $published = @(Select-RoomTestLog $roomCase.Runs[0].Data.liveBepInExLog "\[encounter\] publish .* encounter=$id$" | ForEach-Object Line)
        if ($published -match "phase=Completed active=$total queued=0 hp=0(,0)* encounter=$id$") { break }
        Start-Sleep -Milliseconds 200
    } while ([DateTime]::UtcNow -lt $deadline)
    Save-Tower 0 "authority-$id" $published
    foreach ($phase in 'Settling','Completed') {
        if (!($published -match "phase=$phase active=$total queued=0 hp=0(,0)* encounter=$id$")) { throw "Missing empty $phase snapshot $id" }
    }
    Assert-TowerDamage "Battle Scenes[0]/Battle Scene Chamber ${section}[0]/"
    $pair = @(Read-Tower $section)
    foreach ($side in 0,1) {
        $doors = $pair[$side].doors
        Save-Tower $side "settled-$section" $pair[$side]
        $sealed = if ($section -in 2,3) { 'Battle Gate Coral (1)' } else { 'Battle Gate Coral' }
        $entry = @($doors | Where-Object name -eq $sealed)
        $exit = @($doors | Where-Object name -ne $sealed)
        $entryState = if ($section -eq 4) { 'Close 2' } else { 'Stay Closed' }
        if ($entry.Count -ne 1 -or !$entry[0].solid -or $entry[0].state -ne $entryState -or
            ($section -lt 4 -and ($exit.Count -ne 1 -or $exit[0].solid -or $exit[0].state -ne 'Blast Open'))) {
            throw "Incorrect gate state on client $side section $section"
        }
    }
}
function Assert-TowerRoof {
    $views = @(Invoke-TowerPair scene.query @{rootName='Battle Scenes';nameRegex='^(Battle Gate Top|roof)$';includeInactive=$true;limit=10})
    foreach ($side in 0,1) {
        $parts = @($views[$side].objects | Where-Object path -like '*Chamber 4*')
        Save-Tower $side roof $parts
        $roof = @($parts | Where-Object name -eq 'roof')
        $top = @($parts | Where-Object name -eq 'Battle Gate Top')
        if ($roof.Count -ne 1 -or $top.Count -ne 1 -or !$roof[0].active -or !$roof[0].colliders.Count -or
            @($roof[0].colliders | Where-Object enabled).Count -or @($top[0].colliders | Where-Object active).Count) {
            throw "Roof still blocks the exit for client $side"
        }
    }
}
function Test-CoralKing {
    $path = 'Boss Scene[0]/Coral King[0]'
    $hits = [Collections.Generic.List[object]]::new()
    $guestHit = $false
    $deadline = [DateTime]::UtcNow.AddSeconds(40)
    $stop = [DateTime]::UtcNow.AddMinutes(4)
    try {
        do {
            $pair = @(Read-Tower 5)
            $a = $pair[0]; $b = $pair[1]
            if ($a.defeated -or $a.king.hp -le 0) { break }
            # The replica's local AI is suspended. Compare the rendered actor's
            # position and health, not the name of its suspended control state.
            if ($a.controller -eq 'Start Fight' -and $b.controller -eq 'Start Fight' -and $a.encountered -and $b.encountered -and
                $a.king.hurt -and $b.king.hurt -and $a.king.hp -eq $b.king.hp -and
                [Math]::Abs($a.king.x-$b.king.x) -lt 4 -and [Math]::Abs($a.king.y-$b.king.y) -lt 4 -and
                $a.king.state -notmatch '^(Dormant|Drop In|Intro)' -and $a.king.y -ge 549 -and $a.king.y -lt 570) {
                $side = if ($guestHit) { 0 } else { 1 }
                if ($pair[$side].attack) {
                    $count = if (!$guestHit) { 1 } else { [Math]::Min(5,[Math]::Ceiling($a.king.hp/21.0)) }
                    $hit = Invoke-TowerStrike $side $path $count
                    $hits.Add(@{side=$side;host=$a;guest=$b;hit=$hit})
                    Write-Host "Coral King side $side : $($hit.initialHp) -> $($hit.hp)"
                    if ($hit.sent -gt 0 -and $hit.hp -lt $hit.initialHp) {
                        if (!$guestHit) { Assert-TowerDamage $path; $guestHit = $true }
                        $deadline = [DateTime]::UtcNow.AddSeconds(30)
                        if ($hit.hp -le 0) { break }
                    }
                }
            }
            Start-Sleep -Milliseconds 120
        } while ([DateTime]::UtcNow -lt $deadline -and [DateTime]::UtcNow -lt $stop)
        if (!$guestHit -or ($hit.hp -gt 0 -and !$a.defeated -and $a.king.hp -gt 0)) { throw 'Coral King not defeated by native strikes' }
    } finally { Save-Tower 0 king $hits }
}

function Confirm-TowerDialogue($side, $scene) {
    $route = Invoke-RoomRpc $roomCase.Runs[$side].Data input.route @{scene=$scene;uiRoute=$true;steps=@(
        @{keys=@('Jump','MenuSubmit');ms=100},@{keys=@();ms=320}
    )} 28
    if ($route.data.phase -notin 'finished','entered') { throw "Interrupted dialogue on $scene" }
}
function Wait-TowerWake {
    $arrival = @(Invoke-TowerPair wait.until @{
        scene=$returnScene;ready=$true;connected=$true;roomReady=$true;heroCanInput=$true;heroOnGround=$true;timeoutMs=23000
    } 28)
    if (!$arrival[0].matched -or !$arrival[1].matched) { throw 'Both players must regain control in Coral_Tower_01' }
}
function Test-TowerMovement {
    Wait-TowerWake
    foreach ($side in 0,1) {
        $run = $roomCase.Runs[$side].Data
        $key = @('Left','Right')[$side]
        $before = (Invoke-RoomRpc $run scene.query @{limit=1} 10).data.hero.x
        $move = (Invoke-RoomRpc $run input.route @{scene=$returnScene;steps=@(@{keys=@($key);ms=250},@{keys=@();ms=240})} 10).data
        $end = (Invoke-RoomRpc $run scene.query @{limit=1;playerDataFields=@('defeatedCoralKing','CollectedHeartCoral','disablePause')} 10).data
        Save-Tower $side movement @{before=$before;route=$move;result=$end}
        if ($move.phase -ne 'finished' -or ($end.hero.x-$before)*@( -1,1 )[$side] -lt 1 -or !$end.hero.canInput -or
            $end.scene -ne $returnScene -or !$end.playerData.defeatedCoralKing -or !$end.playerData.CollectedHeartCoral -or $end.playerData.disablePause) {
            throw "Client $side failed post-heart continuation"
        }
        Write-Host "Client $side : Coral King defeated, heart collected, $key from $before to $($end.hero.x)"
    }
}
function Test-TowerHeart {
    # The current game shows a memory dialogue, then spawns the actual heart
    # in the waking world. The pickup at the spawn point is an unrelated tool.
    $ending = @(Invoke-TowerPair wait.until @{
        scene=$arena;ready=$true;timeoutMs=15000
        playerDataBool=@{defeatedCoralKing=$true;CollectedHeartCoral=$false}
        fsm=@{rootName='Boss Scene';name='Coral King';fsmName='Control';state='Heart Death Start'}
    } 20)
    foreach ($side in 0,1) {
        Save-Tower $side death $ending[$side]
        if (!$ending[$side].matched) { throw "Client $side missed native death sequence" }
    }
    # Death begins before the dialogue takes control. Send each player input
    # only while their own dialogue is actually open, never during a transition.
    $deadline = [DateTime]::UtcNow.AddSeconds(40)
    $answered = @($false,$false)
    do {
        $views = @(Invoke-TowerPair scene.query @{limit=1;includeDialogue=$true})
        if ($views[0].scene -eq $returnScene -and $views[1].scene -eq $returnScene) { break }
        foreach ($side in 0,1) {
            $v = $views[$side]
            if ($v.scene -ne $arena -or !$v.ready -or $v.inTransition -or !$v.dialogue.running -or !$v.dialogue.open) { continue }
            Save-Tower $side dialogue $v
            Confirm-TowerDialogue $side $arena
            $answered[$side]=$true
        }
        Start-Sleep -Milliseconds 250
    } while ([DateTime]::UtcNow -lt $deadline)
    if (!$answered[0] -or !$answered[1]) { throw 'Both players must see the memory dialogue' }
    Test-TowerPickup
}
function Test-TowerPickup {
    Wait-TowerWake
    $spawn = @(Invoke-TowerPair wait.until @{
        scene=$returnScene;ready=$true;heroCanInput=$true;timeoutMs=12000
        fsm=@{name='door_wakeOnGround';fsmName='Wake Up';state='End';includeInactive=$true}
        playerDataBool=@{defeatedCoralKing=$true;coralKingHeartAppeared=$true;CollectedHeartCoral=$false}
    } 16)
    # The heart is still in flight when coralKingHeartAppeared turns true.
    # Use its actual landing position on each client, not the nearby tool stand.
    $deadline = [DateTime]::UtcNow.AddSeconds(10)
    do {
        $pickup = @(Invoke-TowerPair scene.query @{nameRegex='^Collectable Item Pickup Heart$';limit=5})
        $landed = @($pickup.objects | Where-Object { $_.active -and $_.pickup.item -eq 'Coral Heart' -and $_.pickup.ready -and $_.interaction.available })
        if ($landed.Count -eq 2) { break }
        Start-Sleep -Milliseconds 120
    } while ([DateTime]::UtcNow -lt $deadline)
    foreach ($side in 1,0) {
        Save-Tower $side wake @{arrival=$spawn[$side];scene=$pickup[$side]}
        $heart = @($pickup[$side].objects | Where-Object { $_.active -and $_.pickup.item -eq 'Coral Heart' -and $_.pickup.ready -and $_.interaction.available })
        if (!$spawn[$side].matched -or $pickup[$side].hero.entryGate -ne 'door_wakeOnGround' -or $heart.Count -ne 1) {
            throw "Client $side did not wake up beside the heart"
        }
        $x = $heart[0].x
        $walk = if ($x -lt $pickup[$side].hero.x) { @{keys=@('Left');ms=1400;stopWhen=@{xLte=$x+0.15}} }
            else { @{keys=@('Right');ms=1400;stopWhen=@{xGte=$x-0.15}} }
        $route = (Invoke-RoomRpc $roomCase.Runs[$side].Data input.route @{scene=$returnScene;steps=@(
            $walk,@{keys=@();ms=320}
        )} 12).data
        $prompt = (Invoke-RoomRpc $roomCase.Runs[$side].Data scene.query @{nameRegex='^Collectable Item Pickup Heart$';limit=5} 10).data
        Save-Tower $side pickup @{walk=$route;prompt=$prompt}
        if (!@($prompt.objects | Where-Object { $_.active -and $_.interaction.showing -and $_.pickup.item -eq 'Coral Heart' }).Count) {
            throw "Client $side has no heart interaction prompt"
        }
        $take = Invoke-RoomRpc $roomCase.Runs[$side].Data input.route @{scene=$returnScene;steps=@(
            @{keys=@('Up');ms=160},@{keys=@();ms=640}
        )} 12
        if ($take.data.phase -ne 'finished') { throw "Interrupted heart interaction for client $side" }
        if ($route.phase -ne 'finished' -or [Math]::Abs($route.x-$x) -gt 1) { throw "Client $side missed the heart" }
    }
    $collected = @(Invoke-TowerPair wait.until @{
        scene=$returnScene;ready=$true;heroCanInput=$false;timeoutMs=10000
        playerDataBool=@{defeatedCoralKing=$true;CollectedHeartCoral=$true}
    } 15)
    foreach ($side in 0,1) {
        Save-Tower $side collected $collected[$side]
        if (!$collected[$side].matched) { throw "Client $side failed heart pickup" }
    }
    $deadline = [DateTime]::UtcNow.AddSeconds(16)
    do {
        $views = @(Invoke-TowerPair scene.query @{limit=1})
        if ($views[0].hero.canInput -and $views[1].hero.canInput) { break }
        foreach ($side in 0,1) {
            if ($views[$side].hero.canInput) { continue }
            Confirm-TowerDialogue $side $returnScene
        }
    } while ([DateTime]::UtcNow -lt $deadline)
    Test-TowerMovement
}
function Test-CoralTowerFlow {
    Enter-Tower
    foreach ($section in 1..4) {
        Start-TowerSection $section
        Test-TowerChamber $section
    }
    Assert-TowerRoof
    Start-TowerSection 5
    Test-CoralKing
    Test-TowerHeart
    Write-Host "Coral Tower cleared. Evidence: $($roomCase.CaseDirs -join ', ')"
}

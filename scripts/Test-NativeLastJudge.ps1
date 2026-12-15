[CmdletBinding()]
param(
    [string]$HostProfile = 'native-bell-a',
    [string]$GuestProfile = 'native-bell-b',
    [ValidateRange(1024, 65535)][int]$Port = 28566,
    [ValidateSet('Dialogue','Idle','Needolin')][string]$GuestStart = 'Dialogue',
    [switch]$CombatOnly,
    [switch]$SharedGateOnly,
    [switch]$UsePrebuilt
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
$profiles = @($HostProfile, $GuestProfile)
$fixtures = @((Join-Path $PSScriptRoot '../artifacts/fixtures/host-default.dat'), (Join-Path $PSScriptRoot '../artifacts/fixtures/guest-default.dat'))
$started = [Collections.Generic.List[string]]::new()
$source = 'Coral_32'
$arena = 'Coral_Judge_Arena'
$bossPath = 'Boss Scene[0]/Last Judge[0]'
$flameSpinPaths = @("$bossPath/Swing Attack Flame[0]", "Swing Attack Flame[0]")
$spinObjects = @('Swing Attack', 'Swing Attack Flame', 'Swing Flame')
$fixture = @{
    cheats = @{ invincible = $true }
    abilities = @{ Needolin = $true; 'Swift Step' = $true }
    stats = @{ needleUpgrades = 4 }
    playerFlags = @{
        encounteredLastJudge = $false; defeatedLastJudge = $false; SeenLastJudgeGateOpen = $false
        metGatePilgrim = $false; gatePilgrimNoNeedolinConvo = $false; visitedCitadel = $false; blackThreadWorld = $false
        visitedGrandGate = $false
        bellShrineBoneForest = $true; bellShrineWilds = $true; bellShrineShellwood = $true
        bellShrineGreymoor = $true; bellShrineBellhart = $true
    }
}
$case = $null

function Call-Side([int]$side, [string]$method, [hashtable]$paramsMap, [int]$timeout = 15) {
    (Invoke-RoomRpc $case.Runs[$side].Data $method $paramsMap $timeout).data
}
function Save-Evidence([int]$side, [string]$label, $data) {
    $data | ConvertTo-Json -Depth 19 | Set-Content -LiteralPath (Join-Path $case.CaseDirs[$side] "$label.json") -Encoding UTF8
}
function Inputs([int]$side, [string]$scene, [string]$label, [object[]]$steps, [int]$timeout = 18) {
    $data = Call-Side $side 'input.route' @{scene=$scene;steps=$steps} $timeout
    Save-Evidence $side $label $data
    return $data
}
function Read-Arena([int]$side) {
    Call-Side $side 'scene.query' @{
        nameRegex='^(Gate NPC|Gate BG Pilgrim|Corpse Pilgrim.*|Gate Bells|Needolin Range|Boss Scene|Intro Judge|Last Judge|Swing Attack|Swing Attack Flame|Swing Flame|Corpse Last Judge.*|left1|right1)$'
        includeDialogue=$true; includeInactive=$true; includeRenderers=$true
        components=@('PlayMakerFSM','Collider2D','HealthManager','Renderer')
        playerDataFields=@('metGatePilgrim','encounteredLastJudge','defeatedLastJudge','SeenLastJudgeGateOpen','disablePause','disableInventory')
    }
}
function State-Of($view, [string]$name, [string]$fsm) {
    ($view.objects | Where-Object name -ceq $name | Select-Object -First 1).fsms |
        Where-Object name -ceq $fsm | Select-Object -First 1 -ExpandProperty state
}
function Wait-Arena([int]$side, [string]$label, [scriptblock]$condition, [int]$seconds = 12) {
    $deadline = [DateTime]::UtcNow.AddSeconds($seconds)
    do {
        $view = Read-Arena $side
        if (& $condition $view) { Save-Evidence $side $label $view; return $view }
        Start-Sleep -Milliseconds 150
    } while ([DateTime]::UtcNow -lt $deadline)
    Save-Evidence $side "failed-$label" $view
    throw "Last Judge check '$label' failed on side $side. Evidence: $($case.CaseDirs[$side])"
}
function Has-FlameSpin($view) {
    $arc = $view.objects | Where-Object { $_.path -cin $flameSpinPaths } | Select-Object -First 1
    $arc.active -and $arc.spriteAnimation.clip -like 'Spin Attack*' -and
        @($arc.renderers | Where-Object { $_.enabled -and !$_.forceRenderingOff }).Count -gt 0
}
function Assert-NoSpin($view, [string]$label) {
    $remaining = @($view.objects | Where-Object { $_.active -and $_.name -cin $spinObjects -and
        ($_.path -ceq "$($_.name)[0]" -or $_.path -ceq "$bossPath/$($_.name)[0]") })
    if ($remaining.Count) { throw "Judge spin still active at $label ($($remaining.name -join ', '))." }
}
function Enter-From-Steps([int]$side) {
    $null = Call-Side $side 'legacy' @{target=$source;argument='right1';slot=$side+1} 40
    $route = Inputs $side $source 'native-arena-entry' @(@{ms=2400;keys=@('Right');stopWhen=@{sceneChanged=$true}})
    if ($route.scene -cne $arena -or $route.gate -cne 'left1') { throw "Side $side did not enter $arena through left1." }
    $ready = Call-Side $side 'wait.until' @{scene=$arena;ready=$true;connected=$true;roomReady=$true;heroCanInput=$true;timeoutMs=12000}
    if (!$ready.matched) { throw "Side $side did not become ready in $arena." }
}
function Approach-GatePilgrim([int]$side) {
    $null = Inputs $side $arena 'walk-to-gate-pilgrim' @(
        @{ms=5000;keys=@('Right');stopWhen=@{xGte=51.1}},
        @{ms=3000;keys=@('Right');stopWhen=@{xGte=51.1}}, @{ms=280;keys=@()}
    )
}
function Start-GateDialogue([int]$side) {
    $null = Inputs $side $arena 'speak-to-gate-pilgrim' @(@{ms=160;keys=@('Up')}, @{ms=500;keys=@()})
    Wait-Arena $side 'both-in-native-dialogue' {param($view)
        $view.scene -ceq $arena -and $view.dialogue.running -and $view.hero.controlRelinquished -and
            (State-Of $view 'Gate NPC' 'Dialogue') -cmatch '^Meet(?: |$)'
    }
}
function Finish-GateDialogue([int]$side, [string]$label) {
    $pulseSteps = @(for ($pulse=0; $pulse -lt 10; $pulse++) { @{ms=160;keys=@('QuickCast')}; @{ms=160;keys=@()} })
    for ($cycle=0; $cycle -lt 3; $cycle++) {
        $null = Inputs $side $arena "$label-input-$cycle" $pulseSteps
        $view = Read-Arena $side
        if (!$view.dialogue.running -and !$view.dialogue.open -and (State-Of $view 'Gate NPC' 'Dialogue') -cnotmatch '^Meet(?: |$)') {
            Save-Evidence $side $label $view
            return $true
        }
    }
    Save-Evidence $side "failed-$label" $view
    return $false
}
function Play-Needolin([int]$side) {
    $null = Inputs $side $arena 'native-needolin-input' @(
        @{ms=4500;keys=@('Needolin')}, @{ms=4500;keys=@('Needolin')}, @{ms=400;keys=@()}
    ) 23
}

function Test-SharedGrandGate {
    Enter-From-Steps 0
    $null = Wait-Arena 0 'host-before-guest-claim' { param($view)
        !$view.playerData.defeatedLastJudge -and !$view.playerData.SeenLastJudgeGateOpen -and
            (State-Of $view 'Boss Scene' 'Control') -ceq 'Out of Range'
    }

    $null = Call-Side 1 'legacy' @{ target = '@room-leave' }
    if (!(Call-Side 1 'wait.until' @{ connected = $false; timeoutMs = 10000 }).matched) { throw 'Guest did not disconnect.' }
    $null = Call-Side 1 'legacy' @{ target = $source; argument = 'right1'; slot = 2 } 40
    if (!(Call-Side 1 'wait.until' @{ scene = $source; heroCanInput = $true; timeoutMs = 12000 }).matched) {
        throw 'Guest must be able to save progress in the approach scene.'
    }
    $guestFlags = @{ playerFlags = @{ defeatedLastJudge = $true; SeenLastJudgeGateOpen = $true } }
    $payload = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes(($guestFlags | ConvertTo-Json -Compress)))
    $null = Call-Side 1 'legacy' @{ target = '@state'; slot = 2; payload = $payload } 30
    $guest = Call-Side 1 'scene.query' @{ playerDataFields = @('defeatedLastJudge', 'SeenLastJudgeGateOpen') }
    Save-Evidence 1 'guest-offline-claim' $guest
    if ($guest.scene -ceq $arena -or !$guest.playerData.defeatedLastJudge -or !$guest.playerData.SeenLastJudgeGateOpen) {
        throw 'Expected the guest to have an already open Grand Gate and be outside the arena.'
    }
    $null = Call-Side 1 'legacy' @{ target = '@room-join'; argument = [string]$Port }
    if (!(Call-Side 1 'wait.until' @{ connected = $true; roomReady = $true; timeoutMs = 20000 } 25).matched) {
        throw 'Guest did not rejoin the room.'
    }

    $null = Wait-Arena 0 'host-after-guest-claim' { param($view)
        $exit = $view.objects | Where-Object path -ceq 'right1[0]' | Select-Object -First 1
        $view.playerData.defeatedLastJudge -and $view.playerData.SeenLastJudgeGateOpen -and
            (State-Of $view 'Boss Scene' 'Control') -ceq 'Gate Opened' -and $exit.active -and $view.hero.canInput
    } 28
    $hostLog = $case.Runs[0].Data.liveBepInExLog
    $ledger = Select-String -LiteralPath $hostLog -Pattern '\[progress\] ledger player=[1-9]\d* id=LastJudgeGate$' |
        Where-Object LineNumber -gt $case.LogOffsets[$hostLog] | Select-Object -First 1
    if (!$ledger) { throw 'Room did not accept the claim from the guest.' }
    Save-Evidence 0 'room-guest-claim' $ledger.Line

    $exitSteps = @(for ($segment = 0; $segment -lt 3; $segment++) {
        @{ ms = 5000; keys = @('Right'); stopWhen = @{ sceneChanged = $true } }
    })
    $crossing = Inputs 0 $arena 'host-walk-through-shared-grand-gate' $exitSteps 28
    $arrival = Call-Side 0 'wait.until' @{ scene = 'Coral_10'; ready = $true; heroCanInput = $true; timeoutMs = 12000 }
    $city = Call-Side 0 'scene.query' @{ playerDataFields = @('defeatedLastJudge', 'SeenLastJudgeGateOpen') }
    Save-Evidence 0 'host-citadel-arrival' $city
    if (!$crossing.transition -or !$arrival.matched -or $city.hero.entryGate -cne 'left1' -or
        !$city.playerData.defeatedLastJudge -or !$city.playerData.SeenLastJudgeGateOpen) {
        throw 'The host did not walk through the native Grand Gate to Coral_10/left1 and regain control.'
    }
    Write-Host 'PASS: guest save outside arena seeded the room and the host walked through the native Grand Gate.'
}

try {
    $caseName = if ($SharedGateOnly) { 'shared-last-judge-gate' } else { 'native-last-judge' }
    $trustArgs = @{}
    if ($SharedGateOnly) { $trustArgs.HostTrustGuestProgress = $false }
    $case = Initialize-RoomTestCase $profiles $fixtures $Port $caseName $fixture $false $started -SkipBuild $UsePrebuilt.IsPresent -SequentialJoin $true @trustArgs
    if ($SharedGateOnly) { Test-SharedGrandGate; return }
    foreach ($side in 0, 1) { Enter-From-Steps $side }
    foreach ($side in 0, 1) { Approach-GatePilgrim $side }
    $null = Start-GateDialogue 0
    if ($GuestStart -cne 'Idle') { $null = Start-GateDialogue 1 }
    if ($GuestStart -ceq 'Needolin' -and !(Finish-GateDialogue 1 'guest-finished-dialogue')) {
        throw 'Guest could not reach the native Needolin scene.'
    }
    if (!(Finish-GateDialogue 0 'host-finished-dialogue')) { throw 'Host could not finish the native Gate NPC dialogue.' }
    $null = Wait-Arena 1 'guest-before-shared-entrance' {param($view)
        switch ($GuestStart) {
            'Idle' { $view.hero.canInput -and !$view.dialogue.running -and !$view.playerData.metGatePilgrim }
            'Dialogue' { $view.dialogue.running -and $view.hero.controlRelinquished }
            'Needolin' { (State-Of $view 'Boss Scene' 'Needolin Scene') -ceq 'Begin' -and $view.playerData.disableInventory }
        }
    }
    # Only the host provides Needolin input. The guest stays in its selected state.
    Play-Needolin 0
    $null = Wait-Arena 0 'host-in-native-battle' {param($view)
        (State-Of $view 'Boss Scene' 'Control') -ceq 'Battle' -and $view.hero.canInput -and !$view.playerData.disableInventory
    } 16
    $null = Wait-Arena 1 'guest-in-native-battle' {param($view)
        $judge = $view.objects | Where-Object name -ceq 'Last Judge' | Select-Object -First 1
        (State-Of $view 'Boss Scene' 'Control') -ceq 'Battle' -and $judge.active -and $judge.health.hp -gt 0 -and
            !$judge.health.dead -and !$judge.health.invincible -and $view.hero.canInput -and !$view.hero.controlRelinquished -and !$view.playerData.disableInventory -and
            !$view.dialogue.running -and !$view.dialogue.open
    } 16

    foreach ($side in 0, 1) {
        $null = Wait-Arena $side 'native-pilgrim-deaths' {param($view)
            @($view.objects | Where-Object { !$_.active -and $_.name -in @('Gate NPC','Gate BG Pilgrim') }).Count -eq 2 -and
                @($view.objects | Where-Object { $_.name -like 'Corpse Pilgrim*' -and $_.path -notlike 'Boss Scene[[]0[]]/*' }).Count -ge 2
        } 5
    }

    $admissionDeadline = [DateTime]::UtcNow.AddSeconds(4)
    do {
        $battles = @(foreach ($side in 0, 1) {
            $inventory = Call-Side $side 'legacy' @{target='@combat';slot=$side+1}
            Save-Evidence $side 'shared-judge-fight' $inventory
            $inventory.nativeBosses | Where-Object id -eq 506
        })
        if (@($battles | Where-Object { $_.entered -and $_.phase -ceq 'Fighting' }).Count -eq 2) { break }
        Start-Sleep -Milliseconds 150
    } while ([DateTime]::UtcNow -lt $admissionDeadline)
    if ($battles.Count -ne 2 -or $battles[0].attempt -le 0 -or $battles[0].attempt -ne $battles[1].attempt -or
        @($battles | Where-Object { $_.entered -and $_.phase -ceq 'Fighting' }).Count -ne 2 -or
        @($battles | Where-Object authority).Count -ne 1) { throw 'The clients did not enter the same shared Judge encounter.' }

    if (@($battles | Where-Object { $_.judgeLeapt -and $_.judgeLanded -and $_.judgeRoared }).Count -ne 2) {
        throw 'The native background jump, landing and roar must run on both sides.'
    }
    if ($GuestStart -ceq 'Dialogue' -and $battles[1].judgeDialogueLinesSkipped -lt 1) {
        throw 'The guest did not jump over any lines before its final native dialogue line.'
    }

    # Confirm that the guest can land a native hit on the shared actor.
    $hostJudge = (Read-Arena 0).objects | Where-Object path -ceq $bossPath | Select-Object -First 1
    $null = Call-Side 1 'legacy' @{target='@combat-attack';argument=$bossPath;slot=2}
    $afterGuestHit = Wait-Arena 0 'guest-hit-reached-authority' {param($view)
        $judge = $view.objects | Where-Object path -ceq $bossPath | Select-Object -First 1
        $judge.health.hp -lt $hostJudge.health.hp
    } 6

    # Stop one native needle hit shy of lethal so the last hit can target the flame spin.
    $hpAfterGuestHit = ($afterGuestHit.objects | Where-Object path -ceq $bossPath | Select-Object -First 1).health.hp
    $needleDamage = $hostJudge.health.hp - $hpAfterGuestHit
    $deadline = [DateTime]::UtcNow.AddSeconds(52)
    do {
        $view = Read-Arena 0
        $judge = $view.objects | Where-Object path -ceq $bossPath | Select-Object -First 1
        if ($judge.health.hp -le $needleDamage) { break }
        if ($judge.active -and !$judge.health.dead -and !$judge.health.invincible -and $view.hero.canAttack) {
            $null = Call-Side 0 'legacy' @{target='@combat-attack';argument=$bossPath;slot=1}
        }
        Start-Sleep -Milliseconds 400
    } while ([DateTime]::UtcNow -lt $deadline)
    Save-Evidence 0 'judge-one-hit-left' $view
    if (!$judge.active -or $judge.health.dead -or $judge.health.hp -le 0 -or $judge.health.hp -gt $needleDamage) {
        throw 'Could not prepare the Last Judge for a single lethal needle hit.'
    }

    # Trigger the authored move at the chosen HP, after the native flame phase has swapped its attack object.
    $judgeFsm = Call-Side 0 'fsm.act' @{path=$bossPath;fsmName='Control';action='getVars'}
    if ($judgeFsm.variables.gameObjects.'Swing Attack' -cne 'Swing Attack Flame') {
        throw 'The Last Judge did not switch to its native flame swing.'
    }
    $null = Call-Side 0 'fsm.act' @{path=$bossPath;fsmName='Control';action='setState';state='Spin Antic'}
    $null = Wait-Arena 1 'guest-flame-spin-visible' {param($view) Has-FlameSpin $view} 5
    $null = Wait-Arena 0 'host-flame-spin-before-last-hit' {param($view)
        (Has-FlameSpin $view) -and $view.hero.canAttack
    } 2
    $null = Call-Side 0 'legacy' @{target='@combat-attack';argument=$bossPath;slot=1}
    $null = Wait-Arena 0 'host-native-death-handoff' {param($view)
        @($view.objects | Where-Object { $_.active -and $_.name -like 'Corpse Last Judge*' }).Count -eq 1
    } 3
    $handoff = Wait-Arena 1 'guest-native-death-handoff' {param($view)
        @($view.objects | Where-Object { $_.active -and $_.name -like 'Corpse Last Judge*' }).Count -eq 1
    } 5
    $guestEnding = $null
    foreach ($side in 0, 1) {
        $ending = Wait-Arena $side 'native-judge-defeated' {param($view)
            $view.playerData.defeatedLastJudge -and !$view.hero.dead -and
                @($view.objects | Where-Object { $_.active -and $_.name -like 'Corpse Last Judge*' }).Count -eq 1
        } 27
        if ($side -eq 1) { $guestEnding = $ending }
        $inventory = Call-Side $side 'legacy' @{target='@combat';slot=$side+1}
        Save-Evidence $side 'judge-death-inventory' $inventory
        $native = $inventory.nativeBosses | Where-Object id -eq 506
        if ($native.judgeDeathBlows -ne 1) { throw "Side $side did not play exactly one native Judge Final Blow." }
    }
    if (!$CombatOnly) {
        $exitSpecs = @(foreach ($side in 0, 1) {
            @{RunData=$case.Runs[$side].Data;Method='input.route';TimeoutSeconds=25;Params=@{scene=$arena;steps=@(
                @{ms=5000;keys=@('Right');stopWhen=@{sceneChanged=$true}}, @{ms=5000;keys=@('Right');stopWhen=@{sceneChanged=$true}}
            )}}
        })
        $exits = @(Invoke-RoomRpcParallel $exitSpecs)
        foreach ($side in 0, 1) {
            $exit = $exits[$side].data
            Save-Evidence $side 'native-citadel-exit' $exit
            if ($exit.scene -cnotin @($arena, 'Coral_10')) {
                throw "Unexpected exit on side ${side}: $($exit.scene)/$($exit.gate)."
            }
        }
        # Allow the full 28.5-second City Reveal video, act card and scene load.
        $arrivalSpecs = @(foreach ($side in 0, 1) {
            @{RunData=$case.Runs[$side].Data;Method='wait.until';TimeoutSeconds=60;Params=@{
                scene='Coral_10';ready=$true;heroCanInput=$true;timeoutMs=50000
            }}
        })
        $arrivals = @(Invoke-RoomRpcParallel $arrivalSpecs)
        foreach ($side in 0, 1) {
            $arrival = $arrivals[$side].data
            Save-Evidence $side 'native-cinematic-arrival' $arrival
            $act2 = Call-Side $side 'scene.query' @{
                playerDataFields=@('defeatedLastJudge','SeenLastJudgeGateOpen','visitedGrandGate','blackThreadWorld')
            }
            Save-Evidence $side 'act-2-playable' $act2
            if (!$arrival.matched -or $act2.scene -cne 'Coral_10' -or !$act2.hero.canInput -or
                !$act2.playerData.defeatedLastJudge -or !$act2.playerData.SeenLastJudgeGateOpen -or
                !$act2.playerData.visitedGrandGate -or $act2.playerData.blackThreadWorld) {
                throw "Side $side did not complete the native Grand Gate entrance into Act 2."
            }
        }
        Write-Host 'Both clients reached playable Act 2 through the native Grand Gate scene.'
    }
    Assert-NoSpin $handoff 'guest native death handoff'
    Assert-NoSpin $guestEnding 'guest native death settlement'
    Write-Host "Both clients completed one native Judge death and the guest flame arc was cleared. $($case.CaseDirs -join ', ')"
} finally {
    Stop-RoomTestClients $started
}

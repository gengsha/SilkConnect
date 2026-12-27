[CmdletBinding()]
param(
    [string]$HostProfile = 'native-bell-a',
    [string]$GuestProfile = 'native-bell-b',
    [int]$Port = 28560,
    [switch]$UsePrebuilt,
    [switch]$ChallengeRecoveryOnly,
    [switch]$VerifyStunFlash
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')

$arena = 'Memory_Ant_Queen'
$returnScene = 'Ant_Queen'
$bossName = 'Hunter Queen Boss'
$introSingerName = 'Audio Loop Carmelita Singing'
$profiles = @($HostProfile, $GuestProfile)
$fixtures = @((Join-Path $PSScriptRoot '../artifacts/fixtures/host-default.dat'),
              (Join-Path $PSScriptRoot '../artifacts/fixtures/guest-default.dat'))
$fixture = @{
    abilities = @{ Needolin = $true; 'Elegy of the Deep' = $true; 'Beastling Call' = $false }
    cheats = @{ invincible = $true }
    stats = @{ needleUpgrades = 4 }
    playerFlags = @{ blackThreadWorld = $true }
}
$started = [Collections.Generic.List[string]]::new()
$arenaQuery = @{
    rootName = 'Boss Scene'
    nameRegex = '^(Boss Scene|Battle Scene|Challenge Region|Hunter Queen Boss|CamLock Boss|Audio Loop Carmelita Singing|Bone Hunter.*|Corpse Hunter Queen.*|spear)$'
    includeInactive = $true
    includeRenderers = $true
    playerDataFields = @('defeatedAntQueen')
    limit = 120
}
$slamQuery = @{
    rootName = 'Hunter_Queen_ground_spear_set(Clone)'
    nameRegex = '^spear$'
    includeInactive = $false
    includePersistent = $true
    includeRenderers = $true
    limit = 20
}
$endingQuery = $arenaQuery.Clone()
$endingQuery.Remove('rootName')
$endingQuery.rootNames = @('Boss Scene', 'Corpse Hunter Queen(Clone)', 'Memory Heart Death(Clone)')
$endingQuery.nameRegex = '^(Boss Scene|Battle Scene|Hunter Queen Boss|Corpse Hunter Queen.*|Memory Heart Death\(Clone\))$'
$endingQuery.includePersistent = $true
$endingQuery.includeRenderers = $false
$openingStates = @('Init', 'BG Dance', 'Challenge Pause', 'Battle Roar Antic', 'Battle Roar', 'Battle Roar End', 'Battle Dance',
                   'Launch In Antic', 'Launch In', 'Entry Pos', 'Enter L', 'Enter R', 'Entry Fall', 'Entry Land', 'Roar Antic', 'Roar', 'Battle Start')
$timeline = @([Collections.Generic.List[object]]::new(), [Collections.Generic.List[object]]::new())

function Save-Evidence([int]$side, [string]$label, $data) {
    $data | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath (Join-Path $case.CaseDirs[$side] "$label.json") -Encoding UTF8
}

function Invoke-Pair([string]$method, [hashtable]$parameters, [int]$seconds = 8) {
    (Invoke-RoomRpcParallel @(foreach ($side in 0, 1) {
        @{ RunData = $case.Runs[$side].Data; Method = $method; Params = $parameters; TimeoutSeconds = $seconds }
    })).data
}

function Test-SpikeVisible($spike) {
    $spike.active -and $spike.spriteRenderer.sprite -and @($spike.renderers | Where-Object {
        $_.enabled -and !$_.forceRenderingOff -and $_.isVisible -and $_.top -gt 19.6
    }).Count -gt 0
}

function Fsm-State($actor, [string]$fsmName) {
    ($actor.fsms | Where-Object name -ceq $fsmName | Select-Object -First 1).state
}

function Verify-ChallengeRecovery {
    $query = $arenaQuery.Clone()
    $query.includeRenderers = $false
    $query.playerDataFields = @('defeatedAntQueen', 'disablePause')

    # Give the host a lead within the authored opening, then leave both players without input.
    foreach ($side in 0, 1) {
        $challenge = Invoke-RoomRpc $case.Runs[$side].Data 'input.route' @{ scene = $arena; steps = @(
            @{ ms = 220; keys = @('Up') }, @{ ms = 100; keys = @() }
        ) } 8
        Save-Evidence $side 'challenge-input' $challenge.data
    }

    $guestLocked = $false
    $deadline = [DateTime]::UtcNow.AddSeconds(18)
    do {
        $pair = @(Invoke-Pair 'scene.query' $query)
        $guest = $pair[1]
        if (!$guestLocked -and $guest.hero.controlRelinquished -and !$guest.hero.canInput -and
            $guest.hero.animation.clip -cin @('Taunt Back', 'Taunt Straight Back')) {
            $guestLocked = $true
            Save-Evidence 1 'guest-locked-in-challenge' $guest
        }
        $ready = @(foreach ($view in $pair) {
            $battle = ($view.objects | Where-Object name -ceq 'Battle Scene' | Select-Object -First 1).battleScene
            $enemy = $view.objects | Where-Object { $_.path.Contains('/Wave 1[0]/') -and $_.active -and $_.health.hp -gt 0 } |
                Select-Object -First 1
            $view.scene -ceq $arena -and $battle.started -and $battle.currentWave -eq 0 -and $null -ne $enemy -and
                $view.hero.canInput -and $view.hero.canAttack -and !$view.hero.controlRelinquished -and !$view.playerData.disablePause
        })
        if ($ready.Count -eq 2 -and $ready[0] -and $ready[1]) { break }
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $deadline)
    foreach ($side in 0, 1) { Save-Evidence $side 'wave-one-challenge-check' $pair[$side] }
    if (!$guestLocked) { throw 'The guest never showed the native challenge control lock.' }
    if ($ready.Count -ne 2 -or !$ready[0] -or !$ready[1]) { throw 'Both players must regain control in the first wave.' }

    $log = $case.Runs[1].Data.liveBepInExLog
    $restored = Select-String -LiteralPath $log -SimpleMatch '[carmelita] guest challenge control restored' |
        Where-Object LineNumber -GT $case.LogOffsets[$log] | Select-Object -First 1
    if (!$restored) { throw 'The guest recovered without observing the shared battle control release.' }
    Save-Evidence 1 'guest-shared-battle-control-release' $restored.Line

    $move = Invoke-RoomRpc $case.Runs[1].Data 'input.route' @{ scene = $arena; steps = @(
        @{ ms = 275; keys = @('Right') }, @{ ms = 300; keys = @() }
    ) } 8
    Save-Evidence 1 'guest-after-challenge-move' $move.data
    if ($move.data.phase -ne 'finished' -or ($move.data.x - $move.data.trace[0].x) -le 1) {
        throw 'Guest did not move in response to normal input after the challenge.'
    }
    Write-Host "Carmelita shared battle released the guest's native challenge lock. Both clients can play wave one. $($case.CaseDirs -join ', ')"
}

function Test-StunFlash {
    $hostLog = $case.Runs[0].Data.liveBepInExLog
    $guestLog = $case.Runs[1].Data.liveBepInExLog
    $hostStart = @(Get-Content -LiteralPath $hostLog).Count
    $guestStart = @(Get-Content -LiteralPath $guestLog).Count
    # Trigger the native pooled flash once, before the test starts hitting the boss.
    $stun = Invoke-RoomRpc $case.Runs[0].Data 'fsm.act' @{
        rootName = 'Boss Scene'; name = $bossName; fsmName = 'Stun Control'; action = 'setState'; state = 'Stun'
    } 8
    Save-Evidence 0 'stun-flash-state' $stun

    $actor = [regex]::Escape($bossName)
    $flashDeadline = [DateTime]::UtcNow.AddSeconds(5)
    do {
        $sent = @(Select-String -LiteralPath $hostLog -Pattern "\[boss-cue\] stun flash send actor=$actor sequence=(\d+)" |
            Where-Object { $_.LineNumber -gt $hostStart })
        $replayed = @(Select-String -LiteralPath $guestLog -Pattern "\[boss-cue\] stun flash replay actor=$actor sequence=(\d+) active=True renderer=True" |
            Where-Object { $_.LineNumber -gt $guestStart })
        if ($sent.Count -gt 0 -and $replayed.Count -gt 0) { break }
        Start-Sleep -Milliseconds 75
    } while ([DateTime]::UtcNow -lt $flashDeadline)
    Save-Evidence 0 'stun-flash-send' @{ lines = @($sent | ForEach-Object Line) }
    Save-Evidence 1 'stun-flash-replay' @{ lines = @($replayed | ForEach-Object Line) }
    return ($sent.Count -eq 1 -and $replayed.Count -eq 1 -and
        $sent[0].Matches[0].Groups[1].Value -ceq $replayed[0].Matches[0].Groups[1].Value)
}

function Test-CarmelitaEnding($view, $corpse) {
    if (!$view.playerData.defeatedAntQueen) { return $false }
    if ($view.scene -ceq $returnScene -and $view.ready -and !$view.inTransition -and $view.hero.canInput) { return $true }

    # The native Heart Death sequence can wait for the player to advance its dialogue.
    $memoryEnding = $view.objects | Where-Object { $_.active -and $_.name -ceq 'Memory Heart Death(Clone)' } | Select-Object -First 1
    return ($view.scene -ceq $arena -and $view.hero.controlRelinquished -and
        $corpse.active -and (Fsm-State $corpse 'Death') -ceq 'Heart Death' -and $null -ne $memoryEnding)
}

try {
    $case = Initialize-RoomTestCase $profiles $fixtures $Port 'native-carmelita' $fixture $false $started -SkipBuild ([bool]$UsePrebuilt) -SequentialJoin $true
    foreach ($side in 0, 1) {
        # Use the same TransitionPoint and Wake Up FSM as the memory entrance.
        $entry = Invoke-RoomRpc $case.Runs[$side].Data 'legacy' @{ target = $arena; argument = 'door_wakeInMemory'; slot = $side + 1 } 40
        Save-Evidence $side 'native-entry' $entry
    }
    $arrival = @(Invoke-Pair 'wait.until' @{
        timeoutMs = 15000; scene = $arena; ready = $true; connected = $true; roomReady = $true; heroCanInput = $true
        fsm = @{ name = 'door_wakeInMemory'; fsmName = 'Wake Up'; state = 'End'; includeInactive = $true }
    } 20)
    foreach ($side in 0, 1) {
        Save-Evidence $side 'awake-in-memory' $arrival[$side]
        if (!$arrival[$side].matched) { throw "Client $side did not finish the native memory entrance. Evidence $($case.CaseDirs[$side])" }
    }
    $before = @(Invoke-Pair 'scene.query' $arenaQuery)
    foreach ($side in 0, 1) {
        Save-Evidence $side 'before-challenge' $before[$side]
        if ($before[$side].playerData.defeatedAntQueen) { throw "Client $side has a defeated Carmelita in the test fixture." }
    }

    foreach ($side in 0, 1) {
        $placement = Invoke-RoomRpc $case.Runs[$side].Data 'legacy' @{ target = '@combat-approach-carmelita'; slot = $side + 1 } 8
        Save-Evidence $side 'approach-placement' $placement
        if ($null -eq $placement.data.x -or $placement.data.x -lt 138 -or $placement.data.x -gt 140) {
            throw "Client $side could not stage outside the native challenge region. Evidence $($case.CaseDirs[$side])"
        }
    }
    $landed = @(Invoke-Pair 'wait.until' @{
        scene = $arena; heroOnGround = $true; heroCanInput = $true; heroXMin = 138; heroXMax = 140; timeoutMs = 4500
    })
    foreach ($side in 0, 1) {
        Save-Evidence $side 'approach-landed' $landed[$side]
        if (!$landed[$side].matched) { throw "Client $side did not land outside the challenge region. Evidence $($case.CaseDirs[$side])" }
    }
    # Walk into the original floor trigger, which spans approximately x=141.92-153.07.
    $routes = @(Invoke-Pair 'input.route' @{ scene = $arena; steps = @(
        @{ ms = 1600; keys = @('Right'); stopWhen = @{ xGte = 146 } },
        @{ ms = 450; keys = @() }
    ) } 22)
    $atChallenge = @(Invoke-Pair 'scene.query' $arenaQuery)
    foreach ($side in 0, 1) {
        Save-Evidence $side 'approach-route' $routes[$side]
        Save-Evidence $side 'at-challenge' $atChallenge[$side]
    }
    foreach ($side in 0, 1) {
        $region = $atChallenge[$side].objects | Where-Object name -ceq 'Challenge Region' | Select-Object -First 1
        if ($routes[$side].phase -ne 'finished' -or (Fsm-State $region 'Challenge') -cne 'In Region') {
            throw "Client $side did not reach the native challenge region. Evidence $($case.CaseDirs[$side])"
        }
    }
    foreach ($side in 0, 1) {
        $introSinger = $atChallenge[$side].objects | Where-Object name -ceq $introSingerName | Select-Object -First 1
        if (!$introSinger.active -or (Fsm-State $introSinger 'Control') -cne 'State 1') {
            throw "Client $side did not have the native entry singing source active before the challenge. Evidence $($case.CaseDirs[$side])"
        }
    }
    if ($ChallengeRecoveryOnly) { Verify-ChallengeRecovery; return }

    $challenge = @(Invoke-Pair 'input.route' @{ scene = $arena; steps = @(
        @{ ms = 220; keys = @('Up') }, @{ ms = 600; keys = @() }
    ) })
    foreach ($side in 0, 1) { Save-Evidence $side 'challenge-input' $challenge[$side] }

    $waves = @(@{}, @{})
    $bossFight = @($false, $false)
    $died = @($false, $false)
    $corpseSeen = @($false, $false)
    $finished = @($false, $false)
    $phaseRoars = @{}
    $guestPhaseRoars = @{}
    $guestMovementSampled = $false
    $guestMovementChecked = $false
    $shortSpikeSeen = @($false, $false)
    $grindSpikeSeen = @($false, $false)
    $chiefsForeground = $false
    $flyScaleMatched = $false
    $flyEntered = $false
    $slamProbeEnd = [DateTime]::MinValue
    $stunFlashVerified = $null
    $observeCorpse = $false
    $performanceStarted = $false
    $performanceSaved = $false
    $steadyBossQuery = $arenaQuery.Clone()
    $steadyBossQuery.nameRegex = '^(Boss Scene|Battle Scene|Hunter Queen Boss|CamLock Boss)$'
    $steadyBossQuery.includeRenderers = $false
    $nextStrike = [DateTime]::UtcNow
    $deadline = $nextStrike.AddSeconds(245)
    do {
        $query = if ($observeCorpse) { $endingQuery }
            elseif ($bossFight[0] -and $bossFight[1] -and $grindSpikeSeen[0] -and $grindSpikeSeen[1]) { $steadyBossQuery }
            else { $arenaQuery }
        $pair = @(Invoke-Pair 'scene.query' $query)
        $wavePair = @($null, $null)
        foreach ($side in 0, 1) {
            $view = $pair[$side]
            $boss = $view.objects | Where-Object name -ceq $bossName | Select-Object -First 1
            $bossState = Fsm-State $boss 'Control'
            $endState = Fsm-State ($view.objects | Where-Object name -ceq 'Boss Scene' | Select-Object -First 1) 'End Memory'
            $battle = ($view.objects | Where-Object name -ceq 'Battle Scene' | Select-Object -First 1).battleScene
            $wave = if ($battle.started -and !$battle.completed) { 1 + [int]$battle.currentWave }
            $waveActors = @($view.objects | Where-Object {
                $wave -in (1..4) -and $_.path -match "/Wave $wave\[0\]/" -and $_.active -and $_.health.hp -gt 0 -and !$_.health.dead
            })
            $wavePair[$side] = $waveActors
            $grind = $view.objects | Where-Object { $_.path -match '/Grind Spikes [LR]\[0\]/' -and (Test-SpikeVisible $_) } | Select-Object -First 1
            if ($grind -and !$grindSpikeSeen[$side]) {
                $grindSpikeSeen[$side] = $true
                Save-Evidence $side 'arena-spikes-visible' $view
            }
            if ($waveActors.Count -gt 0 -and !$waves[$side].ContainsKey($wave)) {
                $waves[$side][$wave] = $true
                Save-Evidence $side "wave-$wave" $view
                if ($wave -eq 1) {
                    $introSinger = $view.objects | Where-Object name -ceq $introSingerName | Select-Object -First 1
                    if ($null -eq $introSinger -or $introSinger.active) {
                        throw "Client $side did not retire the native entry singing source by wave one. Evidence $($case.CaseDirs[$side])"
                    }
                    Write-Host "Client $side retired the native entry singing source before wave one."
                }
                Write-Host "Client $side observed native wave $wave."
            }
            if ($side -eq 0) {
                $authorityBattle = $battle
                # Carmelita can start the next wave while an earlier actor is still alive.
                $authorityWaveActors = @($view.objects | Where-Object {
                    $_.path -match '/Wave ([1-4])\[0\]/' -and [int]$Matches[1] -le $wave -and $_.active -and
                    $_.health.hp -gt 0 -and !$_.health.dead
                })
            }
            $hurtbox = @($boss.colliders | Where-Object { $_.active -and !$_.trigger }).Count -gt 0
            $camera = $view.objects | Where-Object name -ceq 'CamLock Boss' | Select-Object -First 1
            $foreground = $boss.layer -eq 11 -and $null -ne $boss.z -and [Math]::Abs($boss.z) -lt 0.25
            if ($battle.completed -and $view.scene -ceq $arena -and $camera.active -and $boss.active -and $foreground -and
                $boss.health.hp -gt 0 -and $hurtbox -and
                $view.hero.canAttack -and ($side -eq 1 -or $bossState -cnotin $openingStates)) {
                if (!$bossFight[$side]) { Save-Evidence $side 'boss-fighting' $view; $bossFight[$side] = $true }
            }
            if ($side -eq 0 -and $bossState -cin @('P2 Roar', 'P3 Roar')) {
                if (!$phaseRoars.ContainsKey($bossState)) { Save-Evidence $side $bossState $view }
                $phaseRoars[$bossState] = $true
            }
            if ($side -eq 0 -and $bossFight[0] -and $boss.health.hp -le 63) { $observeCorpse = $true }
            if ($side -eq 1 -and $pair[0].scene -ceq $arena -and $boss.spriteAnimation.clip -ceq 'Roar') {
                $authorityBoss = $pair[0].objects | Where-Object name -ceq $bossName | Select-Object -First 1
                $authorityPhase = Fsm-State $authorityBoss 'Control'
                if ($authorityPhase -cin @('P2 Roar', 'P3 Roar') -and !$guestPhaseRoars.ContainsKey($authorityPhase)) {
                    $guestPhaseRoars[$authorityPhase] = $true
                    Save-Evidence $side $authorityPhase $view
                }
            }
            $corpse = $view.objects | Where-Object { $_.active -and $_.name -like 'Corpse Hunter Queen*' } | Select-Object -First 1
            if ($corpse -and !$corpseSeen[$side]) {
                $corpseSeen[$side] = $true
                Save-Evidence $side 'death-corpse' $view
            }
            if ($view.playerData.defeatedAntQueen) { $died[$side] = $true }
            if (!$finished[$side] -and (Test-CarmelitaEnding $view $corpse)) {
                Save-Evidence $side 'aftermath-complete' $view
                $finished[$side] = $true
            }
            $timeline[$side].Add([pscustomobject]@{
                ts = $view.ts; scene = $view.scene; phase = $bossState; endMemory = $endState
                battle = $battle; corpse = $corpse | Select-Object name, active, fsms, spriteAnimation
                boss = $boss | Select-Object active, health, x, y, z, layer, spriteAnimation
                enemies = @($waveActors | Select-Object path, health, x, y, z, layer, worldScale, spriteScale, spriteAnimation)
                defeated = $view.playerData.defeatedAntQueen; hero = $view.hero; cameraLocked = $camera.active
            })
        }
        if ($performanceStarted -and !$performanceSaved -and $corpseSeen[0] -and $corpseSeen[1]) {
            $frames = @(Invoke-Pair 'debug.motion' @{ stop = $true } 20)
            foreach ($side in 0, 1) {
                Copy-Item -LiteralPath $frames[$side].path -Destination (Join-Path $case.CaseDirs[$side] 'boss-frames.json')
            }
            $performanceSaved = $true
        }
        if ($finished[0] -and $finished[1]) { break }

        if (!$guestMovementSampled -and $waves[1].ContainsKey(1) -and $pair[1].hero.canInput -and !$pair[1].hero.controlRelinquished) {
            $move = Invoke-RoomRpc $case.Runs[1].Data 'input.route' @{ scene = $arena; steps = @(
                @{ ms = 275; keys = @('Right') }, @{ ms = 300; keys = @() }
            ) } 8
            Save-Evidence 1 'guest-after-challenge-move' $move
            $hostPose = Invoke-RoomRpc $case.Runs[0].Data 'legacy' @{ target = '@room-pose'; slot = 1 } 8
            Save-Evidence 0 'host-sees-guest' $hostPose
            $guestMovementChecked = $move.data.phase -eq 'finished' -and ($move.data.x - $move.data.trace[0].x) -gt 1 -and
                @($hostPose.data.teammates | Where-Object { [Math]::Abs($_.x - $move.data.x) -lt 1.5 }).Count -gt 0
            $guestMovementSampled = $true
            if (!$guestMovementChecked) { Write-Warning 'Guest move or host avatar tracking after challenge did not match.' }
        }
        $flyA = $wavePair[0] | Where-Object name -CEQ 'Bone Hunter Fly' | Select-Object -First 1
        $flyB = $wavePair[1] | Where-Object name -CEQ 'Bone Hunter Fly' | Select-Object -First 1
        if ($flyA -and [Math]::Abs($flyA.z) -gt 5) { $flyEntered = $true }
        if (!$flyScaleMatched -and $flyA -and $flyB -and [Math]::Abs($flyA.z) -lt 1 -and
            [Math]::Abs($flyA.z - $flyB.z) -lt 0.2 -and $flyA.worldScale -and $flyB.worldScale -and
            $flyA.spriteScale -and $flyB.spriteScale) {
            $scaleDifferences = @(foreach ($axis in 0..2) {
                [Math]::Abs([Math]::Abs($flyA.worldScale[$axis]) - [Math]::Abs($flyB.worldScale[$axis]))
                [Math]::Abs([Math]::Abs($flyA.spriteScale[$axis]) - [Math]::Abs($flyB.spriteScale[$axis]))
            })
            $flyScaleMatched = @($scaleDifferences | Where-Object { $_ -gt 0.03 }).Count -eq 0
            if ($flyScaleMatched) { Save-Evidence 0 'wave-2-fly-matched' @($flyA, $flyB) }
        }
        if (!$chiefsForeground -and [int]$authorityBattle.currentWave -eq 3 -and !$authorityBattle.completed) {
            $chiefs = @(foreach ($chief in $wavePair[0] | Where-Object name -Like 'Bone Hunter Fly Chief*') {
                $remote = $wavePair[1] | Where-Object path -CEQ $chief.path | Select-Object -First 1
                if ($chief.layer -eq 11 -and $remote.layer -eq 11 -and [Math]::Abs($chief.z) -lt 1 -and
                    [Math]::Abs($chief.z - $remote.z) -lt 0.2) { @{ host = $chief; guest = $remote } }
            })
            $chiefsForeground = $chiefs.Count -eq 2
            if ($chiefsForeground) { Save-Evidence 0 'wave-4-chiefs-foreground' $chiefs }
        }

        $authority = $pair[0]
        if ($bossFight[0] -and $bossFight[1] -and $slamProbeEnd -eq [DateTime]::MinValue) {
            $null = Invoke-Pair 'debug.motion' @{ seconds = 120; frameCounters = $true }
            $performanceStarted = $true
            # Exercise the native slam once at full health so RNG cannot skip the pooled attack.
            $slam = Invoke-RoomRpc $case.Runs[0].Data 'fsm.act' @{
                rootName = 'Boss Scene'; name = $bossName; fsmName = 'Control'; action = 'setState'; state = 'Spear Slam'
            } 8
            Save-Evidence 0 'native-spear-slam' $slam
            $slamProbeEnd = [DateTime]::UtcNow.AddSeconds(4)
        }
        if ([DateTime]::UtcNow -lt $slamProbeEnd -and (!$shortSpikeSeen[0] -or !$shortSpikeSeen[1])) {
            $spikes = @(Invoke-Pair 'scene.query' $slamQuery)
            foreach ($side in 0, 1) {
                if (!$shortSpikeSeen[$side] -and @($spikes[$side].objects | Where-Object { Test-SpikeVisible $_ }).Count -gt 0) {
                    $shortSpikeSeen[$side] = $true
                    Save-Evidence $side 'short-spikes-visible' $spikes[$side]
                }
            }
        }
        if ($VerifyStunFlash -and $null -eq $stunFlashVerified -and
            $slamProbeEnd -ne [DateTime]::MinValue -and [DateTime]::UtcNow -ge $slamProbeEnd) {
            $stunFlashVerified = Test-StunFlash
            if ($stunFlashVerified) {
                Write-Host 'Verified the guest replayed Carmelita native Stun Effect with its renderer enabled.'
            }
            # Resample the boss after the forced state before continuing with strikes.
            continue
        }
        if ($authority.scene -ceq $arena -and $authority.hero.canAttack -and !$died[0] -and [DateTime]::UtcNow -ge $nextStrike) {
            $targets = if ($authorityBattle.completed -and $bossFight[0]) {
                $authority.objects | Where-Object name -ceq $bossName
            } else { $authorityWaveActors }
            $target = $targets | Where-Object {
                $_.active -and $_.health.hp -gt 0 -and !$_.health.dead -and !$_.health.invincible
            } | Select-Object -First 1
            if ($target -and
                ($target.name -cne 'Bone Hunter Fly' -or $flyScaleMatched) -and
                ($target.name -cnotlike 'Bone Hunter Fly Chief*' -or $chiefsForeground) -and
                [DateTime]::UtcNow -ge $slamProbeEnd) {
                $null = Invoke-RoomRpc $case.Runs[0].Data 'legacy' @{ target = '@combat-attack'; argument = $target.path; slot = 1 } 5
                $nextStrike = [DateTime]::UtcNow.AddMilliseconds(550)
            }
        }
        Start-Sleep -Milliseconds 125
    } while ([DateTime]::UtcNow -lt $deadline)

    if (!$flyEntered -or !$flyScaleMatched) { throw "Wave 2 fly did not show its native entrance depth and matching settled depth/scale. Entered=$flyEntered matched=$flyScaleMatched." }
    if (!$chiefsForeground) { throw 'Both wave 4 chiefs did not reach the foreground on both clients.' }
    foreach ($side in 0, 1) {
        if (!$shortSpikeSeen[$side] -or !$grindSpikeSeen[$side]) {
            throw "Missing visible spikes on client $side. Short=$($shortSpikeSeen[$side]) full-arena=$($grindSpikeSeen[$side])."
        }
        if (!$finished[$side] -or !$bossFight[$side] -or !$corpseSeen[$side] -or $waves[$side].Count -ne 4) {
            throw "Client $side did not complete Carmelita: waves=$($waves[$side].Count)/4 fight=$($bossFight[$side]) corpse=$($corpseSeen[$side]) defeated=$($died[$side]) endingReached=$($finished[$side]). Evidence $($case.CaseDirs[$side])"
        }
    }
    if (!$guestMovementChecked) { throw "Guest movement and host avatar tracking were not verified after the challenge." }
    if ($phaseRoars.Count -ne 2 -or $guestPhaseRoars.Count -ne 2) {
        throw "Both phase roars were not sampled on both clients. Host=$($phaseRoars.Count) Guest=$($guestPhaseRoars.Count)."
    }
    $guestLog = $case.Runs[1].Data.liveBepInExLog
    foreach ($side in 0, 1) {
        $logPath = $case.Runs[$side].Data.liveBepInExLog
        $npcBindings = @(Select-String -LiteralPath $logPath -Pattern '\[world-combat\] bind .*Corpse Hunter Queen\(Clone\)\[\d+\]/NPC\[' |
            Where-Object LineNumber -GT $case.LogOffsets[$logPath])
        if ($npcBindings.Count) { throw "Client $side bound the local aftermath NPC as a combat enemy." }
    }
    $waveCorpses = @(Select-String -LiteralPath $guestLog -Pattern '\[combat\] corpse\.frame encounter=131 entity=(\d+) body=Corpse Bone Hunter.* renderer=True flying=(\d+)' |
        Where-Object LineNumber -GT $case.LogOffsets[$guestLog])
    Save-Evidence 1 'wave-corpses' @($waveCorpses | ForEach-Object Line)
    if ($waveCorpses.Count -ne 7) { throw "Guest rendered $($waveCorpses.Count)/7 native wave corpses." }
    foreach ($id in 1..7) {
        $body = @($waveCorpses | Where-Object { [int]$_.Matches[0].Groups[1].Value -eq $id })
        # The first five have two authored chunks each; the two chiefs are single bodies.
        if ($body.Count -ne 1 -or ($id -le 5 -and [int]$body[0].Matches[0].Groups[2].Value -lt 2)) {
            throw "Guest wave enemy $id did not render its native body and flying chunks once."
        }
    }
    if ($VerifyStunFlash -and !$stunFlashVerified) {
        throw "Guest did not replay one matching Carmelita native stun flash with its renderer enabled. Evidence $($case.CaseDirs -join ', ')"
    }
    Write-Host "Both clients saw all four waves and Carmelita's fight, recorded defeat, and reached the native memory ending. Evidence $($case.CaseDirs -join ', ')"
} finally {
    try {
        if ($case) {
            foreach ($side in 0, 1) {
                if ($timeline[$side].Count) { Save-Evidence $side 'combat-timeline' $timeline[$side] }
            }
        }
    } finally {
        Stop-RoomTestClients $started
    }
}

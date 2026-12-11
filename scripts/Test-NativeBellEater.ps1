[CmdletBinding()]
param(
    [string]$HostProfile = 'native-bell-a',
    [string]$GuestProfile = 'native-bell-b',
    [int]$Port = 28559,
    [switch]$UsePrebuilt,
    [switch]$IntroPerformance
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')

$arena = 'Bellway_Centipede_Arena'
$profiles = @($HostProfile, $GuestProfile)
$fixtures = @((Join-Path $PSScriptRoot '../artifacts/fixtures/host-default.dat'),
              (Join-Path $PSScriptRoot '../artifacts/fixtures/guest-default.dat'))
$fixture = @{
    abilities = @{ 'Beastling Call' = $false }
    cheats = @{ invincible = $true }
    stats = @{ needleUpgrades = 4 }
    playerFlags = @{ blackThreadWorld = $true }
}
$started = [Collections.Generic.List[string]]::new()
$query = @{
    nameRegex = '^(Centipede Control|Giant Centipede (Head|Butt)|Bell Beast DefeatedCentipede NPC|BodyWall [LR]|CamLock Wide|Bellbeast Jump Attack|Pt Dig|DropBell [1-5])$'
    includeInactive = $true
    playerDataFields = @('UnlockedFastTravelTeleport')
    limit = 100
}
$combatStates = @('P1', 'P2', 'Set P3', 'Can Die')
$deathStates = @('Wait For Both Left', 'Death Pause', 'Death Head Antic', 'Death Head Up',
                 'Death Head Roar', 'Bellbeast Jumps In', 'Bell Beast Connect', 'Yank Wall L',
                 'Shake Sequence', 'Spit Head Out')

function Save-Evidence([int]$side, [string]$label, $data) {
    $data | ConvertTo-Json -Depth 16 | Set-Content -LiteralPath (Join-Path $case.CaseDirs[$side] "$label.json") -Encoding UTF8
}

function Control-State($snapshot, [string]$name) {
    $actor = $snapshot.objects | Where-Object name -ceq $name | Select-Object -First 1
    ($actor.fsms | Where-Object name -ceq 'Control' | Select-Object -First 1).state
}

$samples = @([Collections.Generic.List[object]]::new(), [Collections.Generic.List[object]]::new())
$lastSnapshots = @($null, $null)
try {
    $case = Initialize-RoomTestCase $profiles $fixtures $Port 'native-bell-eater' $fixture $false $started -SkipBuild ([bool]$UsePrebuilt)
    foreach ($side in 0, 1) {
        $entry = Invoke-RoomRpc $case.Runs[$side].Data 'legacy' @{ target = $arena; argument = 'top1'; slot = $side + 1 } 40
        Save-Evidence $side 'entry' $entry
        $arrival = (Invoke-RoomRpc $case.Runs[$side].Data 'scene.query' $query).data
        Save-Evidence $side 'arrival' $arrival
        if ($arrival.scene -cne $arena -or !$arrival.ready -or (Control-State $arrival 'Centipede Control') -cne 'Dormant') {
            throw "Client $side did not load the dormant Bell Eater at top1. Evidence $($case.CaseDirs[$side])"
        }
    }

    if ($IntroPerformance) {
        foreach ($side in 0, 1) {
            $run = $case.Runs[$side].Data
            $null = Invoke-RoomRpc $run 'debug.syncTrace' @{ enabled = $true }
            $capture = Invoke-RoomRpc $run 'debug.motion' @{ seconds = 35; frameCounters = $true }
            if (!$capture.data.started) { throw "Client $side did not start the intro frame capture." }
        }
    }

    # Approach the trigger from top1. The recorded ground route stopped near x=139,
    # so use a short rightward jump for the last part of the approach.
    $routes = Invoke-RoomRpcParallel @(foreach ($side in 0, 1) {
        @{
            RunData = $case.Runs[$side].Data; Method = 'input.route'; TimeoutSeconds = 24
            Params = @{ scene = $arena; steps = @(
                @{ ms = 5000; keys = @('Right'); stopWhen = @{ xGte = 138 } },
                @{ ms = 5000; keys = @('Right'); stopWhen = @{ xGte = 138 } },
                @{ ms = 550; keys = @('Right', 'Jump'); stopWhen = @{ xGte = 142 } },
                @{ ms = 3000; keys = @('Right'); stopWhen = @{ xGte = 142 } }
            ) }
        }
    })
    foreach ($side in 0, 1) {
        Save-Evidence $side 'arena-route' $routes[$side]
        if ($routes[$side].data.scene -cne $arena -or $routes[$side].data.phase -ne 'finished') {
            throw "Client $side did not finish the native approach. Evidence $($case.CaseDirs[$side])"
        }
    }

    # The native trigger overlaps the hero collider before the hero's center reaches
    # its edge. Check the controller's combat state instead of a center-x threshold.
    $battleStarts = Invoke-RoomRpcParallel @(foreach ($side in 0, 1) {
        @{
            RunData = $case.Runs[$side].Data; Method = 'wait.until'; TimeoutSeconds = 20
            Params = @{
                timeoutMs = 15000; scene = $arena; connected = $true; roomReady = $true
                fsm = @{ rootName = 'Boss Scene'; name = 'Centipede Control'; fsmName = 'Control'; state = 'P1' }
            }
        }
    })
    foreach ($side in 0, 1) {
        Save-Evidence $side 'battle-start' $battleStarts[$side]
        if (!$battleStarts[$side].data.matched) {
            throw "Client $side did not reach native phase P1. Evidence $($case.CaseDirs[$side])"
        }
    }

    if ($IntroPerformance) {
        $frames = Invoke-RoomRpcParallel @(foreach ($side in 0, 1) {
            @{ RunData = $case.Runs[$side].Data; Method = 'debug.motion'; Params = @{ stop = $true }; TimeoutSeconds = 20 }
        })
        $traces = Invoke-RoomRpcParallel @(foreach ($side in 0, 1) {
            @{ RunData = $case.Runs[$side].Data; Method = 'debug.syncTrace'; Params = @{ export = $true }; TimeoutSeconds = 20 }
        })
        foreach ($side in 0, 1) {
            $framePath = Join-Path $case.CaseDirs[$side] 'intro-frames.json'
            Copy-Item -LiteralPath $frames[$side].data.path -Destination $framePath
            Copy-Item -LiteralPath $traces[$side].data.path -Destination (Join-Path $case.CaseDirs[$side] 'intro-sync.csv')
            $frameData = Get-Content -Raw -LiteralPath $framePath | ConvertFrom-Json
            if ($frameData.frameTimes.Count -lt 100 -or $frameData.frameTimes.Count -ne $frameData.frameCounters.rows.Count) {
                throw "Client $side did not capture complete intro frame samples. Evidence $framePath"
            }
        }
        Write-Host "Both clients reached P1 with intro performance traces. Evidence $($case.CaseDirs -join ', ')"
        return
    }

    $deathSeen = @($false, $false)
    $presentationSeen = @(@{}, @{})
    $fallingBellNames = @(@{}, @{})
    $finished = @($false, $false)
    $strikeCount = 0
    $nextStrike = [DateTime]::UtcNow
    $deadline = $nextStrike.AddSeconds(120)
    do {
        $observations = Invoke-RoomRpcParallel @(foreach ($side in 0, 1) {
            @{ RunData = $case.Runs[$side].Data; Method = 'scene.query'; Params = $query; TimeoutSeconds = 4 }
        })
        foreach ($side in 0, 1) {
            $snapshot = $observations[$side].data
            $lastSnapshots[$side] = $snapshot
            if ($snapshot.scene -cne $arena -or $snapshot.inTransition -or $snapshot.hero.dead -or $snapshot.playerData.UnlockedFastTravelTeleport) {
                throw "Client $side left the Bell Eater scenario before its death cutscene finished. Evidence $($case.CaseDirs[$side])"
            }
            $controller = Control-State $snapshot 'Centipede Control'
            $npc = $snapshot.objects | Where-Object name -ceq 'Bell Beast DefeatedCentipede NPC' | Select-Object -First 1
            $npcState = Control-State $snapshot 'Bell Beast DefeatedCentipede NPC'
            $wideCamera = $snapshot.objects | Where-Object name -ceq 'CamLock Wide' | Select-Object -First 1
            $walls = @($snapshot.objects | Where-Object name -cin @('BodyWall L', 'BodyWall R') | Select-Object name, x, y)
            $warnings = @($snapshot.objects | Where-Object {
                $_.name -ceq 'Pt Dig' -and $_.path -match '/Giant Centipede (Head|Butt)\[0\]/' -and $_.active -and $_.particles.count -gt 0
            })
            $bells = @(foreach ($bell in $snapshot.objects) {
                if ($bell.name -cnotmatch '^DropBell [1-5]$' -or !$bell.active) { continue }
                $bellState = ($bell.fsms | Where-Object name -ceq 'Control' | Select-Object -First 1).state
                if ($bellState -cin @('Antic', 'Air', 'Bounce Air')) {
                    [pscustomobject]@{
                        name = $bell.name; path = $bell.path; state = $bellState; x = $bell.x; y = $bell.y
                        rendered = $bell.spriteRenderer.enabled -and [bool]$bell.spriteRenderer.sprite
                        collision = [bool]($bell.colliders | Where-Object { $_.type -ceq 'CircleCollider2D' -and $_.active })
                    }
                }
            })
            $jump = $snapshot.objects | Where-Object name -ceq 'Bellbeast Jump Attack' | Select-Object -First 1
            if ($controller -ceq 'P2' -and $wideCamera.active) { $presentationSeen[$side]['wide'] = $true }
            if ($warnings.Count) { $presentationSeen[$side]['warning'] = $true }
            if ($controller -cin @('P2', 'Set P3', 'Can Die')) {
                foreach ($bell in $bells) {
                    if ($bell.state -ceq 'Air' -and $bell.rendered -and $bell.collision) {
                        $fallingBellNames[$side][$bell.name] = $true
                    }
                }
            }
            if ($controller -ceq 'Bellbeast Jumps In' -and $jump.active) { $presentationSeen[$side]['rescueJump'] = $true }
            $samples[$side].Add([pscustomobject]@{
                ts = $snapshot.ts; controller = $controller; npcState = $npcState; npcActive = $npc.active
                canInput = $snapshot.hero.canInput; strikes = $strikeCount
                actors = @($snapshot.objects | Where-Object health | Select-Object name, active, health, x, y, rotationZ, spriteAnimation)
                cameraWide = $wideCamera.active; walls = $walls; warnings = $warnings.path
                bells = $bells; rescueJump = $jump | Select-Object active, x, y, rotationZ, spriteAnimation
            })
            if ($controller -cin $deathStates) { $deathSeen[$side] = $true }
            # Bell Best Appear is terminal on the boss, but activating the NPC is its last action.
            if ($deathSeen[$side] -and $controller -ceq 'Bell Best Appear' -and
                $npc.active -and $npcState -cin @('Idle L', 'Idle R') -and $snapshot.hero.canInput) {
                if (!$finished[$side]) { Save-Evidence $side 'cutscene-complete' $snapshot }
                $finished[$side] = $true
            }
        }
        if ($finished[0] -and $finished[1]) { break }

        # Drive the live authority with real needle attacks. The native HP thresholds
        # and death events move the controller through its phases on their own.
        $hostScene = $lastSnapshots[0]
        if (!$deathSeen[0] -and $hostScene.hero.canAttack -and
            (Control-State $hostScene 'Centipede Control') -cin $combatStates -and [DateTime]::UtcNow -ge $nextStrike) {
            $target = $hostScene.objects | Where-Object {
                $_.name -cin @('Giant Centipede Head', 'Giant Centipede Butt') -and $_.active -and
                $_.health.hp -gt 0 -and !$_.health.dead -and !$_.health.invincible -and $_.y -gt 6
            } | Sort-Object { $_.health.hp } -Descending | Select-Object -First 1
            if ($target) {
                $null = Invoke-RoomRpc $case.Runs[0].Data 'legacy' @{ target = '@combat-attack'; argument = $target.path; slot = 1 } 5
                $strikeCount++
                $nextStrike = [DateTime]::UtcNow.AddMilliseconds(550)
            }
        }
        Start-Sleep -Milliseconds 120
    } while ([DateTime]::UtcNow -lt $deadline)

    if (!$finished[0] -or !$finished[1]) {
        $states = @($lastSnapshots | ForEach-Object { Control-State $_ 'Centipede Control' }) -join ', '
        throw "Bell Eater cutscene not complete on both clients. Host=$($finished[0]) Guest=$($finished[1]); controller states=$states; needle strikes=$strikeCount. Evidence $($case.CaseDirs -join ', ')"
    }
    foreach ($side in 0, 1) {
        $presentationSeen[$side]['fallingBellBarrage'] = $fallingBellNames[$side].Count -ge 2
        $missing = @('wide', 'warning', 'fallingBellBarrage', 'rescueJump' | Where-Object { !$presentationSeen[$side][$_] })
        if ($missing.Count) { throw "Client $side did not show $($missing -join ', '). Evidence $($case.CaseDirs[$side])" }
    }
    Write-Host "Both clients saw the phase-two bell barrage (Host=$($fallingBellNames[0].Count), Guest=$($fallingBellNames[1].Count)) and completed the Bell Eater death cutscene. Evidence $($case.CaseDirs -join ', ')"
} finally {
    try {
        if ($case) {
            foreach ($side in 0, 1) {
                Save-Evidence $side 'combat-timeline' $samples[$side]
                if ($lastSnapshots[$side]) { Save-Evidence $side 'last-state' $lastSnapshots[$side] }
            }
        }
    } finally {
        Stop-RoomTestClients $started
    }
}

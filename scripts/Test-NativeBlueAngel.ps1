[CmdletBinding()]
param(
    [string]$HostProfile = 'native-bell-a',
    [string]$GuestProfile = 'native-bell-b',
    [int]$Port = 28560,
    [switch]$VolleyOnly,
    # Without -VolleyOnly, resume guest attacks after the timed windows until both clients report defeat.
    [ValidateSet('512', '2048', 'Both')][string]$GcBudgetMiB,
    [string]$UdpCaptureDirectory
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
$profiles = @($HostProfile, $GuestProfile)
$fixtures = @((Join-Path $PSScriptRoot '../artifacts/fixtures/host-default.dat'),
    (Join-Path $PSScriptRoot '../artifacts/fixtures/guest-default.dat'))
$started = [Collections.Generic.List[string]]::new()
$scene = 'Bay_Cave_10'
$previousScene = 'Bay_Cave_12'
$bossPath = 'Boss Scene[0]/Blue Angel[0]'
$fixture = @{
    cheats = @{ invincible = $true }
    abilities = @{ 'Swift Step' = $true; 'Cling Grip' = $true; 'Faydown Cloak' = $true; 'Silk Soar' = $true }
    stats = @{ needleUpgrades = 4 }
    # Use the native rematch approach so the save does not require the Linecaster interaction.
    playerFlags = @{ encounteredBlueAngel = $true; defeatedBlueAngel = $false }
}

function Invoke-Side([int]$side, [string]$method, [hashtable]$parameters, [int]$timeout = 15) {
    (Invoke-RoomRpc $roomCase.Runs[$side].Data $method $parameters $timeout).data
}

function Save-Side([int]$side, [string]$label, $data) {
    $data | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath (Join-Path $roomCase.CaseDirs[$side] "$label.json") -Encoding UTF8
}

function Read-Arena([int]$side) {
    Invoke-Side $side 'scene.query' @{
        rootNames = @('Boss Scene', 'Corpse Blue Angel', 'Corpse Blue Angel(Clone)', 'Bubble', 'Pickup', 'right1')
        nameRegex = '^(?:Blue Angel|Blue Angel Bubble|Boss Scene|Surface Water Region Control|Drop Plat Control|Drop Plat [A-E]|battle_gate Angel|Pickup Return|Pickup|Corpse Blue Angel.*|right1)$'
        includeInactive = $true
        playerDataFields = @('defeatedBlueAngel')
        sceneBools = @(@{ scene = $scene; id = 'Pickup Return' })
    }
}

function Save-TelegraphEvidence([int]$side) {
    $view = Invoke-Side $side 'scene.query' @{
        includePersistent = $true; includeInactive = $false; includeRenderers = $true
        rootNames = @('BlueAngel Heatseeker(Clone)', 'BlueAngel Heatseeker Storm Variant(Clone)',
            'BlueAngel Heatseeker', 'BlueAngel Heatseeker Storm Variant')
        nameRegex = '^Antic Beam$'; limit = 24
    } 4
    $beams = @($view.objects | Where-Object {
        $_.active -and @($_.renderers | Where-Object { $_.enabled -and !$_.forceRenderingOff -and $_.isVisible }).Count
    })
    if (!$beams.Count) { return $false }
    Save-Side $side 'telegraph-renderers' $view
    if ($GcBudgetMiB) { return $true } # Keep the renderer assertion without the capture stall.
    try {
        $shot = Invoke-RoomRpc $roomCase.Runs[$side].Data 'screenshot' @{} 5
        $capturePath = [regex]::Match([string]$shot.reply, 'path="([^"]+)"').Groups[1].Value
        if ($capturePath -and (Test-Path -LiteralPath $capturePath -PathType Leaf)) {
            Copy-Item -LiteralPath $capturePath -Destination (Join-Path $roomCase.CaseDirs[$side] 'telegraph.png')
        }
    } catch {
        Write-Warning "Side $side telegraph screenshot failed: $($_.Exception.Message)"
    }
    return $true
}

function Read-Phase([int]$side) {
    $vars = (Invoke-Side $side 'fsm.act' @{ rootName = 'Boss Scene'; action = 'getVars'; path = $bossPath; fsmName = 'Control' }).variables
    if ($vars.bools.'Removed All Platforms') { return 5 }
    if ($vars.bools.P4) { return 4 }
    if ($vars.bools.P3) { return 3 }
    if ($vars.bools.P2) { return 2 }
    return 1
}

# Hold the fight at the verified volley phase. Both clients sample concurrently,
# without RPC polling, further scripted hits, screenshots or forced collections.
function Measure-VolleyGc([int]$budget, [int]$phase) {
    $label = "gc-$budget"
    $samples = [Collections.Generic.List[object]]::new()
    $specs = @(foreach ($index in 0, 1) {
        @{ RunData = $roomCase.Runs[$index].Data; Method = 'debug.motion'
            Params = @{ seconds = 120; frameCounters = $true; gcBudgetMiB = $budget } }
    })
    $receipts = @()
    try {
        $begin = @(Invoke-RoomRpcParallel $specs)
        if ($begin.Count -ne 2 -or !$begin[0].data.started -or !$begin[1].data.started) {
            throw "Both clients must start $label."
        }
        Write-Host "Recording $label for 120 seconds in phase $phase."
        $clock = [Diagnostics.Stopwatch]::StartNew()
        do {
            $sample = [ordered]@{ utc = [DateTime]::UtcNow.ToString('O') }
            foreach ($index in 0, 1) {
                $runData = $roomCase.Runs[$index].Data
                $clientProcess = Get-Process -Id $runData.pid -ErrorAction Stop
                $sample["$($runData.runtimeSlot)PrivateBytes"] = $clientProcess.PrivateMemorySize64
                $sample["$($runData.runtimeSlot)WorkingSetBytes"] = $clientProcess.WorkingSet64
            }
            $samples.Add([pscustomobject]$sample)
            Start-Sleep -Milliseconds 1000
        } while ($clock.Elapsed.TotalSeconds -lt 120)
    } finally {
        foreach ($spec in $specs) { $spec.Params = @{ stop = $true }; $spec.TimeoutSeconds = 40 }
        $receipts = @(Invoke-RoomRpcParallel $specs)
        $samples | Export-Csv -LiteralPath (Join-Path $roomCase.CaseDirs[0] "$label-memory.csv") -NoTypeInformation -Encoding UTF8
        foreach ($index in 0, 1) {
            $result = $receipts[$index].data
            if ($result.path) {
                Copy-Item -LiteralPath $result.path -Destination (Join-Path $roomCase.CaseDirs[$index] "$label-frames.json")
                Save-Side $index "$label-receipt" $result
            }
        }
    }
    foreach ($index in 0, 1) {
        $result = $receipts[$index].data
        if (!$result.path -or $result.gcBudgetMiB -ne $budget -or $result.sampleSeconds -lt 119 -or
            $result.sampleSeconds -gt 121 -or $result.endedBy -notin @('time-limit', 'saved')) {
            throw "Side $index incomplete $label sample ($($result.sampleSeconds) seconds, $($result.endedBy))."
        }
        $null = Invoke-Side $index 'wait.until' @{ timeoutMs = 3000; connected = $true; roomReady = $true; scene = $scene } 6
        $arena = Read-Arena $index
        Save-Side $index "$label-arena" $arena
        if ($arena.playerData.defeatedBlueAngel -or (Read-Phase $index) -ne $phase) {
            throw "Side $index changed encounter phase during $label."
        }
        Write-Host "Side $index $label completed in $($result.sampleSeconds) recorded seconds."
    }
}

function Wait-NativeIntro([int]$side) {
    # wait.until's FSM selector walks the full scene hierarchy every frame.
    $introDeadline = [DateTime]::UtcNow.AddSeconds(20)
    do {
        $current = Invoke-Side $side 'scene.query' @{ rootName = 'Boss Scene'; nameRegex = '^Boss Scene$'; limit = 1 }
        $intro = $current.objects.fsms | Where-Object name -CEQ 'Intro Sequence'
        if ($intro.state -ceq 'Boss Entry' -and $current.hero.canAttack -and !$current.hero.controlRelinquished) {
            Save-Side $side 'arena-start' (Read-Arena $side)
            return
        }
        Start-Sleep -Milliseconds 500
    } while ([DateTime]::UtcNow -lt $introDeadline)
    Save-Side $side 'arena-start-timeout' (Read-Arena $side)
    throw "Side $side did not recover attack control after the native intro (state=$($intro.state), animation=$($current.hero.animation.clip), relinquished=$($current.hero.controlRelinquished))."
}

$wire = $null
$joinPorts = @($Port, $Port)
try {
    if ($UdpCaptureDirectory) {
        . (Join-Path $PSScriptRoot 'udp-budget/UdpBudgetHelpers.ps1')
        $wire = Start-UdpScenarioCapture $UdpCaptureDirectory $Port 0 0 0 410581
        $joinPorts = $wire.Ports
    }
    $roomCase = Initialize-RoomTestCase $profiles $fixtures $Port 'native-blue-angel' $fixture $false $started `
        -SkipBuild $true -SequentialJoin $true -JoinPorts $joinPorts
    for ($side = 0; $side -lt 2; $side++) {
        $run = $roomCase.Runs[$side].Data
        Write-Host "$($profiles[$side]) game=$($run.gameVersion) steam=$($run.steamBuild) plugin=$($run.pluginSha256) harness=$($run.testHarnessSha256)"
        if ($run.gameVersion -cne '1.1.33339' -or [string]$run.steamBuild -cne '27278562') { throw 'DLC runtime identity mismatch.' }
        $staged = Invoke-Side $side 'legacy' @{ target = $previousScene; argument = 'left2'; slot = $side + 1 } 40
        Save-Side $side 'previous-room' $staged
        $route = Invoke-Side $side 'input.route' @{ scene = $previousScene; steps = @(
            @{ ms = 290; keys = @('Right') }, @{ ms = 2500; keys = @('Left') }
        ) }
        Save-Side $side 'native-entry' $route
        if ($route.scene -cne $scene -or $route.gate -cne 'right1') { throw "Side $side did not enter $scene/right1 through Bay_Cave_12/left2." }
    }

    $trace = Invoke-Side 0 'debug.motion' @{ seconds = 60; frameCounters = $true }
    if (!$trace.started) { throw 'The host frame trace did not start.' }
    try {
        $positions = @(foreach ($side in 0, 1) {
            $position = Invoke-Side $side 'legacy' @{ target = '@combat-approach-blue-angel'; slot = $side + 1 }
            Save-Side $side 'near-arena-placement' $position
            $null = Invoke-Side $side 'wait.until' @{
                scene = $scene; timeoutMs = 3000; heroOnGround = $true; heroCanInput = $true
                heroXMin = $position.fightRangeEastX + 2; heroXMax = $position.x + 1
                heroYMin = $position.floorY; heroYMax = $position.y + 1
            } 6
            $position
        })
        foreach ($side in 0, 1) {
            $route = Invoke-Side $side 'input.route' @{ scene = $scene; steps = @(
                @{ ms = 1800; keys = @('Left'); stopWhen = @{ xLte = $positions[$side].fightRangeEastX - 1 } }
            ) } 8
            Save-Side $side 'native-approach' $route
        }
        foreach ($side in 0, 1) { Wait-NativeIntro $side }
    } finally {
        $trace = Invoke-Side 0 'debug.motion' @{ stop = $true }
        if ($trace.path) {
            Copy-Item -LiteralPath $trace.path -Destination (Join-Path $roomCase.CaseDirs[0] 'host-approach-frames.json')
        }
    }

    $traceStartedUtc = [DateTime]::UtcNow.ToString('O')
    $tracingSides = [Collections.Generic.List[int]]::new()
    $stormSeen = [Collections.Generic.HashSet[string]]::new()
    $aimMatched = $false
    $gcSampled = $false
    try {
        foreach ($side in 0, 1) {
            if ($GcBudgetMiB) { break } # Fixed traces begin after both volley assertions.
            $tracingSides.Add($side)
            $motionTrace = Invoke-Side $side 'debug.motion' @{ seconds = 120; frameCounters = $true }
            $eventTrace = Invoke-Side $side 'debug.roomEventTrace' @{}
            if (!$motionTrace.started -or !$eventTrace.started) { throw "Side $side did not start the combat traces." }
        }
        $deadline = [DateTime]::UtcNow.AddSeconds(220)
        $nextTelegraphSample = [DateTime]::UtcNow
        $telegraphObserved = @($false, $false)
        for ($expectedPhase = 2; $expectedPhase -le 6; $expectedPhase++) {
            do {
                $authority = Read-Arena 0
                $replica = Read-Arena 1
                if ($expectedPhase -eq 6) {
                    $converged = $authority.playerData.defeatedBlueAngel -and $replica.playerData.defeatedBlueAngel
                    $needHit = !$authority.playerData.defeatedBlueAngel
                } else {
                    $hostPhase = Read-Phase 0
                    $guestPhase = Read-Phase 1
                    $converged = $hostPhase -eq $expectedPhase -and $guestPhase -eq $expectedPhase
                    $targetHp = @(0, 0, 1312, 874, 524, 349)[$expectedPhase]
                    $needHit = ($authority.objects | Where-Object path -CEQ $bossPath).health.hp -gt $targetHp
                }
                if ($expectedPhase -lt 6 -and [DateTime]::UtcNow -ge $nextTelegraphSample) {
                    foreach ($side in 0, 1) {
                        if (!$telegraphObserved[$side]) { $telegraphObserved[$side] = Save-TelegraphEvidence $side }
                    }
                    if ($VolleyOnly -or ($GcBudgetMiB -and !$gcSampled)) {
                        $guestCombat = Invoke-Side 1 'legacy' @{ target = '@combat'; slot = 2 }
                        $storm = @($guestCombat.worldObjects | Where-Object prefab -CEQ 'BlueAngel Heatseeker Storm Variant')
                        foreach ($dart in $storm) { $null = $stormSeen.Add([string]$dart.entity) }
                        $aimed = @($storm | Where-Object {
                            if (!$_.active -or $null -eq $_.replicatedAngle) { return $false }
                            $difference = [Math]::Abs($_.rotationZ - $_.replicatedAngle)
                            [Math]::Min($difference, 360 - $difference) -lt 0.2 -and $_.replicatedBeamAlpha -gt 0.03
                        })
                        if ($aimed.Count -ge 2) {
                            $aimMatched = $true
                            Save-Side 1 'volley-angle-and-beam' $aimed
                        }
                        if ($stormSeen.Count -ge 15 -and $aimMatched -and $telegraphObserved[0] -and $telegraphObserved[1]) {
                            Save-Side 1 'volley-entities' $storm
                            $hostCombat = Invoke-Side 0 'legacy' @{ target = '@combat'; slot = 1 }
                            Save-Side 0 'volley-entities' @($hostCombat.worldObjects | Where-Object prefab -CEQ 'BlueAngel Heatseeker Storm Variant')
                            if ($GcBudgetMiB) {
                                $phase = Read-Phase 0
                                if ((Read-Phase 1) -ne $phase) { throw 'GC comparison requires matching encounter phases.' }
                                $budgets = if ($GcBudgetMiB -eq 'Both') { @(512, 2048) } else { @([int]$GcBudgetMiB) }
                                foreach ($budget in $budgets) { Measure-VolleyGc $budget $phase }
                                $gcSampled = $true
                                if (!$VolleyOnly) {
                                    # Re-read both HP and phase after the long sampling pause. The boss
                                    # can recover HP while the scripted guest is idle.
                                    Write-Host 'GC sampling finished. Resuming guest attacks until native defeat.'
                                    $deadline = [DateTime]::UtcNow.AddSeconds(220)
                                    continue
                                }
                            }
                            Write-Host "PASS: Native Blue Angel storm, $($stormSeen.Count) guest entities, matching aim and visible telegraphs on both sides."
                            return
                        }
                    }
                    $nextTelegraphSample = [DateTime]::UtcNow.AddSeconds(1)
                }
                if ($converged) { break }
                $target = $replica.objects | Where-Object { $_.path -ceq $bossPath -and $_.active -and !$_.health.dead -and !$_.health.invincible }
                if ($needHit -and $replica.hero.canAttack -and $target -and @($target.colliders | Where-Object active).Count) {
                    $null = Invoke-Side 1 'legacy' @{ target = '@combat-attack'; argument = $bossPath; slot = 2 }
                }
                Start-Sleep -Milliseconds 400
            } while ([DateTime]::UtcNow -lt $deadline)
            Save-Side 0 "phase-$expectedPhase" $authority
            Save-Side 1 "phase-$expectedPhase" $replica
            if (!$converged) { throw "The two clients did not converge on Blue Angel phase $expectedPhase (6 is the corpse outcome)." }
        }
    } finally {
        if ($wire) { Add-UdpScenarioWindow $wire 'native-fight' $traceStartedUtc }
        foreach ($side in $tracingSides) {
            foreach ($traceSpec in @(@{ method = 'debug.motion'; label = 'fight-frames.json' },
                @{ method = 'debug.roomEventTrace'; label = 'fight-room-events.json' })) {
                try {
                    $trace = Invoke-Side $side $traceSpec.method @{ stop = $true } 35
                    if ($trace.path) {
                        Copy-Item -LiteralPath $trace.path -Destination (Join-Path $roomCase.CaseDirs[$side] $traceSpec.label)
                    }
                } catch {
                    Write-Warning "Could not save side $side $($traceSpec.label): $($_.Exception.Message)"
                }
            }
        }
    }

    if ($VolleyOnly -or ($GcBudgetMiB -and !$gcSampled)) { throw "Storm assertions incomplete: guest entities=$($stormSeen.Count), matching aim=$aimMatched, telegraphs=$telegraphObserved" }
    if ($GcBudgetMiB) {
        Write-Host 'PASS: Native Blue Angel volley, GC samples and confirmed defeat on both clients.'
        return
    }
    Write-Host "Visible Antic Beam renderer observed: host=$($telegraphObserved[0]) guest=$($telegraphObserved[1])"
    $returnPath = 'Boss Scene[0]/Pickup Return[0]'
    # Both fighters must see the native corpse drop before anyone claims it.
    foreach ($side in 0, 1) {
        # Death:Achievement can finish while Bubble is still in Idle or Drop to Float.
        # Keep observing until the unclaimed native interaction opens.
        $pearlDeadline = [DateTime]::UtcNow.AddSeconds(8)
        do {
            $arena = Read-Arena $side
            $readyPearl = $arena.objects | Where-Object {
                $_.pickup.item -ceq 'Deep Pearl' -and $_.pickup.ready -and $_.path -cne $returnPath
            }
            if ($readyPearl -or $arena.sceneBools[0].value) { break }
            Start-Sleep -Milliseconds 250
        } while ([DateTime]::UtcNow -lt $pearlDeadline)
        Save-Side $side 'native-aftermath' $arena
        $corpse = $arena.objects | Where-Object { $_.active -and $_.name -cmatch '^Corpse Blue Angel(?:\(Clone\))?$' }
        $death = $corpse.fsms | Where-Object name -CEQ 'Death'
        if ($death.state -cne 'Achievement') { throw "Side $side did not run Corpse Blue Angel through Death:Achievement." }
        if ($arena.sceneBools[0].value -or !$readyPearl) { throw "Side $side did not receive an unclaimed native corpse pickup." }
    }

    # The host's trusted ledger fact arrives first. It must leave the guest's
    # authored pickup available until the guest interacts with it locally.
    foreach ($side in 0, 1) {
        $arena = Read-Arena $side
        $pearl = $arena.objects | Where-Object { $_.pickup.item -ceq 'Deep Pearl' -and $_.pickup.ready -and $_.path -cne $returnPath } | Select-Object -First 1
        if (!$pearl -or $arena.sceneBools[0].value) { throw "Side $side lost the original pearl before interacting." }
        $direction = if ($arena.hero.x -lt $pearl.x) { 'Right' } else { 'Left' }
        $stop = if ($direction -eq 'Right') { @{ xGte = $pearl.x - 0.35 } } else { @{ xLte = $pearl.x + 0.35 } }
        $route = Invoke-Side $side 'input.route' @{ scene = $scene; steps = @(
            @{ ms = 5000; keys = @($direction); stopWhen = $stop },
            @{ ms = 200; keys = @() }, @{ ms = 130; keys = @('Up') }
        ) } 16
        Save-Side $side 'native-claim-input' $route
        $claim = Read-Arena $side
        Save-Side $side 'native-claim' $claim
        $null = Invoke-Side $side 'wait.until' @{ timeoutMs = 20000; scene = $scene; sceneBool = @(@{ scene = $scene; id = 'Pickup Return'; value = $true }) } 23
        $inventory = Invoke-Side $side 'legacy' @{ target = '@progress-items'; slot = $side + 1 }
        Save-Side $side 'reward' $inventory
        if (@($inventory.toolClaims | Where-Object { $_ -ceq 'ToolDeepPearl' }).Count -ne 1) { throw "Side $side has no unique Deep Pearl claim." }
    }

    $null = Invoke-Side 1 'legacy' @{ target = '@room-leave' }
    $null = Invoke-Side 1 'wait.until' @{ timeoutMs = 12000; connected = $false; roomReady = $false }
    $null = Invoke-Side 1 'legacy' @{ target = '@room-join'; argument = [string]$joinPorts[1] }
    $null = Invoke-Side 1 'wait.until' @{ timeoutMs = 20000; connected = $true; roomReady = $true; scene = $scene } 24
    $rejoin = Read-Arena 1
    Save-Side 1 'guest-rejoin' $rejoin
    if (!$rejoin.playerData.defeatedBlueAngel -or !$rejoin.sceneBools[0].value -or
        @($rejoin.objects | Where-Object {
            $_.active -and ($_.path -ceq $bossPath -or $_.pickup.ready -and $_.pickup.item -ceq 'Deep Pearl')
        }).Count) {
        throw 'The guest lost its terminal state or the claimed reward reappeared after rejoin.'
    }

    for ($side = 0; $side -lt 2; $side++) {
        $route = Invoke-Side $side 'input.route' @{ scene = $scene; steps = @(
            @{ ms = 5000; keys = @('Right'); stopWhen = @{ xGte = 105 } },
            @{ ms = 5000; keys = @('Right', 'Jump') }, @{ ms = 5000; keys = @('Right') }
        ) } 22
        Save-Side $side 'native-exit' $route
        if ($route.scene -cne $previousScene -or $route.gate -cne 'left2') { throw "Side $side did not leave through right1 into Bay_Cave_12/left2." }
    }
    Write-Host 'PASS: Blue Angel native entry, phases, terminal, Deep Pearl, reconnect, and native exit.'
} catch {
    if ($null -ne $roomCase) {
        foreach ($side in 0, 1) {
            try { Save-Side $side 'failure-snapshot' (Read-Arena $side) } catch { Write-Warning $_.Exception.Message }
        }
    }
    throw
} finally {
    try { Stop-RoomTestClients $started }
    finally { if ($wire) { Stop-UdpScenarioCapture $wire } }
}

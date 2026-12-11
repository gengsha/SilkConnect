[CmdletBinding()]
param(
    [string]$HostProfile = 'native-bell-a',
    [string]$GuestProfile = 'native-bell-b',
    [ValidateRange(1024,65535)][int]$Port = 28565,
    [switch]$UsePrebuilt
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
$profiles = @($HostProfile, $GuestProfile)
$fixtures = @((Join-Path $PSScriptRoot '../artifacts/fixtures/host-default.dat'), (Join-Path $PSScriptRoot '../artifacts/fixtures/guest-default.dat'))
$started = [Collections.Generic.List[string]]::new()
$bossScene = 'Coral_11'
$controllerPath = 'Black Thread States Thread Only Variant[0]/Normal World[0]/Boss Scene[0]'
$fixture = @{
    cheats = @{ invincible = $true }
    stats = @{ needleUpgrades = 4 }
    playerFlags = @{
        encounteredCoralDrillers = $false; defeatedCoralDrillers = $false
        coralDrillerSoloReady = $false; defeatedCoralDrillerSolo = $false
    }
}
$arenaQuery = @{
    nameRegex = '^(Boss Scene|CamLocks|Start Region|Battle Gate Conch( \([1-3]\))?|Driller [AB]|Coral Conch Driller Giant Mourn|Corpse Coral Conch Driller Giant(\(Clone\))?)$'
    includeInactive = $true; includeRenderers = $true; limit = 48
    playerDataFields = @('encounteredCoralDrillers', 'defeatedCoralDrillers', 'coralDrillerSoloReady', 'defeatedCoralDrillerSolo')
}

function Call-Side([int]$side, [string]$method, [hashtable]$request, [int]$timeout = 15) {
    (Invoke-RoomRpc $roomCase.Runs[$side].Data $method $request $timeout).data
}

function Write-Evidence([int]$side, [string]$label, $value) {
    $path = Join-Path $roomCase.CaseDirs[$side] "$label.json"
    [IO.File]::WriteAllText($path, (ConvertTo-Json -InputObject $value -Depth 20))
}

function Read-Arena([int]$side) {
    $sample = Call-Side $side 'scene.query' $arenaQuery
    $controller = $sample.objects | Where-Object path -CEQ $controllerPath
    $gates = @($sample.objects | Where-Object { $_.path.StartsWith($controllerPath + '/Gates[0]/') })
    $camera = $sample.objects | Where-Object path -CEQ ($controllerPath + '/CamLocks[0]')
    $mourn = $sample.objects | Where-Object name -CEQ 'Coral Conch Driller Giant Mourn'
    [pscustomobject]@{
        scene = $sample.scene; visit = $sample.visit; time = $sample.ts; hero = $sample.hero
        stage = ($controller.fsms | Where-Object name -CEQ 'Control').state
        flags = $sample.playerData; camera = $camera; gates = $gates
        trigger = ($sample.objects | Where-Object path -CEQ ($controllerPath + '/Start Region[0]'))
        drillers = @($sample.objects | Where-Object { $_.path -ceq "$controllerPath/Driller A[0]" -or $_.path -ceq "$controllerPath/Driller B[0]" })
        blocking = @($gates | Where-Object { @($_.colliders | Where-Object { $_.active -and !$_.trigger }).Count -gt 0 } | ForEach-Object name)
        opened = @($gates | Where-Object { @($_.fsms | Where-Object { $_.name -ceq 'BG Control' -and $_.state -ceq 'Opened' }).Count -gt 0 } | ForEach-Object name)
        mourn = $mourn
        corpses = @($sample.objects | Where-Object { $_.active -and $_.name.StartsWith('Corpse Coral Conch Driller Giant') })
    }
}

function Wait-Arena([int]$side, [string]$label, [scriptblock]$accept, [int]$seconds = 14) {
    $deadline = [DateTime]::UtcNow.AddSeconds($seconds)
    do {
        $frame = Read-Arena $side
        if (& $accept $frame) {
            Write-Evidence $side $label $frame
            return $frame
        }
        Start-Sleep -Milliseconds 150
    } while ([DateTime]::UtcNow -lt $deadline)
    Write-Evidence $side "failed-$label" $frame
    throw "$($profiles[$side]) stopped before '$label' (Control=$($frame.stage), x=$($frame.hero.x), y=$($frame.hero.y))."
}

function Enter-Native([int]$side) {
    $staging = Call-Side $side 'legacy' @{ target = 'Coral_11b'; argument = 'right1'; slot = $side + 1 } 40
    Write-Evidence $side 'staging' $staging
    $entry = Call-Side $side 'input.route' @{ scene = 'Coral_11b'; steps = @(
        @{ ms = 320; keys = @('Left') }, @{ ms = 2400; keys = @('Right') }
    ) } 25
    Write-Evidence $side 'native-entry' $entry
    if ($entry.phase -cne 'entered' -or $entry.scene -cne $bossScene -or $entry.gate -cne 'left1') {
        throw "$($profiles[$side]) did not enter Coral_11/left1 from Coral_11b/right1."
    }
    $ready = Call-Side $side 'wait.until' @{ timeoutMs = 12000; scene = $bossScene; ready = $true; connected = $true; roomReady = $true; heroCanInput = $true } 16
    Write-Evidence $side 'room-ready' $ready
    if (!$ready.matched) { throw "$($profiles[$side]) did not become room-ready in Coral_11." }
}

function Assert-SecondDrillerRoar([int]$side) {
    $logPath = $roomCase.Runs[$side].Data.liveBepInExLog
    $traffic = if ($side -eq 0) { 'send' } else { 'replay' }
    $entries = @(Select-RoomTestLog $logPath '\[boss-cue\] (?:roar (?:send|replay) state=Roar R event=|extra roar-motion .* roar=Roar R state=)')
    Write-Evidence $side 'second-driller-roar' @($entries | ForEach-Object { $_.Line })
    $starts = @($entries | Where-Object Line -CMatch "roar $traffic state=Roar R event=START ")
    $ends = @($entries | Where-Object Line -CMatch "roar $traffic state=Roar R event=END ")
    if ($starts.Count -ne 1 -or $ends.Count -ne 1 -or $starts[0].LineNumber -ge $ends[0].LineNumber) {
        $failures.Add("$($profiles[$side]) second roar expected one ordered START/END, got $($starts.Count)/$($ends.Count).")
        return
    }

    $samples = @($entries | Where-Object {
        $_.LineNumber -gt $starts[0].LineNumber -and $_.LineNumber -lt $ends[0].LineNumber -and
        $_.Line -cmatch 'roar-motion .* active=True$'
    })
    $expanded = $false
    foreach ($wave in 'wave1','wave2') {
        $motion = @($samples | ForEach-Object {
            if ($_.Line -cmatch "frame=(\d+) .* $wave=True:([\d.]+) ") {
                [pscustomobject]@{ frame = [int]$Matches[1]; scale = [double]::Parse($Matches[2], [Globalization.CultureInfo]::InvariantCulture) }
            }
        })
        if ($motion.Count -ge 4 -and $motion[-1].frame - $motion[0].frame -gt 3) {
            $scale = $motion | Measure-Object -Property scale -Minimum -Maximum
            if ($scale.Maximum - $scale.Minimum -gt 0.05) { $expanded = $true; break }
        }
    }
    $finalBurst = @($entries | Where-Object {
        $_.LineNumber -gt $ends[0].LineNumber -and $_.Line -cmatch 'state=Final Burst .* final=True:[\d.]+ active=True$'
    })
    if (!$expanded -or !$finalBurst.Count) {
        $failures.Add("$($profiles[$side]) second roar incomplete (expansion=$expanded, visible Final Burst samples=$($finalBurst.Count)).")
    }
}

function Walk-Into-Arena([int]$side) {
    $walk = Call-Side $side 'input.route' @{ scene = $bossScene; steps = @(
        @{ ms = 2400; keys = @('Right'); stopWhen = @{ xGte = 50 } }
    ) } 25
    Write-Evidence $side 'trigger-walk' $walk
    $frame = Read-Arena $side
    if ($frame.scene -ceq $bossScene -and $frame.stage -ceq 'Ready' -and $frame.hero.x -ge 45.7 -and $frame.hero.x -le 55) {
        # The trigger begins above part of the western approach. Use a normal jump if the walk passed below it.
        $jump = Call-Side $side 'input.route' @{ scene = $bossScene; steps = @(@{ ms = 360; keys = @('Jump') }) } 25
        Write-Evidence $side 'trigger-jump' $jump
        $frame = Read-Arena $side
    }
    Write-Evidence $side 'arena-entry' $frame
    return $frame
}

function Test-Fighting($frame, [int]$visit) {
    $frame.scene -ceq $bossScene -and $frame.visit -eq $visit -and $frame.stage -ceq 'Battle Start' -and
        $frame.flags.encounteredCoralDrillers -eq $true -and $frame.flags.defeatedCoralDrillers -eq $false -and
        $frame.drillers.Count -eq 2 -and $frame.camera.active -eq $true -and
        $frame.blocking -ccontains 'Battle Gate Conch' -and $frame.blocking -ccontains 'Battle Gate Conch (1)'
}

function Read-DrillerPresentation([int]$side) {
    $frame = Call-Side $side 'scene.query' @{
        pathContains = "$controllerPath/"; nameRegex = '^(Driller [AB]|Pt AnticDust)$'
        includeInactive = $true; includeRenderers = $true; limit = 48
    }
    $bodies = @(foreach ($unit in ($frame.objects | Where-Object { $_.name -cmatch '^Driller [AB]$' })) {
        [pscustomobject]@{
            name = $unit.name; x = $unit.x; y = $unit.y; angle = $unit.rotationZ
            control = ($unit.fsms | Where-Object name -CEQ 'Control').state
            rendered = $unit.active -and $unit.x -ge 43 -and $unit.x -le 68 -and $unit.y -ge 14 -and $unit.y -le 34 -and
                @($unit.renderers | Where-Object { $_.type -ceq 'MeshRenderer' -and $_.enabled -and !$_.forceRenderingOff }).Count -gt 0
        }
    })
    $smoke = @($frame.objects | Where-Object {
        $_.active -and $_.particles.count -gt 0 -and
        $_.path -cmatch '/Driller [AB]\[0\]/Pt (?:Emerge Antic|Emerge Aim|ShootPoke)\[0\]/Pt AnticDust\[0\]$' -and
        @($_.renderers | Where-Object { $_.enabled -and !$_.forceRenderingOff }).Count -gt 0
    } | ForEach-Object path)
    [pscustomobject]@{ bodies = $bodies; smoke = $smoke }
}

function Observe-DrillerPresentation {
    $samples = [Collections.Generic.List[object]]::new()
    $overlap = @($false, $false)
    $angles = @{ 'Driller A' = [Collections.Generic.HashSet[int]]::new(); 'Driller B' = [Collections.Generic.HashSet[int]]::new() }
    $firstSeen = @(@{}, @{})
    $lastHostBodies = @()
    $lastHostSmoke = @()
    $hostBursts = [Collections.Generic.List[object]]::new()
    $watch = [Diagnostics.Stopwatch]::StartNew()
    do {
        $authority = Read-DrillerPresentation 0
        $visitor = Read-DrillerPresentation 1
        $hostBodies = $authority.bodies
        $guestBodies = $visitor.bodies
        $sampleMs = $watch.ElapsedMilliseconds
        $samples.Add(@{ ms = $sampleMs; host = $hostBodies; guest = $guestBodies; hostSmoke = $authority.smoke; guestSmoke = $visitor.smoke })
        foreach ($path in $authority.smoke) {
            if ($lastHostSmoke -cnotcontains $path) { $hostBursts.Add(@{ ms = $sampleMs; path = $path }) }
        }
        $lastHostSmoke = $authority.smoke
        $side = 0
        foreach ($bodies in @(@{ units = $hostBodies }, @{ units = $guestBodies })) {
            $rendered = @($bodies.units | Where-Object rendered)
            $overlap[$side] = $overlap[$side] -or $rendered.Count -eq 2
            foreach ($unit in $rendered) {
                if (!$firstSeen[$side].ContainsKey($unit.name)) { $firstSeen[$side][$unit.name] = $watch.ElapsedMilliseconds }
            }
            $side++
        }
        foreach ($unit in ($guestBodies | Where-Object rendered)) {
            foreach ($peer in (@($hostBodies + $lastHostBodies) | Where-Object { $_.name -ceq $unit.name -and $_.rendered })) {
                $delta = [Math]::Abs($peer.angle - $unit.angle)
                if ([Math]::Min($delta, 360 - $delta) -le 12 -and
                    [Math]::Abs($peer.x - $unit.x) -le 3 -and [Math]::Abs($peer.y - $unit.y) -le 3) {
                    $null = $angles[$unit.name].Add(([int][Math]::Round($unit.angle / 30)) % 12)
                    break
                }
            }
        }
        $lastHostBodies = $hostBodies
        Start-Sleep -Milliseconds 100
    } while ($watch.Elapsed.TotalSeconds -lt 25)

    # Measure separate host bursts by exact emitter path. Leave a window for
    # replication latency around each onset and omit edge onsets cut by sampling.
    $bursts = @(foreach ($burst in $hostBursts) {
        if ($burst.ms -lt 450 -or $samples[$samples.Count - 1].ms - $burst.ms -lt 450) { continue }
        $matching = @($samples | Where-Object {
            [Math]::Abs($_.ms - $burst.ms) -le 450 -and $_.guestSmoke -ccontains $burst.path
        })
        [pscustomobject]@{ ms = $burst.ms; path = $burst.path; matched = $matching.Count -gt 0 }
    })
    Write-Evidence 1 'combat-bodies' @{
        firstObservedMs = $firstSeen; bothRendered = $overlap; matchingAngleBuckets = $angles
        emergenceBursts = $bursts; samples = $samples.ToArray()
    }
    if (!$overlap[0]) { 'Host did not exercise both Driller bodies in the arena during sampling.' }
    elseif (!$overlap[1]) { 'Guest did not render both Driller bodies in the arena during sampling.' }
    foreach ($name in 'Driller A','Driller B') {
        if ($angles[$name].Count -lt 2) { "Guest $name did not match two distinct observed host angles." }
        $observed = @($bursts | Where-Object { $_.path.Contains("/$name[0]/") })
        $matched = @($observed | Where-Object matched)
        if ($observed.Count -lt 2) { "Host $name did not exercise at least two emergence smoke bursts." }
        elseif ($matched.Count -ne $observed.Count) { "Guest $name replayed $($matched.Count) of $($observed.Count) sampled smoke bursts." }
    }
}

function Test-Settled($frame, [int]$visit) {
    $frame.scene -ceq $bossScene -and $frame.visit -eq $visit -and $frame.stage -cin @('Battle End', 'All Defeated') -and
        $frame.flags.defeatedCoralDrillers -eq $true -and $frame.flags.defeatedCoralDrillerSolo -eq $false -and
        $frame.camera.active -eq $false -and $frame.gates.Count -eq 4 -and $frame.opened.Count -eq 4 -and $frame.blocking.Count -eq 0 -and
        $frame.hero.canInput -and !$frame.hero.controlRelinquished -and !$frame.hero.dead -and
        (!$frame.mourn.active -or ($frame.mourn.fsms | Where-Object name -CEQ 'Control').state -ceq 'End') -and
        @($frame.drillers | Where-Object { $_.active -and @($_.colliders | Where-Object { $_.active -and !$_.trigger }).Count -gt 0 }).Count -eq 0
}

try {
    $roomCase = Initialize-RoomTestCase $profiles $fixtures $Port 'native-giant-conchfly' $fixture $false $started -SkipBuild ([bool]$UsePrebuilt) -SequentialJoin $true
    Write-Host "Giant Conchfly evidence $($roomCase.CaseDirs -join ', ')"
    foreach ($side in 0,1) { Enter-Native $side }
    $before = @(foreach ($side in 0,1) {
        Wait-Arena $side 'ready-before-battle' { param($frame)
            $frame.scene -ceq $bossScene -and $frame.stage -ceq 'Ready' -and
                $frame.flags.encounteredCoralDrillers -eq $false -and $frame.flags.defeatedCoralDrillers -eq $false -and
                $frame.trigger.active -and $frame.camera.active -eq $false -and $frame.hero.canInput -and
                $frame.gates.Count -eq 4 -and $frame.opened.Count -eq 4 -and $frame.blocking.Count -eq 0
        }
    })
    $null = Walk-Into-Arena 0
    $hostFight = Wait-Arena 0 'fighting' { param($frame) Test-Fighting $frame $before[0].visit }
    Write-Evidence 1 'entrance-during-host-fight' (Read-Arena 1)
    $null = Walk-Into-Arena 1
    $failures = [Collections.Generic.List[string]]::new()
    try {
        $guestFight = Wait-Arena 1 'fighting' { param($frame) Test-Fighting $frame $before[1].visit } 8
    } catch {
        $failures.Add($_.Exception.Message)
        $guestFight = Read-Arena 1
    }
    Write-Host "Fight stages: Host=$($hostFight.stage), Guest=$($guestFight.stage). Sampling both Drillers and their emergence smoke."

    foreach ($problem in @(Observe-DrillerPresentation)) { $failures.Add($problem) }

    # Keep authoritative combat native. A/B share the final-hit condition, so choose
    # whichever live Driller presently has a hurtbox. A zero-HP target can still be hittable.
    $strikes = [Collections.Generic.List[object]]::new()
    $deadline = [DateTime]::UtcNow.AddSeconds(85)
    try {
        do {
            $state = Read-Arena 0
            if ($state.flags.defeatedCoralDrillers -or $state.stage -cne 'Battle Start') { break }
            $target = $state.drillers | Where-Object {
                $_.active -and !$_.health.dead -and !$_.health.invincible -and
                    @($_.colliders | Where-Object { $_.active -and !$_.trigger }).Count -gt 0
            } | Sort-Object { $_.health.hp } -Descending | Select-Object -First 1
            if (!$target) { Start-Sleep -Milliseconds 150; continue }
            $strike = Call-Side 0 'legacy' @{ target = '@encounter-strike'; slot = 1; argument = $target.path; fromScene = '2' } 48
            $strikes.Add([pscustomobject]@{ target = $target.name; startHp = $target.health.hp; result = $strike })
            if ($strike.error -or $null -eq $strike.sent) { throw "Host strike failed: $($strike | ConvertTo-Json -Compress)" }
        } while ([DateTime]::UtcNow -lt $deadline -and $strikes.Count -lt 32)
    } finally {
        Write-Evidence 0 'native-needle-strikes' ($strikes.ToArray())
    }

    $timeline = @([Collections.Generic.List[object]]::new(), [Collections.Generic.List[object]]::new())
    $settled = @($false, $false)
    $deadline = [DateTime]::UtcNow.AddSeconds(22)
    try {
        do {
            foreach ($side in 0,1) {
                $frame = Read-Arena $side
                $timeline[$side].Add($frame)
                $settled[$side] = Test-Settled $frame $before[$side].visit
            }
            if ($settled[0] -and $settled[1]) { break }
            Start-Sleep -Milliseconds 200
        } while ([DateTime]::UtcNow -lt $deadline)
    } finally {
        foreach ($side in 0,1) {
            Write-Evidence $side 'aftermath-timeline' ($timeline[$side].ToArray())
        }
    }
    foreach ($side in 0,1) {
        if (!$timeline[$side].Count) { continue }
        $last = $timeline[$side][$timeline[$side].Count - 1]
        Write-Evidence $side 'aftermath' $last
        if (!$settled[$side]) {
            $failures.Add("$($profiles[$side]) did not settle (Control=$($last.stage), defeated=$($last.flags.defeatedCoralDrillers), camera=$($last.camera.active), blocking=$($last.blocking -join ', '), input=$($last.hero.canInput)).")
        }
        if (!@($timeline[$side] | Where-Object { $_.mourn.active -and ($_.mourn.fsms | Where-Object name -CEQ 'Control').state -cin @('Roar', 'Fly Away', 'End') }).Count) {
            $failures.Add("$($profiles[$side]) did not show the native mourning sequence.")
        }
        if (!@($timeline[$side] | Where-Object { $_.corpses.Count }).Count) {
            $failures.Add("$($profiles[$side]) did not expose a corpse in scene.query during the ending.")
        }
        if ($settled[$side]) {
            $direction = if ($last.hero.x -gt 54) { 'Left' } else { 'Right' }
            $move = Call-Side $side 'input.route' @{ scene = $bossScene; steps = @(@{ ms = 320; keys = @($direction) }) } 25
            Write-Evidence $side 'post-fight-movement' $move
            if ($move.phase -cne 'finished' -or $move.scene -cne $bossScene -or [Math]::Abs($move.x - $last.hero.x) -lt 0.5) {
                $failures.Add("$($profiles[$side]) could not move normally after settlement.")
            }
        }
    }
    foreach ($side in 0,1) { Assert-SecondDrillerRoar $side }
    if ($failures.Count) { throw ($failures -join ' ') }
    Write-Host 'Giant Conchfly passed on both clients: native entry, both bodies, facing, repeated emergence smoke, second roar expansion and final burst, battle start and collision, defeat and mourning, gates and camera released, and movement restored.'
} finally {
    Stop-RoomTestClients $started
}

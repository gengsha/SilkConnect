[CmdletBinding()]
param(
    [string]$HostProfile = 'native-bell-a',
    [string]$GuestProfile = 'native-bell-b',
    [ValidateRange(1024,65535)][int]$Port = 28564,
    [switch]$UsePrebuilt,
    [switch]$KeepRunning
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
$profiles = @($HostProfile, $GuestProfile)
$fixtures = @((Join-Path $PSScriptRoot '../artifacts/fixtures/host-default.dat'), (Join-Path $PSScriptRoot '../artifacts/fixtures/guest-default.dat'))
$started = [Collections.Generic.List[string]]::new()
$bossPath = 'Battle Scene[0]/Wave 1[0]/Coral Conch Driller Giant Solo[0]'
$fixture = @{
    cheats = @{ invincible = $true }
    playerFlags = @{ defeatedCoralDrillerSolo = $false }
    stats = @{ needleUpgrades = 4 }
}
$arenaQuery = @{
    nameRegex = '^(Battle Scene|CamLocks|Battle Gate Conch \([1-5]\)|Coral Conch Driller Giant Solo|Corpse Coral Conch Driller Giant Solo(?:\(Clone\))?)$'
    includeInactive = $true; includeRenderers = $true; limit = 32
    playerDataFields = @('defeatedCoralDrillerSolo')
}

function Call-Side([int]$side, [string]$method, [hashtable]$paramsMap, [int]$timeout = 15) {
    (Invoke-RoomRpc $roomCase.Runs[$side].Data $method $paramsMap $timeout).data
}

function Write-Evidence([int]$side, [string]$label, $value) {
    $path = Join-Path $roomCase.CaseDirs[$side] "$label.json"
    [IO.File]::WriteAllText($path, (ConvertTo-Json -InputObject $value -Depth 20))
}

function Read-Arena([int]$side) {
    $sample = Call-Side $side 'scene.query' $arenaQuery
    $controller = $sample.objects | Where-Object path -CEQ 'Battle Scene[0]'
    $gates = @($sample.objects | Where-Object { $_.path -cmatch '^Battle Scene\[0\]/Gates\[0\]/Battle Gate Conch \([1-5]\)\[0\]$' })
    $camera = $sample.objects | Where-Object path -CEQ 'Battle Scene[0]/CamLocks[0]'
    [pscustomobject]@{
        scene = $sample.scene; visit = $sample.visit; time = $sample.ts; hero = $sample.hero
        defeated = $sample.playerData.defeatedCoralDrillerSolo
        battle = $controller.battleScene
        boss = ($sample.objects | Where-Object path -CEQ $bossPath)
        gates = $gates; camera = $camera
        blocking = @($gates | Where-Object { @($_.colliders | Where-Object { $_.active -and !$_.trigger }).Count } | ForEach-Object name)
        opened = @($gates | Where-Object { @($_.fsms | Where-Object { $_.name -ceq 'BG Control' -and $_.state -ceq 'Opened' }).Count } | ForEach-Object name)
        corpses = @($sample.objects | Where-Object name -CLike 'Corpse Coral Conch Driller Giant Solo*' | Where-Object active)
    }
}

function Wait-Arena([int]$side, [string]$label, [scriptblock]$accept, [int]$seconds = 16) {
    $deadline = [DateTime]::UtcNow.AddSeconds($seconds)
    do {
        $snapshot = Read-Arena $side
        if (& $accept $snapshot) {
            Write-Evidence $side $label $snapshot
            return $snapshot
        }
        Start-Sleep -Milliseconds 175
    } while ([DateTime]::UtcNow -lt $deadline)
    Write-Evidence $side "failed-$label" $snapshot
    throw "$($profiles[$side]) did not meet '$label'. See $($roomCase.CaseDirs[$side])."
}

function Enter-Native([int]$side) {
    $staging = Call-Side $side 'legacy' @{ target = 'Coral_28'; argument = 'right1'; slot = $side + 1 } 40
    Write-Evidence $side 'staging' $staging
    # Clear the entry boundary before turning back through the authored transition.
    $entry = Call-Side $side 'input.route' @{ scene = 'Coral_28'; steps = @(
        @{ ms = 300; keys = @('Left') }, @{ ms = 2500; keys = @('Right') }
    ) } 25
    Write-Evidence $side 'native-entry' $entry
    if ($entry.phase -cne 'entered' -or $entry.scene -cne 'Coral_27' -or $entry.gate -cne 'left1') {
        throw "$($profiles[$side]) did not enter Coral_27/left1 from Coral_28/right1. See native-entry.json."
    }
    $ready = Call-Side $side 'wait.until' @{ timeoutMs = 12000; scene = 'Coral_27'; ready = $true; connected = $true; roomReady = $true; heroCanInput = $true } 16
    Write-Evidence $side 'room-ready' $ready
    if (!$ready.matched) { throw "$($profiles[$side]) did not become ready in Coral_27." }
}

function Start-Fight([int]$side) {
    # The native trigger starts at x=9.98. Stop well inside it and before the east gate.
    $walk = Call-Side $side 'input.route' @{ scene = 'Coral_27'; steps = @(
        @{ ms = 3000; keys = @('Right'); stopWhen = @{ xGte = 13 } }
    ) } 25
    Write-Evidence $side 'fight-entry' $walk
    if ($walk.phase -cne 'finished' -or $walk.scene -cne 'Coral_27' -or $walk.x -lt 9.5) {
        throw "$($profiles[$side]) did not walk into the native battle trigger. See fight-entry.json."
    }
}

function Observe-Presentation {
    $query = @{
        nameRegex = '^(Coral Conch Driller Giant Solo|Coral Conch Driller Roar(?: \(\d+\))?|Driller [ABC]|Pt AnticDust|Sprite)$'
        includeInactive = $false; includeRenderers = $true; limit = 200
    }
    $specs = @(foreach ($side in 0,1) {
        @{ RunData = $roomCase.Runs[$side].Data; Method = 'scene.query'; Params = $query; TimeoutSeconds = 12 }
    })
    $samples = @([Collections.Generic.List[object]]::new(), [Collections.Generic.List[object]]::new())
    $matchingAngles = [Collections.Generic.HashSet[int]]::new()
    $sawSmoke = @(@{ boss = $false; summoned = $false }, @{ boss = $false; summoned = $false })
    $bodies = @(@{ roar = $false; charge = $false }, @{ roar = $false; charge = $false })
    $guestShotVisible = $false
    $lastHostAngle = $null
    $deadline = [DateTime]::UtcNow.AddSeconds(45)
    do {
        $pair = @(Invoke-RoomRpcParallel $specs | ForEach-Object data)
        $angles = @($null, $null)
        foreach ($side in 0,1) {
            $boss = $pair[$side].objects | Where-Object path -CEQ $bossPath
            if ($boss) { $angles[$side] = $boss.rotationZ }
            $smoke = @($pair[$side].objects | Where-Object {
                $_.path.EndsWith('/Pt Emerge Antic[0]/Pt AnticDust[0]') -and $_.particles.count -gt 0
            })
            foreach ($cloud in $smoke) {
                if ($cloud.path.StartsWith($bossPath + '/')) { $sawSmoke[$side].boss = $true }
                elseif ($cloud.path -match '/(?:Roar Drillers|Charge Drillers)\[0\]/') { $sawSmoke[$side].summoned = $true }
            }
            $visibleObjects = @($pair[$side].objects | Where-Object {
                $_.path -match '^Battle Scene\[0\]/(?:Roar Drillers|Charge Drillers)\[0\]/[^/]+$|(?:^|/)Conch Projectile Heavy\(Clone\)\[\d+\]/Sprite\[0\]$' -and
                @($_.renderers | Where-Object { $_.enabled -and !$_.forceRenderingOff -and $_.isVisible }).Count -gt 0
            })
            foreach ($item in $visibleObjects) {
                if ($item.path -like '*/Roar Drillers*') {
                    # A body traversing the chamber after leaving the emergence effect.
                    if ($item.y -ge 35 -and $item.y -le 40) { $bodies[$side].roar = $true }
                } elseif ($item.path -like '*/Charge Drillers*') {
                    $bodies[$side].charge = $true
                } elseif ($side -eq 1) {
                    $guestShotVisible = $true
                }
            }
            $samples[$side].Add(@{ time = $pair[$side].ts; angle = $angles[$side]; smoke = $smoke; visibleBodies = $visibleObjects })
        }
        if ($null -ne $angles[1]) {
            foreach ($hostAngle in @($angles[0], $lastHostAngle)) {
                if ($null -eq $hostAngle) { continue }
                $difference = [Math]::Abs($hostAngle - $angles[1])
                if ([Math]::Min($difference, 360 - $difference) -le 12) {
                    $null = $matchingAngles.Add(([int][Math]::Round($angles[1] / 30)) % 12)
                    break
                }
            }
        }
        $lastHostAngle = $angles[0]
        if ($matchingAngles.Count -ge 2 -and $sawSmoke[0].boss -and $sawSmoke[0].summoned -and $sawSmoke[1].boss -and $sawSmoke[1].summoned -and
            $bodies[0].roar -and $bodies[0].charge -and $bodies[1].roar -and $bodies[1].charge -and $guestShotVisible) { break }
        Start-Sleep -Milliseconds 125
    } while ([DateTime]::UtcNow -lt $deadline)
    foreach ($side in 0,1) { Write-Evidence $side 'combat-presentation' ($samples[$side].ToArray()) }
    Write-Evidence 1 'presentation-summary' @{
        matchingAngleBuckets = @($matchingAngles); host = $sawSmoke[0]; guest = $sawSmoke[1]; bodies = $bodies
        guestShotVisible = $guestShotVisible
    }
    foreach ($side in 0,1) {
        foreach ($kind in 'roar', 'charge') {
            if (!$bodies[$side][$kind]) { "$($profiles[$side]) did not show the $kind Driller body in its attack" }
        }
    }
    # Wall bounces are checked visually. The projectile root's rotation is not a measure of rebound trajectory.
    if (!$guestShotVisible) { 'Guest did not render the conch projectile during the observation window' }
    if ($matchingAngles.Count -lt 2) { 'Guest did not match two distinct host angle ranges while the boss was alive' }
    foreach ($kind in @('boss', 'summoned')) {
        if ($sawSmoke[0][$kind] -and !$sawSmoke[1][$kind]) { "Guest did not emit $kind emergence smoke that was sampled on the host" }
        elseif (!$sawSmoke[0][$kind]) { "Host did not exercise $kind emergence smoke during the observation window" }
    }
}

try {
    $roomCase = Initialize-RoomTestCase $profiles $fixtures $Port 'native-raging-conchfly' $fixture $false $started -SkipBuild ([bool]$UsePrebuilt) -SequentialJoin $true
    Write-Host "Raging Conchfly evidence $($roomCase.CaseDirs -join ', ')"
    foreach ($side in 0,1) { Enter-Native $side }
    $before = @(foreach ($side in 0,1) {
        Wait-Arena $side 'before-fight' { param($s)
            $s.scene -ceq 'Coral_27' -and $s.battle.completionFlag -ceq 'defeatedCoralDrillerSolo' -and
                $s.defeated -eq $false -and $s.battle.started -eq $false -and $s.battle.completed -eq $false -and
                $s.camera.active -eq $false -and $s.gates.Count -eq 5 -and $s.opened.Count -eq 5 -and $s.blocking.Count -eq 0
        }
    })
    $fighting = { param($s)
        $s.visit -eq $before[$side].visit -and $s.defeated -eq $false -and $s.battle.started -and !$s.battle.completed -and
            $s.battle.currentEnemies -eq 1 -and $s.boss.active -and $s.boss.health.hp -gt 0 -and !$s.boss.health.dead -and
            $s.camera.active -and $s.blocking -ccontains 'Battle Gate Conch (1)' -and $s.blocking -ccontains 'Battle Gate Conch (2)'
    }
    Start-Fight 0
    $hostFight = Wait-Arena 0 'fighting' $fighting
    # Sample after the host intro is visible on the replica, when ROAR ENTER would have locked the guest.
    $null = Wait-Arena 1 'guest-entrance-while-host-fights' { param($s)
        $s.visit -eq $before[1].visit -and !$s.battle.started -and !$s.camera.active -and
            $s.boss.active -and $s.boss.health.hp -gt 0 -and $s.hero.canInput -and !$s.hero.controlRelinquished -and $s.hero.x -lt 5 -and
            @($s.boss.renderers | Where-Object { $_.type -eq 'MeshRenderer' -and $_.enabled -and !$_.forceRenderingOff }).Count -gt 0 -and
            $s.gates.Count -eq 5 -and $s.opened.Count -eq 5 -and $s.blocking.Count -eq 0
    }
    Start-Fight 1
    $inFight = @($hostFight, (Wait-Arena 1 'fighting' $fighting))
    Write-Host "Both clients are in the native fight. Host HP=$($inFight[0].boss.health.hp), Guest HP=$($inFight[1].boss.health.hp)."

    # Register the authority's hit observer before the first guest needle attack.
    $null = Call-Side 0 'legacy' @{ target = '@combat'; slot = 1 }
    $strikes = [Collections.Generic.List[object]]::new()
    $deadline = [DateTime]::UtcNow.AddSeconds(110)
    $presentationFailures = @()
    $observed = $false
    try {
        do {
            $hostState = Read-Arena 0
            if ($hostState.battle.completed -or $hostState.boss.health.dead -or !$hostState.boss.active) { break }
            if (!$observed -and $hostState.boss.health.hp -le 580) {
                $observed = $true
                $presentationFailures = @(Observe-Presentation)
                $deadline = $deadline.AddSeconds(45)
            }
            $strike = Call-Side 1 'legacy' @{ target = '@encounter-strike'; slot = 2; argument = $bossPath; fromScene = '4' } 48
            $strikes.Add($strike)
            if ($strike.error -or $null -eq $strike.sent) { throw "Guest strike failed: $($strike.error)" }
            if (@($strike.strikePositions | Where-Object { $_.x -lt 10 -or $_.x -gt 35.5 -or $_.y -lt 33.25 -or $_.y -gt 40.5 }).Count -gt 0 -or
                @($strike.strikePositions).Count -ne $strike.sent) { throw 'Guest strike moved outside the arena or did not record its landing.' }
            $guestState = Read-Arena 1
            if ($guestState.hero.x -lt 9.5 -or $guestState.hero.x -gt 36.5 -or $guestState.hero.y -lt 33.0 -or
                $guestState.hero.y -gt 41 -or !$guestState.hero.canInput -or $guestState.hero.controlRelinquished) {
                Write-Evidence 1 'guest-unsafe-position' $guestState
                throw 'Guest left the open arena or lost input after a strike batch.'
            }
            if ($strike.defeated) { break }
        } while ([DateTime]::UtcNow -lt $deadline)
    } finally {
        Write-Evidence 1 'guest-strikes' ($strikes.ToArray())
    }
    if (($strikes | Measure-Object -Property sent -Sum).Sum -le 0) { throw 'No guest needle strikes were sent.' }

    # Collect on both sides throughout the native seven-second ending delay.
    $death = @([Collections.Generic.List[object]]::new(), [Collections.Generic.List[object]]::new())
    $complete = @($false, $false)
    $deadline = [DateTime]::UtcNow.AddSeconds(22)
    do {
        foreach ($side in 0,1) {
            $end = Read-Arena $side
            foreach ($corpse in $end.corpses) {
                $death[$side].Add([pscustomobject]@{ time = $end.time; corpse = $corpse })
            }
            $complete[$side] = $end.scene -ceq 'Coral_27' -and $end.visit -eq $before[$side].visit -and
                $end.defeated -eq $true -and $end.battle.completed -eq $true -and $end.battle.currentEnemies -eq 0 -and
                (!$end.boss.active -or $end.boss.health.dead) -and $end.hero.canInput -and
                $end.camera.active -eq $false -and $end.gates.Count -eq 5 -and $end.opened.Count -eq 5 -and $end.blocking.Count -eq 0
            if ($complete[$side]) { Write-Evidence $side 'aftermath' $end }
            else { Write-Evidence $side 'last-aftermath-sample' $end }
        }
        if (!$complete[0] -or !$complete[1]) { Start-Sleep -Milliseconds 175 }
    } while ((!$complete[0] -or !$complete[1]) -and [DateTime]::UtcNow -lt $deadline)
    foreach ($side in 0,1) { Write-Evidence $side 'death-corpse' ($death[$side].ToArray()) }

    $authorityLog = $roomCase.Runs[0].Data.liveBepInExLog
    # BattleEncounter replays with the remote avatar, or its encounter hit object if the avatar is unavailable.
    $pattern = 'event=combat\.damage .*enemy="' + [regex]::Escape($bossPath) + '" ' +
        '(?:source="[^"]+" owner=remote:\d+|source="SilkConnect Encounter Hit\[0\]" owner=unknown) ' +
        'attack=Nail hpBefore=(?<before>\d+) hpAfter=(?<after>-?\d+) dead=(?<dead>True|False)'
    $hits = @(Select-String -LiteralPath $authorityLog -Pattern $pattern | Where-Object { $_.LineNumber -gt $roomCase.LogOffsets[$authorityLog] })
    Write-Evidence 0 'guest-hits-on-authority' @($hits | ForEach-Object Line)
    $lethal = @($hits | Where-Object {
        $hit = $_.Matches[0].Groups
        [int]$hit['before'].Value -gt 0 -and ([int]$hit['after'].Value -le 0 -or $hit['dead'].Value -eq 'True')
    })
    $failures = @(foreach ($side in 0,1) {
        if (!$complete[$side]) { "$($profiles[$side]) did not settle, reopen all five gates, release CamLocks and return player control" }
        if (!$death[$side].Count) { "$($profiles[$side]) did not show the native corpse during the ending" }
    })
    # On the authority the native pool places the projectile in DontDestroyOnLoad, outside scene.query.
    $hostShots = @(Select-String -LiteralPath $authorityLog -Pattern '\[world-combat\] bind .*encounter=119 .*prefab=Conch Projectile Heavy dynamic=True' |
        Where-Object { $_.LineNumber -gt $roomCase.LogOffsets[$authorityLog] })
    Write-Evidence 0 'conch-projectile-spawns' @($hostShots | ForEach-Object Line)
    if (!$hostShots.Count) { $failures += 'Host did not spawn a native conch projectile for this encounter' }
    $guestLog = $roomCase.Runs[1].Data.liveBepInExLog
    $stops = @(Select-String -LiteralPath $guestLog -SimpleMatch '[world-audio] scene loop-stop scope=119' |
        Where-Object { $_.LineNumber -gt $roomCase.LogOffsets[$guestLog] })
    Write-Evidence 1 'loop-stops' @($stops | ForEach-Object Line)
    $loopStarts = @(Select-String -LiteralPath $authorityLog -Pattern 'send scene-cue clip=driller_boss_.* scope=119 .*emitter=audio-emitter:' |
        Where-Object { $_.LineNumber -gt $roomCase.LogOffsets[$authorityLog] })
    $matchingStops = @(foreach ($stop in $stops) {
        if ($stop.Line -cmatch 'clip=(?<clip>\S+) emitter=(?<emitter>audio-emitter:-?\d+)') {
            $clip = [regex]::Escape($Matches.clip)
            $emitter = [regex]::Escape($Matches.emitter)
            if ($loopStarts.Line -cmatch "clip=$clip .* emitter=$emitter$") { $stop.Line }
        }
    })
    Write-Evidence 1 'matched-loop-stops' $matchingStops
    if (!$matchingStops.Count) { $failures += 'Guest did not receive a Driller loop-stop cue matching the original emitter' }
    if (!$observed) { $failures += 'Fight did not reach the presentation observation window' }
    $failures += $presentationFailures
    if (!$lethal.Count) { $failures += 'Host did not record a lethal forwarded guest needle hit' }
    if ($failures.Count) { throw ($failures -join '. ') }
    Write-Host 'Raging Conchfly passed: guest projectile and summon presentation, guest lethal hit, native corpse and defeat flag on both clients, all gate FSMs reopened without collision, camera lock released, and control restored.'
} finally {
    if ($KeepRunning -and $started.Count -gt 0) {
        Write-Host "Leaving test windows open for manual play: $($started -join ', '). The isolated saves remain in use."
    } else {
        Stop-RoomTestClients $started
    }
}

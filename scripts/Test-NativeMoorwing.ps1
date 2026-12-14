[CmdletBinding()]
param(
    [string]$HostProfile = 'native-bell-a',
    [string]$GuestProfile = 'native-bell-b',
    [int]$Port = 28560,
    [switch]$UsePrebuilt,
    [switch]$VerifyPerformanceAndPassage,
    [switch]$VerifyAttackRetirement,
    [switch]$VerifyLocalAftermath,
    [switch]$VerifyRoars,
    [switch]$VerifyStunFlash
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
$profiles = @($HostProfile, $GuestProfile)
$fixtures = @((Join-Path $PSScriptRoot '../artifacts/fixtures/host-default.dat'), (Join-Path $PSScriptRoot '../artifacts/fixtures/guest-default.dat'))
$started = [Collections.Generic.List[string]]::new()
$frameTraceActive = @($false, $false)
$fixture = @{
    cheats = @{invincible = $true}
    playerFlags = @{encounteredVampireGnatBoss = $false; defeatedVampireGnatBoss = $false}
}

function Call-Side([int]$side, [string]$method, [hashtable]$paramsMap, [int]$timeout = 15) {
    (Invoke-RoomRpc $roomCase.Runs[$side].Data $method $paramsMap $timeout).data
}

function Write-Evidence([int]$side, [string]$name, $data) {
    [IO.File]::WriteAllText((Join-Path $roomCase.CaseDirs[$side] "$name.json"), ($data | ConvertTo-Json -Depth 20))
}

$attackVisualNames = '^(?:Slashes|Thread Sphere Slash(?:\(Clone\)| \[visual\])?|Summon Sickle(?: Effect)?(?: Rage)?)$'

function Read-Fight([int]$side) {
    $names = '^Vampire Gnat(?: Scene)?$|^Vampire Gnat Corpse|^Boss Death FinalHit'
    if ($VerifyAttackRetirement) { $names += '|' + $attackVisualNames }
    Call-Side $side 'scene.query' @{
        nameRegex = $names
        includeInactive = $true
        includeAdditive = $true
        playerDataFields = @('encounteredVampireGnatBoss', 'defeatedVampireGnatBoss')
    }
}

function Read-AttackRetirement([int]$side) {
    $inventory = Call-Side $side 'legacy' @{target = '@combat'; slot = $side + 1}
    $fight = Read-Fight $side
    [ordered]@{
        sickles = @($inventory.worldObjects | Where-Object prefab -CEQ 'Vampire Gnat Sickle')
        visuals = @($fight.objects | Where-Object { $_.name -cmatch $attackVisualNames })
    }
}

function Confirm-Roars {
    $events = @(@(), @())
    for ($side = 0; $side -lt 2; $side++) {
        $sideLog = $roomCase.Runs[$side].Data.liveBepInExLog
        $eventPattern = '\[boss-cue\] roar (?:send|replay) state=(?<state>.+?) event=(?<event>START|BURST|END) sequence=(?<sequence>\d+)(?: emitterState=(?<emitter>.*))?'
        $events[$side] = @(Select-String -LiteralPath $sideLog -Pattern $eventPattern |
            Where-Object { $_.LineNumber -gt $roomCase.LogOffsets[$sideLog] } | ForEach-Object {
                $groups = $_.Matches[0].Groups
                [pscustomobject]@{state = $groups['state'].Value; event = $groups['event'].Value;
                    sequence = [uint32]$groups['sequence'].Value; emitter = $groups['emitter'].Value}
            })
        Write-Evidence $side 'native-roars' $events[$side]
    }
    $intro = @($events[0] | Where-Object { $_.state -cin @('Roar', 'Quick Roar') -and $_.event -ceq 'START' })
    $combat = @($events[0] | Where-Object { $_.state -cin @('Rage Start', 'Rage Roar') -and $_.event -cin @('START', 'BURST') })
    if (!$intro.Count -or !$combat.Count) { throw 'The host did not emit both an intro and a combat roar.' }
    $endings = @($events[0] | Where-Object { $_.event -ceq 'END' })
    if (!$endings.Count) { throw 'The host did not stop a continuous roar on leaving its native state.' }
    foreach ($event in $events[0]) {
        $replica = @($events[1] | Where-Object { $_.sequence -eq $event.sequence -and $_.state -ceq $event.state -and $_.event -ceq $event.event })
        if ($replica.Count -ne 1 -or ($event.event -cne 'END' -and $replica[0].emitter -cnotmatch '^(Emit|Burst|Re Start|Re Burst)')) {
            throw "Guest did not drive its native emitter for roar $($event.state) ($($event.event), sequence $($event.sequence))."
        }
    }
    Write-Host 'Verified the guest native emitter played the intro and combat roars and stopped on state exit.'
}

function Confirm-AttackRetirement([bool]$sawSlashReplica) {
    $retireDeadline = [DateTime]::UtcNow.AddSeconds(8)
    do {
        $owner = Read-AttackRetirement 0
        $replica = Read-AttackRetirement 1
        $retiredIds = @($owner.sickles | Where-Object { !$_.active -and $_.life -ceq 'Retired' } | ForEach-Object { "$($_.entity)/$($_.lifecycle)" })
        $paired = @($replica.sickles | Where-Object { $retiredIds -ccontains "$($_.entity)/$($_.lifecycle)" })
        $activeSickles = @($owner.sickles + $replica.sickles | Where-Object active)
        $activeVisuals = @($owner.visuals + $replica.visuals | Where-Object active)
        $retired = $paired.Count -gt 0 -and !$activeSickles.Count -and !$activeVisuals.Count -and
            !@($paired | Where-Object life -CNE 'Retired').Count
        if (!$retired) { Start-Sleep -Milliseconds 300 }
    } while (!$retired -and [DateTime]::UtcNow -lt $retireDeadline)
    Write-Evidence 0 'attack-retirement' $owner
    Write-Evidence 1 'attack-retirement' $replica
    if (!$retired) { throw 'Moorwing attack retirement assertion failed. See attack-retirement.json on each side.' }
    $reused = @($paired | Where-Object { $_.reusedReplica -and $_.replicaInstance -ne 0 })
    Write-Host "Verified retirement on both sides for $($paired.Count) matching Moorwing sickle lifecycles and no active attack visuals at settlement."
    if ($reused.Count) { Write-Host "Verified $($reused.Count) retired sickle entities used a pooled guest instance." }
    else { Write-Warning 'The sampled sickle lifecycles did not exercise a guest pool hit.' }
    if ($sawSlashReplica) { Write-Host 'Observed Thread Sphere Slash on the guest during combat and confirmed it was gone by settlement.' }
    else { Write-Warning 'Thread Sphere Slash was not sampled active on the guest. Its visible lifetime remains unverified.' }
}

function Confirm-FightMusic {
    for ($side = 0; $side -lt 2; $side++) {
        $sideLog = $roomCase.Runs[$side].Data.liveBepInExLog
        $music = @(Select-RoomTestLog -LiteralPath $sideLog -Pattern '\[audio-state\] (?:send|replay).*scene=Greymoor_08\b|\[audio-state\] output cue=Boss Strive ' |
            Where-Object { $_.LineNumber -gt $roomCase.LogOffsets[$sideLog] } | ForEach-Object Line)
        Write-Evidence $side 'fight-music' $music
        $normalPattern = if ($side -eq 0) { 'send subtype=2 cue=Normal .*mixer=Music$' }
            else { 'replay subtype=2 cue=Normal mixer=Music .*resolvedMixer=Music$' }
        if (!@($music | Where-Object { $_ -cmatch $normalPattern }).Count -or
            !@($music | Where-Object { $_ -cmatch 'output cue=Boss Strive .*H196-25 Strive:playing' }).Count) {
            throw "Side $side did not reach Boss Strive with the native Music/Normal snapshot. See fight-music.json."
        }
    }
    Write-Host 'Verified Boss Strive and Music/Normal on both sides.'
}

function Confirm-CameraSettled($fightVisits) {
    $deadline = [DateTime]::UtcNow.AddSeconds(10)
    $quietSince = $null
    $samples = @([Collections.Generic.List[object]]::new(), [Collections.Generic.List[object]]::new())
    try {
        do {
            $quiet = $true
            for ($side = 0; $side -lt 2; $side++) {
                $sample = Call-Side $side 'scene.query' @{includeCameraRumbles = $true}
                $samples[$side].Add([ordered]@{t = $sample.t; scene = $sample.scene; visit = $sample.visit; rumbles = $sample.cameraRumbles})
                if ($sample.scene -cne 'Greymoor_08' -or $sample.visit -ne $fightVisits[$side] -or $sample.inTransition) {
                    throw "Side $side changed rooms before we could verify camera settlement."
                }
                if ($null -eq $sample.cameraRumbles) { throw "Side $side could not read active camera rumbles." }
                if ($sample.cameraRumbles.Count -gt 0) { $quiet = $false }
            }
            $now = [DateTime]::UtcNow
            if (!$quiet) { $quietSince = $null }
            elseif ($null -eq $quietSince) { $quietSince = $now }
            elseif (($now - $quietSince).TotalSeconds -ge 1) {
                Write-Host 'Verified both cameras settled while host and guest were still in the boss room.'
                return
            }
            Start-Sleep -Milliseconds 200
        } while ([DateTime]::UtcNow -lt $deadline)
        throw 'Moorwing camera rumble did not settle while both players remained in Greymoor_08.'
    } finally {
        for ($side = 0; $side -lt 2; $side++) { Write-Evidence $side 'camera-settlement' ($samples[$side].ToArray()) }
    }
}

function Read-Gate([int]$side) {
    Call-Side $side 'scene.query' @{nameRegex = '^Terrain Collider$'; pathContains = 'Bell Wall Gate'; components = @('Collider2D'); includeInactive = $true; includeAdditive = $true}
}

function Gate-Blocks($sample) {
    @($sample.objects.colliders | Where-Object { $_.active -and !$_.trigger }).Count -gt 0
}

function Enter-Native([int]$side) {
    $entry = Invoke-RoomRpc $roomCase.Runs[$side].Data 'legacy' @{target = 'Greymoor_16'; argument = 'left1'; slot = $side + 1} 40
    Write-Evidence $side 'previous-room' $entry
    $entry = Call-Side $side 'input.route' @{scene = 'Greymoor_16'; steps = @(
        @{ms = 290; keys = @('Right')},
        @{ms = 2400; keys = @('Left')}
    )} 12
    Write-Evidence $side 'native-entry' $entry
    if ($entry.scene -ne 'Greymoor_08' -or $entry.gate -ne 'right1') {
        throw "Side $side did not cross Greymoor_16/left1 into Greymoor_08/right1. Evidence $($roomCase.CaseDirs[$side])"
    }

    $null = Invoke-RoomRpc $roomCase.Runs[$side].Data 'legacy' @{target = '@combat-approach-moorwing'; slot = $side + 1}
    $placed = Call-Side $side 'wait.until' @{
        timeoutMs = 5000; scene = 'Greymoor_08'; heroOnGround = $true; heroCanInput = $true
        heroXMin = 45; heroXMax = 48; heroYMin = 4; heroYMax = 5
    } 8
    Write-Evidence $side 'outside-fight-range' $placed
    Write-Host "$($profiles[$side]) entered Greymoor_08/right1 and is staged outside the fight range."
}

function Walk-IntoFight([int]$side) {
    $route = Call-Side $side 'input.route' @{scene = 'Greymoor_08'; steps = @(
        @{ms = 2500; keys = @('Left'); stopWhen = @{xLte = 38}}
    )} 8
    Write-Evidence $side 'approach' $route
    if ($route.scene -ne 'Greymoor_08') { throw "Side $side left Greymoor_08 while approaching the fight range." }
}

function Confirm-Fight([int]$side) {
    $deadline = [DateTime]::UtcNow.AddSeconds(20)
    do {
        $fight = Read-Fight $side
        $boss = $fight.objects | Where-Object { $_.name -eq 'Vampire Gnat' -and $_.active -and $_.health -and !$_.health.dead } | Select-Object -First 1
        $controller = $fight.objects | Where-Object name -CEQ 'Vampire Gnat Scene' | Select-Object -First 1
        $fighting = @($controller.fsms | Where-Object { $_.name -ceq 'Control' -and $_.state -ceq 'Fighting' }).Count -eq 1
        $admitted = if ($side -eq 0) {
            $fighting -and $fight.playerData.encounteredVampireGnatBoss
        } else {
            $fight.hero.x -lt 42.5 -and @($boss.colliders | Where-Object active).Count -gt 0
        }
        if ($boss -and $admitted) {
            Write-Evidence $side 'battle-entered' $fight
            Write-Host "$($profiles[$side]) ready in the Moorwing fight at x=$($fight.hero.x)."
            return
        }
        Start-Sleep -Milliseconds 200
    } while ([DateTime]::UtcNow -lt $deadline)
    Write-Evidence $side 'failed-admission' $fight
    throw "Side $side reached the arena but did not meet its Moorwing readiness conditions. Evidence $($roomCase.CaseDirs[$side])"
}

function Confirm-StunFlash([string]$bossPath) {
    $hostLog = $roomCase.Runs[0].Data.liveBepInExLog
    $guestLog = $roomCase.Runs[1].Data.liveBepInExLog
    $hostStart = @(Get-Content -LiteralPath $hostLog).Count
    $guestStart = @(Get-Content -LiteralPath $guestLog).Count
    # Enter the same native state as a combo stagger, using the isolated test RPC.
    $state = Call-Side 0 'fsm.act' @{path = $bossPath; includeAdditive = $true; fsmName = 'Stun Control'; action = 'setState'; state = 'Stun'}
    Write-Evidence 0 'stun-flash-state' $state
    $deadline = [DateTime]::UtcNow.AddSeconds(5)
    do {
        $sent = @(Select-String -LiteralPath $hostLog -Pattern '\[boss-cue\] stun flash send actor=Vampire Gnat sequence=(\d+)' |
            Where-Object { $_.LineNumber -gt $hostStart })
        $replayed = @(Select-String -LiteralPath $guestLog -Pattern '\[boss-cue\] stun flash replay actor=Vampire Gnat sequence=(\d+) active=True renderer=True' |
            Where-Object { $_.LineNumber -gt $guestStart })
        if ($sent.Count -gt 0 -and $replayed.Count -gt 0) { break }
        Start-Sleep -Milliseconds 75
    } while ([DateTime]::UtcNow -lt $deadline)
    Write-Evidence 0 'stun-flash-send' @($sent | ForEach-Object Line)
    Write-Evidence 1 'stun-flash-replay' @($replayed | ForEach-Object Line)
    if ($sent.Count -ne 1 -or $replayed.Count -ne 1 -or
        $sent[0].Matches[0].Groups[1].Value -cne $replayed[0].Matches[0].Groups[1].Value) {
        throw 'Moorwing did not replay one matching native stun flash with its renderer enabled on the guest.'
    }
    Write-Host 'Verified the guest replayed the native Stun Effect with its renderer enabled.'
}

function Save-FightFrameTrace([int]$side) {
    $capture = Call-Side $side 'debug.motion' @{stop = $true} 20
    if (!$capture.path -or !(Test-Path -LiteralPath $capture.path -PathType Leaf)) {
        throw "The frame trace for $($profiles[$side]) was not saved."
    }
    $label = if ($side -eq 0) { 'host' } else { 'guest' }
    Copy-Item -LiteralPath $capture.path -Destination (Join-Path $roomCase.CaseDirs[$side] "$label-fight-frames.json")
    $frameTraceActive[$side] = $false
}

function Cross-OpenedGate([int]$side) {
    $ready = Call-Side $side 'wait.until' @{
        timeoutMs = 8000; scene = 'Greymoor_08'; heroCanInput = $true; heroOnGround = $true; heroXMin = 8.5
    } 12
    Write-Evidence $side 'west-exit-start' $ready
    $route = Call-Side $side 'input.route' @{scene = 'Greymoor_08'; steps = @(
        @{ms = 5000; keys = @('Left')},
        @{ms = 5000; keys = @('Left')},
        @{ms = 5000; keys = @('Left')}
    )} 25
    Write-Evidence $side 'west-exit' $route
    if ($route.phase -ne 'entered' -or $route.scene -ne 'Belltown_06' -or $route.gate -ne 'right1') {
        throw "$($profiles[$side]) did not walk through Greymoor_08/left2 into Belltown_06/right1. See $($roomCase.CaseDirs[$side])."
    }
    Write-Host "$($profiles[$side]) walked through the opened Bell Wall Gate and entered Belltown_06/right1."
}

try {
    $roomCase = Initialize-RoomTestCase $profiles $fixtures $Port 'native-moorwing' $fixture $false $started -SkipBuild ([bool]$UsePrebuilt) -SequentialJoin $true
    Enter-Native 0
    Enter-Native 1
    for ($side = 0; $side -lt 2; $side++) {
        $state = Call-Side $side 'legacy' @{target = '@verify-state'; slot = $side + 1}
        Write-Evidence $side 'fight-fixture' $state
        if ($state.'cheat.nativeInvincibility' -cne 'FullInvincible') {
            throw "Side $side reached Greymoor_08 without native test invincibility."
        }
    }
    Walk-IntoFight 0
    Walk-IntoFight 1
    Confirm-Fight 0
    Confirm-Fight 1
    $before = Read-Fight 0
    $bossPath = ($before.objects | Where-Object { $_.name -eq 'Vampire Gnat' -and $_.active } | Select-Object -First 1).path
    if (!$bossPath) { throw 'Moorwing was missing before the fight.' }
    $fightVisits = @(0, 0)
    for ($side = 0; $side -lt 2; $side++) {
        $gateBefore = Read-Gate $side
        $fightVisits[$side] = $gateBefore.visit
        Write-Evidence $side 'gate-before' $gateBefore
        if (!(Gate-Blocks $gateBefore)) { throw "Side $side was missing the closed arena barrier before the fight." }
    }
    $null = Call-Side 0 'legacy' @{target = '@combat'; slot = 1}
    if ($VerifyStunFlash) { Confirm-StunFlash $bossPath }
    $attacks = [Collections.Generic.List[object]]::new()
    if ($VerifyPerformanceAndPassage) {
        for ($side = 0; $side -lt 2; $side++) {
            $capture = Call-Side $side 'debug.motion' @{seconds = 120; frameCounters = $true}
            if (!$capture.started) { throw "The frame recorder for $($profiles[$side]) did not start." }
            $frameTraceActive[$side] = $true
        }
    }
    Write-Host 'Starting guest-only needle attacks on Moorwing.'

    $deadline = [DateTime]::UtcNow.AddSeconds(110)
    $defeated = $false
    $sawSlashReplica = $false
    do {
        $authority = Read-Fight 0
        if ($authority.playerData.defeatedVampireGnatBoss) { $defeated = $true; break }
        $guest = Read-Fight 1
        if ($VerifyAttackRetirement -and !$sawSlashReplica -and
            @($guest.objects | Where-Object { $_.active -and $_.name -ceq 'Thread Sphere Slash [visual]' }).Count) {
            $sawSlashReplica = $true
            Write-Evidence 1 'active-pooled-slash' $guest
        }
        $target = $guest.objects | Where-Object { $_.path -ceq $bossPath -and $_.active -and !$_.health.dead } | Select-Object -First 1
        if ($guest.hero.canAttack -and $target -and !$target.health.invincible -and @($target.colliders | Where-Object active).Count) {
            $attack = Invoke-RoomRpc $roomCase.Runs[1].Data 'legacy' @{target = '@combat-attack'; argument = $bossPath; slot = 2} 15
            $attacks.Add([ordered]@{time = [DateTime]::UtcNow.ToString('o'); before = ($authority.objects | Where-Object path -CEQ $bossPath | Select-Object -First 1); attack = $attack})
        }
        Start-Sleep -Milliseconds 180
    } while ([DateTime]::UtcNow -lt $deadline)
    if (!$defeated -or $attacks.Count -eq 0) {
        Write-Evidence 1 'guest-attacks' ($attacks.ToArray())
        Write-Evidence 0 'failed-combat' (Read-Fight 0)
        Write-Evidence 1 'failed-combat' (Read-Fight 1)
        throw 'Guest needle attacks did not defeat Moorwing in the allotted fight.'
    }

    for ($side = 0; $side -lt 2; $side++) {
        $deadline = [DateTime]::UtcNow.AddSeconds(20)
        do {
            $end = Read-Fight $side
            $gate = Read-Gate $side
            $complete = $end.playerData.defeatedVampireGnatBoss -and !(Gate-Blocks $gate)
            if (!$complete) { Start-Sleep -Milliseconds 180 }
        } while (!$complete -and [DateTime]::UtcNow -lt $deadline)
        Write-Evidence $side 'terminal' $end
        Write-Evidence $side 'terminal-gate' $gate
        if (!$complete) { throw "Side $side did not reach the native defeat flag and gate release." }
    }
    for ($side = 0; $side -lt 2; $side++) {
        if ($frameTraceActive[$side]) { Save-FightFrameTrace $side }
    }
    Write-Evidence 1 'guest-attacks' ($attacks.ToArray())
    $hostLog = $roomCase.Runs[0].Data.liveBepInExLog
    $hitPattern = 'event=combat\.damage .* enemy="' + [regex]::Escape($bossPath) + '" .* attack=Nail hpBefore=-?\d+ hpAfter=-?\d+ dead=(?:True|False)'
    $authorityHits = @(Select-String -LiteralPath $hostLog -Pattern $hitPattern |
        Where-Object { $_.LineNumber -gt $roomCase.LogOffsets[$hostLog] } | ForEach-Object Line)
    Write-Evidence 0 'authority-hits' $authorityHits
    $guestLog = $roomCase.Runs[1].Data.liveBepInExLog
    $since = $roomCase.LogOffsets[$guestLog]
    $burst = @(Select-String -LiteralPath $guestLog -SimpleMatch '[boss-outcome] Vampire Gnat Corpse final hit prefab=Boss Death FinalHit(Clone) active=True' |
        Where-Object { $_.LineNumber -gt $since })
    if ($burst.Count -ne 1) { throw "Expected one native Moorwing final hit on the killing guest, observed $($burst.Count)." }
    $lethalPattern = 'source="SilkConnect forwarded native hit\[0\]" owner=unknown attack=Nail hpBefore=\d+ (?:hpAfter=-?0\b|hpAfter=-\d+\b|hpAfter=\d+ dead=True\b)'
    if ($authorityHits.Count -eq 0 -or $authorityHits[-1] -notmatch $lethalPattern) {
        throw 'Moorwing was defeated but the authoritative guest killing blow was not recorded.'
    }
    Write-Evidence 1 'final-hit' @($burst | ForEach-Object { @{line = $_.Line; lineNumber = $_.LineNumber} })
    Write-Host "Verified one active native final-hit burst on the killing guest and native gate release on both clients. $($roomCase.CaseDirs -join ', ')"
    if ($VerifyLocalAftermath) {
        foreach ($side in 0,1) {
            $sideLog = $roomCase.Runs[$side].Data.liveBepInExLog
            $local = @(Select-String -LiteralPath $sideLog -Pattern '\[boss-outcome\] local aftermath owns effects corpse=Vampire Gnat Corpse' |
                Where-Object { $_.LineNumber -gt $roomCase.LogOffsets[$sideLog] })
            Write-Evidence $side 'local-aftermath' @($local | ForEach-Object Line)
            if ($local.Count -ne 1) { throw "Expected one locally owned Moorwing aftermath on side $side, found $($local.Count)." }
        }
    }
    Confirm-CameraSettled $fightVisits
    Confirm-FightMusic
    if ($VerifyRoars) { Confirm-Roars }
    if ($VerifyAttackRetirement) { Confirm-AttackRetirement $sawSlashReplica }
    if ($VerifyPerformanceAndPassage) {
        Cross-OpenedGate 0
        Cross-OpenedGate 1
    }
} finally {
    try {
        for ($side = 0; $side -lt 2; $side++) {
            if ($frameTraceActive[$side]) { Save-FightFrameTrace $side }
        }
    } finally {
        Stop-RoomTestClients $started
    }
}

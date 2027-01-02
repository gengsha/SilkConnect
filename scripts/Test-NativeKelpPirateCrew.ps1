[CmdletBinding()]
param(
    [string]$HostProfile = 'native-bell-a',
    [string]$GuestProfile = 'native-bell-b',
    [int]$Port = 28568,
    [switch]$VerifyCannonAudio,
    [switch]$ProjectileSilence,
    [switch]$UsePrebuilt
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
$profiles = @($HostProfile, $GuestProfile)
$fixtures = @((Join-Path $PSScriptRoot '../artifacts/fixtures/host-default.dat'),
    (Join-Path $PSScriptRoot '../artifacts/fixtures/guest-default.dat'))
$started = [Collections.Generic.List[string]]::new()
$scene = 'Bay_Cave_11'
$previousScene = 'Bay_Cave_02'
$bossName = 'Bay Pirate Hulk Kelp Variant'
$corpseName = 'Corpse Bay Pirate Hulk Kelp'
$replicaMeshName = 'SilkConnect Kelp Replica Mesh'
$jellyName = 'Bay Jelly Tiny Recycle Variant'
$bombName = 'Bay Kelp Jelly Bomb'
$visibleTracks = [Collections.Generic.List[object]]::new()
$movementFrames = @{}
$fixture = @{
    cheats = @{ invincible = $true }
    stats = @{ needleUpgrades = 4 }
    crest = @{ id = 'Hunter' }
    playerFlags = @{ encounteredKelpPirateCrew = $false; defeatedKelpPirateCrew = $false }
}

function Call-Side([int]$side, [string]$method, [hashtable]$parameters, [int]$timeout = 15) {
    (Invoke-RoomRpc $roomCase.Runs[$side].Data $method $parameters $timeout).data
}

function Save-Side([int]$side, [string]$label, $data) {
    $data | ConvertTo-Json -Depth 18 | Set-Content -LiteralPath (Join-Path $roomCase.CaseDirs[$side] "$label.json") -Encoding UTF8
}

function Read-Arena([int]$side) {
    Call-Side $side 'scene.query' @{
        rootNames = @('Battle Scene', 'Battle Return Scene', 'left1')
        nameRegex = '^(?:Battle Scene|Battle Return Scene|Bay Pirate .+Kelp Variant(?: \(\d+\))?|Inspect Region|Battle Gate Kelp|Collectable Item Pickup Return|left1)$'
        includeInactive = $true
        playerDataFields = @('encounteredKelpPirateCrew', 'defeatedKelpPirateCrew')
        limit = 48
    }
}

function Read-Inspect($arena) {
    $arena.objects | Where-Object path -CEQ "Battle Scene[0]/Wave Final[0]/${bossName}[0]/Inspect Region[0]"
}

function Confirm-InspectCleared([int]$side, $arena, [string]$stage) {
    $inspect = Read-Inspect $arena
    if (!$inspect.interaction -or $inspect.interaction.available -or $inspect.interaction.showing) {
        $failures.Add("$($profiles[$side]) still had an interactable or visible opening prompt at $stage.")
    }
}

function Gate-Blocks($arena) {
    $gate = $arena.objects | Where-Object name -CEQ 'Battle Gate Kelp'
    if (@($gate.colliders | Where-Object { $_ -and !$_.trigger }).Count -ne 1) {
        throw 'The authored Battle Gate Kelp collider is missing or ambiguous.'
    }
    @($gate.colliders | Where-Object { $_.active -and !$_.trigger }).Count -eq 1
}

function Read-Targets($arena) {
    $arena.objects | Where-Object {
        $_.path -cmatch '^Battle Scene\[0\]/Wave (1|2|2a|Final)\[0\]/' -and
        $_.active -and $_.health -and !$_.health.dead -and !$_.health.invincible -and
        @($_.colliders | Where-Object { $_.active -and !$_.trigger }).Count
    }
}


function Test-Rendered($item) {
    $item.active -and @($item.renderers | Where-Object { $_.enabled -and $_.isVisible -and !$_.forceRenderingOff }).Count -gt 0
}

function Save-MovementFrame([string]$phase, $track) {
    $specs = foreach ($side in 0, 1) {
        @{ RunData = $roomCase.Runs[$side].Data; Method = 'screenshot'; Params = @{ windowFrame = $true }; TimeoutSeconds = 12 }
    }
    $frames = @(Invoke-RoomRpcParallel $specs)
    foreach ($side in 0, 1) {
        $path = $frames[$side].data.path
        Copy-Item -LiteralPath $path -Destination (Join-Path $roomCase.CaseDirs[$side] "movement-$phase.png")
        Save-Side $side "movement-$phase" $track.boss[$side]
    }
    $movementFrames[$phase] = $track.boss
}

function Get-ArmedJellies($Frame) {
    # The HealthManager hurtbox is off in flight. The native contact hitbox is
    # a separate DamageHero child and has no renderer of its own.
    foreach ($root in $Frame.objects) {
        if ($root.name -cnotlike "$jellyName*" -or !(Test-Rendered $root)) { continue }
        $contact = $Frame.objects | Where-Object { $_.path -ceq "$($root.path)/Collider Attack[0]" }
        if ($contact.active -and @($contact.colliders | Where-Object active).Count) { $root }
    }
}

function Confirm-ProjectileSilence {
    # Hold both reliable and pose traffic only on the replica. The native host keeps playing.
    $query = @{rootNames=@($jellyName, "$jellyName(Clone)"); nameRegex='^(Bay Jelly Tiny Recycle Variant.*|Collider Attack|Collider Burst)$';
        includeInactive=$false; includePersistent=$true; includeRenderers=$true; limit=32}
    # Tiny Attack also plays during Antic Spawn, before the native collider arms.
    # Select a real contact window before withholding any packets.
    $deadline = [DateTime]::UtcNow.AddSeconds(10)
    do {
        $flight = Call-Side 1 'scene.query' $query
        $armed = @(Get-ArmedJellies $flight)
        if ($armed.Count) { break }
    } while ([DateTime]::UtcNow -lt $deadline)
    Save-Side 1 'flight-armed' $flight
    if (!$armed.Count) { throw 'No active attack collider after Antic Spawn.' }
    try {
        foreach ($channel in 'recv:Combat','recv:CombatPose') {
            $null = Call-Side 1 'fault.inject' @{target='network';channel=$channel;mode='delayMs';ms=7000}
        }
        $before = Call-Side 1 'scene.query' $query
        Save-Side 1 'flight-before-silence' $before
        $live = @(Get-ArmedJellies $before | Where-Object { $_.path -cin $armed.path })
        if (!$live.Count) { throw 'No live replica attack with enabled collider at the start of the interruption.' }
        $deadline = [DateTime]::UtcNow.AddSeconds(5)
        do {
            $after = Call-Side 1 'scene.query' $query
            $held = @($after.objects | Where-Object { $_.path -cin $live.path -and $_.active })
            $unsafe = @($held | Where-Object {
                $rootPath = $_.path
                $contact = @($after.objects | Where-Object { $_.path -ceq "$rootPath/Collider Attack[0]" })
                $contact.Count -ne 1 -or @($contact.colliders | Where-Object enabled).Count -or
                    @($_.colliders | Where-Object active).Count -or !$_.renderers.Count -or
                    @($_.renderers | Where-Object { !$_.forceRenderingOff }).Count
            })
            if ($held.Count -eq $live.Count -and !$unsafe.Count) { break }
            Start-Sleep -Milliseconds 100
        } while ([DateTime]::UtcNow -lt $deadline)
        Save-Side 1 'flight-after-silence' $after
        $fault = Call-Side 1 'fault.status' @{}
        Save-Side 1 'flight-interruption' $fault
        if ($held.Count -ne $live.Count -or $unsafe.Count -or !$fault.network.delayedCount) {
            throw 'Guest retained contact/rendering, lost the original replica, or had no delayed frames.'
        }
        $hostState = Read-Arena 0
        Save-Side 0 'flight-authority' $hostState
        if (!(Gate-Blocks $hostState) -or $hostState.playerData.defeatedKelpPirateCrew) { throw 'Host left the encounter.' }
        Write-Host "PASS: matched native barrage, $($live.Count) silent guest attacks hidden and colliders disabled; host remains in battle."
    } finally {
        $null = Call-Side 1 'fault.clear' @{target='network'}
    }
}

function Observe-Presentation([hashtable]$observed, [bool]$captureMovement = $false) {
    $query = @{
        rootNames = @('Battle Scene', $jellyName, "$jellyName(Clone)", $bombName, "$bombName(Clone)", $corpseName, "$corpseName(Clone)", $replicaMeshName)
        nameRegex = '^(?:Bay Pirate Hulk Kelp Variant|Corpse Bay Pirate Hulk Kelp(?:\(Clone\))?|Bay Jelly Tiny Recycle Variant(?:\(Clone\))?|Bay Kelp Jelly Bomb(?:\(Clone\))?|Pt Run|Pt Tele Antic|SilkConnect Kelp Replica Mesh)$'
        includeInactive = $false; includePersistent = $true; includeRenderers = $true; limit = 32
    }
    $specs = foreach ($side in 0, 1) {
        @{ RunData = $roomCase.Runs[$side].Data; Method = 'scene.query'; Params = $query; TimeoutSeconds = 8 }
    }
    $samples = @(Invoke-RoomRpcParallel $specs | ForEach-Object data)
    $bosses = @($null, $null)
    $jellies = @($null, $null)
    $bombs = @($null, $null)
    $corpses = @($null, $null)
    foreach ($side in 0, 1) {
        $objects = $samples[$side].objects
        $bosses[$side] = $objects | Where-Object name -CEQ $bossName | Select-Object -First 1
        $jellies[$side] = @($objects | Where-Object { $_.name -clike "$jellyName*" -and $_.spriteAnimation.clip -ceq 'Tiny Attack' -and (Test-Rendered $_) })
        $bombs[$side] = @($objects | Where-Object { $_.name -clike "$bombName*" -and (Test-Rendered $_) })
        $corpses[$side] = $objects | Where-Object { $_.name -clike "$corpseName*" -and (Test-Rendered $_) } | Select-Object -First 1
        if ($corpses[$side].spriteAnimation.clip -cin @('Death Air','Death Land')) {
            $key = "$side/$($corpses[$side].spriteAnimation.clip)"
            if (!$observed[$key]) { Save-Side $side ($corpses[$side].spriteAnimation.clip -replace ' ', '-') $corpses[$side] }
            $observed[$key] = $true
        }
    }
    $display = $samples[1].objects | Where-Object name -CEQ $replicaMeshName | Select-Object -First 1
    if (($bosses[0] -or $bosses[1] -or $corpses[0] -or $corpses[1]) -and $visibleTracks.Count -lt 640) {
        $track = [ordered]@{ time = [DateTime]::UtcNow.ToString('o'); boss = $bosses; display = $display; spike = $jellies; bomb = $bombs; corpse = $corpses }
        $visibleTracks.Add($track)
        if ($captureMovement -and (Test-Rendered $bosses[0]) -and (Test-Rendered $display)) {
            if (!$movementFrames.ContainsKey('start') -and $bosses[0].spriteAnimation.clip -cin @('Wake', 'Sing', 'Idle')) {
                Save-MovementFrame 'start' $track
            }
            if ($movementFrames.ContainsKey('start')) {
                $start = $movementFrames['start']
                if (!$movementFrames.ContainsKey('air') -and $bosses[0].y -gt $start[0].y + 3 -and
                    $bosses[1].y -gt $start[1].y + 3) {
                    Save-MovementFrame 'air' $track
                }
                if (!$movementFrames.ContainsKey('ground-shift') -and
                    [Math]::Abs($bosses[0].x - $start[0].x) -gt 4 -and [Math]::Abs($bosses[1].x - $start[1].x) -gt 4 -and
                    [Math]::Abs($bosses[0].y - $start[0].y) -lt 1 -and [Math]::Abs($bosses[1].y - $start[1].y) -lt 1) {
                    Save-MovementFrame 'ground-shift' $track
                }
            }
        }
    }
    if (!$observed.ContainsKey('barrage')) {
        $matched = @($jellies[1] | Where-Object {
            $guestJelly = $_
            @($jellies[0] | Where-Object {
                [Math]::Abs($_.x - $guestJelly.x) -le 3 -and [Math]::Abs($_.y - $guestJelly.y) -le 3 -and
                [Math]::Abs($_.z - $guestJelly.z) -le 0.25
            }).Count
        })
        if ($matched.Count -ge 2) {
            $observed['barrage'] = $true
            foreach ($side in 0, 1) { Save-Side $side 'live-barrage' $samples[$side] }
        } elseif ($jellies[0].Count -and !$observed.ContainsKey('barrage-probe')) {
            $observed['barrage-probe'] = $true
            foreach ($side in 0, 1) { Save-Side $side 'live-barrage-probe' $samples[$side] }
        }
    }
    foreach ($name in 'Pt Run', 'Pt Tele Antic') {
        foreach ($side in 0, 1) {
            $key = "$side/$name"
            if ($observed[$key]) { continue }
            $rendered = $samples[$side].objects | Where-Object {
                $_.name -ceq $name -and $_.path.StartsWith("Battle Scene[0]/Wave Final[0]/${bossName}[0]/", [StringComparison]::Ordinal) -and
                $_.particles.count -gt 0 -and
                @($_.renderers | Where-Object { $_.enabled -and $_.isVisible -and !$_.forceRenderingOff }).Count
            } | Select-Object -First 1
            if ($rendered) {
                $observed[$key] = $true
                Save-Side $side "live-$($name.Replace(' ', '-'))" $samples[$side]
            }
        }
    }
}

function Confirm-Tracks {
    Save-Side 1 'dual-presentation-tracks' ($visibleTracks.ToArray())
    foreach ($phase in 'start', 'air', 'ground-shift') {
        if (!$movementFrames.ContainsKey($phase)) { $failures.Add("No paired window frames captured for boss movement phase $phase.") }
    }
    $paired = @($visibleTracks | Where-Object { (Test-Rendered $_.boss[0]) -and $_.boss[1] -and (Test-Rendered $_.display) })
    if ($paired.Count -lt 12) { $failures.Add('Too few paired visible boss poses to verify movement.') }
    else {
        $motion = foreach ($side in 0, 1) {
            $x = $paired | ForEach-Object { $_.boss[$side].x } | Measure-Object -Minimum -Maximum
            $y = $paired | ForEach-Object { $_.boss[$side].y } | Measure-Object -Minimum -Maximum
            [pscustomobject]@{ xSpan = $x.Maximum - $x.Minimum; ySpan = $y.Maximum - $y.Minimum }
        }
        $matched = @($paired | Where-Object {
            [Math]::Abs($_.boss[0].x - $_.boss[1].x) -le 2.75 -and [Math]::Abs($_.boss[0].y - $_.boss[1].y) -le 2.75
        }).Count
        $aligned = @($paired | Where-Object {
            $boss = $_.boss[1]
            [Math]::Abs($boss.x - $_.display.x) -lt 0.5 -and [Math]::Abs($boss.y - $_.display.y) -lt 0.5 -and
                !@($boss.renderers | Where-Object { $_.enabled -and !$_.forceRenderingOff }).Count
        }).Count
        Save-Side 1 'boss-movement' @{ host = $motion[0]; guest = $motion[1]; matched = $matched; paired = $paired.Count; displayAligned = $aligned }
        if ($aligned -lt 0.95 * $paired.Count) { $failures.Add('Guest display mesh did not replace the original and follow the boss.') }
        if ($motion[0].xSpan -lt 4 -or $motion[0].ySpan -lt 3 -or
            $motion[1].xSpan -lt 0.65 * $motion[0].xSpan -or $motion[1].ySpan -lt 0.65 * $motion[0].ySpan -or
            $matched -lt 0.65 * $paired.Count) { $failures.Add('Guest boss did not follow both ground travel and ascent.') }
    }
    foreach ($side in 0, 1) {
        foreach ($clip in 'Death Air', 'Death Land') {
            if (!$observed["$side/$clip"]) { $failures.Add("$($profiles[$side]) did not render the native corpse clip $clip.") }
        }
        $formedBombs = @($visibleTracks | ForEach-Object { $_.bomb[$side] } | Where-Object { $_.spriteAnimation.clip -cin @('Jelly Bomb Form', 'Jelly Bomb Idle') })
        if (!$formedBombs.Count) { $failures.Add("$($profiles[$side]) did not render airborne formed jelly bombs.") }
        $flights = @($visibleTracks | ForEach-Object { $_.spike[$side] } | Group-Object path | Where-Object {
            $height = $_.Group | Measure-Object y -Minimum -Maximum
            $_.Count -ge 2 -and ($height.Maximum - $height.Minimum) -ge 2.5
        })
        if (!$flights.Count) { $failures.Add("$($profiles[$side]) did not show a moving Tiny Attack spike across multiple samples.") }
    }
}

function Read-Wayfinder([int]$side) {
    Call-Side $side 'scene.query' @{
        components = @('CollectableItemPickup'); includeInactive = $true; limit = 30
        sceneBools = @(@{ scene = $scene; id = 'Collectable Item Pickup Return' }, @{ scene = $scene; id = 'Pickup' })
    }
}

function Confirm-WayfinderCleared([int]$side, $reward, [string]$stage) {
    $stones = @($reward.objects | Where-Object { $_.pickup.item -ceq 'Bay Wayfinder Stone' })
    if (@($reward.sceneBools | Where-Object value -EQ $true).Count -ne 2 -or
        !$stones.Count -or @($stones | Where-Object { $_.pickup.amount -ne 1 }).Count) {
        $failures.Add("$($profiles[$side]) did not retain exactly one stone and both native marks at $stage.")
    }
    if (@($stones | Where-Object { $_.interaction.available -or $_.interaction.showing }).Count) {
        $failures.Add("$($profiles[$side]) showed a leftover Wayfinder Stone interaction at $stage.")
    }
}

function Confirm-WayfinderStone {
    $deadline = [DateTime]::UtcNow.AddSeconds(10)
    do {
        $before = Read-Wayfinder 0
        $stone = $before.objects | Where-Object {
            $_.pickup.ready -and !$_.pickup.consumed -and $_.interaction.available -and $_.pickup.item -ceq 'Bay Wayfinder Stone'
        } | Select-Object -First 1
        if ($stone) { break }
        Start-Sleep -Milliseconds 170
    } while ([DateTime]::UtcNow -lt $deadline)
    Save-Side 0 'wayfinder-before' $before
    Save-Side 1 'wayfinder-before' (Read-Wayfinder 1)
    if (!$stone -or $stone.pickup.amount -ne 0) { throw 'Host did not expose an unclaimed Wayfinder Stone.' }
    Save-Side 0 'wayfinder-native-claim' (Call-Side 0 'fsm.act' @{ path = $stone.path; action = 'pickupInstant' })
    foreach ($side in 0, 1) {
        $wait = Call-Side $side 'wait.until' @{
            timeoutMs = 16000; scene = $scene; sceneBool = @(@{ scene = $scene; id = 'Collectable Item Pickup Return'; value = $true })
        } 27
        Save-Side $side 'wayfinder-receipt-wait' $wait
        $reward = Read-Wayfinder $side
        Save-Side $side 'wayfinder-aftermath' $reward
        Confirm-WayfinderCleared $side $reward 'after one shared claim'
    }
    $guestLog = $roomCase.Runs[1].Data.liveBepInExLog
    if (!@(Select-String -LiteralPath $guestLog -SimpleMatch '[progress] replayed native Bay Wayfinder Stone pickup' |
            Where-Object { $_.LineNumber -gt $roomCase.LogOffsets[$guestLog] }).Count) {
        throw 'Guest did not run the native Wayfinder Stone pickup callback.'
    }
    foreach ($side in 0, 1) {
        $null = Call-Side $side 'input.route' @{ scene = $scene; steps = @(
            @{ ms = 180; keys = @('Jump') }, @{ ms = 400; keys = @() }, @{ ms = 180; keys = @('Jump') }
        ) }
    }
}

function Read-CannonAudio([int]$side, [string]$pattern) {
    $audioLog = $roomCase.Runs[$side].Data.liveBepInExLog
    Select-String -LiteralPath $audioLog -Pattern $pattern | Where-Object { $_.LineNumber -gt $roomCase.LogOffsets[$audioLog] }
}

function Can-StrikeCannon($target) {
    if ($target.name -cne 'Bay Pirate Cannon Kelp Variant') { return $true }
    $firstWave = $target.path.StartsWith('Battle Scene[0]/Wave 1[0]/', [StringComparison]::Ordinal)
    if (!$firstWave -and $target.health.hp -gt 18) { return $true }
    $starts = @(Read-CannonAudio 0 ('cannon charge-start actor=' + [regex]::Escape($target.path) + ' emitter=(?<emitter>audio-emitter:-?\d+)'))
    if (!$starts.Count) { return $false }
    $start = $starts[-1]
    $emitter = [regex]::Escape($start.Matches[0].Groups['emitter'].Value)
    $stops = @(Read-CannonAudio 0 "cannon charge-stop emitter=$emitter reason=" | Where-Object { $_.LineNumber -gt $start.LineNumber })
    if ($firstWave) { return @(Read-CannonAudio 0 "cannon charge-stop emitter=$emitter reason=native-stop").Count -gt 0 }
    !$stops.Count
}

function Confirm-CannonAudio {
    $hostAudio = @(Read-CannonAudio 0 'cannon charge-(?:start|stop)|send scene-cue clip=pirate_cannon_shot\d')
    $guestAudio = @(Read-CannonAudio 1 '\[world-audio\].*(?:rock_roller_about_to_explode_loop|pirate_cannon_shot\d)')
    Save-Side 0 'cannon-audio' ($hostAudio.Line)
    Save-Side 1 'cannon-audio' ($guestAudio.Line)
    foreach ($reason in 'native-stop', 'owner-died') {
        $wave = if ($reason -eq 'native-stop') { 'Wave 1' } else { 'Wave 2a' }
        $startPattern = 'cannon charge-start actor=.*' + [regex]::Escape($wave + '[0]') + '/.* emitter=(audio-emitter:-?\d+)'
        $start = $hostAudio | Where-Object { $_.Line -match $startPattern } | Select-Object -First 1
        if (!$start -or $start.Line -notmatch $startPattern) { throw "No cannon charge started in $wave." }
        $emitter = [regex]::Escape($Matches[1])
        if (!@($hostAudio | Where-Object { $_.LineNumber -gt $start.LineNumber -and $_.Line -match "cannon charge-stop emitter=$emitter reason=$reason$" }).Count) {
            throw "$wave did not stop its cannon charge through $reason."
        }
        $playing = $null
        $matchedStops = 0
        foreach ($event in $guestAudio) {
            if ($event.Line -match "(?:replay clip=|drop muted key=)rock_roller_about_to_explode_loop.* emitter=$emitter$") {
                $playing = [int]($event.Line -match 'replay clip=')
                continue
            }
            if ($null -ne $playing -and $event.Line -match "scene loop-stop scope=153 clip=rock_roller_about_to_explode_loop emitter=$emitter stopped=$playing$") {
                $matchedStops++
                $playing = $null
            }
        }
        if (!$matchedStops -or $null -ne $playing) { throw "Guest did not handle the matched cannon charge stop for $wave." }
    }
    if (!@($guestAudio | Where-Object { $_.Line -match '(?:replay clip=|drop muted key=)pirate_cannon_shot\d' }).Count) {
        throw 'Guest did not receive a regular cannon shot.'
    }
    Write-Host 'PASS: cannon charge audio ends on normal fire and on a lethal interruption, with matched guest stop events.'
}

function Confirm-Roars {
    $events = @(@(), @())
    for ($side = 0; $side -lt 2; $side++) {
        $sideLog = $roomCase.Runs[$side].Data.liveBepInExLog
        $direction = if ($side -eq 0) { 'send' } else { 'replay' }
        $pattern = "\[boss-cue\] roar $direction state=(?<state>.+?) event=(?<event>START|BURST|END) sequence=(?<sequence>\d+)(?: emitterState=(?<emitter>.*))?"
        $events[$side] = @(Select-String -LiteralPath $sideLog -Pattern $pattern |
            Where-Object { $_.LineNumber -gt $roomCase.LogOffsets[$sideLog] } | ForEach-Object {
                $groups = $_.Matches[0].Groups
                [pscustomobject]@{ state = $groups['state'].Value; event = $groups['event'].Value;
                    sequence = [uint32]$groups['sequence'].Value; emitter = $groups['emitter'].Value }
            })
        Save-Side $side 'native-roars' $events[$side]
    }
    foreach ($state in 'Wake Roar', 'Summon Roar') {
        if (!@($events[0] | Where-Object { $_.state -ceq $state -and $_.event -cin @('START', 'BURST') }).Count) {
            $failures.Add("Host did not publish the native roar in $state.")
        }
    }
    if (!@($events[0] | Where-Object { $_.event -ceq 'END' -and $_.state -ceq 'Wake Roar' }).Count) {
        $failures.Add('Host did not publish the end of the boss entrance roar.')
    }
    foreach ($event in $events[0]) {
        $matches = @($events[1] | Where-Object {
            $_.sequence -eq $event.sequence -and $_.state -ceq $event.state -and $_.event -ceq $event.event -and
            ($event.event -ceq 'END' -or $_.emitter -cmatch '^(Emit|Burst|Re Start|Re Burst)')
        })
        if ($matches.Count -ne 1) {
            $failures.Add("Guest native emitter did not replay $($event.state) $($event.event) (sequence $($event.sequence)).")
        }
    }
}

function Move-Natively([int]$side, [string]$source, [string]$target, [string]$gate, [string]$label, [hashtable[]]$steps) {
    $route = Call-Side $side 'input.route' @{ scene = $source; steps = $steps }
    Save-Side $side $label $route
    if ($route.phase -cne 'entered' -or $route.scene -cne $target -or $route.gate -cne $gate) {
        throw "$($profiles[$side]) did not cross from $source to $target/$gate. See $($roomCase.CaseDirs[$side])/$label.json."
    }
    Write-Host "$($profiles[$side]) entered $target/$gate natively."
}

function Place-InRoom([int]$side, [string]$stage) {
    $place = Call-Side $side 'legacy' @{ target = '@combat-place-kelp-pirate-crew'; argument = $stage; slot = $side + 1 }
    Save-Side $side "placement-$stage" $place
    if (!$place.x) { throw "$($profiles[$side]) $stage placement failed: $($place.error)" }
    $ready = Call-Side $side 'wait.until' @{
        timeoutMs = 5000; scene = $scene; roomReady = $true; heroOnGround = $true; heroCanInput = $true
        heroXMin = $place.x - 0.5; heroXMax = $place.x + 0.5; heroYMin = $place.floorY; heroYMax = $place.y + 0.5
    } 8
    Save-Side $side "grounded-$stage" $ready
    if (!$ready.matched) { throw "$($profiles[$side]) did not land after $stage placement." }
    $place
}

$attacks = [Collections.Generic.List[object]]::new()
$failures = [Collections.Generic.List[string]]::new()
$attacker = 1
try {
    $roomCase = Initialize-RoomTestCase $profiles $fixtures $Port 'native-kelp-pirate-crew' $fixture $false $started `
        -SkipBuild ([bool]$UsePrebuilt) -SequentialJoin $true
    foreach ($side in 0, 1) {
        $run = $roomCase.Runs[$side].Data
        Write-Host "$($profiles[$side]) game=$($run.gameVersion) steam=$($run.steamBuild) plugin=$($run.pluginSha256) harness=$($run.testHarnessSha256)"
        $staged = Call-Side $side 'legacy' @{ target = $previousScene; argument = 'right1'; slot = $side + 1 } 40
        Save-Side $side 'previous-room' $staged
        Move-Natively $side $previousScene $scene 'left1' 'native-entry' @(
            @{ ms = 250; keys = @('Left') }, @{ ms = 2500; keys = @('Right') }
        )
    }

    foreach ($side in 0, 1) {
        $placement = Place-InRoom $side 'inspect'
        $approach = Call-Side $side 'input.route' @{ scene = $scene; steps = @(
            @{ ms = 1100; keys = @('Right'); stopWhen = @{ xGte = $placement.inspectX } }
        ) }
        Save-Side $side 'inspect-approach' $approach
        $before = Read-Arena $side
        Save-Side $side 'arena-before' $before
        if (!(Read-Inspect $before).interaction.available -or
            $before.playerData.encounteredKelpPirateCrew -or $before.playerData.defeatedKelpPirateCrew -or
            [Math]::Abs($before.hero.x - $placement.inspectX) -gt 1.5) {
            throw "$($profiles[$side]) did not reach the fresh inspect prompt."
        }
    }

    # The host uses the native prompt. The guest stays beside it and observes the shared encounter.
    $inspect = Call-Side 0 'input.route' @{ scene = $scene; steps = @(@{ ms = 160; keys = @('Up') }) }
    Save-Side 0 'native-inspect' $inspect
    $deadline = [DateTime]::UtcNow.AddSeconds(14)
    do {
        $hostArena = Read-Arena 0
        $hostStarted = $hostArena.playerData.encounteredKelpPirateCrew -and (Gate-Blocks $hostArena) -and @(Read-Targets $hostArena).Count
        $guestArena = Read-Arena 1
        $guestStarted = $guestArena.playerData.encounteredKelpPirateCrew -and (Gate-Blocks $guestArena) -and @(Read-Targets $guestArena).Count
        if ($hostStarted -and $guestStarted) { break }
        Start-Sleep -Milliseconds 170
    } while ([DateTime]::UtcNow -lt $deadline)
    Save-Side 0 'battle-entry' $hostArena
    Save-Side 1 'battle-entry' $guestArena
    if (!$hostStarted) { throw 'Host never entered the first native wave with the battle gate shut.' }
    if (!$guestStarted) {
        $failures.Add('Host started the four-wave encounter, but the guest did not get the synchronized first wave and closed gate.')
        $attacker = 0
        Write-Host "$($failures[-1]) Continuing with host needle attacks to observe native completion and compare both endpoints."
    }

    Confirm-InspectCleared 0 $hostArena 'native opening'
    Confirm-InspectCleared 1 $guestArena 'same-room opening'
    if ($ProjectileSilence -and (!$guestStarted -or $failures.Count)) { throw 'Both clients must enter the native fight.' }
    if ($guestStarted -and !$ProjectileSilence) {
        $null = Place-InRoom 1 'outside'
        Move-Natively 1 $scene $previousScene 'right1' 'mid-battle-exit' @(@{ ms = 2500; keys = @('Left') })
        Move-Natively 1 $previousScene $scene 'left1' 'mid-battle-reentry' @(
            @{ ms = 250; keys = @('Left') }, @{ ms = 2500; keys = @('Right') }
        )
        $lateReady = Call-Side 1 'wait.until' @{
            timeoutMs = 8000; scene = $scene; roomReady = $true; playerDataBool = @{ encounteredKelpPirateCrew = $true }
        } 11
        Save-Side 1 'late-entry-wait' $lateReady
        $lateArena = Read-Arena 1
        Save-Side 1 'late-entry' $lateArena
        Confirm-InspectCleared 1 $lateArena 'mid-battle reentry'
        $null = Place-InRoom 1 'join'
    }

    $observed = @{}
    $observeUntil = $null
    $deadline = [DateTime]::UtcNow.AddSeconds(150)
    $end = @($hostArena, $guestArena)
    do {
        $end = @((Read-Arena 0), (Read-Arena 1))
        if ($end[0].playerData.defeatedKelpPirateCrew -and !(Gate-Blocks $end[0])) { break }
        $arena = $end[$attacker]
        $target = Read-Targets $arena | Sort-Object path | Select-Object -First 1
        $finalWave = $target -and $target.name -ceq $bossName
        if ($ProjectileSilence) {
            # At full health the native boss never summoned. Match the reported
            # low-health phase using actual guest attacks, not an FSM or HP edit.
            if ($finalWave -and $target.health.hp -le 500) { $observed['lowHealth'] = $true }
            if ($observed['lowHealth']) {
                Observe-Presentation $observed
                if ($observed['barrage']) { Confirm-ProjectileSilence; return }
                continue
            }
        } else {
            if ($finalWave -and !$observeUntil) { $observeUntil = [DateTime]::UtcNow.AddSeconds(17) }
            if ($observeUntil) { Observe-Presentation $observed ($finalWave -and [DateTime]::UtcNow -lt $observeUntil) }
        }
        if ($arena.hero.canAttack -and $target -and ($ProjectileSilence -or !$finalWave -or [DateTime]::UtcNow -ge $observeUntil) -and
            (!$VerifyCannonAudio -or (Can-StrikeCannon $target))) {
            try {
                $attack = Call-Side $attacker 'legacy' @{ target = '@combat-attack'; argument = $target.path; slot = $attacker + 1 }
            } catch {
                if ($VerifyCannonAudio -and $_.Exception.Message.Contains('The hero cannot attack yet.')) { continue }
                throw
            }
            $attacks.Add([ordered]@{ time = [DateTime]::UtcNow.ToString('o'); side = $attacker; target = $target; receipt = $attack })
        }
        Start-Sleep -Milliseconds 150
    } while ([DateTime]::UtcNow -lt $deadline)

    if ($ProjectileSilence) { throw 'No matched live barrage in the fight.' }
    if ($end[0].playerData.defeatedKelpPirateCrew -and !(Gate-Blocks $end[0]) -and $attacker -eq 1) {
        $deadline = [DateTime]::UtcNow.AddSeconds(12)
        while ((!$end[1].playerData.defeatedKelpPirateCrew -or (Gate-Blocks $end[1])) -and [DateTime]::UtcNow -lt $deadline) {
            Start-Sleep -Milliseconds 170
            $end[1] = Read-Arena 1
        }
    }
    for ($side = 0; $side -lt 2; $side++) {
        Save-Side $side 'battle-aftermath' $end[$side]
        if (!$end[$side].playerData.defeatedKelpPirateCrew -or (Gate-Blocks $end[$side])) {
            $failures.Add("$($profiles[$side]) did not reach the native completion flag and open gate.")
        }
    }

    $hostLog = $roomCase.Runs[0].Data.liveBepInExLog
    $hitPattern = 'event=combat\.damage .* enemy="Battle Scene\[0\]/Wave Final\[0\]/' + [regex]::Escape($bossName) + '\[0\]" .* attack=Nail hpBefore='
    $bossHits = @(Select-String -LiteralPath $hostLog -Pattern $hitPattern |
        Where-Object { $_.LineNumber -gt $roomCase.LogOffsets[$hostLog] } | ForEach-Object Line)
    Save-Side 0 'boss-needle-hits' $bossHits
    if (!$bossHits.Count -or $bossHits[-1] -notmatch '(?:source="SilkConnect Encounter Hit\[0\]"|owner=remote:\d+) .*hpBefore=\d+ (?:hpAfter=-?0\b|hpAfter=-\d+\b|hpAfter=\d+ dead=True\b)') {
        $failures.Add('No authoritative guest killing blow was recorded for Kelp Pirate Crew.')
    }

    if ($observeUntil -and $end[0].playerData.defeatedKelpPirateCrew) {
        $deathDeadline = [DateTime]::UtcNow.AddSeconds(7)
        while ((!$observed['0/Death Land'] -or !$observed['1/Death Land']) -and [DateTime]::UtcNow -lt $deathDeadline) {
            Observe-Presentation $observed
            Start-Sleep -Milliseconds 110
        }
    }
    Confirm-Tracks
    if ($VerifyCannonAudio) { Confirm-CannonAudio }
    if ($end[0].playerData.defeatedKelpPirateCrew -and $end[1].playerData.defeatedKelpPirateCrew) { Confirm-WayfinderStone }
    $exitSides = @(1, 0 | Where-Object { !(Gate-Blocks $end[$_]) })
    foreach ($side in $exitSides) { $null = Place-InRoom $side 'exit' }
    foreach ($side in $exitSides) {
        Move-Natively $side $scene $previousScene 'right1' 'native-exit' @(@{ ms = 2500; keys = @('Left') })
    }
    if ($exitSides -contains 1 -and $end[1].playerData.defeatedKelpPirateCrew) {
        Move-Natively 1 $previousScene $scene 'left1' 'post-claim-reentry' @(
            @{ ms = 250; keys = @('Left') }, @{ ms = 2500; keys = @('Right') }
        )
        $returnArena = Read-Arena 1
        Save-Side 1 'arena-after-reentry' $returnArena
        if (!$returnArena.playerData.defeatedKelpPirateCrew -or (Gate-Blocks $returnArena)) {
            $failures.Add('Guest did not retain the native completion flag and open gate on reentry.')
        }
        Confirm-InspectCleared 1 $returnArena 'post-claim reentry'
        $returnReward = Read-Wayfinder 1
        Save-Side 1 'wayfinder-after-reentry' $returnReward
        Confirm-WayfinderCleared 1 $returnReward 'post-claim reentry'
        $null = Place-InRoom 1 'exit'
        Move-Natively 1 $scene $previousScene 'right1' 'post-claim-exit' @(@{ ms = 2500; keys = @('Left') })
    }
    Confirm-Roars
    if (!$observed['barrage']) { $failures.Add('Guest did not render the matched green jelly barrage.') }
    foreach ($name in 'Pt Run', 'Pt Tele Antic') {
        if (!$observed["1/$name"]) {
            $hostResult = if ($observed["0/$name"]) { 'host rendered it' } else { 'host rendering was not sampled' }
            Write-Warning "Guest rendering was not observed for $name ($hostResult)."
        }
    }
    if ($failures.Count) { throw ($failures -join ' ') }
    Write-Host 'PASS: Kelp Pirate Crew native entry, shared waves, matched boss travel, live spike flights and jelly bombs, native intro and combat roars, forwarded lethal needle strike, native corpse animations, both completion flags and gates, opening prompt stays gone for present and returning clients, one Wayfinder Stone per client, no duplicate pickup after claim or reentry, and native exit.'
} finally {
    try {
        if ($roomCase) { Save-Side $attacker 'needle-attacks' ($attacks.ToArray()) }
    } finally {
        Stop-RoomTestClients $started
    }
}

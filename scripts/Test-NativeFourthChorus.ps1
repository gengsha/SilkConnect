[CmdletBinding()]
param(
    [string]$HostProfile = 'p22-song04-a',
    [string]$GuestProfile = 'p22-song04-b',
    [ValidateRange(1024,65535)][int]$Port = 28338,
    [switch]$UsePrebuilt,
    [switch]$BeastflyHunt,
    [switch]$HelperFirst,
    [switch]$CapturePerformance,
    [switch]$LateGuestRecovery,
    [switch]$LateGuestBrokenFloor,
    [switch]$FullLateGuest
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
$profiles = @($HostProfile, $GuestProfile)
$fixtures = @((Join-Path $PSScriptRoot '../artifacts/fixtures/host-default.dat'), (Join-Path $PSScriptRoot '../artifacts/fixtures/guest-default.dat'))
$started = [Collections.Generic.List[string]]::new()
$fixture = @{
    abilities = @{ "Drifter's Cloak" = $true; 'Swift Step' = $true }
    playerFlags = @{ encounteredSongGolem = $true; defeatedSongGolem = $false }
    stats = @{ needleUpgrades = 2 }
    cheats = @{ invincible = $true }
}

if ($HelperFirst -and !$BeastflyHunt) { throw "HelperFirst requires BeastflyHunt." }
if ($BeastflyHunt) {
    $fixture.stats.needleUpgrades = 4
    if ($CapturePerformance -or $LateGuestRecovery -or $LateGuestBrokenFloor -or $FullLateGuest) { throw 'BeastflyHunt is a separate native-entry check.' }
    $fixture.playerFlags.defeatedSongGolem = $true
    $fixture.playerFlags.defeatedBoneFlyerGiant = $true
    $fixture.playerFlags.defeatedBoneFlyerGiantGolemScene = $false
    $fixture.quests = @{'Beastfly Hunt'='unseen'}
}

function Call-Side([int]$side, [string]$method, [hashtable]$parameters, [int]$timeout = 15) {
    (Invoke-RoomRpc $roomCase.Runs[$side].Data $method $parameters $timeout).data
}

function Save-Evidence([int]$side, [string]$label, $data) {
    $file = Join-Path $roomCase.CaseDirs[$side] "$label.json"
    [IO.File]::WriteAllText($file, ($data | ConvertTo-Json -Depth 20))
}

function Read-Arena([int]$side, [bool]$sampleMusic = $false) {
    Call-Side $side 'scene.query' @{
        nameRegex = '^(Boss Scene|song_golem|SG_head|Hand Damager|Start Range|Wall [LR]|CamLock Boss|CamLock Normal|Battle End Floor|Pre Activation Floor|Lava Plats|Hazard Saver|Song Golem Floor(?: \(\d+\))?)$'
        includeInactive = $true
        includeAdditive = $true
        includeMusic = $sampleMusic
        playerDataFields = @('hasBrolly', 'encounteredSongGolem', 'defeatedSongGolem')
        limit = 90
    }
}

function Arena-Object($arena, [string]$name) {
    $arena.objects | Where-Object name -CEQ $name | Select-Object -First 1
}

function Blocking-Walls($arena) {
    @($arena.objects | Where-Object { $_.name -cin @('Wall L','Wall R') } | ForEach-Object {
        $_.colliders | Where-Object { $_.active -and !$_.trigger }
    }).Count
}

function Enter-NativeGate([int]$side, [scriptblock]$beforeGate) {
    $staging = Call-Side $side 'legacy' @{ target = 'Bone_East_09'; argument = 'left2'; slot = $side + 1 } 40
    Save-Evidence $side 'staging' $staging
    if ($beforeGate) { & $beforeGate }
    $entry = Call-Side $side 'input.route' @{ scene = 'Bone_East_09'; steps = @(
        @{ ms = 290; keys = @('Right') },
        @{ ms = 2400; keys = @('Left') }
    ) } 12
    Save-Evidence $side 'native-entry' $entry
    if ($entry.phase -ne 'entered' -or $entry.scene -ne 'Bone_East_08' -or $entry.gate -ne 'right1') {
        throw "$($profiles[$side]) did not cross Bone_East_09/left2 into Bone_East_08/right1."
    }
}

function Test-BeastflyStage($view) {
    $actors = @($view.objects | Where-Object { $_.name -ceq 'Bone Flyer Giant' -and $_.health })
    $main = $view.objects | Where-Object path -CEQ 'Boss Scene[0]/Lava Plats[0]'
    $arena = $view.objects | Where-Object path -CEQ 'Boss Scene Beastfly[0]/Lava Plats[0]'
    $summon = $view.objects | Where-Object path -CEQ 'Boss Scene Beastfly[0]/Summon Enemies[0]'
    return $actors.Count -eq 1 -and $actors[0].active -and $actors[0].health.hp -gt 0 -and
        $null -ne $main -and !$main.active -and $arena.active -and $summon.active
}

function Test-BeastflyHuntEntry {
    $payload = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes('{"quests":{"Beastfly Hunt":"accepted"}}'))
    $holder = [int]$HelperFirst.IsPresent
    $helper = 1 - $holder
    $null = Call-Side $holder 'legacy' @{target='@state';slot=$holder+1;payload=$payload}
    Enter-NativeGate 0
    Enter-NativeGate 1
    $query = @{
        nameRegex='^(Boss Beastfly Loader|Boss Scene|Bone Flyer Giant|Lava Plats|Battle Gate.*|Start Range.*|Summon Enemies|Song Golem Floor 5|Wake Range)$'
        includeInactive=$true; includeAdditive=$true; includeRenderers=$true; wishName='Beastfly Hunt'
        playerDataFields=@('defeatedSongGolem','defeatedBoneFlyerGiant','defeatedBoneFlyerGiantGolemScene'); limit=80
    }
    $deadline = [DateTime]::UtcNow.AddSeconds(8)
    do {
        $views = @(foreach ($side in 0,1) { Call-Side $side 'scene.query' $query })
        $loaded = @(foreach ($view in $views) { Test-BeastflyStage $view })
        if ($loaded -notcontains $false) { break }
        Start-Sleep -Milliseconds 200
    } while ([DateTime]::UtcNow -lt $deadline)
    foreach ($side in 0,1) {
        $view = $views[$side]
        Save-Evidence $side 'beastfly-stage' $view
        if ($view.scene -cne 'Bone_East_08' -or !$view.ready -or !$view.playerData.defeatedSongGolem -or
            !$view.playerData.defeatedBoneFlyerGiant -or $view.playerData.defeatedBoneFlyerGiantGolemScene -or
            $view.wish.accepted -ne ($side -eq $holder) -or $view.wish.completed -or !(Arena-Object $view 'Boss Beastfly Loader')) {
            throw "Invalid quest or loader fixture on side $side."
        }
        Write-Host "Side $side accepted=$($view.wish.accepted) rematch stage=$($loaded[$side])"
    }
    if ($loaded -contains $false) { throw "Beastfly actor, summons or platforms missing: $($loaded -join '/')." }
    $initial = (Arena-Object $views[0] 'Bone Flyer Giant').health.hp
    foreach ($side in 1,0) {
        $placement = Call-Side $side 'legacy' @{target='@combat-approach-fourth-chorus';argument='beastfly';slot=$side+1}
        Save-Evidence $side 'beastfly-placement' $placement
        $null = Call-Side $side 'wait.until' @{scene='Bone_East_08';timeoutMs=5000;heroOnGround=$true;heroCanInput=$true;
            heroXMin=$placement.x-0.5;heroXMax=$placement.x+0.5;heroYMin=$placement.floorY} 8
    }
    foreach ($side in 0,1) {
        $approach = Call-Side $side 'input.route' @{scene='Bone_East_08';steps=@(
            @{ms=1100;keys=@('Left');stopWhen=@{xLte=81.8}}
        )} 8
        Save-Evidence $side 'beastfly-approach' $approach
    }
    $deadline = [DateTime]::UtcNow.AddSeconds(90)
    $matched = $false
    $attacks = 0
    do {
        $views = @(foreach ($side in 0,1) { Call-Side $side 'scene.query' $query })
        $bosses = @(foreach ($view in $views) { Arena-Object $view 'Bone Flyer Giant' })
        if ($views[$holder].playerData.defeatedBoneFlyerGiantGolemScene) { break }
        if ($bosses.Count -eq 2) {
            $target = $bosses[$helper]
            if (!$matched -and $attacks -gt 0 -and $target.health.hp -gt 0 -and $target.health.hp -lt $initial -and
                $target.health.hp -eq $bosses[$holder].health.hp) {
                foreach ($side in 0,1) { Save-Evidence $side 'beastfly-hit' $views[$side] }
                $matched = $true
                Write-Host "Helper hit: both clients $initial -> $($target.health.hp)."
            }
            if ($views[$helper].hero.canAttack -and $target.active -and $target.health.hp -gt 0 -and
                !$bosses[0].health.invincible -and @($target.colliders | Where-Object active).Count) {
                $null = Call-Side $helper 'legacy' @{target='@combat-attack';argument=$target.path;slot=$helper+1}
                $attacks++
            }
        }
        Start-Sleep -Milliseconds 180
    } while ([DateTime]::UtcNow -lt $deadline)
    foreach ($side in 0,1) { Save-Evidence $side 'beastfly-combat' $views[$side] }
    if (!$matched -or !$views[$holder].playerData.defeatedBoneFlyerGiantGolemScene) {
        throw "Rematch hit/kill not confirmed: matched=$matched attacks=$attacks."
    }
    Start-Sleep -Seconds 7
    $query.includePersistent = $true
    $query.nameRegex = '^(Bone Flyer Giant|Corpse Giant Bone Flyer Quest.*|Collectable Item Pickup|Item Chunk|Lava Plats)$'
    $views = @(foreach ($side in 0,1) { Call-Side $side 'scene.query' $query })
    foreach ($side in 0,1) { Save-Evidence $side 'beastfly-end' $views[$side] }
    foreach ($side in 0,1) {
        $view = $views[$side]
        $items = @($view.objects | Where-Object { $_.pickup.item -ceq 'Beastfly Remains' })
        $drops = @($items | Where-Object { $_.active -and $_.pickup.enabled -and !$_.pickup.consumed })
        $alive = @($view.objects | Where-Object { $_.name -ceq 'Bone Flyer Giant' -and $_.active -and $_.health.hp -gt 0 })
        Write-Host "Side $side defeated=$($view.playerData.defeatedBoneFlyerGiantGolemScene) drops=$($drops.Count) alive=$($alive.Count)"
        if ($view.scene -cne 'Bone_East_08' -or !$view.ready -or !$view.hero.canInput -or $alive.Count -or
            $view.wish.accepted -ne ($side -eq $holder) -or $view.wish.completed -or
            $view.playerData.defeatedBoneFlyerGiantGolemScene -ne ($side -eq $holder) -or
            $drops.Count -ne [int]($side -eq $holder) -or !$items.Count -or
            @($items | Where-Object { $_.pickup.amount -ne 0 }).Count) { throw "Incorrect rematch aftermath on side $side." }
    }
    Write-Host "PASS: helper $helper killed the rematch, only holder $holder received the defeat and one pickup."
}

function Enter-Fight([int]$side, [scriptblock]$beforeGate, [switch]$gateOnly) {
    Enter-NativeGate $side $beforeGate
    $arrival = Read-Arena $side
    Save-Evidence $side 'before-approach' $arrival
    if (!$arrival.playerData.hasBrolly -or $arrival.playerData.defeatedSongGolem) {
        throw "$($profiles[$side]) did not arrive with the cloak and an undefeated Fourth Chorus."
    }
    Write-Host "$($profiles[$side]) crossed the native gate into Bone_East_08/right1."
    if (!$gateOnly) { Approach-Fight $side }
}

function Approach-Fight([int]$side, [switch]$skipMusicPlacement) {
    if ($side -eq 1 -and !$skipMusicPlacement) {
        $deadline = [DateTime]::UtcNow.AddSeconds(5)
        do {
            $protected = @(Read-CaseLog $side '\[boss-music\] protect scene=Bone_East_08 cue=SongGolem ').Count -gt 0
            if (!$protected) { Start-Sleep -Milliseconds 200 }
        } until ($protected -or [DateTime]::UtcNow -ge $deadline)
        if (!$protected) { throw 'Guest did not receive SongGolem music protection after native scene entry.' }
        $musicPlacement = Call-Side $side 'legacy' @{ target = '@combat-approach-fourth-chorus'; argument = 'music'; slot = $side + 1 }
        Save-Evidence $side 'music-placement' $musicPlacement
        $musicLanding = Call-Side $side 'wait.until' @{
            scene = 'Bone_East_08'; timeoutMs = 5000; heroOnGround = $true; heroCanInput = $true
            heroXMin = ($musicPlacement.x - 0.5); heroXMax = ($musicPlacement.x + 0.5); heroYMin = $musicPlacement.floorY
        } 8
        Save-Evidence $side 'music-landing' $musicLanding
    }

    # Set down on a solid platform east of Start Range, then walk into the native trigger.
    $placement = Call-Side $side 'legacy' @{ target = '@combat-approach-fourth-chorus'; argument = 'fight'; slot = $side + 1 }
    Save-Evidence $side 'fight-placement' $placement
    if ($side -eq 0 -and !$placement.fightRangeActive) {
        throw 'Host native Start Range was inactive before the fight approach.'
    }
    $landing = Call-Side $side 'wait.until' @{
        scene = 'Bone_East_08'; timeoutMs = 5000; heroOnGround = $true; heroCanInput = $true
        heroXMin = ($placement.x - 0.5); heroXMax = ($placement.x + 0.5); heroYMin = $placement.floorY
    } 8
    Save-Evidence $side 'fight-landing' $landing
    $approach = Call-Side $side 'input.route' @{ scene = 'Bone_East_08'; steps = @(
        @{ ms = 1000; keys = @('Left'); stopWhen = @{ xLte = 81.8 } }
    ) } 8
    Save-Evidence $side 'approach' $approach
    $deadline = [DateTime]::UtcNow.AddSeconds(12)
    do {
        $arena = Read-Arena $side
        $head = Arena-Object $arena 'SG_head'
        $golem = Arena-Object $arena 'song_golem'
        if ($arena.hero.x -le 83.2 -and $arena.hero.y -gt $placement.floorY -and $arena.hero.onGround -and
            !$arena.hero.dead -and !$arena.hero.hazardDeath -and !$arena.hero.hazardRespawning -and
            $golem.active -and $head.active -and $head.health.hp -gt 0) {
            Save-Evidence $side 'fighting' $arena
            Write-Host "$($profiles[$side]) entered the active Song Golem fight on solid ground at x=$($arena.hero.x), y=$($arena.hero.y), HP=$($head.health.hp)."
            return
        }
        Start-Sleep -Milliseconds 200
    } while ([DateTime]::UtcNow -lt $deadline)
    Save-Evidence $side 'failed-approach' $arena
    throw "$($profiles[$side]) did not reach the active fight. Hero x=$($arena.hero.x), y=$($arena.hero.y), head active=$($head.active)."
}

function Read-CaseLog([int]$side, [string]$pattern) {
    $log = $roomCase.Runs[$side].Data.liveBepInExLog
    Select-RoomTestLog -LiteralPath $log -Pattern $pattern |
        Where-Object { $_.LineNumber -gt $roomCase.LogOffsets[$log] } | ForEach-Object Line
}

function Read-ThirdPlatform([int]$side) {
    $arena = Call-Side $side 'scene.query' @{ nameRegex = '^Song Golem Floor \(3\)$'; limit = 1 }
    $platform = Arena-Object $arena 'Song Golem Floor (3)'
    [pscustomobject]@{
        time = [DateTimeOffset]$arena.ts
        path = $platform.path
        state = ($platform.fsms | Where-Object name -CEQ 'Control').state
        solid = $platform.colliders[0].active
    }
}

function Confirm-LateGuestBrokenFloor {
    Enter-Fight 1 -GateOnly -BeforeGate {
        $deadline = [DateTime]::UtcNow.AddSeconds(10)
        do {
            $platform = Read-ThirdPlatform 0
            if ($platform.solid -and $platform.state -cin @('Idle', 'Step', 'Bob', 'Swipe Dust', 'Reform')) { break }
            Start-Sleep -Milliseconds 100
        } while ([DateTime]::UtcNow -lt $deadline)
        $break = Call-Side 0 'fsm.act' @{
            path = $platform.path; fsmName = 'Control'; action = 'sendEvent'; event = 'PLAT BREAK'
        }
        Save-Evidence 0 'break-before-guest-entry' $break
        if ($break.stateAfter -cne 'Break') { throw 'Host did not break the third platform before guest entry.' }
    }

    $deadline = [DateTime]::UtcNow.AddSeconds(9)
    $samples = [Collections.Generic.List[object]]::new()
    $hostAntic = $guestAntic = $hostSolid = $guestSolid = $null
    $guestInitiallyBroken = $false
    do {
        $authorityFloor = Read-ThirdPlatform 0
        $guestFloor = Read-ThirdPlatform 1
        $samples.Add([ordered]@{ host = $authorityFloor; guest = $guestFloor })
        if (!$guestFloor.solid -and $guestFloor.state -cin @('Break', 'Reform Antic')) { $guestInitiallyBroken = $true }
        if (!$hostAntic -and $authorityFloor.state -ceq 'Reform Antic') { $hostAntic = $authorityFloor.time }
        if (!$guestAntic -and $guestFloor.state -ceq 'Reform Antic') { $guestAntic = $guestFloor.time }
        if (!$hostSolid -and $authorityFloor.solid) { $hostSolid = $authorityFloor.time }
        if (!$guestSolid -and $guestInitiallyBroken -and $guestFloor.solid) { $guestSolid = $guestFloor.time }
        if ($hostSolid -and $guestSolid) { break }
        Start-Sleep -Milliseconds 70
    } while ([DateTime]::UtcNow -lt $deadline)

    $trace = @(Read-CaseLog 1 '\[song-golem-floor\] restored .*path=Boss Scene\[0\]/Lava Plats\[0\]/Song Golem Floor \(3\)\[0\]$')
    Save-Evidence 1 'late-guest-broken-floor' ([ordered]@{ trace = $trace; samples = $samples })
    $restore = $trace | Select-Object -First 1
    if ($restore -notmatch 'state=(Break|Reform Antic) remaining=(\d+\.\d+) duration=(\d+\.\d+)') {
        throw 'Guest did not receive a timed floor snapshot. See late-guest-broken-floor.json.'
    }
    $phase = $Matches[1]
    $remaining = [double]::Parse($Matches[2], [Globalization.CultureInfo]::InvariantCulture)
    $duration = [double]::Parse($Matches[3], [Globalization.CultureInfo]::InvariantCulture)
    if (!$guestInitiallyBroken -or !$hostSolid -or !$guestSolid -or $remaining -ge $duration -or
        [Math]::Abs(($hostSolid - $guestSolid).TotalSeconds) -gt 0.75 -or
        ($phase -ceq 'Break' -and (!$hostAntic -or !$guestAntic -or [Math]::Abs(($hostAntic - $guestAntic).TotalSeconds) -gt 0.75))) {
        throw 'Guest did not resume the in-progress floor phases alongside Host. See late-guest-broken-floor.json.'
    }
    Write-Host "Guest entered during $phase with $remaining of $duration seconds left. Both floors reformed within $([Math]::Abs(($hostSolid - $guestSolid).TotalSeconds)) seconds."
}

function Confirm-LateGuestRecovery {
    $guest = Read-Arena 1
    $platform = Arena-Object $guest 'Song Golem Floor (3)'
    $floor = $platform.colliders | Where-Object { $_.active -and !$_.trigger } | Select-Object -First 1
    if (!$floor -or !$guest.hero.onGround -or [Math]::Abs($guest.hero.x - $floor.center[0]) -ge $floor.size[0] / 2) {
        throw 'Guest must be over the intact third platform before the lava test.'
    }
    $payload = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes('{"cheats":{"invincible":false}}'))
    $null = Call-Side 1 'legacy' @{ target = '@state'; slot = 2; payload = $payload }
    $null = Call-Side 0 'fsm.act' @{
        path = $platform.path; fsmName = 'Control'; action = 'sendEvent'; event = 'PLAT BREAK'
    }
    $deadline = [DateTime]::UtcNow.AddSeconds(8)
    $sawBreak = $sawSaver = $sawRecovery = $false
    $stableFrom = $null
    $landed = $false
    do {
        $guest = Read-Arena 1
        $platform = Arena-Object $guest 'Song Golem Floor (3)'
        $saver = Arena-Object $guest 'Hazard Saver'
        if (($platform.fsms | Where-Object name -CEQ 'Control').state -ceq 'Break' -and !$platform.colliders[0].active) { $sawBreak = $true }
        if (!$sawSaver -and $saver.colliders[0].active) {
            Save-Evidence 1 'lava-saver-active' $guest
            $authorityArena = Read-Arena 0
            Save-Evidence 0 'guest-lava-saver-active' $authorityArena
            $sawSaver = !(Arena-Object $authorityArena 'Hazard Saver').colliders[0].active
        }
        if ($guest.hero.hazardDeath -or $guest.hero.hazardRespawning) { $sawRecovery = $true }
        if ($sawRecovery -and $guest.hero.canInput -and $guest.hero.onGround -and !$guest.hero.dead -and
            !$guest.hero.hazardDeath -and !$guest.hero.hazardRespawning -and $guest.hero.y -ge 5.5 -and !$saver.colliders[0].active) {
            if (!$stableFrom) { $stableFrom = [DateTime]::UtcNow }
            if (([DateTime]::UtcNow - $stableFrom).TotalSeconds -ge 0.8) { $landed = $true; break }
        } else { $stableFrom = $null }
        Start-Sleep -Milliseconds 80
    } while ([DateTime]::UtcNow -lt $deadline)
    Save-Evidence 1 'lava-recovery' $guest
    if (!$sawBreak -or !$sawSaver -or !$landed) {
        throw "Guest lava recovery failed. Native break=$sawBreak local saver=$sawSaver hazard recovery=$sawRecovery. See lava-recovery.json."
    }
    Write-Host 'Guest recovered from native lava damage and stayed on solid ground. Host saver remained inactive.'
}

$guestNailPattern = 'event=combat\.damage .*SG_head[^"]*" (?:source="SilkConnect forwarded native hit\[0\]" owner=\S+|source="[^"]*" owner=remote:\d+) attack=Nail hpBefore=\d+ hpAfter=-?\d+ '

function Confirm-LateGuestHit {
    $initialHp = (Arena-Object (Read-Arena 0) 'SG_head').health.hp
    $null = Call-Side 0 'legacy' @{ target = '@combat'; slot = 1 }
    $deadline = [DateTime]::UtcNow.AddSeconds(6)
    do {
        $guest = Read-Arena 1
        $head = Arena-Object $guest 'SG_head'
        # WorldCombat can apply the guest's strike through its own hit source.
        $hit = @(Read-CaseLog 0 $guestNailPattern)
        $matchedHit = $head.health.hp -lt $initialHp -and ($hit -match " hpAfter=$($head.health.hp) ")
        if ($matchedHit) { break }
        if ($guest.hero.canAttack -and $head.active -and !$head.health.invincible -and @($head.colliders | Where-Object active).Count) {
            $null = Call-Side 1 'legacy' @{ target = '@combat-attack'; argument = $head.path; slot = 2 }
        }
        Start-Sleep -Milliseconds 230
    } while ([DateTime]::UtcNow -lt $deadline)
    Save-Evidence 1 'late-guest-hit' $guest
    Save-Evidence 0 'late-guest-hit' $hit
    if (!$matchedHit) {
        throw 'Guest needle damage was not confirmed on the authority and replica. See late-guest-hit.json.'
    }
    Write-Host "Guest native needle hit was recorded on Host and replicated to Guest (HP $initialHp -> $($head.health.hp))."
}

function Confirm-GuestFightMusic {
    # Wait past the authored eight-second entrance fade before striking the boss.
    Start-Sleep -Milliseconds 8500
    $arena = Read-Arena 1 $true
    $trace = @(Read-CaseLog 1 '\[boss-music\]|\[audio-state\] replay subtype=2 .*mixer=Music scene=Bone_East_08')
    Save-Evidence 1 'music-after-approach' ([ordered]@{ arena = $arena; trace = $trace })
    $blocked = @($trace | Where-Object { $_ -cmatch '\[boss-music\] blocked scene=Bone_East_08 cue=SongGolem .*inside=True' })
    $released = @($trace | Where-Object { $_ -cmatch '\[boss-music\] release scene=Bone_East_08 cue=SongGolem' })
    $mix = @($trace | Where-Object { $_ -cmatch '\[audio-state\] replay subtype=2 .*mixer=Music scene=Bone_East_08' }) | Select-Object -Last 1
    if (!$blocked.Count -or $released.Count -or $mix -cnotmatch 'cue=Normal ' -or
        $arena.playerData.defeatedSongGolem -or $arena.music.cue -cne 'SongGolem' -or
        $arena.music.playingClips -cnotcontains 'H92 Chorus') {
        throw 'Guest entrance music protection failed after the native fade window. See music-after-approach.json.'
    }
    if ($arena.hero.x -gt 83.2 -or $arena.hero.y -lt 5.5 -or $arena.hero.dead -or
        $arena.hero.hazardDeath -or $arena.hero.hazardRespawning) {
        throw "Guest lost the fight position during the fade window. Hero x=$($arena.hero.x), y=$($arena.hero.y). See music-after-approach.json."
    }
    Write-Host "Guest crossed the Music Region and kept SongGolem/Normal after 8.5 seconds. Listener volume=$($arena.music.listenerVolume)."
}

function Trigger-PlatformBreakSound {
    # Exercise the native platform action directly, since Break Away is not selected on every fight.
    $null = Call-Side 0 'fsm.act' @{
        path = 'Boss Scene[0]/Lava Plats[0]/Song Golem Floor[0]'; fsmName = 'Control'
        action = 'setState'; state = 'Break Away'
    }
}

function Confirm-Presentation {
    $hostCues = @(Read-CaseLog 0 '\[song-golem-rock\] send action=Drop |\[audio-state\] send .*cue=(SongGolem|Normal) scene=Bone_East_08|chorus_make_fire_rocks_fall|\[world-audio\] send .*clip=(chorus_hand_attack_horizontal|chorus_hand_attack_down|breakable_wall_death) ')
    $guestCues = @(Read-CaseLog 1 '\[song-golem-rock\] replay action=Drop |\[audio-state\] replay subtype=2 cue=Silent mixer=Music scene=Bone_East_08|\[boss-music\]|chorus_make_fire_rocks_fall|\[world-audio\] replay clip=(chorus_hand_attack_horizontal|chorus_hand_attack_down|breakable_wall_death) ')
    Save-Evidence 0 'presentation' $hostCues
    Save-Evidence 1 'presentation' $guestCues
    $drops = @($hostCues | Where-Object { $_ -match '\[song-golem-rock\] send action=Drop ' } | ForEach-Object { $_ -replace '^.*\] send ', '' })
    $replays = @($guestCues | Where-Object { $_ -match '\[song-golem-rock\] replay action=Drop ' } | ForEach-Object { $_ -replace '^.*\] replay ', '' })
    $matched = @($replays | Where-Object { $drops -ccontains $_ })
    $release = @($guestCues | Where-Object { $_ -cmatch '\[boss-music\] release scene=Bone_East_08 cue=SongGolem' })
    $outro = @($guestCues | Where-Object { $_ -cmatch 'replay subtype=2 cue=Silent mixer=Music scene=Bone_East_08' })
    $sound = @($guestCues | Where-Object { $_ -match '\[world-audio\] (replay clip=|drop muted key=)chorus_make_fire_rocks_fall' })
    Write-Host "Fourth Chorus guest presentation: matched drops=$($matched.Count)/$($drops.Count), music releases=$($release.Count), outro mixes=$($outro.Count), fire-rock sound=$($sound.Count)."
    $sweep = @($guestCues | Where-Object { $_ -cmatch 'replay clip=chorus_hand_attack_horizontal .*template=True rolloff=Custom min=39\.00 route=(?!default)' })
    $slam = @($guestCues | Where-Object { $_ -cmatch 'replay clip=chorus_hand_attack_down .*template=True rolloff=Custom min=39\.00 route=(?!default)' })
    $floorSent = @($hostCues | Where-Object { $_ -cmatch 'send scene-cue clip=breakable_wall_death ' })
    $floorReplayed = @($guestCues | Where-Object { $_ -cmatch 'replay clip=breakable_wall_death .*template=True' })
    Write-Host "Guest sound effects: sweep=$($sweep.Count), slam=$($slam.Count), platform=$($floorReplayed.Count)/$($floorSent.Count)."
    if (!$matched.Count -or $release.Count -ne 1 -or !$outro.Count -or !$sound.Count -or
        !$sweep.Count -or !$slam.Count -or !$floorSent.Count -or !$floorReplayed.Count) {
        throw 'Fourth Chorus presentation did not meet the guest checks. See presentation.json on each side.'
    }
}

function Read-Aftermath([int]$side) {
    $arena = Read-Arena $side
    $head = Arena-Object $arena 'SG_head'
    $golem = Arena-Object $arena 'song_golem'
    $bossScene = $arena.objects | Where-Object { $_.name -ceq 'Boss Scene' -and $_.fsms.name -ccontains 'Control' } | Select-Object -First 1
    $sceneState = ($bossScene.fsms | Where-Object name -CEQ 'Control').state
    $walls = Blocking-Walls $arena
    $floor = Arena-Object $arena 'Battle End Floor'
    $afterColliders = @($arena.objects | Where-Object { $_.path -clike '*/Battle End Floor*/*' } | ForEach-Object {
        $_.colliders | Where-Object { $_.active -and !$_.trigger }
    }).Count
    $finished = $arena.playerData.defeatedSongGolem -and (!$golem.active -or ($golem.fsms | Where-Object name -CEQ 'Control').state -ceq 'End') -and
        (!$head.active -or $head.health.dead) -and $sceneState -cin @('End','Defeated') -and $walls -eq 0 -and $floor.active -and $afterColliders -gt 0
    [ordered]@{ finished = $finished; sceneState = $sceneState; walls = $walls; battleEndFloor = $floor.active; floorColliders = $afterColliders; arena = $arena }
}

function Confirm-NativeExit([int]$side) {
    # The eastern exit is above the fight. Stage on its original ledge, then drive the native gate with input.
    $placement = Call-Side $side 'legacy' @{ target = '@combat-approach-fourth-chorus'; argument = 'exit'; slot = $side + 1 }
    Save-Evidence $side 'exit-placement' $placement
    $null = Call-Side $side 'wait.until' @{
        scene = 'Bone_East_08'; timeoutMs = 5000; heroOnGround = $true; heroCanInput = $true
        heroXMin = 148; heroXMax = 149.5; heroYMin = 18
    } 8
    $route = Call-Side $side 'input.route' @{ scene = 'Bone_East_08'; steps = @(
        @{ ms = 2500; keys = @('Right') }
    ) } 12
    Save-Evidence $side 'native-exit' $route
    if ($route.phase -cne 'entered' -or $route.scene -cne 'Bone_East_09' -or $route.gate -cne 'left2') {
        throw "$($profiles[$side]) did not exit via Bone_East_08/right1 to Bone_East_09/left2."
    }
    $arrival = Call-Side $side 'scene.query' @{ playerDataFields = @('defeatedSongGolem'); limit = 1 }
    Save-Evidence $side 'after-native-exit' $arrival
    if (!$arrival.playerData.defeatedSongGolem) { throw "$($profiles[$side]) lost the defeat flag after exiting." }
    Write-Host "$($profiles[$side]) exited via right1 into Bone_East_09/left2 with the defeat flag."
}

$captures = [Collections.Generic.List[object]]::new()
try {
    $roomCase = Initialize-RoomTestCase $profiles $fixtures $Port 'native-fourth-chorus' $fixture $false $started -SequentialJoin $true -SkipBuild $UsePrebuilt.IsPresent
    if ($BeastflyHunt) { Test-BeastflyHuntEntry; return }
    Enter-Fight 0
    if ($LateGuestBrokenFloor -or $FullLateGuest) {
        Confirm-LateGuestBrokenFloor
        if (!$FullLateGuest) { return }
        Approach-Fight 1 -SkipMusicPlacement
    } else {
        Enter-Fight 1
    }
    if ($LateGuestRecovery -or $FullLateGuest) {
        Confirm-LateGuestRecovery
        Confirm-LateGuestHit
        if (!$FullLateGuest) { return }
    }
    if ($CapturePerformance) {
        # Start the joint window before the native music fade and keep the death sequence.
        foreach ($spec in @(
            @{ method = 'debug.motion'; options = @{ seconds = 120; frameCounters = $true }; file = 'fight-frames.json' },
            @{ method = 'debug.roomEventTrace'; options = @{}; file = 'fight-room-events.json' })) {
            foreach ($index in 0, 1) {
                $reply = Call-Side $index $spec.method $spec.options
                if (!$reply.started) { throw "Side $index failed to start $($spec.method)." }
                $captures.Add(@{ side = $index; method = $spec.method; file = $spec.file })
            }
        }
    }
    $attacker = 0
    if ($FullLateGuest) {
        $attacker = 1
    } else {
        Confirm-GuestFightMusic
        Trigger-PlatformBreakSound
        $null = Call-Side 0 'legacy' @{ target = '@combat'; slot = 1 }
    }
    $deadline = [DateTime]::UtcNow.AddSeconds(90)
    $attacks = 0
    $stun = $false
    $waitedForDrop = $false
    do {
        $arena = Read-Arena 0
        $head = Arena-Object $arena 'SG_head'
        if ($arena.playerData.defeatedSongGolem -or $head.health.dead) { break }
        $body = Arena-Object $arena 'song_golem'
        if (!$stun -and ($body.fsms | Where-Object name -CEQ 'Control').state -cmatch '^Stun') {
            Save-Evidence 0 'stun' $arena
            Save-Evidence 1 'stun' (Read-Arena 1)
            $stun = $true
        }
        if (!$FullLateGuest -and !$waitedForDrop -and $head.health.hp -gt 0 -and $head.health.hp -le 65) {
            $waitedForDrop = $true
            $dropDeadline = [DateTime]::UtcNow.AddSeconds(8)
            do {
                $sawDrop = @(Read-CaseLog 0 '\[song-golem-rock\] send action=Drop ').Count -gt 0
                if (!$sawDrop) { Start-Sleep -Milliseconds 250 }
            } until ($sawDrop -or [DateTime]::UtcNow -ge $dropDeadline)
        }
        $attackArena = if ($attacker -eq 0) { $arena } else { Read-Arena $attacker }
        $targetHead = Arena-Object $attackArena 'SG_head'
        if ($attackArena.hero.canAttack -and $targetHead.active -and $targetHead.health.hp -gt 0 -and
            !$targetHead.health.invincible -and (!$FullLateGuest -or @($targetHead.colliders | Where-Object active).Count)) {
            $null = Call-Side $attacker 'legacy' @{ target = '@combat-attack'; argument = $targetHead.path; slot = $attacker + 1 }
            $attacks++
        }
        Start-Sleep -Milliseconds 200
    } while ([DateTime]::UtcNow -lt $deadline)
    $hostLog = $roomCase.Runs[0].Data.liveBepInExLog
    $hits = @(Select-RoomTestLog -LiteralPath $hostLog -Pattern 'event=combat\.damage .*SG_head.*hpBefore=' |
        Where-Object { $_.LineNumber -gt $roomCase.LogOffsets[$hostLog] } | ForEach-Object Line)
    Save-Evidence 0 'native-hits' $hits
    Write-Host "$($profiles[$attacker]) issued $attacks native needle attacks. Host logged $($hits.Count) hits on SG_head."

    $deadline = [DateTime]::UtcNow.AddSeconds(24)
    do {
        $hostEnd = Read-Aftermath 0
        $guestEnd = Read-Aftermath 1
        if ($hostEnd.finished -and $guestEnd.finished) { break }
        Start-Sleep -Milliseconds 250
    } while ([DateTime]::UtcNow -lt $deadline)
    Save-Evidence 0 'aftermath' $hostEnd
    Save-Evidence 1 'aftermath' $guestEnd
    foreach ($end in @($hostEnd, $guestEnd)) {
        Write-Host "Aftermath: defeated=$($end.arena.playerData.defeatedSongGolem) sceneControl=$($end.sceneState) walls=$($end.walls) endFloor=$($end.battleEndFloor) floorColliders=$($end.floorColliders)."
    }
    if (!$attacks -or !$hostEnd.finished -or !$guestEnd.finished) {
        throw 'Fourth Chorus did not reach a verified native death and completed arena change on both clients. See aftermath.json on each side.'
    }
    if ($FullLateGuest) {
        $guestHits = @($hits | Where-Object { $_ -match $guestNailPattern })
        $killingHits = @($guestHits | Where-Object { $_ -match ' hpBefore=[1-9]\d* hpAfter=(?:0|-\d+) dead=True\b' })
        Save-Evidence 0 'guest-killing-hit' $killingHits
        if (!$killingHits.Count) { throw 'Host did not log a fatal native needle hit from Guest.' }
        Write-Host "Host recorded $($guestHits.Count) native Guest hits on SG_head including the final blow."
        Confirm-NativeExit 0
        Confirm-NativeExit 1
        Write-Host 'PASS: Fourth Chorus late native entry, floor restoration, Guest lava recovery and kill, dual aftermath and native exits.'
    } else {
        Confirm-Presentation
    }
} finally {
    try {
        foreach ($capture in $captures) {
            try {
                $reply = Call-Side $capture.side $capture.method @{ stop = $true } 35
                $path = Join-Path $roomCase.CaseDirs[$capture.side] $capture.file
                Copy-Item -LiteralPath $reply.path -Destination $path -ErrorAction Stop
            } catch { Write-Warning "Failed to save $($capture.file) for side $($capture.side). $($_.Exception.Message)" }
        }
    } finally { Stop-RoomTestClients $started }
}

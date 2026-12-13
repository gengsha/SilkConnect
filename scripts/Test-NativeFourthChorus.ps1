[CmdletBinding()]
param(
    [string]$HostProfile = 'p22-song04-a',
    [string]$GuestProfile = 'p22-song04-b',
    [ValidateRange(1024,65535)][int]$Port = 28338,
    [switch]$UsePrebuilt,
    [switch]$CapturePerformance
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

function Call-Side([int]$side, [string]$method, [hashtable]$parameters, [int]$timeout = 15) {
    (Invoke-RoomRpc $roomCase.Runs[$side].Data $method $parameters $timeout).data
}

function Save-Evidence([int]$side, [string]$label, $data) {
    $file = Join-Path $roomCase.CaseDirs[$side] "$label.json"
    [IO.File]::WriteAllText($file, ($data | ConvertTo-Json -Depth 20))
}

function Read-Arena([int]$side, [bool]$sampleMusic = $false) {
    Call-Side $side 'scene.query' @{
        nameRegex = '^(Boss Scene|song_golem|SG_head|Hand Damager|Start Range|Wall [LR]|CamLock Boss|CamLock Normal|Battle End Floor|Pre Activation Floor|Lava Plats|Song Golem Floor(?: \(\d+\))?)$'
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

function Enter-Fight([int]$side) {
    $staging = Call-Side $side 'legacy' @{ target = 'Bone_East_09'; argument = 'left2'; slot = $side + 1 } 40
    Save-Evidence $side 'staging' $staging
    $entry = Call-Side $side 'input.route' @{ scene = 'Bone_East_09'; steps = @(
        @{ ms = 290; keys = @('Right') },
        @{ ms = 2400; keys = @('Left') }
    ) } 12
    Save-Evidence $side 'native-entry' $entry
    if ($entry.phase -ne 'entered' -or $entry.scene -ne 'Bone_East_08' -or $entry.gate -ne 'right1') {
        throw "$($profiles[$side]) did not cross Bone_East_09/left2 into Bone_East_08/right1."
    }
    $arrival = Read-Arena $side
    Save-Evidence $side 'before-approach' $arrival
    if (!$arrival.playerData.hasBrolly -or $arrival.playerData.defeatedSongGolem) {
        throw "$($profiles[$side]) did not arrive with the cloak and an undefeated Fourth Chorus."
    }
    Write-Host "$($profiles[$side]) crossed the native gate into Bone_East_08/right1."
    if ($side -eq 1) {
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

$captures = [Collections.Generic.List[object]]::new()
try {
    $roomCase = Initialize-RoomTestCase $profiles $fixtures $Port 'native-fourth-chorus' $fixture $false $started -SequentialJoin $true -SkipBuild $UsePrebuilt.IsPresent
    Enter-Fight 0
    Enter-Fight 1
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
    Confirm-GuestFightMusic
    Trigger-PlatformBreakSound
    $null = Call-Side 0 'legacy' @{ target = '@combat'; slot = 1 }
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
        if (!$waitedForDrop -and $head.health.hp -gt 0 -and $head.health.hp -le 65) {
            $waitedForDrop = $true
            $dropDeadline = [DateTime]::UtcNow.AddSeconds(8)
            do {
                $sawDrop = @(Read-CaseLog 0 '\[song-golem-rock\] send action=Drop ').Count -gt 0
                if (!$sawDrop) { Start-Sleep -Milliseconds 250 }
            } until ($sawDrop -or [DateTime]::UtcNow -ge $dropDeadline)
        }
        if ($arena.hero.canAttack -and $head.active -and $head.health.hp -gt 0 -and !$head.health.invincible) {
            $null = Call-Side 0 'legacy' @{ target = '@combat-attack'; argument = $head.path; slot = 1 }
            $attacks++
        }
        Start-Sleep -Milliseconds 200
    } while ([DateTime]::UtcNow -lt $deadline)
    $hostLog = $roomCase.Runs[0].Data.liveBepInExLog
    $hits = @(Select-RoomTestLog -LiteralPath $hostLog -Pattern 'event=combat\.damage .*SG_head.*hpBefore=' |
        Where-Object { $_.LineNumber -gt $roomCase.LogOffsets[$hostLog] } | ForEach-Object Line)
    Save-Evidence 0 'native-hits' $hits
    Write-Host "Host issued $attacks native needle attacks. Logged $($hits.Count) hits on SG_head."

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
    Confirm-Presentation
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

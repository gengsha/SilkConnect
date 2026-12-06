[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$HostProfile,
    [Parameter(Mandatory)][string]$GuestProfile,
    [Parameter(Mandatory)][ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })][string]$HostFixture,
    [Parameter(Mandatory)][ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })][string]$GuestFixture,
    [ValidateRange(1024,65535)][int]$Port = 28323,
    [switch]$LateSceneLoad,
    [switch]$QueuedHandoff,
    [switch]$NativeExit,
    [switch]$ReadSaveRetry,
    [switch]$ReconnectInBattle,
    [switch]$HostFirst,
    [switch]$ConcurrentEntry,
    [switch]$ProjectileHandoff,
    [switch]$StaleTraffic,
    [switch]$ReuseClients,
    [switch]$MotionEvidence,
    [switch]$TracePresentation,
    [switch]$WithAudio,
    [switch]$KeepClients
)

$ErrorActionPreference = 'Stop'
if ($HostProfile -eq $GuestProfile) { throw 'Song_04 requires two isolated profiles.' }
if (($HostFirst -or $ConcurrentEntry) -and ($LateSceneLoad -or $QueuedHandoff -or $ReadSaveRetry -or $ReconnectInBattle)) {
    throw 'Host-first and concurrent entry run separately from late entry, handoff and retry scenarios.'
}
if ($HostFirst -and $ConcurrentEntry) { throw 'Choose host-first or concurrent entry.' }
if ($ProjectileHandoff -and ($HostFirst -or $ConcurrentEntry -or $QueuedHandoff -or $ReadSaveRetry)) {
    throw 'Projectile handoff uses guest-first entry and a live third wave.'
}
if ($StaleTraffic -and (!$ReadSaveRetry -or !$ReconnectInBattle)) {
    throw 'Stale traffic requires the read-save retry and active-battle reconnect.'
}
$debug = Join-Path $PSScriptRoot 'Invoke-DebugWarp.ps1'
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
. (Join-Path $PSScriptRoot 'MotionEvidence.ps1')
$fixtureState = Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot '../examples/debug-room-state.json') | ConvertFrom-Json
$fixtureState.cheats.invincible = $true
$profiles = @($HostProfile, $GuestProfile)
$fixtures = @($HostFixture, $GuestFixture)
$started = [Collections.Generic.List[string]]::new()
$battlePath = 'Black Thread States[0]/Normal World[0]/Scene States[0]/Battle Scene[0]'

function Read-Combat([int]$side, [string]$Label = $null) {
    if ($Label -and $roomCase -and $roomCase.CaseDirs) {
        $file = & $debug -Profile $profiles[$side] -Slot ($side + 1) -CombatInventory -Label $Label -ArchiveDir $roomCase.CaseDirs[$side]
        return [pscustomobject]@{ file = $file; data = Get-Content -Raw -LiteralPath $file | ConvertFrom-Json }
    }
    $raw = & $debug -Profile $profiles[$side] -Slot ($side + 1) -CombatInventory -NoArchive
    return [pscustomobject]@{ file = '(in-memory)'; raw = $raw; data = ($raw | ConvertFrom-Json) }
}

function Save-Sample([int]$side, $sample, [string]$Label) {
    if ($sample.file -and $sample.file -ne '(in-memory)') { return $sample }
    $dir = if ($roomCase -and $roomCase.CaseDirs) { $roomCase.CaseDirs[$side] } else { Split-Path -Parent $roomCase.Runs[$side].File }
    $safe = ($Label -replace '[^a-zA-Z0-9._-]+', '-').Trim('-')
    if ($safe.Length -gt 48) { $safe = $safe.Substring(0, 48) }
    $seq = (@(Get-ChildItem -LiteralPath $dir -File -ErrorAction SilentlyContinue | Where-Object { $_.Name -match '^\d{3}-' }).Count + 1).ToString('000')
    $path = Join-Path $dir "${seq}-${safe}.json"
    [IO.File]::WriteAllText($path, ($sample.data | ConvertTo-Json -Depth 12), [Text.UTF8Encoding]::new($false))
    return [pscustomobject]@{ file = $path; data = $sample.data }
}

function Wait-Song([int]$side, [scriptblock]$accept, [string]$description) {
    $deadline = [DateTime]::UtcNow.AddSeconds(18)
    do {
        $sample = Read-Combat $side
        if (& $accept $sample.data.song04) { return (Save-Sample $side $sample $description) }
        Start-Sleep -Milliseconds 150
    } while ([DateTime]::UtcNow -lt $deadline)
    $saved = Save-Sample $side $sample "timeout-$description"
    throw "$description did not settle for $($profiles[$side]). Evidence $($saved.file)."
}

function Walk([int]$side, [float]$x) {
    & $debug -Profile $profiles[$side] -Slot ($side + 1) -Song04WalkX $x | ForEach-Object { Write-Host $_ }
}


function Wait-EncounterEnemy([int]$side, [int]$wave, [string]$name, [int]$timeoutSeconds = 12) {
    $target = "$battlePath/Wave $wave[0]/$name[0]"
    $deadline = [DateTime]::UtcNow.AddSeconds($timeoutSeconds)
    do {
        $sample = Read-Combat $side
        $enemy = @($sample.data.enemies | Where-Object { $_.path -eq $target -and !$_.dead } | Select-Object -First 1)
        if ($enemy) { return }
        Start-Sleep -Milliseconds 150
    } while ([DateTime]::UtcNow -lt $deadline)
    $saved = Save-Sample $side $sample "timeout-enemy-$wave-$name"
    throw "Encounter enemy did not materialize before strike: $target. Evidence $($saved.file)."
}

function Strike([int]$side, [int]$wave, [string]$name, [int]$count = 14) {
    $target = "$battlePath/Wave $wave[0]/$name[0]"
    Wait-EncounterEnemy $side $wave $name
    $attack = @{ Profile = $profiles[$side]; Slot = $side + 1; EncounterStrike = $target }
    if ($count -lt 14) { $attack.AttackCount = $count }
    for ($round = 1; $round -le 3; $round++) {
        try { $file = & $debug @attack }
        catch {
            if ($count -ne 14 -or $round -eq 3 -or $_.Exception.Message -notmatch
                'Evidence: (.+?\.json)\. \{') { throw }
            $report = $Matches[1]
            $partial = Get-Content -Raw -LiteralPath $report | ConvertFrom-Json
            if ($partial.error -ne 'The native attack sequence did not settle.' -or
                $partial.sent -le 0 -or $partial.hp -le 0 -or $partial.hp -ge $partial.initialHp) { throw }
            Write-Host "Native needle advanced $target to $($partial.hp) HP. Continuing the clear. Evidence $report"
            continue
        }
        $reply = Get-Content -Raw -LiteralPath $file | ConvertFrom-Json
        if ($count -eq 14 -and !$reply.defeated) { throw "Native needle did not defeat $target. Evidence $file" }
        return
    }
}

function Enter-Song([int]$side) {
    & $debug -Profile $profiles[$side] -Slot ($side + 1) -Scene Song_04 -Gate bot1 | ForEach-Object { Write-Host $_ }
    $arrival = Read-Combat $side
    if ($arrival.data.song04.completionFlag -or $arrival.data.song04.hero.x -gt 36 -or
        @($arrival.data.song04.gateColliders | Where-Object active).Count -ne 0) {
        throw "Expected an unfinished scene and an open corridor. Evidence $($arrival.file)."
    }
}

try {
    $roomCase = Initialize-RoomTestCase $profiles $fixtures $Port 'song04' $fixtureState $ReuseClients.IsPresent $started $WithAudio.IsPresent
    $left = $roomCase.Runs[0].Data
    $right = $roomCase.Runs[1].Data
    if ($TracePresentation) {
        foreach ($run in $roomCase.Runs) { $null = Invoke-RoomRpc $run.Data 'debug.shrinePresentation' @{song04=$true} }
    }
    if ($ReadSaveRetry) {
        # The host watches from Tut_01 while the only entered client discards
        # an unfinished attempt through the native title and save-load flow.
        Enter-Song 1
        Walk 1 53
        $beforeRetry = Wait-Song 1 { param($s) $s.started -and $s.currentEnemies -eq 2 } 'First attempt before returning to title'
        $abandoned = Wait-RoomEncounterAuthority $left.liveBepInExLog 1
        Assert-RoomEncounterOwner $abandoned $left.liveBepInExLog 'Song_04' 2
        Strike 1 1 'Song Pilgrim 03'
        $menuLine = (Select-RoomTestLog -LiteralPath $right.liveBepInExLog -Pattern 'event=debug\.menuReady' | Select-Object -Last 1).LineNumber
        & $debug -Profile $GuestProfile -Slot 2 -ProgressProbe Return-Title | ForEach-Object { Write-Host $_ }
        $deadline = [DateTime]::UtcNow.AddSeconds(18)
        do {
            $menu = Select-RoomTestLog -LiteralPath $right.liveBepInExLog -Pattern 'event=debug\.menuReady' |
                Where-Object LineNumber -GT $menuLine | Select-Object -First 1
            if (!$menu) { Start-Sleep -Milliseconds 150 }
        } until ($menu -or [DateTime]::UtcNow -ge $deadline)
        if (!$menu) { throw 'The guest title screen did not become ready after abandoning the arena.' }
        & $debug -Profile $GuestProfile -Slot 2 -Load | ForEach-Object { Write-Host $_ }
        & $debug -Profile $GuestProfile -Slot 2 -StateFile $roomCase.StateFiles[1] | Out-Null
        # Returning to the title may retain SSMP transport. Reconnect explicitly
        # so this scenario also covers a fresh connection generation.
        & $debug -Profile $GuestProfile -RoomAction Leave | ForEach-Object { Write-Host $_ }
        & $debug -Profile $GuestProfile -RoomAction Join -RoomArgument $Port | ForEach-Object { Write-Host $_ }
        Write-Host "Read-save retry left the unfinished first attempt $($beforeRetry.file)."
    }
    if (!$LateSceneLoad) { Enter-Song 0 }
    Enter-Song 1
    $firstSide = if ($HostFirst) { 0 } else { 1 }
    if ($ConcurrentEntry) {
        foreach ($side in 0,1) {
            Walk $side 45
            $null = Wait-Song $side { param($s) $s.hero.x -gt 44 -and $s.hero.x -lt 46 -and !$s.started } 'Both players outside the wake box'
        }
        # Each command starts continuous native movement. Dispatch both before
        # waiting on either client's entry or wave state.
        Walk 0 53
        Walk 1 53
    } else { Walk $firstSide 53 }
    $first = Wait-Song $firstSide { param($s) $s.started -and $s.currentWaveIndex -eq 0 -and $s.currentEnemies -eq 2 } 'Native wave one'
    if ($ConcurrentEntry) {
        $second = Wait-Song 0 { param($s) $s.started -and $s.currentWaveIndex -eq 0 -and
            $s.currentEnemies -eq 2 -and @($s.gateColliders | Where-Object active).Count -ge 2 } 'Both players in native wave one'
    }
    $admissionCount = if ($ReadSaveRetry) { 2 } else { 1 }
    $admission = Wait-RoomEncounterAuthority $left.liveBepInExLog $admissionCount
    if ($ConcurrentEntry) { $firstSide = if ($admission.Player -eq 0) { 0 } else { 1 } }
    Assert-RoomEncounterOwner $admission $left.liveBepInExLog 'Song_04' ($firstSide + 1)
    $initialEpoch = $admission.Epoch
    $attempt = $admission.Attempt
    if ($ConcurrentEntry) { Write-Host "Both players entered wave one: $($first.file) and $($second.file). $($admission.Line)" }
    else { Write-Host "$($profiles[$firstSide]) entered first $($first.file). $($admission.Line)" }
    $secondSide = 1 - $firstSide
    if ($ReadSaveRetry) {
        if ($attempt -ne ($abandoned.Attempt + 1) -or $initialEpoch -le $abandoned.Epoch -or
            $admission.Connection -eq $abandoned.Connection -or $admission.Visit -le $abandoned.Visit -or
            $first.data.song04.waves[0].enemies.Count -ne 2 -or
            @($first.data.song04.waves[0].enemies | Where-Object hp -NE 55).Count -ne 0) {
            throw "The reloaded save did not open a fresh encounter. Evidence $($first.file). $($abandoned.Line) $($admission.Line)"
        }
        Write-Host "New attempt after native save load: $($admission.Line)."
    }
    Strike $firstSide 1 'Song Pilgrim 03'
    Strike $firstSide 1 'Song Reed'
    $null = Wait-Song $firstSide { param($s) $s.currentWaveIndex -eq 1 } 'Native wave two'
    $wounded = $false
    for ($woundTry = 0; $woundTry -lt 8 -and !$wounded; $woundTry++) {
        Strike $firstSide 2 'Pilgrim 04 Song' 1
        $woundState = Read-Combat $firstSide
        $woundTarget = $woundState.data.song04.waves[1].enemies | Where-Object path -Like '*Pilgrim 04 Song*'
        $wounded = $woundTarget -and $woundTarget.hp -gt 0 -and $woundTarget.hp -lt 30
    }
    if (!$wounded) { throw 'The native needle did not wound the second-wave target.' }
    if ($LateSceneLoad) { Enter-Song 0 }
    if (!$ConcurrentEntry) {
        $outside = Read-Combat $secondSide
        if ($outside.data.song04.started -or @($outside.data.song04.gateColliders | Where-Object active).Count -ne 0) {
            throw "Wave-two traffic closed the corridor. Evidence $($outside.file)."
        }
        Write-Host "Open corridor $($outside.file)."
        Walk $secondSide 53
    }
    $owner = Read-Combat $firstSide
    $expectedHp = $owner.data.song04.waves[1].enemies.hp -join ','
    $inside = Wait-Song $secondSide { param($s) $s.started -and $s.currentWaveIndex -eq 1 -and $s.hero.x -gt 49 -and
        @($s.gateColliders | Where-Object active).Count -ge 2 -and ($s.waves[1].enemies.hp -join ',') -eq $expectedHp } 'Local wave-two entry, collision and HP'
    if (@($inside.data.song04.waves[0].enemies).Count -ne 0 -or
        ($inside.data.song04.waves[1].enemies.hp -join ',') -ne ($owner.data.song04.waves[1].enemies.hp -join ',') -or
        ($inside.data.song04.waves[1].enemies | Where-Object path -like '*Pilgrim 04 Song*').hp -ge 30) {
        throw "Wave-two catch-up differs. Replica $($inside.file). Owner $($owner.file)."
    }
    if ($MotionEvidence) { Start-MotionEvidence $roomCase 'wave-two' }
    Write-Host "Replica wave two $($inside.file). Owner wave two $($owner.file)."

    $finishSide = $firstSide
    $partnerReenters = !$HostFirst -and !$ConcurrentEntry
    if ($partnerReenters) {
        $finishSide = 0
        $successorEpoch = $initialEpoch + 1
        if ($QueuedHandoff) {
            Strike 1 2 'Pilgrim 01 Song (1)'
            Strike 1 2 'Pilgrim 04 Song'
            # Watch the server immediately after each native hit. Another strike can
            # arrive after the last enemy deactivates but before the queue is published.
            $target = "$battlePath/Wave 2[0]/Song Handmaiden[0]"
            $queuePattern = "publish player=$($admission.Player) epoch=$initialEpoch attempt=$attempt .*active=2 queued=3 hp="
            $queued = $null
            $attackDeadline = [DateTime]::UtcNow.AddSeconds(12)
            for ($strike = 0; $strike -lt 10 -and [DateTime]::UtcNow -lt $attackDeadline; $strike++) {
                try { & $debug -Profile $GuestProfile -Slot 2 -CombatAttack $target | Out-Null }
                catch {
                    if ($_.Exception.Message -like '*The hero cannot attack yet.*') {
                        # This command rejected the attack before any hit was attempted.
                        $strike--
                        Start-Sleep -Milliseconds 100
                        continue
                    }
                    if ($_.Exception.Message -notlike '*Choose an active, living enemy*') { throw }
                    $deadline = [DateTime]::UtcNow.AddSeconds(3)
                    do {
                        $queued = Select-RoomTestLog -LiteralPath $left.liveBepInExLog -Pattern $queuePattern | Select-Object -Last 1
                        if (!$queued) { Start-Sleep -Milliseconds 45 }
                    } until ($queued -or [DateTime]::UtcNow -ge $deadline)
                    if (!$queued) { throw }
                    break
                }
                $deadline = [DateTime]::UtcNow.AddMilliseconds(750)
                do {
                    $queued = Select-RoomTestLog -LiteralPath $left.liveBepInExLog -Pattern $queuePattern | Select-Object -Last 1
                    if (!$queued) { Start-Sleep -Milliseconds 45 }
                } until ($queued -or [DateTime]::UtcNow -ge $deadline)
                if ($queued) { break }
            }
            if (!$queued) { throw 'The guest did not queue wave three.' }
        }
        if ($ProjectileHandoff) {
            Strike 1 2 'Pilgrim 01 Song (1)'
            Strike 1 2 'Pilgrim 04 Song'
            Strike 1 2 'Song Handmaiden'
            $null = Wait-Song 1 { param($s) $s.currentWaveIndex -eq 2 } 'Guest activates native wave three'
            $beforeHandoff = Wait-Song 0 { param($s) $s.currentWaveIndex -eq 2 -and
                ($s.waves[2].enemies.hp -join ',') -eq '55,35' } 'Host sees both live enemies before the handoff'
            # Wait for the native entrance to enable the thrower's own hurtbox.
            # Wave activation alone is earlier than Activate/Active in this FSM.
            $deadline = [DateTime]::UtcNow.AddSeconds(15)
            do {
                $armed = Invoke-RoomRpc $roomCase.Runs[1].Data 'scene.query' @{
                    pathContains = "$battlePath/Wave 3[0]/Pilgrim 03 Song[0]"; limit = 1
                }
                $thrower = @($armed.data.objects)[0]
                $canThrow = @($thrower.colliders | Where-Object { $_.active -and !$_.trigger }).Count -gt 0 -and
                    @($thrower.fsms | Where-Object { $_.name -eq 'Control' -and $_.state -in @('In Range','Out of Range','Recover','Rethrow?','Throw Antic','Throw Antic Quick','Throw') }).Count -gt 0
                if (!$canThrow) { Start-Sleep -Milliseconds 100 }
            } until ($canThrow -or [DateTime]::UtcNow -ge $deadline)
            if (!$canThrow) { throw 'The native thrower entrance did not enable its hurtbox before the projectile probe.' }
            [IO.File]::WriteAllText((Join-Path $roomCase.CaseDirs[1] 'thrower-native-ready.json'), ($armed.data | ConvertTo-Json -Depth 15))
            & $debug -Profile $GuestProfile -RoomAction Song04-Bell | ForEach-Object { Write-Host $_ }
            $deadline = [DateTime]::UtcNow.AddSeconds(4)
            do {
                $projectileReplica = Read-Combat 0
                $projectileOwner = Read-Combat 1
                $remoteBell = @($projectileReplica.data.worldObjects | Where-Object { $_.encounter -eq 1 -and $_.prefab -eq 'Throwing Bell' -and $_.active })
                $nativeBell = @($projectileOwner.data.worldObjects | Where-Object { $_.encounter -eq 1 -and $_.prefab -eq 'Throwing Bell' -and $_.active })
                if ($remoteBell.Count -gt 0 -and $nativeBell.Count -gt 0) { break }
            } while ([DateTime]::UtcNow -lt $deadline)
            if ($remoteBell.Count -eq 0 -or $nativeBell.Count -eq 0) { throw 'Native throwing bell did not replicate in the encounter-owned stream.' }
            if ($remoteBell[0].authority -or !$nativeBell[0].authority -or $remoteBell[0].entity -ne $nativeBell[0].entity -or
                $remoteBell[0].attempt -ne $nativeBell[0].attempt) { throw 'Throwing bell has the wrong controller authority or identity.' }
            Write-Host "Encounter-owned throwing bell on both endpoints. $($projectileReplica.file), $($projectileOwner.file)"
        }
        $hostVisit = Get-RoomSceneVisit $left.liveBepInExLog 'Song_04' 1
        $hostVisitNumber = ($hostVisit -split 'visit=')[-1]
        & $debug -Profile $GuestProfile -RoomAction Leave | ForEach-Object { Write-Host $_ }
        $deadline = [DateTime]::UtcNow.AddSeconds(12)
        do {
            $takeover = Select-RoomTestLog -LiteralPath $left.liveBepInExLog -Pattern "\[encounter\] local\.authority visit=$hostVisitNumber epoch=$successorEpoch attempt=$attempt(?: |$)" | Select-Object -Last 1
            if ($takeover) { break }
            Start-Sleep -Milliseconds 300
        } while ([DateTime]::UtcNow -lt $deadline)
        if (!$takeover) { throw 'Host did not take over the guest encounter.' }
        if ($ProjectileHandoff) {
            $spawn = Select-RoomTestLog -LiteralPath $right.liveBepInExLog -Pattern '\[encounter\] probe\.bell\s+.*?instance=(-?\d+)' | Select-Object -Last 1
            if (!$spawn) { throw 'Missing a native throwing bell checkout.' }
            $instance = $spawn.Matches[0].Groups[1].Value
            # The server can hand off authority before the outgoing client handles its disconnect.
            $cleanupPattern = "probe\.bell\.cleanup .*instance=$instance spawned=False active=False reason=visit"
            $deadline = [DateTime]::UtcNow.AddSeconds(8)
            do {
                $cleanup = Select-RoomTestLog -LiteralPath $right.liveBepInExLog -Pattern $cleanupPattern | Select-Object -Last 1
                if (!$cleanup) { Start-Sleep -Milliseconds 100 }
            } until ($cleanup -or [DateTime]::UtcNow -ge $deadline)
            if (!$cleanup) { throw "The outgoing authority did not recycle throwing bell instance $instance." }
            Write-Host "Native throwing bell checkout and cleanup. $($spawn.Line) $($cleanup.Line)"
            $afterHandoff = Read-Combat 0
            if (($afterHandoff.data.song04.waves[2].enemies.hp -join ',') -ne '55,35') {
                throw "A third-wave enemy changed HP during handoff. Evidence $($beforeHandoff.file), $($afterHandoff.file)."
            }
        }
        if ($QueuedHandoff) {
            $null = Wait-Song 0 { param($s) $s.currentWaveIndex -eq 2 } 'Queued third wave after handoff'
            # Local activation precedes the successor's server publication.
            $deadline = [DateTime]::UtcNow.AddSeconds(5)
            do {
                $third = Select-RoomTestLog -LiteralPath $left.liveBepInExLog -Pattern "publish player=0 epoch=$successorEpoch attempt=$attempt .*active=3 queued=0" | Select-Object -Last 1
                if (!$third) { Start-Sleep -Milliseconds 100 }
            } until ($third -or [DateTime]::UtcNow -ge $deadline)
            if (!$third -or (Select-RoomTestLog -LiteralPath $left.liveBepInExLog -Pattern "publish player=\d+ epoch=$initialEpoch attempt=$attempt .*active=3 queued=0")) {
                throw 'Wave three did not activate exclusively under the successor.'
            }
            Write-Host "Queued under the guest: $($queued.Line). Activated under the host: $($third.Line)."
        }
        # Reload the guest before reconnecting to exercise a new connection and a new native controller.
        & $debug -Profile $GuestProfile -Slot 2 -Scene Tut_01 -Gate left1 | ForEach-Object { Write-Host $_ }
        & $debug -Profile $GuestProfile -RoomAction Join -RoomArgument $Port | ForEach-Object { Write-Host $_ }
        Enter-Song 1
    }
    if (!$QueuedHandoff -and !$ProjectileHandoff) {
        Strike $finishSide 2 'Pilgrim 01 Song (1)'
        Strike $finishSide 2 'Pilgrim 04 Song'
        Strike $finishSide 2 'Song Handmaiden'
    }
    $null = Wait-Song $finishSide { param($s) $s.currentWaveIndex -eq 2 } 'Native wave three'
    $controlHitDefeatedTarget = $false
    if ($ReconnectInBattle) {
        Walk 1 53
        $rejoined = Wait-Song 1 { param($s) $s.started -and $s.currentWaveIndex -eq 2 -and
            @($s.gateColliders | Where-Object active).Count -ge 2 } 'Reconnected client entered active wave three'
        $owner = Read-Combat 0
        if (@($rejoined.data.song04.waves[0].enemies).Count -ne 0 -or
            @($rejoined.data.song04.waves[1].enemies).Count -ne 0 -or
            ($rejoined.data.song04.waves[2].enemies.hp -join ',') -ne ($owner.data.song04.waves[2].enemies.hp -join ',')) {
            throw "Reconnect restored different live actors. Evidence $($rejoined.file), $($owner.file)."
        }
        if ($StaleTraffic) {
            & $debug -Profile $HostProfile -Slot 1 -RoomAction Song04-Stale-Traffic | ForEach-Object { Write-Host $_ }
            & $debug -Profile $GuestProfile -Slot 2 -RoomAction Song04-Stale-Traffic | ForEach-Object { Write-Host $_ }
            $reject = '\[encounter\] probe\.stale-rejected kind=(\S+) player=(\d+) connection=(\d+) visit=(\d+) packetEpoch=(\d+) packetAttempt=(\d+) epoch=(\d+) attempt=(\d+)$'
            $deadline = [DateTime]::UtcNow.AddSeconds(8)
            do {
                $receipts = @(Select-RoomTestLog -LiteralPath $left.liveBepInExLog -Pattern $reject)
                if ($receipts.Count -lt 6) { Start-Sleep -Milliseconds 100 }
            } until ($receipts.Count -ge 6 -or [DateTime]::UtcNow -ge $deadline)
            # Peer IDs can change on reconnect. Resolve each current sender from
            # the server's accepted scene visit, using the isolated save slot.
            $senders = @{}
            foreach ($slot in 1,2) { $senders[$slot] = Get-RoomSceneVisit $left.liveBepInExLog 'Song_04' $slot }
            foreach ($kind in 'EncounterHitRequest','EncounterPublish','EncounterWithdraw') {
                $senderSlot = if ($kind -eq 'EncounterHitRequest') { 2 } else { 1 }
                $current = "epoch=$successorEpoch attempt=$attempt"
                foreach ($staleIdentity in "packetEpoch=$initialEpoch packetAttempt=$attempt", "packetEpoch=$successorEpoch packetAttempt=$($abandoned.Attempt)") {
                    $match = "kind=$kind $($senders[$senderSlot]) $staleIdentity $current$"
                    if (@($receipts.Line -match $match).Count -ne 1) { throw "Missing a unique rejection for $kind ($staleIdentity)." }
                }
            }
            $afterReplay = Read-Combat 0
            if ($afterReplay.data.song04.currentWaveIndex -ne 2 -or
                ($afterReplay.data.song04.waves[2].enemies.hp -join ',') -ne ($owner.data.song04.waves[2].enemies.hp -join ',')) {
                throw "Replay changed the encounter before the control hit. Evidence $($owner.file), $($afterReplay.file)."
            }
            $receipts.Line | ForEach-Object { Write-Host $_ }
            Write-Host "Same wave and HP after all six replays $($afterReplay.file)."
        }
        $target = "$battlePath/Wave 3[0]/Song Pilgrim 03[0]"
        $before = ($owner.data.enemies | Where-Object path -CEQ $target).hp
        if ($before -le 0) { throw "Missing live native hit target. Evidence $($owner.file)." }
        $guestVisit = Get-RoomSceneVisit $left.liveBepInExLog 'Song_04' 2
        $guestPlayer = [regex]::Match($guestVisit, '^player=(\d+)').Groups[1].Value
        $hitPattern = "event=combat\.damage .* visit=$hostVisitNumber scene=`"Song_04`" slot=1 enemy=`"$([regex]::Escape($target))`" .* owner=remote:$guestPlayer attack=Nail hpBefore=(\d+) hpAfter=(-?\d+) dead=(True|False)$"
        $hit = $null
        $missing = $null
        for ($strike = 0; $strike -lt 6 -and !$hit; $strike++) {
            try { Strike 1 3 'Song Pilgrim 03' 1 }
            catch {
                if (!$_.Exception.Message.Contains("Unknown enemy path: $target")) { throw }
                $missing = $_
            }
            # Authority can apply a lethal hit and remove the actor from inventory.
            # The native damage receipt proves the sender and HP in both cases.
            $deadline = [DateTime]::UtcNow.AddMilliseconds(750)
            do {
                $hit = Select-RoomTestLog -LiteralPath $left.liveBepInExLog -Pattern $hitPattern |
                    Where-Object { [int]$_.Matches[0].Groups[2].Value -lt [int]$_.Matches[0].Groups[1].Value } |
                    Select-Object -Last 1
                if (!$hit) { Start-Sleep -Milliseconds 75 }
            } until ($hit -or [DateTime]::UtcNow -ge $deadline)
            if (!$hit -and $missing) { throw $missing }
        }
        if (!$hit) { throw "The reconnected client's native hit did not lower HP at authority. Evidence $($owner.file)." }
        $controlHitDefeatedTarget = $hit.Matches[0].Groups[3].Value -eq 'True'
        Write-Host "Reconnected client rejoined $($rejoined.file) and dealt damage. $($hit.Line)"
    }
    if (!$controlHitDefeatedTarget) { Strike $finishSide 3 'Song Pilgrim 03' }
    Strike $finishSide 3 'Pilgrim 03 Song'
    $null = Wait-Song $finishSide { param($s) $s.currentWaveIndex -eq 3 } 'Native wave four'
    Strike $finishSide 4 'Song Reed'
    $overlap = Wait-Song $finishSide { param($s) $s.currentWaveIndex -eq 4 -and $s.currentEnemies -eq 2 } 'Fifth wave with one fourth-wave survivor'
    Strike $finishSide 5 'Song Handmaiden'
    Strike $finishSide 4 'Song Reed (1)'
    $finished = Wait-Song $finishSide { param($s) $s.completionFlag -and @($s.gateColliders | Where-Object active).Count -eq 0 } 'Native final settlement'
    if ($partnerReenters -and !$ReconnectInBattle) {
        $outside = Read-Combat 1
        if ($outside.data.song04.completionFlag -or @($outside.data.song04.gateColliders | Where-Object active).Count -ne 0) {
            throw "The clear changed the unentered save or blocked its corridor. Evidence $($outside.file)."
        }
        Walk 1 53
    }
    $otherFinished = Wait-Song (1 - $finishSide) { param($s) $s.completionFlag -and @($s.gateColliders | Where-Object active).Count -eq 0 } 'Partner native settlement'
    if ($TracePresentation) {
        foreach ($side in 0,1) {
            $trace = (Invoke-RoomRpc $roomCase.Runs[$side].Data 'debug.shrinePresentation' @{stop=$true}).data
            $traceFile = Join-Path $roomCase.CaseDirs[$side] 'native-presentation.json'
            $trace | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $traceFile -Encoding utf8
            foreach ($image in @($trace.events | Where-Object kind -eq 'image')) {
                Copy-Item -LiteralPath $image.path -Destination $roomCase.CaseDirs[$side]
            }
        }
    }
    foreach ($side in 0,1) {
        Walk $side 82
        $crossed = Wait-Song $side { param($s) $s.hero.x -gt 80 } 'Walk through native right battle gate'
        Write-Host "Passed the arena exit $($crossed.file)"
        if ($NativeExit) {
            $exit = & $debug -Profile $profiles[$side] -Slot ($side + 1) -Song04Exit
            if ($exit -notmatch 'actualScene="Song_10" actualGate="left1"') { throw "Unexpected native exit: $exit" }
            Write-Host "Passed the native scene transition: $exit"
        }
    }
    Write-Host "Wave overlap $($overlap.file). Native completion $($finished.file). Partner completion $($otherFinished.file)."
} finally {
    if ($MotionEvidence -and $roomCase) { Save-MotionEvidence $roomCase 'song-finished' }
    if (!$KeepClients) { Stop-RoomTestClients $started }
}

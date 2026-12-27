[CmdletBinding()]
param(
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,29}$')][string]$HostProfile = 'smoke-a',
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,29}$')][string]$GuestProfile = 'smoke-b',
    [ValidateRange(1, 4)][int]$HostSlot = 1,
    [ValidateRange(1, 4)][int]$GuestSlot = 2,
    [switch]$GuestFirst,
    [switch]$NewGame,
    [switch]$Handoff,
    [switch]$BossRanking,
    [switch]$VerifyRoars,
    [switch]$MeasureFrames,
    [switch]$UsePrebuilt,
    [int]$Port = 27166
)
$ErrorActionPreference='Stop'
$start=Join-Path $PSScriptRoot Start-Debug.ps1
$debug=Join-Path $PSScriptRoot Invoke-DebugWarp.ps1
if ($HostProfile -eq $GuestProfile) { throw 'Boss smoke needs two isolated profiles.' }
$slots=@{$HostProfile=$HostSlot; $GuestProfile=$GuestSlot}
$started=[Collections.Generic.List[string]]::new()
$manifests=@{}
$target='Black Thread States[0]/Normal World[0]/Battle Scene[0]/Wave 1[0]/Mossbone Mother[0]'
$authority,$replica=if($GuestFirst){$GuestProfile,$HostProfile}else{$HostProfile,$GuestProfile}
function Read-Boss([string]$profile){
    $file=& $debug -Profile $profile -Slot $slots[$profile] -CombatInventory
    Get-Content -LiteralPath $file -Raw | ConvertFrom-Json
}
function Wait-Boss([string]$profile,[scriptblock]$predicate){
    $deadline=[DateTime]::UtcNow.AddSeconds(20)
    do {
        $state=Read-Boss $profile
        if (& $predicate $state) { return $state }
        Start-Sleep -Milliseconds 400
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Boss condition did not settle for $profile."
}
function Wait-Ranking([string]$profile) {
    $deadline=[DateTime]::UtcNow.AddSeconds(15)
    $expectedEpoch = if ($Handoff) { 2 } else { 1 }
    do {
        $latest = Select-String -LiteralPath $manifests[$profile].liveBepInExLog -Pattern '\[ranking\] epoch=' |
            Select-Object -Last 1
        if ($latest.Line -match '\[ranking\] epoch=(\d+) rev=(\d+) damage=((?:SilkHost|SilkGuest)=\d+,(?:SilkHost|SilkGuest)=\d+)$') {
            $contribution = $Matches[3]
            $epoch, $revision = [int]$Matches[1], [int]$Matches[2]
            $byName = @{}
            foreach ($row in $contribution.Split(',')) {
                $name, $damage = $row.Split('=')
                $byName[$name] = [int]$damage
            }
            if ($epoch -eq $expectedEpoch -and $byName.SilkHost -gt 0 -and $byName.SilkGuest -gt 0 -and
                $byName.SilkHost + $byName.SilkGuest -eq 120) {
                Write-Host $latest.Line
                return "epoch=$epoch rev=$revision damage=$contribution"
            }
        }
        Start-Sleep -Milliseconds 250
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Missing the final 120 HP split on ${profile}. Last ranking: $($latest.Line)"
}
if ($VerifyRoars -or $MeasureFrames) {
    if ($HostSlot -ne 1 -or $GuestSlot -ne 2 -or $GuestFirst -or $NewGame -or $Handoff -or $BossRanking) {
        throw 'The isolated roar check uses Host slot 1 and Guest slot 2 with fixture saves.'
    }
    . (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
    $profiles = @($HostProfile, $GuestProfile)
    $fixtures = @('host-default.dat', 'guest-default.dat' | ForEach-Object { Join-Path $PSScriptRoot "../artifacts/fixtures/$_" })
    $fixture = Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot '../examples/debug-room-state.json') | ConvertFrom-Json
    $fixture.cheats.invincible = $true
    try {
        $case = Initialize-RoomTestCase $profiles $fixtures $Port 'native-mossbone-roars' $fixture $false $started `
            -SkipBuild ([bool]$UsePrebuilt) -SequentialJoin $true
        for ($side = 0; $side -lt 2; $side++) {
            $run = $case.Runs[$side].Data
            $entry = Invoke-RoomRpc $run 'legacy' @{target='Tut_03'; argument='right1'; fromScene='Tut_01'; slot=$side+1} 40
            $ready = Invoke-RoomRpc $run 'wait.until' @{timeoutMs=12000; scene='Tut_03'; ready=$true; roomReady=$true} 17
            $entry | ConvertTo-Json -Depth 15 | Set-Content -LiteralPath (Join-Path $case.CaseDirs[$side] 'native-entry.json')
            if (!$ready.data.matched) { throw "Side $side did not enter the native Mossbone Mother scene." }
        }
        if ($MeasureFrames) {
            function Invoke-MotherTrace([hashtable]$options) {
                Invoke-RoomRpcParallel @(for ($n=0; $n -lt 2; $n++) {
                    @{RunData=$case.Runs[$n].Data; Method='debug.motion'; Params=$options; TimeoutSeconds=20}
                })
            }
            $null = Invoke-MotherTrace @{seconds=25; frameCounters=$true}
            $timer = [Diagnostics.Stopwatch]::StartNew()
        }
        for ($side = 0; $side -lt 2; $side++) {
            $null = Invoke-RoomRpc $case.Runs[$side].Data 'legacy' @{target='@combat-approach-mother'; slot=$side+1}
        }
        $pattern = '\[boss-cue\] roar (?:send|replay) state=(?<state>.+?) event=(?<event>START|BURST|END) sequence=(?<sequence>\d+)(?: emitterState=(?<emitter>.*))?'
        $deadline = [DateTime]::UtcNow.AddSeconds(18)
        do {
            $events = @(for ($side = 0; $side -lt 2; $side++) {
                $liveLog = $case.Runs[$side].Data.liveBepInExLog
                $roars = @(Select-String -LiteralPath $liveLog -Pattern $pattern | Where-Object { $_.LineNumber -gt $case.LogOffsets[$liveLog] } |
                    ForEach-Object {
                        $groups = $_.Matches[0].Groups
                        [pscustomobject]@{state=$groups['state'].Value; event=$groups['event'].Value;
                            sequence=[uint32]$groups['sequence'].Value; emitter=$groups['emitter'].Value}
                    })
                ,$roars
            })
            $start = $events[0] | Where-Object { $_.state -cin @('Roar', 'Roar 2') -and $_.event -ceq 'START' }
            $stop = $events[0] | Where-Object { $_.state -ceq 'Roar End' -and $_.event -ceq 'END' } | Select-Object -First 1
            $guestStart = $events[1] | Where-Object { $_.sequence -in $start.sequence -and $_.emitter -cmatch '^(Emit|Re Start)' }
            $guestEnd = $events[1] | Where-Object { $_.sequence -eq $stop.sequence -and $_.event -ceq 'END' -and $_.emitter -ceq 'Final Burst' }
            if ($guestStart -and $guestEnd) { break }
            Start-Sleep -Milliseconds 250
        } while ([DateTime]::UtcNow -lt $deadline)
        for ($side = 0; $side -lt 2; $side++) {
            ConvertTo-Json -InputObject $events[$side] | Set-Content -LiteralPath (Join-Path $case.CaseDirs[$side] 'native-roars.json')
        }
        if (!$guestStart -or !$guestEnd) { throw "Mossbone Mother did not replay its native start and explicit Roar End. $($case.CaseDirs -join ', ')" }
        if ($MeasureFrames) {
            # Alternate test strikes so both authority and replica contribute during sampling.
            for ($hit=0; $hit -lt 20 -and $timer.Elapsed.TotalSeconds -lt 24; $hit++) {
                $side = 1 - ($hit % 2)
                $actor = (Invoke-RoomRpc $case.Runs[$side].Data 'scene.query' @{}).data.hero
                if ($actor.canAttack -and !$actor.controlRelinquished) {
                    $null = Invoke-RoomRpc $case.Runs[$side].Data 'legacy' @{target='@combat-attack'; argument=$target; slot=$side+1} 10
                }
                Start-Sleep -Milliseconds 750
            }
            $remainingMs = 25300 - $timer.ElapsedMilliseconds
            if ($remainingMs -gt 0) { Start-Sleep -Milliseconds $remainingMs }
            $traces = Invoke-MotherTrace @{stop=$true}
            for ($side=0; $side -lt 2; $side++) {
                $dst = Join-Path $case.CaseDirs[$side] 'mother-frames.json'
                Copy-Item -LiteralPath $traces[$side].data.path -Destination $dst
                $trace = Get-Content -Raw -LiteralPath $dst | ConvertFrom-Json
                $times = $trace.frameTimes
                if ($trace.windowTiming.window.endedBy -ne 'time-limit' -or $times.Count -lt 20 -or
                    $times[-1]-$times[0] -lt 24.5 -or $trace.frameCounters.rows.Count -ne $times.Count) {
                    throw "Incomplete frame capture: $dst"
                }
                $ms = @(for ($j=1; $j -lt $times.Count; $j++) { 1000*($times[$j]-$times[$j-1]) }) | Sort-Object
                Write-Host ('Side {0}: frames={1} p99={2:F2}ms max={3:F2}ms >=100ms={4} {5}' -f $side,$times.Count,$ms[[int][Math]::Floor($ms.Count*.99)],$ms[-1],@($ms | Where-Object { $_ -ge 100 }).Count,$dst)
            }
        }
        Write-Host "Verified the guest's native Mossbone Mother roar and explicit Roar End. $($case.CaseDirs -join ', ')"
    } finally { Stop-RoomTestClients $started }
    return
}
try {
    foreach($profile in $HostProfile,$GuestProfile) {
        $launch = & $start -Profile $profile -RoomTest -Configuration Release -BossRanking:$BossRanking -TeammateStatus
        $launch | Out-Host
        $started.Add($profile)
        $line = $launch | Where-Object { $_ -like 'Run manifest: *' } | Select-Object -Last 1
        $manifests[$profile] = Get-Content -LiteralPath $line.Substring('Run manifest: '.Length) -Raw | ConvertFrom-Json
        if ($NewGame) {
            & $debug -Profile $profile -Slot $slots[$profile] -NewGame | Out-Host
            & $debug -Profile $profile -Save | Out-Host
        } else { & $debug -Profile $profile -Slot $slots[$profile] -Load | Out-Host }
    }
    if ($manifests[$HostProfile].storage -eq $manifests[$GuestProfile].storage -or
        $manifests[$HostProfile].pluginSha256 -ne $manifests[$GuestProfile].pluginSha256) {
        throw 'Boss test isolation or build identity mismatch.'
    }
    & $debug -Profile $HostProfile -RoomAction Host -RoomArgument $Port | Out-Host
    foreach($profile in $HostProfile,$GuestProfile) {
        & $debug -Profile $profile -RoomAction Join -RoomArgument $Port | Out-Host
    }
    $before = @{}
    $journalRecord = 'Mossbone Mother'
    foreach($profile in $authority,$replica) {
        & $debug -Profile $profile -FromScene Tut_01 -Slot $slots[$profile] -Scene Tut_03 -Gate right1 | Out-Host
        $initial=Read-Boss $profile
        $before[$profile] = $initial.mossMother
        if (!$initial.mossMother -or $initial.mossMother.defeated -or $initial.mossMother.encountered -or
            ($initial.mossMother.journalKills | Where-Object { $_.record -ceq $journalRecord -and $_.kills -gt 0 })) {
            throw 'Use an untouched Mossbone Mother test save.'
        }
        if (($initial.enemies | Where-Object path -CEQ $target).journalRecord -cne $journalRecord) {
            throw 'Native Mossbone Mother journal record is missing.'
        }
    }
    foreach($profile in $authority,$replica) {
        & $debug -Profile $profile -Slot $slots[$profile] -ApproachMother | Out-Host
    }
    foreach($profile in $authority,$replica){
        $open=Wait-Boss $profile {param($state) $state.mossMother.encountered -and @($state.mossMother.controllers | Where-Object state -EQ Closed).Count -eq 2}
        Write-Host "$profile entered the native fight and closed both gates."
    }
    $originalAuthority = $authority
    $receiver = $replica
    $remaining = 120
    for($attempt=0;$attempt -lt 42;$attempt++){
        $sample=Read-Boss $authority
        $boss=$sample.enemies | Where-Object path -CEQ $target
        if ($sample.mossMother.defeated -or !$boss -or $boss.dead) { break }
        & $debug -Profile $receiver -Slot $slots[$receiver] -CombatAttack $target | Out-Host
        Start-Sleep -Milliseconds 750
        if ($receiver -eq $replica) {
            $remote = Read-Boss $authority
            $remaining = ($remote.enemies | Where-Object path -CEQ $target).hp
            if ($remaining -lt 120) {
                Write-Host "Remote native strikes settled to $remaining HP."
                $receiver = $authority
                if ($Handoff) {
                    & $debug -Profile $originalAuthority -FromScene Tut_03 -Slot $slots[$originalAuthority] -Scene Tut_01 -Gate left1 | Out-Host
                    $taken = Wait-Boss $replica { param($state) ($state.enemies | Where-Object path -CEQ $target).bodyType -eq 'Dynamic' }
                    if (($taken.enemies | Where-Object path -CEQ $target).hp -ne $remaining) { throw 'Handoff lost settled HP.' }
                    $authority, $replica = $replica, $originalAuthority
                    $receiver = $authority
                    & $debug -Profile $replica -FromScene Tut_01 -Slot $slots[$replica] -Scene Tut_03 -Gate right1 | Out-Host
                    & $debug -Profile $replica -Slot $slots[$replica] -ApproachMother | Out-Host
                    $null = Wait-Boss $replica { param($state) $state.mossMother.encountered -and
                        ($state.enemies | Where-Object path -CEQ $target).hp -eq $remaining }
                    Write-Host "Authority transferred to $authority at $remaining HP."
                    for ($strike = 0; $strike -lt 8; $strike++) {
                        & $debug -Profile $replica -Slot $slots[$replica] -CombatAttack $target | Out-Host
                        Start-Sleep -Milliseconds 750
                        $afterHandoff = Read-Boss $authority
                        if (($afterHandoff.enemies | Where-Object path -CEQ $target).hp -lt $remaining) { break }
                    }
                    if (($afterHandoff.enemies | Where-Object path -CEQ $target).hp -ge $remaining) { throw 'The returning replica could not damage the new authority.' }
                }
            } elseif ($attempt -ge 7) { throw 'Eight replica strikes failed to reach native authority.' }
        }
    }
    foreach($profile in $authority,$replica){
        $won=Wait-Boss $profile {param($state) $state.mossMother.defeated}
        $won.mossMother.gates | Format-Table path,active,door,blocked,target,entry | Out-Host
        Write-Host "$profile shards=$($won.mossMother.shards) (before $($before[$profile].shards)), shard drops=$(@($won.mossMother.drops).Count)"
        if ($won.mossMother.shards -ne $before[$profile].shards -or $won.mossMother.rosaries -ne $before[$profile].rosaries -or
            @($won.mossMother.drops).Count -ne 0) { throw 'First-clear currency differs from the native baseline.' }
        $reward = $won.mossMother.journalKills | Where-Object record -CEQ $journalRecord
        if (!$reward -or $reward.kills -ne 1) { throw "$profile did not record exactly one native Boss journal kill." }
        Write-Host "$profile received a native Mossbone Mother journal kill."
        & $debug -Profile $profile -Screenshot | Out-Host
    }
    if ($BossRanking) {
        $hostRanking = Wait-Ranking $HostProfile
        $guestRanking = Wait-Ranking $GuestProfile
        if ($hostRanking -cne $guestRanking) { throw "Final rankings differ. Host: $hostRanking. Guest: $guestRanking" }
        foreach ($profile in $HostProfile,$GuestProfile) {
            $readHud = {
                param([string]$action)
                $file = & $debug -Profile $profile -RoomAction $action
                Get-Content -LiteralPath $file -Raw | ConvertFrom-Json
            }
            $visible = & $readHud 'Hud'
            if (!$visible.rankingVisible -or $visible.suppressed -or !$visible.audioMuted) { throw "Ranking HUD unavailable for $profile." }
            $shownShot = & $debug -Profile $profile -Screenshot
            $hidden = & $readHud 'Hud-Ranking-Key'
            if ($hidden.rankingVisible) { throw "F1 did not hide the ranking for $profile." }
            $hiddenShot = & $debug -Profile $profile -Screenshot
            $shown = & $readHud 'Hud-Ranking-Key'
            if (!$shown.rankingVisible) { throw "F1 did not restore the ranking for $profile." }
            [pscustomobject]@{ profile=$profile; rankingShown=$shownShot; rankingHidden=$hiddenShot } | Format-List | Out-Host
        }
    }
    foreach($profile in $authority,$replica){
        & $debug -Profile $profile -Slot $slots[$profile] -ExitMother | Out-Host
        & $debug -Profile $profile -Save | Out-Host
    }
} finally {
    $started.Reverse()
    foreach($profile in $started){
        try { & $debug -Profile $profile -Quit | Out-Host }
        catch { Write-Warning "Failed to stop $profile. $($_.Exception.Message)" }
    }
}
Write-Output 'Both saves recorded native Mossbone Mother defeat and one journal kill, then entered Bone Bottom through the authored door.'

[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$HostProfile,
    [Parameter(Mandatory)][string]$GuestProfile,
    [Parameter(Mandatory)][ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })][string]$HostFixture,
    [Parameter(Mandatory)][ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })][string]$GuestFixture,
    [ValidateRange(1024,65535)][int]$Port = 28375,
    [switch]$ReuseClients,
    [switch]$MapStateOnly
)

$ErrorActionPreference = 'Stop'
if ($HostProfile -eq $GuestProfile) { throw 'Use two isolated profiles.' }
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
$debug = Join-Path $PSScriptRoot 'Invoke-DebugWarp.ps1'
$started = [Collections.Generic.List[string]]::new()

function Read-Hud([string]$Profile, [string]$Action = 'Hud') {
    $raw = & $debug -Profile $Profile -RoomAction $Action -NoArchive
    return ($raw | ConvertFrom-Json)
}

function Wait-Hud([string]$Profile, [scriptblock]$Predicate, [int]$TimeoutSeconds, [string]$Description) {
    $deadline = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
    $last = $null
    while ([DateTime]::UtcNow -lt $deadline) {
        $last = Read-Hud $Profile
        if (& $Predicate $last) { return $last }
        Start-Sleep -Milliseconds 150
    }
    throw "Timed out waiting for $Description on '$Profile'. Last HUD: $($last | ConvertTo-Json -Depth 6 -Compress)"
}

function Wait-LogLine([string]$LogPath, [int]$SkipLines, [string]$Pattern, [int]$TimeoutSeconds, [string]$Description) {
    $deadline = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
    while ([DateTime]::UtcNow -lt $deadline) {
        $match = Get-Content -LiteralPath $LogPath | Select-Object -Skip $SkipLines | Where-Object { $_ -match $Pattern } | Select-Object -Last 1
        if ($match) { return $match }
        Start-Sleep -Milliseconds 150
    }
    throw "Timed out waiting for log pattern '$Pattern' ($Description) in $LogPath"
}

function Assert-True([bool]$Condition, [string]$Message) {
    if (!$Condition) { throw $Message }
}

try {
    $roomCase = Initialize-RoomTestCase @($HostProfile,$GuestProfile) @($HostFixture,$GuestFixture) $Port 'ui-and-tp' `
        @{ cheats = @{ invincible = $true }; playerFlags = @{ HasMossGrottoMap = $true; defeatedMossMother = $false; encounteredMossMother = $false } } $ReuseClients.IsPresent $started $false @($Port, $Port) $false $false $true

    $hostRun = $roomCase.Runs[0].Data
    $guestRun = $roomCase.Runs[1].Data
    $hostLogStart = @(Get-Content -LiteralPath $hostRun.liveBepInExLog).Count
    $guestLogStart = @(Get-Content -LiteralPath $guestRun.liveBepInExLog).Count

    # 1. Default-off verification for both TeammateStatus and BossDamageRanking.
    $defaultHost = Read-Hud $HostProfile
    Assert-True (!$defaultHost.statusEnabled) 'Expected TeammateStatus default-off before toggling'
    Assert-True (!$defaultHost.rankingEnabled) 'Expected BossDamageRanking default-off before toggling'

    # 2. Enable Teammate Status live via `/schud on` chat command and verify own row + peer row + RTT + native masks.
    & $debug -Profile $HostProfile -RoomAction Chat -RoomArgument '/schud on' -NoArchive | Out-Null
    $statusHud = Wait-Hud $HostProfile {
        param($h)
        $own = $h.teammates | Where-Object { $_.own -eq $true -and $_.name -eq 'SilkHost' -and $null -ne $_.rttMs -and $_.rttMs -ge 0 }
        $peer = $h.teammates | Where-Object { $_.own -eq $false -and $_.name -eq 'SilkGuest' -and $_.state -eq '' -and $null -ne $_.rttMs -and $_.rttMs -ge 0 -and $_.health -ge 1 }
        $h.statusEnabled -and $null -eq $h.suppressed -and $own -and $peer -and $h.usingNativeMasks -and $h.renderedStatusCount -eq 2
    } 15 'Teammate Status HUD with own row, peer row, RTT ms, and native masks'

    # Verify native Pause & Chat suppression.
    $null = Read-Hud $HostProfile 'Hud-Toggle-Pause'
    $null = Wait-Hud $HostProfile { param($h) $h.suppressed -eq 'menu' -and $h.paused -and $h.renderedStatusCount -eq 0 } 6 'HUD pause suppression'
    $null = Read-Hud $HostProfile 'Hud-Toggle-Pause'
    $null = Wait-Hud $HostProfile { param($h) $null -eq $h.suppressed -and $h.renderedStatusCount -eq 2 } 6 'HUD resume after unpause'

    $null = Read-Hud $HostProfile 'Hud-Open-Chat'
    $null = Wait-Hud $HostProfile { param($h) $h.suppressed -eq 'chat' -and $h.chatOpen } 6 'HUD chat suppression'
    $null = Read-Hud $HostProfile 'Hud-Close-Chat'
    $null = Wait-Hud $HostProfile { param($h) $null -eq $h.suppressed -and $h.renderedStatusCount -eq 2 } 6 'HUD resume after closing chat'
    Start-Sleep -Milliseconds 350

    # Capture screenshot showing HC-grade Teammate Status HUD.
    $statusShot = & $debug -Profile $HostProfile -Screenshot -Label 'hud-teammate-status' -ArchiveDir $roomCase.CaseDirs[0]
    # Map service smoke check: open the Guest map through the harness API, hold
    # the reported open state past the 850ms repair interval, and capture the
    # Host UI. This exercises map-service state only (not Hornet's Map Control FSM).
    $null = Read-Hud $GuestProfile 'Hud-Map-Open'
    $null = Wait-Hud $GuestProfile { param($h) $h.mapOpen } 8 'Guest map service open'
    Start-Sleep -Milliseconds 1800
    $peerMapShot = & $debug -Profile $HostProfile -Screenshot -Label 'guest-map-open-ui-state' -ArchiveDir $roomCase.CaseDirs[0]
    $null = Read-Hud $GuestProfile 'Hud-Map-Close'
    $null = Wait-Hud $GuestProfile { param($h) !$h.mapOpen } 6 'Guest map service close'

    # 3. Teammate Map Markers on Silksong GameMap (without mutating exploration state).
    & $debug -Profile $HostProfile -Slot 1 -FromScene Tut_01 -Scene Tut_02 -Gate right1 | Out-Null
    $mapReady = Wait-Hud $HostProfile {
        param($h)
        $entry = $h.mapEntries | Where-Object { $_.name -eq 'SilkGuest' -and $_.fresh -and $_.hasMap }
        $h.localHasMap -and $null -ne $entry
    } 15 'valid native GameMap coordinate projection for Host and Guest'

    $beforeScenesMapped = (Invoke-RoomRpc $hostRun 'scene.query' @{ playerDataFields = @('respawnScene'); limit = 1 }).data
    $null = Read-Hud $HostProfile 'Hud-Map-Open'
    $mapOpened = Wait-Hud $HostProfile {
        param($h)
        $entry = $h.mapEntries | Where-Object { $_.name -eq 'SilkGuest' -and $_.iconActive }
        $h.mapOpen -and $h.activeMapMarkers -ge 1 -and $null -ne $entry
    } 8 'active teammate marker on open native GameMap'
    $null = Read-Hud $HostProfile 'Hud-Map-Close'
    $mapClosed = Wait-Hud $HostProfile { param($h) !$h.mapOpen -and $h.activeMapMarkers -eq 0 } 6 'teammate marker hidden on map close'
    if ($MapStateOnly) {
        Write-Host "MapState PASSED: Guest map service remained open for 1.8s; Host UI screenshot: $peerMapShot; teammate map markers opened/closed."
        return
    }

    # 4. `/tp <teammate>` chat command: usage error, unknown target, cross-scene prefix warp, and quoted same-scene warp.
    $guestBeforeRespawn = (Invoke-RoomRpc $guestRun 'scene.query' @{ playerDataFields = @('respawnScene', 'respawnMarkerName'); limit = 1 }).data
    & $debug -Profile $GuestProfile -RoomAction Chat -RoomArgument '/tp' -NoArchive | Out-Null
    $null = Wait-LogLine $guestRun.liveBepInExLog $guestLogStart '用法：/tp <队友名>' 6 '/tp usage message'
    & $debug -Profile $GuestProfile -RoomAction Chat -RoomArgument '/tp NobodyHere' -NoArchive | Out-Null
    $null = Wait-LogLine $guestRun.liveBepInExLog $guestLogStart '找不到在线队友：NobodyHere' 6 '/tp missing target message'

    # Some current guest fixtures already include Tut_02 in scenesMapped. Only
    # assert the unvisited-scene denial when the fixture actually satisfies it.
    $guestProgress = (Invoke-RoomRpc $guestRun 'scene.query' @{ playerDataFields = @('scenesMapped'); limit = 1 }).data
    $guestVisitedScenes = @($guestProgress.playerData.scenesMapped)
    if ($guestVisitedScenes -notcontains 'Tut_02') {
        & $debug -Profile $GuestProfile -RoomAction Chat -RoomArgument '/tp SilkH' -NoArchive | Out-Null
        $null = Wait-LogLine $guestRun.liveBepInExLog $guestLogStart '\[tp\] denied .*reason=unvisited scene=Tut_02' 8 'Guest denied teleport to unvisited Tut_02'
        $afterDenied = (Invoke-RoomRpc $guestRun 'scene.query' @{ limit = 1 }).data
        Assert-True ($afterDenied.scene -eq 'Tut_01') 'Expected guest to stay in Tut_01 after denied teleport'
        Write-Host 'Unvisited Tut_02 teleport denied; guest stayed in Tut_01.'
    } else {
        Write-Host 'Guest fixture already maps Tut_02; skipped the unvisited-scene denial assertion.'
    }

    # Visit the room through the native transition so the same target becomes eligible.
    & $debug -Profile $GuestProfile -Slot 2 -FromScene Tut_01 -Scene Tut_02 -Gate right1 -NoArchive | Out-Null
    & $debug -Profile $GuestProfile -Slot 2 -FromScene Tut_02 -Scene Tut_01 -Gate left1 -NoArchive | Out-Null

    $visitAfterReturn = (Invoke-RoomRpc $guestRun 'scene.query' @{ limit = 1 }).data.visit
    $null = Wait-LogLine $guestRun.liveBepInExLog $guestLogStart "\[room\] member .* visit=$visitAfterReturn slot=2 scene=Tut_01 present=True" 10 'Guest gameplay visit confirmed after the round trip'

    # Cross-scene `/tp` with unique prefix (`SilkH` -> `SilkHost` in `Tut_02`).
    & $debug -Profile $GuestProfile -RoomAction Chat -RoomArgument '/tp SilkH' -NoArchive | Out-Null
    $null = Wait-LogLine $guestRun.liveBepInExLog $guestLogStart '\[tp\] arrived mode=cross-scene scene=Tut_02' 20 'Guest cross-scene /tp arrival in Tut_02'
    $null = Invoke-RoomRpc $guestRun 'wait.until' @{ timeoutMs = 8000; scene = 'Tut_02'; ready = $true }
    $hostPosAfterCross = (Invoke-RoomRpc $hostRun 'scene.query' @{ limit = 1 }).data
    $guestPosAfterCross = (Invoke-RoomRpc $guestRun 'scene.query' @{ playerDataFields = @('respawnScene', 'respawnMarkerName'); limit = 1 }).data
    Assert-True ($guestPosAfterCross.scene -eq 'Tut_02' -and $guestPosAfterCross.ready) 'Expected Guest playable in Tut_02 after cross-scene /tp'
    $distCross = [Math]::Sqrt([Math]::Pow($guestPosAfterCross.hero.x - $hostPosAfterCross.hero.x, 2) + [Math]::Pow($guestPosAfterCross.hero.y - $hostPosAfterCross.hero.y, 2))
    Assert-True ($distCross -le 3.5) "Expected Guest to land near Host after cross-scene /tp, distance=$([Math]::Round($distCross, 2))"
    Assert-True ($guestPosAfterCross.playerData.respawnScene -eq $guestBeforeRespawn.playerData.respawnScene) 'Expected /tp NOT to modify Guest respawnScene'

    # Same-scene `/tp` with quoted name after Host walks left natively on the Tut_02 platform.
    $walkRoute = Join-Path $roomCase.CaseDirs[0] 'walk-left.json'
    [IO.File]::WriteAllText($walkRoute, '[{"ms":500,"keys":["Left"]}]', [Text.UTF8Encoding]::new($false))
    & $debug -Profile $HostProfile -Slot 1 -FromScene Tut_02 -InputRouteFile $walkRoute -NoArchive | Out-Null
    Start-Sleep -Milliseconds 400
    $hostPosBeforeSame = (Invoke-RoomRpc $hostRun 'scene.query' @{ limit = 1 }).data
    $hostMoved = [Math]::Sqrt([Math]::Pow($hostPosBeforeSame.hero.x - $hostPosAfterCross.hero.x, 2) + [Math]::Pow($hostPosBeforeSame.hero.y - $hostPosAfterCross.hero.y, 2))
    Assert-True ($hostMoved -ge 1.5) "Expected Host to move before same-scene /tp, moved=$([Math]::Round($hostMoved, 2))"
    & $debug -Profile $GuestProfile -RoomAction Chat -RoomArgument '/tp "SilkHost"' -NoArchive | Out-Null
    $null = Wait-LogLine $guestRun.liveBepInExLog $guestLogStart '\[tp\] arrived mode=same-scene scene=Tut_02' 10 'Guest same-scene /tp arrival'
    $guestPosAfterSame = (Invoke-RoomRpc $guestRun 'scene.query' @{ limit = 1 }).data
    $distSame = [Math]::Sqrt([Math]::Pow($guestPosAfterSame.hero.x - $hostPosBeforeSame.hero.x, 2) + [Math]::Pow($guestPosAfterSame.hero.y - $hostPosBeforeSame.hero.y, 2))
    Assert-True ($distSame -le 2.5) "Expected Guest near Host after same-scene /tp, distance=$([Math]::Round($distSame, 2))"

    # 5. Offline fade-out row and reconnect recovery.
    & $debug -Profile $GuestProfile -RoomAction Leave -NoArchive | Out-Null
    $offlineHud = Wait-Hud $HostProfile {
        param($h)
        $peer = $h.teammates | Where-Object { $_.name -eq 'SilkGuest' -and $_.offline -eq $true -and $_.state -eq 'Disconnected' -and $null -eq $_.rttMs }
        $null -ne $peer
    } 10 'disconnected teammate offline fade-out row'
    & $debug -Profile $GuestProfile -RoomAction Join -RoomArgument $Port -NoArchive | Out-Null
    $null = Wait-Hud $HostProfile {
        param($h)
        $peer = $h.teammates | Where-Object { $_.name -eq 'SilkGuest' -and $_.offline -eq $false -and $null -ne $_.rttMs -and $_.rttMs -ge 0 }
        $null -ne $peer
    } 12 'reconnected teammate recovery on HUD'

    # 6. Damage Ranking UI (Host-enabled, Mossbone Mother split damage, percentage bars, F1 local toggle).
    $null = Read-Hud $HostProfile 'Hud-Ranking-On'
    & $debug -Profile $HostProfile -Slot 1 -FromScene Tut_02 -Scene Tut_03 -Gate right1 | Out-Null
    & $debug -Profile $GuestProfile -Slot 2 -FromScene Tut_02 -Scene Tut_03 -Gate right1 | Out-Null
    & $debug -Profile $HostProfile -Slot 1 -ApproachMother | Out-Null
    & $debug -Profile $GuestProfile -Slot 2 -ApproachMother | Out-Null
    $waitMotherEnd = [DateTime]::UtcNow.AddSeconds(15)
    while ([DateTime]::UtcNow -lt $waitMotherEnd) {
        $hc = (& $debug -Profile $HostProfile -Slot 1 -CombatInventory -NoArchive | ConvertFrom-Json)
        $gc = (& $debug -Profile $GuestProfile -Slot 2 -CombatInventory -NoArchive | ConvertFrom-Json)
        if ($hc.mossMother.encountered -and $gc.mossMother.encountered) { break }
        Start-Sleep -Milliseconds 350
    }

    $bossPath = 'Black Thread States[0]/Normal World[0]/Battle Scene[0]/Wave 1[0]/Mossbone Mother[0]'
    for ($i = 0; $i -lt 4; $i++) {
        & $debug -Profile $GuestProfile -Slot 2 -CombatAttack $bossPath -NoArchive | Out-Null
        Start-Sleep -Milliseconds 500
        $rkCheck = Read-Hud $HostProfile
        if ($rkCheck.rankingRows | Where-Object { $_.name -eq 'SilkGuest' -and $_.damage -gt 0 }) { break }
    }
    for ($i = 0; $i -lt 4; $i++) {
        & $debug -Profile $HostProfile -Slot 1 -CombatAttack $bossPath -NoArchive | Out-Null
        Start-Sleep -Milliseconds 500
        $rkCheck = Read-Hud $HostProfile
        if ($rkCheck.rankingRows | Where-Object { $_.name -eq 'SilkHost' -and $_.damage -gt 0 }) { break }
    }

    $rankHud = Wait-Hud $HostProfile {
        param($h)
        $h.rankingVisible -and $h.rankingTitle -eq 'Mossbone Mother' -and $h.renderedRankingCount -eq 2 -and
            ($h.rankingRows | Where-Object { $_.name -eq 'SilkHost' -and $_.damage -gt 0 }) -and
            ($h.rankingRows | Where-Object { $_.name -eq 'SilkGuest' -and $_.damage -gt 0 })
    } 10 'live Mossbone Mother damage ranking with both players'
    $guestRankHud = Wait-Hud $GuestProfile {
        param($h)
        $h.rankingVisible -and $h.rankingTitle -eq 'Mossbone Mother' -and @($h.rankingRows).Count -eq 2
    } 10 'Guest receiving live Mossbone Mother damage ranking'

    # Capture screenshot showing Teammate Status + Damage Ranking overlay together.
    $rankShot = & $debug -Profile $HostProfile -Screenshot -Label 'hud-damage-ranking' -ArchiveDir $roomCase.CaseDirs[0]

    # Verify F1 local visibility toggle works independently on Host without hiding Guest's board.
    $null = Read-Hud $HostProfile 'Hud-Ranking-Key'
    $hiddenRank = Wait-Hud $HostProfile { param($h) !$h.rankingVisible -and $h.renderedRankingCount -eq 0 } 5 'F1 hides local ranking board'
    $guestStillVisible = Read-Hud $GuestProfile
    Assert-True ($guestStillVisible.rankingVisible) 'Expected Host F1 toggle NOT to hide Guest ranking board'
    $null = Read-Hud $HostProfile 'Hud-Ranking-Key'
    $null = Wait-Hud $HostProfile { param($h) $h.rankingVisible -and $h.renderedRankingCount -eq 2 } 5 'F1 restores local ranking board'

    # Reset overrides cleanly so subsequent warm-client cases start at defaults.
    $null = Read-Hud $HostProfile 'Hud-Status-Off'
    $null = Read-Hud $HostProfile 'Hud-Ranking-Off'

    Write-Host ("UiAndTp PASSED: TeammateStatus(RTT=$($statusHud.localRttMs)ms, nativeMasks=$($statusHud.usingNativeMasks)), " +
        "MapMarkers(localMap=($([Math]::Round($mapReady.localMapX,2)),$([Math]::Round($mapReady.localMapY,2))), active=$($mapOpened.activeMapMarkers)), " +
        "/tp(crossDist=$([Math]::Round($distCross,2)), sameDist=$([Math]::Round($distSame,2))), " +
        "DamageRanking(rows=$(@($rankHud.rankingRows).Count), F1=OK). Shots: $statusShot, $rankShot")
} finally {
    Stop-RoomTestClients $started
}

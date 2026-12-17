[CmdletBinding()]
param(
    [string]$HostProfile = 'p22-song04-a',
    [string]$GuestProfile = 'p22-song04-b',
    [string]$HostFixture = (Join-Path $PSScriptRoot '../artifacts/fixtures/host-default.dat'),
    [string]$GuestFixture = (Join-Path $PSScriptRoot '../artifacts/fixtures/guest-default.dat'),
    [int]$Port = 28359,
    [switch]$Modes,
    [string]$CrestId = 'Hunter',
    [switch]$ReuseClients
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
$debug = Join-Path $PSScriptRoot 'Invoke-DebugWarp.ps1'
$profiles = @($HostProfile, $GuestProfile)
$started = [Collections.Generic.List[string]]::new()
$state = Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot '../examples/debug-room-state.json') | ConvertFrom-Json
$state.crest = [pscustomobject]@{ id = $CrestId }
$state.stats.needleUpgrades = 0
$state.stats.silk = 0
# Prevent the fixture's native silk-heart regeneration from contaminating
# attacker/non-attacker resource deltas. This is a disposable save setting.
$state.stats.silkHearts = 0
$state.cheats.invincible = $true
$state.cheats.infiniteSilk = $false
function Inventory([int]$side) {
    (& $debug -Profile $profiles[$side] -Slot ($side + 1) -CombatInventory -NoArchive) | ConvertFrom-Json
}
function Silk([int]$side) {
    $result = Invoke-RoomRpc $roomCase.Runs[$side].Data 'scene.query' @{ playerDataFields = @('silk', 'silkMax') }
    return $result.data
}
# Hunter upgrade attacks can leave a native recovery window after the first
# paired contact. Retry only a pre-attack readiness refusal: no contact ran.
function Invoke-ReadyAttack([int]$side, [string]$path) {
    $deadline = [DateTime]::UtcNow.AddSeconds(5)
    while ($true) {
        try {
            & $debug -Profile $profiles[$side] -Slot ($side + 1) -CombatAttack $path | Out-Host
            return
        } catch {
            if ($_.Exception.Message -notmatch 'The hero cannot attack yet' -or [DateTime]::UtcNow -ge $deadline) {
                $diagnostic = Invoke-RoomRpc $roomCase.Runs[$side].Data 'scene.query' @{}
                [IO.File]::WriteAllText((Join-Path $roomCase.CaseDirs[$side] 'attack-refused.json'), ($diagnostic.data | ConvertTo-Json -Depth 16))
                throw
            }
            Start-Sleep -Milliseconds 150
        }
    }
}
try {
    $roomCase = Initialize-RoomTestCase $profiles @($HostFixture, $GuestFixture) $Port 'hit-silk' $state $ReuseClients.IsPresent $started
    for ($side = 0; $side -lt 2; $side++) {
        & $debug -Profile $profiles[$side] -Slot ($side + 1) -Scene Tut_02 -Gate right1 | Out-Host
    }
    # Allow native crest transition and combat binding to finish after the entry callback.
    Start-Sleep -Milliseconds 1000
    $before = @(Inventory 0; Inventory 1)
    $candidates = @($before[0].enemies | Where-Object { $_.active -and !$_.dead -and $_.hp -ge 10 -and !$_.specialDeath -and $_.path -ne 'MossBone Crawler (1)[0]' -and $_.position.x -gt 30 -and $_.position.x -lt 130 } | Select-Object -First 2)
    if ($candidates.Count -ne 2) { throw 'Two live generic ordinary enemies are required in Tut_02.' }
    [IO.File]::WriteAllText((Join-Path $roomCase.CaseDirs[0] 'before.json'), ($before | ConvertTo-Json -Depth 16))
    $silkBefore = @(Silk 0; Silk 1)
    [IO.File]::WriteAllText((Join-Path $roomCase.CaseDirs[0] 'silk-before.json'), ($silkBefore | ConvertTo-Json -Depth 16))
    for ($side = 1; $side -ge 0; $side--) {
        $path = $candidates[$side].path
        $prior = @(Silk 0; Silk 1)
        Invoke-ReadyAttack $side $path
        $other = 1 - $side
        $sceneShot = & $debug -Profile $profiles[$other] -Screenshot -Label "remote-reaper-scene-post-attack-side-$side" -ArchiveDir $roomCase.CaseDirs[$other]
        Write-Host "Remote post-attack scene snapshot: $sceneShot"
        Start-Sleep -Milliseconds 300
        $after = @(Inventory 0; Inventory 1)
        $silkAfter = @(Silk 0; Silk 1)
        [IO.File]::WriteAllText((Join-Path $roomCase.CaseDirs[$side] "after-side-$side.json"), (@{ combat = $after; silk = $silkAfter } | ConvertTo-Json -Depth 16))
        Write-Host ($silkAfter | ConvertTo-Json -Depth 8 -Compress)
        $hostEnemy = $after[0].enemies | Where-Object path -EQ $path
        $guestEnemy = $after[1].enemies | Where-Object path -EQ $path
        if ($hostEnemy -and $guestEnemy -and $hostEnemy.hp -ne $guestEnemy.hp) { throw 'Shared HP disagrees.' }
        if ($hostEnemy -and !$hostEnemy.dead -and $hostEnemy.hp -ge $candidates[$side].hp) { throw 'Native attack missed; no damage acceptance evidence.' }
        if ($CrestId -in @('Hunter_v2', 'Hunter_v3')) {
            if ($silkAfter[$side].hero.hunterMeterHits -ne $prior[$side].hero.hunterMeterHits + 1 -or
                $silkAfter[1 - $side].hero.hunterMeterHits -ne $prior[1 - $side].hero.hunterMeterHits) {
                throw "Native Hunter meter did not settle only on actual attacker $side."
            }
        }
        $other = 1 - $side
        if ($silkAfter[$side].playerData.silk -ne $prior[$side].playerData.silk + 1) { throw "Actual attacker side $side did not gain exactly one silk." }
        if ($silkAfter[$other].playerData.silk -ne $prior[$other].playerData.silk) { throw 'Silk incorrectly awarded to the non-attacking player.' }
    }
    if ($Modes) {
        $matrix = @(
            @{ mode = 'Full'; first = $true; forbidden = $false; gain = 1; duplicate = $true },
            @{ mode = 'FirstHit'; first = $true; forbidden = $false; gain = 1 },
            @{ mode = 'FirstHit'; first = $false; forbidden = $false; gain = 0 },
            @{ mode = 'None'; first = $true; forbidden = $false; gain = 0 },
            @{ mode = 'Full'; first = $true; forbidden = $true; gain = 0 },
            @{ mode = 'Full'; first = $true; forbidden = $false; gain = 1; delayed = $true },
            @{ mode = 'Full'; first = $true; forbidden = $false; gain = 1; zeroDamage = $true }
        )
        $results = [Collections.Generic.List[object]]::new()
        foreach ($scenario in $matrix) {
            $available = Inventory 0
            $target = $available.enemies | Where-Object { $_.active -and !$_.dead -and $_.hp -ge 5 -and !$_.specialDeath -and $_.path -ne 'MossBone Crawler (1)[0]' -and $_.position.x -gt 30 -and $_.position.x -lt 130 } | Select-Object -First 1
            if (!$target) { throw 'No native generic enemy remains for silk-mode contact.' }
            for ($side = 0; $side -lt 2; $side++) {
                $null = Invoke-RoomRpc $roomCase.Runs[$side].Data 'combat.hitOptions' @{ path = $target.path; mode = $scenario.mode; first = $scenario.first; forbidden = $scenario.forbidden; zeroDamage = [bool]$scenario.zeroDamage }
            }
            $null = Invoke-RoomRpc $roomCase.Runs[1].Data 'fault.inject' @{ target = 'network'; mode = 'capture'; channel = 'recv:Combat'; kind = 'WorldHitResult'; count = 1 }
            if ($scenario.duplicate) {
                $null = Invoke-RoomRpc $roomCase.Runs[1].Data 'fault.inject' @{ target = 'network'; mode = 'duplicate'; channel = 'send:Combat'; kind = 'WorldHitRequest'; count = 1 }
            }
            if ($scenario.delayed) {
                $null = Invoke-RoomRpc $roomCase.Runs[1].Data 'fault.inject' @{ target = 'network'; mode = 'delayMs'; channel = 'send:Combat'; kind = 'WorldHitRequest'; count = 1; ms = 350 }
            }
            $prior = @(Silk 0; Silk 1)
            Invoke-ReadyAttack 1 $target.path
            Start-Sleep -Milliseconds 700
            $after = @(Inventory 0; Inventory 1)
            $resource = @(Silk 0; Silk 1)
            $hpHost = $after[0].enemies | Where-Object path -CEQ $target.path
            $hpGuest = $after[1].enemies | Where-Object path -CEQ $target.path
            if ($hpHost -and $hpGuest -and $hpHost.hp -ne $hpGuest.hp) { throw 'Silk-mode shared HP disagrees.' }
            if ($scenario.zeroDamage) {
                if (!$hpHost -or $hpHost.hp -ne $target.hp) { throw 'Zero-rounded native contact changed HP.' }
            } elseif ($hpHost -and $hpHost.hp -ge $target.hp) { throw 'Silk-mode native contact did not cause damage.' }
            if ($resource[1].playerData.silk -ne $prior[1].playerData.silk + $scenario.gain -or $resource[0].playerData.silk -ne $prior[0].playerData.silk) {
                throw "Incorrect silk settlement for $($scenario.mode), first=$($scenario.first), forbidden=$($scenario.forbidden)."
            }
            if ($CrestId -in @('Hunter_v2', 'Hunter_v3')) {
                $meterGain = if ($scenario.mode -eq 'None' -or $scenario.forbidden) { 0 } else { 1 }
                if ($resource[1].hero.hunterMeterHits -ne $prior[1].hero.hunterMeterHits + $meterGain -or
                    $resource[0].hero.hunterMeterHits -ne $prior[0].hero.hunterMeterHits) { throw 'Native Hunter meter receipt is incorrect.' }
            }
            $replay = Invoke-RoomRpc $roomCase.Runs[1].Data 'fault.inject' @{ target = 'network'; mode = 'replay'; channel = 'recv:Combat' }
            if ($replay.data.replayed -ne 1) { throw 'Expected one captured silk-result packet.' }
            Start-Sleep -Milliseconds 150
            $replayed = @(Silk 0; Silk 1)
            if ($replayed[1].playerData.silk -ne $resource[1].playerData.silk) { throw 'Duplicate permission awarded silk again.' }
            $results.Add(@{ scenario = $scenario; path = $target.path; prior = $prior; after = $resource; replay = $replay.data })
            for ($side = 0; $side -lt 2; $side++) {
                $null = Invoke-RoomRpc $roomCase.Runs[$side].Data 'combat.hitOptions' @{ clear = $true }
                $null = Invoke-RoomRpc $roomCase.Runs[$side].Data 'fault.clear' @{ target = 'network' }
            }
        }
        [IO.File]::WriteAllText((Join-Path $roomCase.CaseDirs[0] 'native-silk-modes.json'), ($results | ConvertTo-Json -Depth 20))
        Write-Host 'Seven native silk-mode scenarios passed, including duplicate/delayed requests and replayed one-shot permissions.'
    }
    Write-Host "Paired native damage and attacker-only silk passed. Evidence: $($roomCase.CaseDirs -join ', ')"
} finally {
    if ($roomCase) {
        for ($side = 0; $side -lt 2; $side++) {
            $null = Invoke-RoomRpc $roomCase.Runs[$side].Data 'combat.hitOptions' @{ clear = $true }
            $null = Invoke-RoomRpc $roomCase.Runs[$side].Data 'fault.clear' @{ target = 'network' }
        }
    }
    Stop-RoomTestClients $started
}

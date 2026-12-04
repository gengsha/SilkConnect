[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$HostProfile,
    [Parameter(Mandatory)][string]$GuestProfile,
    [Parameter(Mandatory)][ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })][string]$HostFixture,
    [Parameter(Mandatory)][ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })][string]$GuestFixture,
    [ValidateRange(1024,65535)][int]$Port = 28354,
    [switch]$ReuseClients
)

$ErrorActionPreference = 'Stop'
if ($HostProfile -eq $GuestProfile) { throw 'Use two isolated profiles.' }
$debug = Join-Path $PSScriptRoot 'Invoke-DebugWarp.ps1'
. (Join-Path $PSScriptRoot 'RoomTestSession.ps1')
$profiles = @($HostProfile, $GuestProfile)
$fixtures = @($HostFixture, $GuestFixture)
$started = [Collections.Generic.List[string]]::new()
$fixtureState = Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot '../examples/debug-room-state.json') | ConvertFrom-Json
$fixtureState.cheats.invincible = $true

function Wait-Encounter([int]$side, [scriptblock]$predicate, [string]$description) {
    $deadline = [DateTime]::UtcNow.AddSeconds(18)
    do {
        $raw = & $debug -Profile $profiles[$side] -Slot ($side + 1) -CombatInventory -NoArchive
        $data = $raw | ConvertFrom-Json
        $state = $data.encounters | Where-Object id -EQ 2
        if ($state -and (& $predicate $state)) {
            $dir = $roomCase.CaseDirs[$side]
            $safe = ($description -replace '[^a-zA-Z0-9._-]+', '-').Trim('-')
            if ($safe.Length -gt 48) { $safe = $safe.Substring(0, 48) }
            $seq = (@(Get-ChildItem -LiteralPath $dir -File -ErrorAction SilentlyContinue | Where-Object { $_.Name -match '^\d{3}-' }).Count + 1).ToString('000')
            $file = Join-Path $dir "${seq}-${safe}.json"
            [IO.File]::WriteAllText($file, ($data | ConvertTo-Json -Depth 12), [Text.UTF8Encoding]::new($false))
            return [pscustomobject]@{ File = $file; State = $state }
        }
        Start-Sleep -Milliseconds 120
    } while ([DateTime]::UtcNow -lt $deadline)
    $dir = $roomCase.CaseDirs[$side]
    $file = Join-Path $dir 'timeout-last-sample.json'
    [IO.File]::WriteAllText($file, ($data | ConvertTo-Json -Depth 12), [Text.UTF8Encoding]::new($false))
    throw "$description failed for $($profiles[$side]). Last sample $file"
}

function Walk([int]$side, [float]$x) {
    & $debug -Profile $profiles[$side] -Slot ($side + 1) -EncounterWalkX $x | ForEach-Object { Write-Host $_ }
}

function Strike([int]$side, [string]$path, [switch]$Once) {
    $attack = @{ Profile = $profiles[$side]; Slot = $side + 1; EncounterStrike = $path }
    if ($Once) { $attack.AttackCount = 1 }
    try { $file = & $debug @attack }
    catch {
        # A previous native slash may have killed this target and advanced the wave.
        # Accept an absent target only with its exact death receipt in this visit.
        $unknown = "Unknown enemy path: $path"
        if ($Once -or !$_.Exception.Message.Contains($unknown)) { throw }
        $log = $roomCase.Runs[$side].Data.liveBepInExLog
        $pattern = "event=combat\.damage .* visit=$($authority.Visit) scene=`"Chapel_Wanderer`" slot=$($side + 1) enemy=`"$([regex]::Escape($path))`" .* dead=True$"
        # The file reply can reach PowerShell before BepInEx flushes its log.
        $deadline = [DateTime]::UtcNow.AddSeconds(3)
        do {
            $death = Select-RoomTestLog -LiteralPath $log -Pattern $pattern | Select-Object -Last 1
            if (!$death) { Start-Sleep -Milliseconds 100 }
        } until ($death -or [DateTime]::UtcNow -ge $deadline)
        if (!$death) { throw }
        Write-Host "Target already died in this visit. $($death.Line)"
        return
    }
    $state = Get-Content -Raw -LiteralPath $file | ConvertFrom-Json
    if (!$Once -and !$state.defeated) { throw "Native needle did not defeat $path. See $file" }
}

function Open-RightGate($state) {
    return @($state.gateColliders | Where-Object { $_.path -match '/Battle Gate Bone \(1\)\[0\]' -and $_.active }).Count -eq 0
}

try {
    $roomCase = Initialize-RoomTestCase $profiles $fixtures $Port 'wanderer' $fixtureState $ReuseClients.IsPresent $started
    $left = $roomCase.Runs[0].Data

    for ($side = 0; $side -lt 2; $side++) {
        & $debug -Profile $profiles[$side] -Slot ($side + 1) -Scene Chapel_Wanderer -Gate left1 | ForEach-Object { Write-Host $_ }
        # Step off each ledge before reversing through the arena's east side.
        Walk $side 49
        $null = Wait-Encounter $side { param($s) $s.hero.x -ge 48 -and $s.hero.y -lt 108 -and !$s.started } 'Upper approach'
        Walk $side 66
        $null = Wait-Encounter $side { param($s) $s.hero.x -ge 64 -and $s.hero.y -lt 83 -and !$s.started } 'Reached the arena floor'
    }
    Walk 1 37
    $first = Wait-Encounter 1 { param($s) $s.started -and $s.currentWaveIndex -eq 0 -and $s.currentEnemies -eq 3 -and !(Open-RightGate $s) } 'Guest native wave one'
    $authority = Wait-RoomEncounterAuthority $left.liveBepInExLog 1
    Assert-RoomEncounterOwner $authority $left.liveBepInExLog 'Chapel_Wanderer' 2
    Write-Host "Guest entered first $($first.File). $($authority.Line)"
    foreach ($enemy in $first.State.waves[0].enemies) { Strike 1 $enemy.path }
    $waveTwo = Wait-Encounter 1 { param($s) $s.currentWaveIndex -eq 1 -and $s.currentEnemies -eq 2 } 'Guest native wave two'
    $target = $waveTwo.State.waves[1].enemies | Where-Object path -Like '*/Pilgrim 02[[]0[]]'
    for ($i = 0; $i -lt 8; $i++) {
        Strike 1 $target.path -Once
        $file = & $debug -Profile $GuestProfile -Slot 2 -CombatInventory
        $state = (Get-Content -Raw -LiteralPath $file | ConvertFrom-Json).encounters | Where-Object id -EQ 2
        $hurt = $state.waves[1].enemies | Where-Object path -CEQ $target.path
        if ($hurt.hp -gt 0 -and $hurt.hp -lt $target.hp) { break }
    }
    if ($hurt.hp -le 0 -or $hurt.hp -ge $target.hp) { throw "Expected a wounded wave-two survivor. See $file" }
    Write-Host "Guest wave two HP $($hurt.hp). Evidence $file"
    Walk 0 46
    $corridor = Wait-Encounter 0 { param($s) $s.hero.x -lt 47 -and $s.hero.x -gt 44 -and !$s.started -and (Open-RightGate $s) } 'Late player walked through the open arena gate'
    Write-Host "Host stayed outside the trigger with unobstructed entry $($corridor.File)"
    Walk 0 37
    $late = Wait-Encounter 0 {
        param($s)
        $replica = $s.waves[1].enemies | Where-Object path -CEQ $target.path
        $s.started -and $s.currentWaveIndex -eq 1 -and $s.currentEnemies -eq 2 -and !(Open-RightGate $s) -and
            $replica.hp -eq $hurt.hp -and $replica.active -and @($s.waves[0].enemies | Where-Object { $_.active -or !$_.dead }).Count -eq 0
    } 'Late player received wave two with HP and retired wave one'
    Write-Host "Host received wave two $($late.File)"

    for ($wave = 1; $wave -lt 4; $wave++) {
        $snapshot = Wait-Encounter 1 { param($s) $s.currentWaveIndex -eq $wave -and $s.waves[$wave].active } "Guest wave $($wave + 1)"
        foreach ($enemy in $snapshot.State.waves[$wave].enemies) { Strike 1 $enemy.path }
    }
    for ($side = 0; $side -lt 2; $side++) {
        $clear = Wait-Encounter $side { param($s) $s.completed -and (Open-RightGate $s) } 'Native settlement and open east gate'
        Walk $side 46
        $null = Wait-Encounter $side { param($s) $s.hero.x -lt 47 -and $s.hero.x -gt 44 } 'Inside the cleared arena before exit'
        Walk $side 56
        $exited = Wait-Encounter $side { param($s) $s.hero.x -gt 55 -and (Open-RightGate $s) } 'Walked across the reopened east gate'
        Write-Host "Native completion $($clear.File). Passed the arena exit $($exited.File)"
    }
} finally {
    Stop-RoomTestClients $started
}
